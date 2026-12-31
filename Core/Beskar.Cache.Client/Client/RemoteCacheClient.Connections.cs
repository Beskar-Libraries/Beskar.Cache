using System.Net;
using System.Runtime.CompilerServices;
using Beskar.Cache.Client.Internal;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Enums;
using Beskar.Memory.Results;
using Beskar.Networking.Abstractions.Enums;
using Beskar.Networking.Abstractions.Errors;
using Beskar.Networking.Abstractions.Interfaces;

namespace Beskar.Cache.Client.Client;

public sealed partial class RemoteCacheClient
{
   private async ValueTask<Result<ActiveCacheConnection, CacheError>> EnsureLaneConnectedAsync(
      ConnectionLane lane,
      EndPoint endPoint,
      CancellationToken ct,
      bool forceConnect)
   {
      var current = Volatile.Read(ref lane.ActiveConnection);
      if (current is not null && !current.IsClosed)
      {
         return current;
      }

      if (!forceConnect && !_autoReconnect)
      {
         return CacheError.Create(CacheErrorCode.NotConnected, "Cache client is not connected.");
      }

      CancellationToken disposeToken;
      try
      {
         disposeToken = _disposeCts.Token;
      }
      catch (ObjectDisposedException)
      {
         return DisposedError;
      }

      using var waitCts = ct.CanBeCanceled
         ? CancellationTokenSource.CreateLinkedTokenSource(ct, disposeToken)
         : null;
      var waitToken = waitCts?.Token ?? disposeToken;

      try
      {
         await lane.ConnectLock.WaitAsync(waitToken).ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
         return Volatile.Read(ref _disposed) != 0 ? DisposedError : CancelledError;
      }
      catch (ObjectDisposedException)
      {
         return DisposedError;
      }

      try
      {
         if (Volatile.Read(ref _disposed) != 0)
         {
            return DisposedError;
         }

         current = Volatile.Read(ref lane.ActiveConnection);
         if (current is not null && !current.IsClosed)
         {
            return current;
         }

         if (current is not null)
         {
            Interlocked.CompareExchange(ref lane.ActiveConnection, null, current);
            await current.CloseAsync(CacheError.Create(CacheErrorCode.NotConnected, "Reconnecting.")).ConfigureAwait(false);
         }

         using var connectCts = ct.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(ct, disposeToken)
            : CancellationTokenSource.CreateLinkedTokenSource(disposeToken);
         connectCts.CancelAfter(_connectTimeout);

         var networkClient = _clientFactory();
         Result<INetworkSession, NetworkCodeError> connectResult;
         try
         {
            connectResult = await networkClient.ConnectAsync(endPoint, connectCts.Token).ConfigureAwait(false);
         }
         catch (OperationCanceledException)
         {
            await networkClient.DisposeAsync().ConfigureAwait(false);
            if (Volatile.Read(ref _disposed) != 0)
            {
               return DisposedError;
            }

            return ct.IsCancellationRequested ? CancelledError : TimeoutError;
         }
         catch (Exception ex)
         {
            await networkClient.DisposeAsync().ConfigureAwait(false);
            return CacheError.Create(CacheErrorCode.TransportError, ex.Message);
         }

         if (connectResult.Failed)
         {
            await networkClient.DisposeAsync().ConfigureAwait(false);
            LogConnectFailed(_logger, endPoint, connectResult.Error.Message);
            return CacheError.Create(CacheErrorCode.NotConnected, connectResult.Error.Message);
         }

         var session = connectResult.Success;
         Result<INetworkStream, NetworkCodeError> streamResult;
         try
         {
            streamResult = await session.OpenStreamAsync(NetworkStreamDirection.Bidirectional, connectCts.Token).ConfigureAwait(false);
         }
         catch (OperationCanceledException)
         {
            await session.DisposeAsync().ConfigureAwait(false);
            await networkClient.DisposeAsync().ConfigureAwait(false);
            if (Volatile.Read(ref _disposed) != 0)
            {
               return DisposedError;
            }

            return ct.IsCancellationRequested ? CancelledError : TimeoutError;
         }
         catch (Exception ex)
         {
            await session.DisposeAsync().ConfigureAwait(false);
            await networkClient.DisposeAsync().ConfigureAwait(false);
            return CacheError.Create(CacheErrorCode.TransportError, ex.Message);
         }

         if (streamResult.Failed)
         {
            await session.DisposeAsync().ConfigureAwait(false);
            await networkClient.DisposeAsync().ConfigureAwait(false);
            return CacheError.Create(CacheErrorCode.TransportError, streamResult.Error.Message);
         }

         ActiveCacheConnection connection;
         try
         {
            connection = new ActiveCacheConnection(
               lane,
               networkClient,
               session,
               streamResult.Success,
               _maxFrameBodyBytes,
               _maxWriteBatchSize,
               _returnFrameWriterCallback,
               _executeScheduledDrainCallback);
         }
         catch (Exception ex)
         {
            await streamResult.Success.DisposeAsync().ConfigureAwait(false);
            await session.DisposeAsync().ConfigureAwait(false);
            await networkClient.DisposeAsync().ConfigureAwait(false);
            return CacheError.Create(CacheErrorCode.TransportError, ex.Message);
         }

         connection.ReceiveLoopTask = Task.Run(() => ReceiveLoopAsync(lane, connection, endPoint), CancellationToken.None);

         var helloResponse = await SendOnConnection(
            lane,
            connection,
            CacheOpCode.Hello,
            decodeAsPrimitive: false,
            (Token: _authTokenBytes, NodeId: _clientNodeId),
            static (writer, corrId, state) =>
            {
               ReadOnlySpan<byte> tokenSpan = state.Token ?? [];
               CacheFrameCodec.WriteHelloRequest(writer, corrId, 0, tokenSpan, state.NodeId);
            },
            _connectTimeout,
            connectCts.Token).ConfigureAwait(false);

         if (helloResponse.HasTransportError)
         {
            var helloError = helloResponse.TransportError;
            if (Volatile.Read(ref _disposed) != 0)
            {
               helloError = DisposedError;
            }
            else if (helloError.Code == CacheErrorCode.Cancelled
               && !ct.IsCancellationRequested
               && connectCts.IsCancellationRequested)
            {
               helloError = TimeoutError;
            }

            await connection.CloseAsync(helloError).ConfigureAwait(false);
            return helloError;
         }

         if (helloResponse.Status != CacheResponseStatus.Ok)
         {
            var authError = DecodeError(helloResponse);
            await connection.CloseAsync(authError).ConfigureAwait(false);
            return authError;
         }

         if (!CacheFrameCodec.TryDecodeHelloResponse(helloResponse.BodySpan, out var hello))
         {
            var protoError = CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Hello response.");
            await connection.CloseAsync(protoError).ConfigureAwait(false);
            return protoError;
         }

         var negotiatedMaxFrame = Math.Min(_maxFrameBodyBytes, Math.Max(1024, hello.MaxFrameBodyBytes));
         var metadata = new CacheNodeMetadata(
            hello.TopologyMode,
            hello.TopologyEpoch,
            negotiatedMaxFrame,
            hello.ServerFeatures);

         connection.ServerMaxFrameBodyBytes = negotiatedMaxFrame;
         connection.NodeMetadata = metadata;
         _nodeMetadata = metadata;

         if (Volatile.Read(ref _disposed) != 0)
         {
            await connection.CloseAsync(DisposedError).ConfigureAwait(false);
            return DisposedError;
         }

         Volatile.Write(ref lane.ActiveConnection, connection);

         RemoteCacheClientMetrics.RecordConnected();
         LogConnected(_logger, endPoint, negotiatedMaxFrame);
         return connection;
      }
      finally
      {
         try
         {
            lane.ConnectLock.Release();
         }
         catch (ObjectDisposedException)
         {
            // ignored
         }
      }
   }

