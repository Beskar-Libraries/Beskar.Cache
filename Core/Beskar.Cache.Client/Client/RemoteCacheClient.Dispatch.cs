using System.Buffers;
using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Beskar.Cache.Client.Internal;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Contracts.Routing;
using Beskar.Cache.Protocol.Enums;

namespace Beskar.Cache.Client.Client;

public sealed partial class RemoteCacheClient
{
   private ValueTask<RawCacheResponse> ExecuteStringKeyRequest(
      CacheOpCode opCode,
      string key,
      bool decodeAsPrimitive,
      CancellationToken ct)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult(RawCacheResponse.FromTransportError(DisposedError));
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult(RawCacheResponse.FromTransportError(CancelledError));
      }

      if ((long)key.Length * 3 <= KeyStackThreshold)
      {
         Span<byte> stackKey = stackalloc byte[KeyStackThreshold];
         var keyLen = Encoding.UTF8.GetBytes(key, stackKey);
         var keySpan = stackKey[..keyLen];
         var slot = CacheSlotCalculator.ComputeSlot(keySpan);
         var laneIndex = _router.ResolvePoolLane(slot, _lanes.Length);
         var lane = _lanes[laneIndex];
         var connection = Volatile.Read(ref lane.ActiveConnection);

         if (connection is not null && !connection.IsClosed)
         {
            if (TryWaitInFlightGateImmediate(out var gateDisposed))
            {
               return SendPreEncodedKeyOnConnectedLane(lane, connection, opCode, decodeAsPrimitive, keySpan, ct);
            }

            if (gateDisposed)
            {
               return ValueTask.FromResult(RawCacheResponse.FromTransportError(DisposedError));
            }
         }

         var endPoint = _router.ResolveEndPoint(slot);
         return ExecuteOnLane(
            lane,
            endPoint,
            opCode,
            decodeAsPrimitive,
            expectedBodyBytes: 0,
            (Op: opCode, Key: key),
            static (writer, corrId, state) => WriteStringKeyFrame(writer, state.Op, corrId, state.Key),
            ct);
      }

      var largeSlot = CacheSlotCalculator.ComputeSlot(key);
      return ExecuteKeyedRequest(
         largeSlot,
         opCode,
         decodeAsPrimitive,
         (Op: opCode, Key: key),
         static (writer, corrId, state) => WriteStringKeyFrame(writer, state.Op, corrId, state.Key),
         ct);
   }

   private ValueTask<RawCacheResponse> SendPreEncodedKeyOnConnectedLane(
      ConnectionLane lane,
      ActiveCacheConnection connection,
      CacheOpCode opCode,
      bool decodeAsPrimitive,
      ReadOnlySpan<byte> keyUtf8,
      CancellationToken ct)
   {
      var correlationId = NextCorrelationId();
      var deadlineTicks = ComputeDeadlineTicks(_operationTimeout);
      var pending = _requestPool.Get(null);
      pending.Prepare(connection, correlationId, opCode, decodeAsPrimitive, deadlineTicks, _inFlightGate, _requestPool);

      var inFlight = connection.RegisterPending(correlationId, pending);

      if (connection.IsClosed)
      {
         var removed = connection.TryRemovePending(correlationId, out _);
         pending.ReleaseBeforeAwait(returnToPool: removed);
         return ValueTask.FromResult(RawCacheResponse.FromTransportError(ClosedBeforeWriteError));
      }

      if (ct.CanBeCanceled)
      {
         pending.AttachCancellation(ct.UnsafeRegister(CancellationCallback, pending));
      }

      if (pending.IsCompleted)
      {
         return pending.AsValueTask();
      }

      try
      {
         if (inFlight == 1 && Interlocked.CompareExchange(ref connection.WriterState, 1, 0) == 0)
         {
            var directTask = TryDirectWriteKeyAndFlush(lane, connection, opCode, correlationId, keyUtf8);
            if (directTask.IsCompletedSuccessfully)
            {
               if (directTask.Result)
               {
                  RemoteCacheClientMetrics.RecordRequestSent();
                  return pending.AsValueTask();
               }

               if (connection.TryRemovePending(correlationId, out _))
               {
                  pending.ReleaseBeforeAwait(returnToPool: true);
                  return ValueTask.FromResult(RawCacheResponse.FromTransportError(ClosedBeforeWriteError));
               }

               return pending.AsValueTask();
            }

            return FinishSendAfterAsyncWriteAsync(connection, correlationId, pending, directTask);
         }

         if (TryEnqueueKeyFrameAndScheduleDrain(connection, opCode, correlationId, keyUtf8))
         {
            RemoteCacheClientMetrics.RecordRequestSent();
            return pending.AsValueTask();
         }

         if (connection.TryRemovePending(correlationId, out _))
         {
            pending.ReleaseBeforeAwait(returnToPool: true);
            return ValueTask.FromResult(RawCacheResponse.FromTransportError(ClosedBeforeWriteError));
         }

         return pending.AsValueTask();
      }
      catch (Exception ex)
      {
         var removed = connection.TryRemovePending(correlationId, out _);
         pending.ReleaseBeforeAwait(returnToPool: removed);
         var error = CacheError.Create(CacheErrorCode.TransportError, ex.Message);
         _ = CloseConnectionInBackgroundAsync(lane, connection, error);
         return ValueTask.FromResult(RawCacheResponse.FromTransportError(error));
      }
   }

   private ValueTask<RawCacheResponse> ExecuteKeyedRequest<TState>(
      ushort slot,
      CacheOpCode opCode,
      bool decodeAsPrimitive,
      TState state,
      Action<IBufferWriter<byte>, uint, TState> writeFrame,
      CancellationToken ct)
   {
      var laneIndex = _router.ResolvePoolLane(slot, _lanes.Length);
      var endPoint = _router.ResolveEndPoint(slot);
      return ExecuteOnLane(_lanes[laneIndex], endPoint, opCode, decodeAsPrimitive, expectedBodyBytes: 0, state, writeFrame, ct);
   }

   private ValueTask<RawCacheResponse> ExecuteKeyedSizedRequest<TState>(
      ushort slot,
      CacheOpCode opCode,
      long expectedBodyBytes,
      TState state,
      Action<IBufferWriter<byte>, uint, TState> writeFrame,
      CancellationToken ct)
   {
      var laneIndex = _router.ResolvePoolLane(slot, _lanes.Length);
      var endPoint = _router.ResolveEndPoint(slot);
      return ExecuteOnLane(_lanes[laneIndex], endPoint, opCode, decodeAsPrimitive: false, expectedBodyBytes, state, writeFrame, ct);
   }

   private ValueTask<RawCacheResponse> ExecuteControlRequest<TState>(
      CacheOpCode opCode,
      TState state,
      Action<IBufferWriter<byte>, uint, TState> writeFrame,
      CancellationToken ct)
   {
      return ExecuteOnLane(_lanes[0], _router.ResolveControlEndPoint(), opCode, decodeAsPrimitive: false, expectedBodyBytes: 0, state, writeFrame, ct);
   }

   private ValueTask<RawCacheResponse> ExecuteControlSizedRequest<TState>(
      CacheOpCode opCode,
      long expectedBodyBytes,
      TState state,
      Action<IBufferWriter<byte>, uint, TState> writeFrame,
      CancellationToken ct)
   {
      return ExecuteOnLane(_lanes[0], _router.ResolveControlEndPoint(), opCode, decodeAsPrimitive: false, expectedBodyBytes, state, writeFrame, ct);
   }

   private ValueTask<RawCacheResponse> ExecuteOnLane<TState>(
      ConnectionLane lane,
      EndPoint endPoint,
      CacheOpCode opCode,
      bool decodeAsPrimitive,
      long expectedBodyBytes,
      TState state,
      Action<IBufferWriter<byte>, uint, TState> writeFrame,
      CancellationToken ct)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult(RawCacheResponse.FromTransportError(DisposedError));
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult(RawCacheResponse.FromTransportError(CancelledError));
      }

      var connection = Volatile.Read(ref lane.ActiveConnection);
      if (connection is not null && !connection.IsClosed)
      {
         if (expectedBodyBytes > 0 && expectedBodyBytes > connection.ServerMaxFrameBodyBytes)
         {
            return ValueTask.FromResult(RawCacheResponse.FromTransportError(
               CacheError.Create(
                  CacheErrorCode.ValueTooLarge,
                  string.Create(CultureInfo.InvariantCulture, $"Request body ({expectedBodyBytes} bytes) exceeds negotiated server MaxFrameBodyBytes ({connection.ServerMaxFrameBodyBytes})."))));
         }

         return SendOnConnection(
            lane,
            connection,
            opCode,
            decodeAsPrimitive,
            state,
            writeFrame,
            _operationTimeout,
            ct);
      }

      return ConnectAndSendOnLaneAsync(lane, endPoint, opCode, decodeAsPrimitive, expectedBodyBytes, state, writeFrame, ct);
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private async ValueTask<RawCacheResponse> ConnectAndSendOnLaneAsync<TState>(
      ConnectionLane lane,
      EndPoint endPoint,
      CacheOpCode opCode,
      bool decodeAsPrimitive,
      long expectedBodyBytes,
      TState state,
      Action<IBufferWriter<byte>, uint, TState> writeFrame,
      CancellationToken ct)
   {
      var connectionResult = await EnsureLaneConnectedAsync(lane, endPoint, ct, forceConnect: false).ConfigureAwait(false);
      if (connectionResult.Failed)
      {
         return RawCacheResponse.FromTransportError(connectionResult.Error);
      }

      var connection = connectionResult.Success;
      if (expectedBodyBytes > 0 && expectedBodyBytes > connection.ServerMaxFrameBodyBytes)
      {
         return RawCacheResponse.FromTransportError(
            CacheError.Create(
               CacheErrorCode.ValueTooLarge,
               string.Create(CultureInfo.InvariantCulture, $"Request body ({expectedBodyBytes} bytes) exceeds negotiated server MaxFrameBodyBytes ({connection.ServerMaxFrameBodyBytes}).")));
      }

      return await SendOnConnection(
         lane,
         connection,
         opCode,
         decodeAsPrimitive,
         state,
         writeFrame,
         _operationTimeout,
         ct).ConfigureAwait(false);
   }

   private ValueTask<RawCacheResponse> SendOnConnection<TState>(
      ConnectionLane lane,
      ActiveCacheConnection connection,
      CacheOpCode opCode,
      bool decodeAsPrimitive,
      TState state,
      Action<IBufferWriter<byte>, uint, TState> writeFrame,
      TimeSpan timeout,
      CancellationToken ct)
   {
      if (!TryWaitInFlightGateImmediate(out var gateDisposed))
      {
         if (gateDisposed)
         {
            return ValueTask.FromResult(RawCacheResponse.FromTransportError(DisposedError));
         }

         return SendOnConnectionWaitGateAsync(lane, connection, opCode, decodeAsPrimitive, state, writeFrame, timeout, ct);
      }

      return SendOnConnectionWithGateAcquired(lane, connection, opCode, decodeAsPrimitive, state, writeFrame, timeout, ct);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private bool TryWaitInFlightGateImmediate(out bool disposed)
   {
      disposed = false;
      try
      {
         return _inFlightGate.Wait(0);
      }
      catch (ObjectDisposedException)
      {
         disposed = true;
         return false;
      }
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private async ValueTask<RawCacheResponse> SendOnConnectionWaitGateAsync<TState>(
      ConnectionLane lane,
      ActiveCacheConnection connection,
      CacheOpCode opCode,
      bool decodeAsPrimitive,
      TState state,
      Action<IBufferWriter<byte>, uint, TState> writeFrame,
      TimeSpan timeout,
      CancellationToken ct)
   {
      try
      {
         await _inFlightGate.WaitAsync(ct).ConfigureAwait(false);
      }
      catch (OperationCanceledException)
      {
         return RawCacheResponse.FromTransportError(CancelledError);
      }
      catch (ObjectDisposedException)
      {
         return RawCacheResponse.FromTransportError(DisposedError);
      }

      return await SendOnConnectionWithGateAcquired(
         lane,
         connection,
         opCode,
         decodeAsPrimitive,
         state,
         writeFrame,
         timeout,
         ct).ConfigureAwait(false);
   }

   private ValueTask<RawCacheResponse> SendOnConnectionWithGateAcquired<TState>(
      ConnectionLane lane,
      ActiveCacheConnection connection,
      CacheOpCode opCode,
      bool decodeAsPrimitive,
      TState state,
      Action<IBufferWriter<byte>, uint, TState> writeFrame,
      TimeSpan timeout,
      CancellationToken ct)
   {
      var correlationId = NextCorrelationId();
      var deadlineTicks = ComputeDeadlineTicks(timeout);
      var pending = _requestPool.Get(null);
      pending.Prepare(connection, correlationId, opCode, decodeAsPrimitive, deadlineTicks, _inFlightGate, _requestPool);

      var inFlight = connection.RegisterPending(correlationId, pending);

      if (connection.IsClosed)
      {
         var removed = connection.TryRemovePending(correlationId, out _);
         pending.ReleaseBeforeAwait(returnToPool: removed);
         return ValueTask.FromResult(RawCacheResponse.FromTransportError(ClosedBeforeWriteError));
      }

      if (ct.CanBeCanceled)
      {
         pending.AttachCancellation(ct.UnsafeRegister(CancellationCallback, pending));
      }

      if (pending.IsCompleted)
      {
         return pending.AsValueTask();
      }

      try
      {
         if (inFlight == 1 && Interlocked.CompareExchange(ref connection.WriterState, 1, 0) == 0)
         {
            var directTask = TryDirectWriteAndFlush(lane, connection, correlationId, state, writeFrame);
            if (directTask.IsCompletedSuccessfully)
            {
               if (directTask.Result)
               {
                  RemoteCacheClientMetrics.RecordRequestSent();
                  return pending.AsValueTask();
               }

               if (connection.TryRemovePending(correlationId, out _))
               {
                  pending.ReleaseBeforeAwait(returnToPool: true);
                  return ValueTask.FromResult(RawCacheResponse.FromTransportError(ClosedBeforeWriteError));
               }

               return pending.AsValueTask();
            }

            return FinishSendAfterAsyncWriteAsync(connection, correlationId, pending, directTask);
         }

         if (TryEnqueueFrameAndScheduleDrain(connection, correlationId, state, writeFrame))
         {
            RemoteCacheClientMetrics.RecordRequestSent();
            return pending.AsValueTask();
         }

         if (connection.TryRemovePending(correlationId, out _))
         {
            pending.ReleaseBeforeAwait(returnToPool: true);
            return ValueTask.FromResult(RawCacheResponse.FromTransportError(ClosedBeforeWriteError));
         }

         return pending.AsValueTask();
      }
      catch (Exception ex)
      {
         var removed = connection.TryRemovePending(correlationId, out _);
         pending.ReleaseBeforeAwait(returnToPool: removed);
         var error = CacheError.Create(CacheErrorCode.TransportError, ex.Message);
         _ = CloseConnectionInBackgroundAsync(lane, connection, error);
         return ValueTask.FromResult(RawCacheResponse.FromTransportError(error));
      }
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private static async ValueTask<RawCacheResponse> FinishSendAfterAsyncWriteAsync(
      ActiveCacheConnection connection,
      uint correlationId,
      PendingCacheRequest pending,
      ValueTask<bool> writeTask)
   {
      var writeSucceeded = await writeTask.ConfigureAwait(false);
      if (!writeSucceeded)
      {
         if (connection.TryRemovePending(correlationId, out _))
         {
            pending.ReleaseBeforeAwait(returnToPool: true);
            return RawCacheResponse.FromTransportError(ClosedBeforeWriteError);
         }

         return await pending.AsValueTask().ConfigureAwait(false);
      }

      RemoteCacheClientMetrics.RecordRequestSent();
      return await pending.AsValueTask().ConfigureAwait(false);
   }
}
