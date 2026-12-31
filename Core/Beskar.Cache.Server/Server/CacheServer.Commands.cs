using System.IO.Pipelines;
using System.Security.Cryptography;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Enums;
using Beskar.Cache.Server.Internal;
using Beskar.Memory.Buffers;

namespace Beskar.Cache.Server.Server;

public sealed partial class CacheServer
{
   private void HandleHello(
      uint correlationId,
      ReadOnlySpan<byte> body,
      PipeWriter writer,
      ref bool isAuthenticated,
      ref Guid sessionNodeId,
      ref bool closeSession)
   {
      if (body.Length < sizeof(uint) + sizeof(ushort))
      {
         WriteBadRequest(writer, correlationId, "Malformed Hello frame.");
         return;
      }

      var reader = new ByteReader(body);
      var clientFeatures = reader.ReadLittleEndian<uint>();
      var tokenLen = reader.ReadLittleEndian<ushort>();

      const int nodeIdSize = 16;
      var hasNodeId = (clientFeatures & (uint)CacheClientFeatures.NodeIdentity) != 0;
      var expectedRemaining = tokenLen + (hasNodeId ? nodeIdSize : 0);

      if (reader.BytesRemaining != expectedRemaining)
      {
         WriteBadRequest(writer, correlationId, "Invalid Hello frame length.");
         return;
      }

      var providedToken = reader.ReadBytes(tokenLen);
      var parsedNodeId = hasNodeId ? new Guid(reader.ReadBytes(nodeIdSize)) : Guid.Empty;

      if (_authTokenBytes is not null)
      {
         if (!CryptographicOperations.FixedTimeEquals(providedToken, _authTokenBytes))
         {
            isAuthenticated = false;
            sessionNodeId = Guid.Empty;
            closeSession = true;
            CacheServerMetrics.RecordAuthFailure();
            CacheFrameCodec.WriteErrorResponse(writer, CacheResponseStatus.Unauthorized, correlationId, "Invalid authentication token.");
            return;
         }

         isAuthenticated = true;
      }

      sessionNodeId = parsedNodeId;

      var features = CacheServerFeatures.TypedPrimitives
         | CacheServerFeatures.AtomicGenericNumbers
         | CacheServerFeatures.CompareAndDelete
         | CacheServerFeatures.BatchCommands;

      if (_allowClear)
      {
         features |= CacheServerFeatures.AllowClear;
      }

      CacheFrameCodec.WriteHelloResponse(
         writer,
         correlationId,
         _maxFrameBodyBytes,
         (uint)features,
         CacheTopologyMode.Standalone,
         topologyEpoch: 0);
   }

   private static void HandlePing(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer)
   {
      if (body.Length != 0 && body.Length != sizeof(long))
      {
         WriteBadRequest(writer, correlationId, "Malformed Ping frame.");
         return;
      }

      var timestamp = body.Length == sizeof(long)
         ? new ByteReader(body).ReadLittleEndian<long>()
         : 0L;

      CacheFrameCodec.WritePingResponse(writer, correlationId, timestamp);
   }

   private void HandleGet(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer)
   {
      const int getMetadataBytes = sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int);

      if (!TryReadSingleKey(body, out var key))
      {
         WriteBadRequest(writer, correlationId, "Malformed Get frame.");
         return;
      }

      if (_shardedEngine is not null)
      {
         var snapshot = _shardedEngine.GetSnapshot(key);
         if (snapshot.Failed)
         {
            WriteEngineError(writer, correlationId, snapshot.Error);
            return;
         }

         if (snapshot.Success.Found)
         {
            var payloadLen = snapshot.Success.IsInlinePrimitive
               ? snapshot.Success.InlineValue.ByteLength
               : snapshot.Success.Value.Length;

            if ((long)getMetadataBytes + payloadLen > _maxFrameBodyBytes)
            {
               CacheFrameCodec.WriteErrorResponse(
                  writer,
                  CacheResponseStatus.ValueTooLarge,
                  correlationId,
                  "Get response exceeds MaxFrameBodyBytes.");
               return;
            }
         }

         CacheFrameCodec.WriteGetResponse(writer, correlationId, snapshot.Success);
         return;
      }

      var result = _engine.Get(key);
      if (result.Failed)
      {
         WriteEngineError(writer, correlationId, result.Error);
         return;
      }

      if (result.Success.Found && (long)getMetadataBytes + result.Success.Value.Length > _maxFrameBodyBytes)
      {
         CacheFrameCodec.WriteErrorResponse(
            writer,
            CacheResponseStatus.ValueTooLarge,
            correlationId,
            "Get response exceeds MaxFrameBodyBytes.");
         return;
      }

