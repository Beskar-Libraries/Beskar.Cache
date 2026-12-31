using System.IO.Pipelines;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;
using Beskar.Memory.Buffers;
using Beskar.Memory.Owners;
using ShardedCacheEngine = Beskar.Cache.Engine.Engine.ShardedCacheEngine;

namespace Beskar.Cache.Server.Server;

public sealed partial class CacheServer
{
   private void HandleGetMany(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer)
   {
      if (body.Length < sizeof(ushort))
      {
         WriteBadRequest(writer, correlationId, "Malformed GetMany frame.");
         return;
      }

      var reader = new ByteReader(body);
      var count = reader.ReadLittleEndian<ushort>();
      if (count > CacheProtocolConstants.MaxBatchKeyCount)
      {
         WriteBadRequest(writer, correlationId, "GetMany key count exceeds limit.");
         return;
      }

      if (count == 0)
      {
         if (reader.BytesRemaining != 0)
         {
            WriteBadRequest(writer, correlationId, "Unexpected trailing bytes in GetMany frame.");
            return;
         }

         CacheFrameCodec.WriteGetManyResponse(writer, correlationId, ReadOnlySpan<CacheEntrySnapshot>.Empty);
         return;
      }

      if (!TryValidateBatchKeys(reader, count, out var validationError))
      {
         WriteBadRequest(writer, correlationId, validationError);
         return;
      }

      if (_shardedEngine is not null)
      {
         HandleGetManySnapshots(_shardedEngine, correlationId, count, ref reader, writer);
         return;
      }

      HandleGetManyResults(correlationId, count, ref reader, writer);
   }

   private void HandleGetManySnapshots(
      ShardedCacheEngine engine,
      uint correlationId,
      ushort count,
      ref ByteReader reader,
      PipeWriter writer)
   {
      using var snapshotsOwner = new SpanOwner<CacheEntrySnapshot>(count, clearArray: false);
      var snapshots = snapshotsOwner.Span;
      long estimatedBytes = sizeof(ushort);

      for (var i = 0; i < count; i++)
      {
         if (!TryReadBatchKey(ref reader, out var key, out var truncatedReason))
         {
            WriteBadRequest(writer, correlationId, truncatedReason);
            return;
         }

         var entry = engine.GetSnapshot(key);
         if (entry.Failed)
         {
            WriteEngineError(writer, correlationId, entry.Error);
            return;
         }

         snapshots[i] = entry.Success;
         estimatedBytes += sizeof(byte);
         if (entry.Success.Found)
         {
            var payloadLen = entry.Success.IsInlinePrimitive
               ? entry.Success.InlineValue.ByteLength
               : entry.Success.Value.Length;
            estimatedBytes += sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int) + payloadLen;
         }
      }

      if (reader.BytesRemaining != 0)
      {
         WriteBadRequest(writer, correlationId, "Unexpected trailing bytes in GetMany frame.");
         return;
      }

      if (estimatedBytes > _maxFrameBodyBytes)
      {
         CacheFrameCodec.WriteErrorResponse(
            writer,
            CacheResponseStatus.ValueTooLarge,
            correlationId,
            "Batch GetMany response exceeds MaxFrameBodyBytes.");
         return;
      }

      CacheFrameCodec.WriteGetManyResponse(writer, correlationId, snapshots);
   }

   private void HandleGetManyResults(
      uint correlationId,
      ushort count,
      ref ByteReader reader,
      PipeWriter writer)
   {
      using var resultsOwner = new SpanOwner<CacheGetResult>(count, clearArray: false);
      var results = resultsOwner.Span;
      long estimatedBytes = sizeof(ushort);

      for (var i = 0; i < count; i++)
      {
         if (!TryReadBatchKey(ref reader, out var key, out var truncatedReason))
         {
            WriteBadRequest(writer, correlationId, truncatedReason);
            return;
         }

         var entry = _engine.Get(key);
         if (entry.Failed)
         {
            WriteEngineError(writer, correlationId, entry.Error);
            return;
         }

         results[i] = entry.Success;
         estimatedBytes += sizeof(byte);
         if (entry.Success.Found)
         {
            estimatedBytes += sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int) + entry.Success.Value.Length;
         }
      }

      if (reader.BytesRemaining != 0)
      {
         WriteBadRequest(writer, correlationId, "Unexpected trailing bytes in GetMany frame.");
         return;
      }

      if (estimatedBytes > _maxFrameBodyBytes)
      {
         CacheFrameCodec.WriteErrorResponse(
            writer,
            CacheResponseStatus.ValueTooLarge,
            correlationId,
            "Batch GetMany response exceeds MaxFrameBodyBytes.");
         return;
      }

      CacheFrameCodec.WriteGetManyResponse(writer, correlationId, results);
   }

   private void HandleDeleteMany(uint correlationId, ReadOnlySpan<byte> body, PipeWriter writer, Guid sessionNodeId)
   {
      if (body.Length < sizeof(ushort))
      {
         WriteBadRequest(writer, correlationId, "Malformed DeleteMany frame.");
         return;
      }

      var reader = new ByteReader(body);
      var count = reader.ReadLittleEndian<ushort>();
      if (count > CacheProtocolConstants.MaxBatchKeyCount)
      {
         WriteBadRequest(writer, correlationId, "DeleteMany key count exceeds limit.");
         return;
      }

      if (!TryValidateBatchKeys(reader, count, out var validationError))
      {
         WriteBadRequest(writer, correlationId, validationError);
         return;
      }

      var deletedCount = 0;
      for (var i = 0; i < count; i++)
      {
         if (!TryReadBatchKey(ref reader, out var key, out var truncatedReason))
         {
            WriteBadRequest(writer, correlationId, truncatedReason);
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
            deletedCount++;
         }
      }

      if (reader.BytesRemaining != 0)
      {
         WriteBadRequest(writer, correlationId, "Unexpected trailing bytes in DeleteMany frame.");
         return;
      }

      CacheFrameCodec.WriteDeleteManyResponse(writer, correlationId, deletedCount);
   }

   private static bool TryReadBatchKey(ref ByteReader reader, out ReadOnlySpan<byte> key, out string errorMessage)
   {
      if (reader.BytesRemaining < sizeof(ushort))
      {
         key = default;
         errorMessage = "Truncated batch key list.";
         return false;
      }

      var keyLen = reader.ReadLittleEndian<ushort>();
      if (reader.BytesRemaining < keyLen)
      {
         key = default;
         errorMessage = "Truncated batch key.";
         return false;
      }

      key = reader.ReadBytes(keyLen);
      errorMessage = string.Empty;
      return true;
   }

   private static bool TryValidateBatchKeys(ByteReader reader, ushort count, out string errorMessage)
   {
      if (reader.BytesRemaining < count * sizeof(ushort))
      {
         errorMessage = "Truncated batch key list.";
         return false;
      }

      for (var i = 0; i < count; i++)
      {
         if (!TryReadBatchKey(ref reader, out _, out errorMessage))
         {
            return false;
         }
      }

      if (reader.BytesRemaining != 0)
      {
         errorMessage = "Unexpected trailing bytes in batch frame.";
         return false;
      }

      errorMessage = string.Empty;
      return true;
   }
}