   private async Task ReceiveLoopAsync(ConnectionLane lane, ActiveCacheConnection connection, EndPoint endPoint)
   {
      if (!connection.DisposeGuard.TryEnter())
      {
         return;
      }

      var reader = connection.Stream.Transport.Input;
      var ct = connection.LoopCts.Token;
      var closeReason = CacheError.Create(CacheErrorCode.NotConnected, "Server closed the connection.");

      try
      {
         while (!ct.IsCancellationRequested)
         {
            var readResult = await reader.ReadAsync(ct).ConfigureAwait(false);
            var buffer = readResult.Buffer;
            CacheError protocolError;

            while (CacheFrameCodec.TryReadFrame(
               ref buffer,
               _maxFrameBodyBytes,
               out var header,
               out var body,
               out protocolError))
            {
               if (connection.TryRemovePending(header.CorrelationId, out var pending))
               {
                  if (pending.ExpectedOpCode == CacheOpCode.Get && header.Status == CacheResponseStatus.Ok)
                  {
                     if (pending.DecodeAsPrimitive)
                     {
                        if (CacheFrameCodec.TryDecodeGetPrimitiveResponse(body, out var decodedPrim, out var tooLarge))
                        {
                           pending.Complete(RawCacheResponse.FromDecodedPrimitive(decodedPrim));
                        }
                        else if (tooLarge)
                        {
                           pending.Fail(CacheError.Create(CacheErrorCode.TypeMismatch, "Entry payload exceeds inline primitive bounds."));
                        }
                        else
                        {
                           pending.Fail(CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Get response."));
                        }
                     }
                     else if (CacheFrameCodec.TryDecodeGetResponse(body, out var decodedGet))
                     {
                        pending.Complete(RawCacheResponse.FromDecodedGet(decodedGet));
                     }
                     else
                     {
                        pending.Fail(CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Get response."));
                     }
                  }
                  else
                  {
                     pending.Complete(RawCacheResponse.FromSequence(header.Status, in body));
                  }
               }
            }

            if (protocolError.Code != CacheErrorCode.None)
            {
               closeReason = protocolError;
               reader.AdvanceTo(buffer.End);
               break;
            }

            reader.AdvanceTo(buffer.Start, buffer.End);

            if (readResult.IsCompleted)
            {
               break;
            }
         }
      }
      catch (OperationCanceledException)
      {
         closeReason = CacheError.Create(CacheErrorCode.NotConnected, "Client receive loop stopped.");
      }
      catch (Exception ex)
      {
         closeReason = CacheError.Create(CacheErrorCode.TransportError, ex.Message);
      }
      finally
      {
         Interlocked.CompareExchange(ref lane.ActiveConnection, null, connection);
         connection.FailAllPending(closeReason);
         LogDisconnected(_logger, endPoint, closeReason.Message);
         ReleaseConnectionGuard(connection);
         _ = CloseConnectionInBackgroundAsync(lane, connection, closeReason);
      }
   }

   private void SweepExpiredDeadlines()
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      var nowTicks = _timeProvider.GetUtcNow().UtcTicks;

      for (var i = 0; i < _lanes.Length; i++)
      {
         var connection = Volatile.Read(ref _lanes[i].ActiveConnection);
         if (connection is null || connection.Pending.IsEmpty)
         {
            continue;
         }

         foreach (var pair in connection.Pending)
         {
            var deadline = pair.Value.DeadlineUtcTicks;
            if (deadline > 0 && nowTicks >= deadline)
            {
               if (connection.TryRemovePending(pair.Key, out var expired))
               {
                  RemoteCacheClientMetrics.RecordTimeout();
                  expired.Fail(TimeoutError);
               }
            }
         }
      }
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private static void ReleaseConnectionGuard(ActiveCacheConnection connection)
   {
      if (connection.DisposeGuard.Exit())
      {
         connection.CompleteDeferredDispose();
      }
   }

   private static Task CloseConnectionInBackgroundAsync(ConnectionLane lane, ActiveCacheConnection connection, CacheError error)
   {
      Interlocked.CompareExchange(ref lane.ActiveConnection, null, connection);
      return Task.Run(() => connection.CloseAsync(error).AsTask(), CancellationToken.None);
   }
}