      CacheFrameCodec.WriteGetResponse(writer, correlationId, result.Success);
   }

   private void HandleSet(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer, Guid sessionNodeId)
   {
      const int minSize = sizeof(byte) + sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(long) + sizeof(ushort) + sizeof(int);
      if (body.Length < minSize)
      {
         WriteBadRequest(writer, correlationId, "Malformed Set frame.");
         return;
      }

      var reader = new ByteReader(body);
      var conditionRaw = reader.ReadByte();
      if (conditionRaw > (byte)CacheSetCondition.IfExists)
      {
         WriteBadRequest(writer, correlationId, "Invalid set condition.");
         return;
      }

      var kindRaw = reader.ReadByte();
      if (!CacheFrameCodec.IsValidValueKind(kindRaw))
      {
         WriteBadRequest(writer, correlationId, "Invalid value kind.");
         return;
      }

      var ttlTicks = reader.ReadLittleEndian<long>();
      var slidingTicks = reader.ReadLittleEndian<long>();
      var expectedVersion = reader.ReadLittleEndian<long>();
      var keyLen = reader.ReadLittleEndian<ushort>();

      if (ttlTicks < 0 || slidingTicks < 0 || expectedVersion < 0 || reader.BytesRemaining < keyLen + sizeof(int))
      {
         WriteBadRequest(writer, correlationId, "Invalid Set metadata or key length.");
         return;
      }

      var key = reader.ReadBytes(keyLen);
      var valueLen = reader.ReadLittleEndian<int>();
      if (valueLen < 0 || reader.BytesRemaining != valueLen)
      {
         WriteBadRequest(writer, correlationId, "Invalid Set value length.");
         return;
      }

      var value = reader.ReadBytes(valueLen);
      var options = new CacheEntryOptions
      {
         Condition = (CacheSetCondition)conditionRaw,
         ValueKind = (CacheValueKind)kindRaw,
         TimeToLive = ttlTicks > 0 ? TimeSpan.FromTicks(ttlTicks) : null,
         SlidingExpiration = slidingTicks > 0 ? TimeSpan.FromTicks(slidingTicks) : null,
         ExpectedVersion = expectedVersion
      };

      var result = _engine.Set(key, value, options);
      if (result.Failed)
      {
         WriteEngineError(writer, correlationId, result.Error);
         return;
      }

      if (result.Success.IsStored)
      {
         PublishKeyInvalidation(key, sessionNodeId);
      }

      CacheFrameCodec.WriteSetResponse(writer, correlationId, result.Success);
   }

   private void HandleDelete(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer, Guid sessionNodeId)
   {
      if (!TryReadSingleKey(body, out var key))
      {
         WriteBadRequest(writer, correlationId, "Malformed Delete frame.");
         return;
      }

      var result = _engine.Delete(key);
      if (result.Failed)
      {
         WriteEngineError(writer, correlationId, result.Error);
         return;
      }

      if (result.Success)
      {
         PublishKeyInvalidation(key, sessionNodeId);
      }

      var status = result.Success ? CacheResponseStatus.Ok : CacheResponseStatus.NotFound;
      CacheFrameCodec.WriteEmptyResponse(writer, status, correlationId);
   }

   private void HandleDeleteIfVersion(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer, Guid sessionNodeId)
   {
      if (body.Length < sizeof(long) + sizeof(ushort))
      {
         WriteBadRequest(writer, correlationId, "Malformed DeleteIfVersion frame.");
         return;
      }

      var reader = new ByteReader(body);
      var expectedVersion = reader.ReadLittleEndian<long>();
      var keyLen = reader.ReadLittleEndian<ushort>();

      if (expectedVersion <= 0 || reader.BytesRemaining != keyLen)
      {
         WriteBadRequest(writer, correlationId, "Invalid DeleteIfVersion frame.");
         return;
      }

      var key = reader.ReadBytes(keyLen);
      var result = _engine.DeleteIfVersion(key, expectedVersion);
      if (result.Failed)
      {
         WriteEngineError(writer, correlationId, result.Error);
         return;
      }

      if (result.Success.Deleted)
      {
         PublishKeyInvalidation(key, sessionNodeId);
      }

      CacheFrameCodec.WriteDeleteIfVersionResponse(writer, correlationId, result.Success);
   }

   private void HandleExists(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer)
   {
      if (!TryReadSingleKey(body, out var key))
      {
         WriteBadRequest(writer, correlationId, "Malformed Exists frame.");
         return;
      }

      var result = _engine.Exists(key);
      if (result.Failed)
      {
         WriteEngineError(writer, correlationId, result.Error);
         return;
      }

      CacheFrameCodec.WriteExistsResponse(writer, correlationId, result.Success);
   }

   private void HandleTouch(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer, Guid sessionNodeId)
   {
      if (body.Length < sizeof(long) + sizeof(long) + sizeof(ushort))
      {
         WriteBadRequest(writer, correlationId, "Malformed Touch frame.");
         return;
      }

      var reader = new ByteReader(body);
      var ttlTicks = reader.ReadLittleEndian<long>();
      var slidingTicks = reader.ReadLittleEndian<long>();
      var keyLen = reader.ReadLittleEndian<ushort>();

      if (ttlTicks < 0 || slidingTicks < 0 || reader.BytesRemaining != keyLen)
      {
         WriteBadRequest(writer, correlationId, "Invalid Touch frame.");
         return;
      }

      var key = reader.ReadBytes(keyLen);
      var ttl = ttlTicks > 0 ? TimeSpan.FromTicks(ttlTicks) : (TimeSpan?)null;
      var sliding = slidingTicks > 0 ? TimeSpan.FromTicks(slidingTicks) : (TimeSpan?)null;

      var result = _engine.Touch(key, ttl, sliding);
      if (result.Failed)
      {
         WriteEngineError(writer, correlationId, result.Error);
         return;
      }

      if (result.Success.Found)
      {
         PublishKeyInvalidation(key, sessionNodeId);
      }

      CacheFrameCodec.WriteTouchResponse(writer, correlationId, result.Success);
   }

   private void HandleIncrement(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer, Guid sessionNodeId)
   {
      if (body.Length < sizeof(long) + sizeof(long) + sizeof(ushort))
      {
         WriteBadRequest(writer, correlationId, "Malformed Increment frame.");
         return;
      }

      var reader = new ByteReader(body);
      var delta = reader.ReadLittleEndian<long>();
      var ttlTicks = reader.ReadLittleEndian<long>();
      var keyLen = reader.ReadLittleEndian<ushort>();

      if (ttlTicks < 0 || reader.BytesRemaining != keyLen)
      {
         WriteBadRequest(writer, correlationId, "Invalid Increment frame.");
         return;
      }

      var key = reader.ReadBytes(keyLen);
      var ttl = ttlTicks > 0 ? TimeSpan.FromTicks(ttlTicks) : (TimeSpan?)null;

      var result = _engine.Increment(key, delta, ttl);
      if (result.Failed)
      {
         WriteEngineError(writer, correlationId, result.Error);
         return;
      }

      PublishKeyInvalidation(key, sessionNodeId);
      CacheFrameCodec.WriteIncrementResponse(writer, correlationId, result.Success);
   }

   private void HandleAddNumber(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer, Guid sessionNodeId)
   {
      const int minSize = sizeof(byte) + sizeof(byte) + sizeof(ulong) + sizeof(ulong) + sizeof(long) + sizeof(ushort);
      if (body.Length < minSize)
      {
         WriteBadRequest(writer, correlationId, "Malformed AddNumber frame.");
         return;
      }

      var reader = new ByteReader(body);
      var kindRaw = reader.ReadByte();
      var byteLen = reader.ReadByte();
      var lo = reader.ReadLittleEndian<ulong>();
      var hi = reader.ReadLittleEndian<ulong>();
      var ttlTicks = reader.ReadLittleEndian<long>();
      var keyLen = reader.ReadLittleEndian<ushort>();

      if (!CacheFrameCodec.IsValidValueKind(kindRaw)
         || byteLen > CachePrimitiveValue.MaxInlineBytes
         || ttlTicks < 0
         || reader.BytesRemaining != keyLen)
      {
         WriteBadRequest(writer, correlationId, "Invalid AddNumber frame.");
         return;
      }

      var key = reader.ReadBytes(keyLen);
      var delta = new CachePrimitiveValue((CacheValueKind)kindRaw, lo, hi, byteLen);
      var ttl = ttlTicks > 0 ? TimeSpan.FromTicks(ttlTicks) : (TimeSpan?)null;

      var result = _engine.AddNumber(key, delta, ttl);
      if (result.Failed)
      {
         WriteEngineError(writer, correlationId, result.Error);
         return;
      }

      PublishKeyInvalidation(key, sessionNodeId);
      CacheFrameCodec.WriteAddNumberResponse(writer, correlationId, result.Success);
   }

   private void HandleStats(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer)
   {
      if (!body.IsEmpty)
      {
         WriteBadRequest(writer, correlationId, "Unexpected payload in Stats frame.");
         return;
      }

      CacheFrameCodec.WriteStatsResponse(writer, correlationId, _engine.GetStats());
   }

   private void HandleClear(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer, Guid sessionNodeId)
   {
      if (!body.IsEmpty)
      {
         WriteBadRequest(writer, correlationId, "Unexpected payload in Clear frame.");
         return;
      }

      if (!_allowClear)
      {
         CacheFrameCodec.WriteErrorResponse(
            writer,
            CacheResponseStatus.InvalidOperation,
            correlationId,
            "Clear command is disabled on this server.");
         return;
      }

      _engine.Clear();
      PublishClearInvalidation(sessionNodeId);
      CacheFrameCodec.WriteEmptyResponse(writer, CacheResponseStatus.Ok, correlationId);
   }

   private void PublishKeyInvalidation(ReadOnlySpan<byte> key, Guid originNodeId)
   {
      var publisher = _invalidationPublisher;
      if (publisher is null)
      {
         return;
      }

      try
      {
         publisher.PublishKey(key, originNodeId);
      }
      catch (Exception ex)
      {
         LogInvalidationError(_logger, ex.Message);
      }
   }

   private void PublishClearInvalidation(Guid originNodeId)
   {
      var publisher = _invalidationPublisher;
      if (publisher is null)
      {
         return;
      }

      try
      {
         publisher.PublishClear(originNodeId);
      }
      catch (Exception ex)
      {
         LogInvalidationError(_logger, ex.Message);
      }
   }
}
