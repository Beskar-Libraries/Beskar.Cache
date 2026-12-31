using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Enums;
using Beskar.Cache.Protocol.Models;
using Beskar.Cache.Server.Internal;
using Beskar.Memory.Buffers;
using Beskar.Memory.Owners;
using Beskar.Memory.Results;
using Beskar.Networking.Abstractions.Errors;
using Beskar.Networking.Abstractions.Interfaces;

namespace Beskar.Cache.Server.Server;

public sealed partial class CacheServer
{
   private async Task AcceptLoopAsync(CancellationToken ct)
   {
      while (!ct.IsCancellationRequested)
      {
         Result<INetworkSession, NetworkCodeError> sessionResult;
         try
         {
            sessionResult = await _listener.AcceptSessionAsync(ct).ConfigureAwait(false);
         }
         catch (OperationCanceledException)
         {
            break;
         }
         catch (ObjectDisposedException)
         {
            break;
         }

         if (sessionResult.Failed)
         {
            if (ct.IsCancellationRequested || !_listener.IsBound)
            {
               break;
            }

            continue;
         }

         var session = sessionResult.Success;
         if (!TryAcquireConnectionSlot())
         {
            LogConnectionLimitReached(_logger, session.RemoteAddress, _options.MaxConnections);
            await session.DisposeAsync().ConfigureAwait(false);
            continue;
         }

         _sessions[session.Id] = session;
         if (Volatile.Read(ref _state) != 1)
         {
            _sessions.TryRemove(session.Id, out _);
            Interlocked.Decrement(ref _activeConnections);
            await session.DisposeAsync().ConfigureAwait(false);
            break;
         }

         CacheServerMetrics.RecordConnectionOpened();

         var task = Task.Run(() => RunSessionAsync(session, ct), CancellationToken.None);
         _sessionTasks[session.Id] = task;

         if (task.IsCompleted || !_sessions.ContainsKey(session.Id))
         {
            _sessionTasks.TryRemove(session.Id, out _);
         }
      }
   }

   private async Task RunSessionAsync(INetworkSession session, CancellationToken ct)
   {
      var isAuthenticated = _authTokenBytes is null;
      var sessionNodeId = Guid.Empty;
      CancellationTokenSource? handshakeCts = null;

      if (!isAuthenticated && _handshakeTimeout > TimeSpan.Zero)
      {
         handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
         handshakeCts.CancelAfter(_handshakeTimeout);
      }

      try
      {
         var acceptToken = !isAuthenticated && handshakeCts is not null ? handshakeCts.Token : ct;
         var streamResult = await session.AcceptStreamAsync(acceptToken).ConfigureAwait(false);
         if (streamResult.Failed)
         {
            return;
         }

         var stream = streamResult.Success;
         var reader = stream.Transport.Input;
         var writer = stream.Transport.Output;

         while (!ct.IsCancellationRequested)
         {
            var readToken = !isAuthenticated && handshakeCts is not null ? handshakeCts.Token : ct;
            var readResult = await reader.ReadAsync(readToken).ConfigureAwait(false);
            var buffer = readResult.Buffer;
            var wroteAnyResponse = false;
            var protocolViolation = false;
            var closeSession = false;
            CacheError protocolError;

            while (CacheFrameCodec.TryReadFrame(
               ref buffer,
               _maxFrameBodyBytes,
               out var header,
               out var body,
               out protocolError))
            {
               if (header.CorrelationId == 0)
               {
                  CacheServerMetrics.RecordProtocolError();
                  LogProtocolViolation(_logger, session.Id, "Client request CorrelationId must be non-zero.");
                  protocolViolation = true;
                  break;
               }

               DispatchFrame(header, body, writer, ref isAuthenticated, ref sessionNodeId, ref closeSession);
               CacheServerMetrics.RecordRequestProcessed();
               wroteAnyResponse = true;

               if (isAuthenticated && handshakeCts is not null)
               {
                  handshakeCts.Dispose();
                  handshakeCts = null;
               }

               if (closeSession)
               {
                  break;
               }
            }

            if (!protocolViolation && protocolError.Code != CacheErrorCode.None)
            {
               CacheServerMetrics.RecordProtocolError();
               LogProtocolViolation(_logger, session.Id, protocolError.Message);
               protocolViolation = true;
            }

            reader.AdvanceTo(buffer.Start, buffer.End);

            if (wroteAnyResponse)
            {
               var flushToken = !isAuthenticated && handshakeCts is not null ? handshakeCts.Token : ct;
               var flushResult = await writer.FlushAsync(flushToken).ConfigureAwait(false);
               if (flushResult.IsCanceled || flushResult.IsCompleted)
               {
                  break;
               }
            }

            if (protocolViolation || closeSession || readResult.IsCompleted)
            {
               break;
            }
         }
      }
      catch (OperationCanceledException)
      {
         // ignored
      }
      catch (Exception ex)
      {
         LogSessionError(_logger, session.Id, ex.Message);
      }
      finally
      {
         handshakeCts?.Dispose();

         try
         {
            await session.DisposeAsync().ConfigureAwait(false);
         }
         catch
         {
            // ignored
         }

         _sessions.TryRemove(session.Id, out _);
         _sessionTasks.TryRemove(session.Id, out _);
         Interlocked.Decrement(ref _activeConnections);
         CacheServerMetrics.RecordConnectionClosed();
      }
   }

   private void DispatchFrame(
      CacheFrameHeader header,
      ReadOnlySequence<byte> body,
      PipeWriter writer,
      ref bool isAuthenticated,
      ref Guid sessionNodeId,
      ref bool closeSession)
   {
      if (body.IsSingleSegment)
      {
         DispatchFrameSpan(header, body.FirstSpan, writer, ref isAuthenticated, ref sessionNodeId, ref closeSession);
         return;
      }

      var length = (int)body.Length;
      if (length <= 512)
      {
         Span<byte> stackBody = stackalloc byte[length];
         body.CopyTo(stackBody);
         DispatchFrameSpan(header, stackBody, writer, ref isAuthenticated, ref sessionNodeId, ref closeSession);
         return;
      }

      if (!_memoryThrottle.TryReserve(length))
      {
         CacheFrameCodec.WriteErrorResponse(
            writer,
            CacheResponseStatus.ServerBusy,
            header.CorrelationId,
            "Server in-flight scratch memory budget exceeded.");
         return;
      }

      try
      {
         using var rented = new SpanOwner<byte>(length, clearArray: false);
         body.CopyTo(rented.Span);
         DispatchFrameSpan(header, rented.Span, writer, ref isAuthenticated, ref sessionNodeId, ref closeSession);
      }
      finally
      {
         _memoryThrottle.Release(length);
      }
   }

   private void DispatchFrameSpan(
      CacheFrameHeader header,
      ReadOnlySpan<byte> body,
      PipeWriter writer,
      ref bool isAuthenticated,
      ref Guid sessionNodeId,
      ref bool closeSession)
   {
      var opCode = header.OpCode;
      if (opCode == CacheOpCode.Hello)
      {
         HandleHello(header.CorrelationId, body, writer, ref isAuthenticated, ref sessionNodeId, ref closeSession);
         return;
      }

      if (!isAuthenticated)
      {
         CacheServerMetrics.RecordAuthFailure();
         CacheFrameCodec.WriteErrorResponse(
            writer,
            CacheResponseStatus.Unauthorized,
            header.CorrelationId,
            "Authentication required.");
         return;
      }

      switch (opCode)
      {
         case CacheOpCode.Ping:
            HandlePing(header.CorrelationId, body, writer);
            break;

         case CacheOpCode.Get:
            HandleGet(header.CorrelationId, body, writer);
            break;

         case CacheOpCode.Set:
            HandleSet(header.CorrelationId, body, writer, sessionNodeId);
            break;

         case CacheOpCode.Delete:
            HandleDelete(header.CorrelationId, body, writer, sessionNodeId);
            break;

         case CacheOpCode.DeleteIfVersion:
            HandleDeleteIfVersion(header.CorrelationId, body, writer, sessionNodeId);
            break;

         case CacheOpCode.Exists:
            HandleExists(header.CorrelationId, body, writer);
            break;

         case CacheOpCode.Touch:
            HandleTouch(header.CorrelationId, body, writer, sessionNodeId);
            break;

         case CacheOpCode.Increment:
            HandleIncrement(header.CorrelationId, body, writer, sessionNodeId);
            break;

         case CacheOpCode.AddNumber:
            HandleAddNumber(header.CorrelationId, body, writer, sessionNodeId);
            break;

         case CacheOpCode.GetMany:
            HandleGetMany(header.CorrelationId, body, writer);
            break;

         case CacheOpCode.DeleteMany:
            HandleDeleteMany(header.CorrelationId, body, writer, sessionNodeId);
            break;

         case CacheOpCode.Stats:
            HandleStats(header.CorrelationId, body, writer);
            break;

         case CacheOpCode.Clear:
            HandleClear(header.CorrelationId, body, writer, sessionNodeId);
            break;

         default:
            WriteBadRequest(
               writer,
               header.CorrelationId,
               string.Create(CultureInfo.InvariantCulture, $"Unknown opcode 0x{header.Code:X2}."));
            break;
      }
   }

   private bool TryAcquireConnectionSlot()
   {
      while (true)
      {
         var current = Volatile.Read(ref _activeConnections);
         if (current >= _options.MaxConnections)
         {
            return false;
         }

         if (Interlocked.CompareExchange(ref _activeConnections, current + 1, current) == current)
         {
            return true;
         }
      }
   }

   private static bool TryReadSingleKey(ReadOnlySpan<byte> body, out ReadOnlySpan<byte> key)
   {
      key = default;
      if (body.Length < sizeof(ushort))
      {
         return false;
      }

      var reader = new ByteReader(body);
      var keyLen = reader.ReadLittleEndian<ushort>();
      if (reader.BytesRemaining != keyLen)
      {
         return false;
      }

      key = reader.ReadBytes(keyLen);
      return true;
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private static void WriteBadRequest(PipeWriter writer, uint correlationId, string message)
   {
      CacheFrameCodec.WriteErrorResponse(writer, CacheResponseStatus.BadRequest, correlationId, message);
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private static void WriteEngineError(PipeWriter writer, uint correlationId, CacheError error)
   {
      CacheFrameCodec.WriteErrorResponse(
         writer,
         CacheFrameCodec.MapErrorCodeToStatus(error.Code),
         correlationId,
         error.Message);
   }
}
