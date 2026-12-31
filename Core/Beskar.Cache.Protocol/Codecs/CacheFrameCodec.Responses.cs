using System.Buffers;
using System.Buffers.Binary;
using System.Text.Unicode;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;

namespace Beskar.Cache.Protocol.Codecs;

public static partial class CacheFrameCodec
{
   /// <summary>Writes an empty response frame with the specified status.</summary>
   public static void WriteEmptyResponse(
      IBufferWriter<byte> writer,
      CacheResponseStatus status,
      uint correlationId)
   {
      var span = writer.GetSpan(CacheProtocolConstants.HeaderSize);
      WriteHeader(span, (byte)status, correlationId, 0, 0);
      writer.Advance(CacheProtocolConstants.HeaderSize);
   }

   /// <summary>Writes an error response frame with an optional compact UTF-8 diagnostic message.</summary>
   public static void WriteErrorResponse(
      IBufferWriter<byte> writer,
      CacheResponseStatus status,
      uint correlationId,
      string? message = null)
   {
      if (string.IsNullOrEmpty(message))
      {
         WriteEmptyResponse(writer, status, correlationId);
         return;
      }

      Span<byte> messageBuffer = stackalloc byte[512];
      Utf8.FromUtf16(
         message,
         messageBuffer,
         out _,
         out var bytesWritten,
         replaceInvalidSequences: true,
         isFinalBlock: false);

      var total = CacheProtocolConstants.HeaderSize + bytesWritten;
      var span = writer.GetSpan(total);

      WriteHeader(span, (byte)status, correlationId, 0, bytesWritten);
      messageBuffer[..bytesWritten].CopyTo(span[CacheProtocolConstants.HeaderSize..]);
      writer.Advance(total);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Ping"/> response frame.</summary>
   public static void WritePingResponse(IBufferWriter<byte> writer, uint correlationId, long timestamp)
   {
      const int bodyLength = sizeof(long);
      var total = CacheProtocolConstants.HeaderSize + bodyLength;
      var span = writer.GetSpan(total);

      WriteHeader(span, (byte)CacheResponseStatus.Ok, correlationId, 0, bodyLength);
      BinaryPrimitives.WriteInt64LittleEndian(span[CacheProtocolConstants.HeaderSize..], timestamp);
      writer.Advance(total);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Hello"/> response frame with capabilities and topology metadata.</summary>
   public static void WriteHelloResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      int maxFrameBodyBytes,
      uint serverFeatures,
      CacheTopologyMode topologyMode,
      long topologyEpoch)
   {
      const int bodyLength = sizeof(int) + sizeof(uint) + sizeof(byte) + sizeof(long);
      var total = CacheProtocolConstants.HeaderSize + bodyLength;
      var span = writer.GetSpan(total);

      WriteHeader(span, (byte)CacheResponseStatus.Ok, correlationId, 0, bodyLength);

      var offset = CacheProtocolConstants.HeaderSize;
      BinaryPrimitives.WriteInt32LittleEndian(span[offset..], maxFrameBodyBytes);
      offset += sizeof(int);

      BinaryPrimitives.WriteUInt32LittleEndian(span[offset..], serverFeatures);
      offset += sizeof(uint);

      span[offset++] = (byte)topologyMode;
      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], topologyEpoch);
      writer.Advance(total);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Get"/> response frame including <see cref="CacheValueKind"/>.</summary>
   public static void WriteGetResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      in CacheGetResult result)
   {
      if (!result.Found)
      {
         WriteEmptyResponse(writer, CacheResponseStatus.NotFound, correlationId);
         return;
      }

      WriteGetResponseCore(writer, correlationId, result.ValueKind, result.Version, result.ExpiresAtUtcTicks, result.Value.Span);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Get"/> response frame from a zero-allocation <see cref="CacheEntrySnapshot"/>.</summary>
   public static void WriteGetResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      in CacheEntrySnapshot snapshot)
   {
      if (!snapshot.Found)
      {
         WriteEmptyResponse(writer, CacheResponseStatus.NotFound, correlationId);
         return;
      }

      if (snapshot.IsInlinePrimitive)
      {
         Span<byte> inlineBuf = stackalloc byte[CachePrimitiveValue.MaxInlineBytes];
         var length = snapshot.InlineValue.WriteBytes(inlineBuf);
         WriteGetResponseCore(writer, correlationId, snapshot.ValueKind, snapshot.Version, snapshot.ExpiresAtUtcTicks, inlineBuf[..length]);
         return;
      }

      WriteGetResponseCore(writer, correlationId, snapshot.ValueKind, snapshot.Version, snapshot.ExpiresAtUtcTicks, snapshot.Value.Span);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Set"/> response frame.</summary>
   public static void WriteSetResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      in CacheSetResult result)
   {
      const int bodyLength = sizeof(long);
      var total = CacheProtocolConstants.HeaderSize + bodyLength;
      var span = writer.GetSpan(total);

      var status = result.IsStored ? CacheResponseStatus.Ok : CacheResponseStatus.ConditionNotMet;
      WriteHeader(span, (byte)status, correlationId, 0, bodyLength);
      BinaryPrimitives.WriteInt64LittleEndian(span[CacheProtocolConstants.HeaderSize..], result.Version);
      writer.Advance(total);
   }

   /// <summary>Writes a <see cref="CacheOpCode.DeleteIfVersion"/> response frame.</summary>
   public static void WriteDeleteIfVersionResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      in CacheDeleteResult result)
   {
      if (!result.Deleted && !result.ConditionNotMet)
      {
         WriteEmptyResponse(writer, CacheResponseStatus.NotFound, correlationId);
         return;
      }

      const int bodyLength = sizeof(long);
      var total = CacheProtocolConstants.HeaderSize + bodyLength;
      var span = writer.GetSpan(total);

      var status = result.Deleted ? CacheResponseStatus.Ok : CacheResponseStatus.ConditionNotMet;
      WriteHeader(span, (byte)status, correlationId, 0, bodyLength);
      BinaryPrimitives.WriteInt64LittleEndian(span[CacheProtocolConstants.HeaderSize..], result.CurrentVersion);
      writer.Advance(total);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Exists"/> response frame.</summary>
   public static void WriteExistsResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      in CacheExistsResult result)
   {
      if (!result.Exists)
      {
         WriteEmptyResponse(writer, CacheResponseStatus.NotFound, correlationId);
         return;
      }

      const int bodyLength = sizeof(long) + sizeof(long);
      var total = CacheProtocolConstants.HeaderSize + bodyLength;
      var span = writer.GetSpan(total);

      WriteHeader(span, (byte)CacheResponseStatus.Ok, correlationId, 0, bodyLength);
      BinaryPrimitives.WriteInt64LittleEndian(span[CacheProtocolConstants.HeaderSize..], result.Version);
      BinaryPrimitives.WriteInt64LittleEndian(span[(CacheProtocolConstants.HeaderSize + sizeof(long))..], result.ExpiresAtUtcTicks);
      writer.Advance(total);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Touch"/> response frame.</summary>
   public static void WriteTouchResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      in CacheTouchResult result)
   {
      if (!result.Found)
      {
         WriteEmptyResponse(writer, CacheResponseStatus.NotFound, correlationId);
         return;
      }

      const int bodyLength = sizeof(long);
      var total = CacheProtocolConstants.HeaderSize + bodyLength;
      var span = writer.GetSpan(total);

      WriteHeader(span, (byte)CacheResponseStatus.Ok, correlationId, 0, bodyLength);
      BinaryPrimitives.WriteInt64LittleEndian(span[CacheProtocolConstants.HeaderSize..], result.ExpiresAtUtcTicks);
      writer.Advance(total);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Increment"/> response frame.</summary>
   public static void WriteIncrementResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      in CacheIncrementResult result)
   {
      const int bodyLength = sizeof(long) + sizeof(long);
      var total = CacheProtocolConstants.HeaderSize + bodyLength;
      var span = writer.GetSpan(total);

      WriteHeader(span, (byte)CacheResponseStatus.Ok, correlationId, 0, bodyLength);
      BinaryPrimitives.WriteInt64LittleEndian(span[CacheProtocolConstants.HeaderSize..], result.Value);
      BinaryPrimitives.WriteInt64LittleEndian(span[(CacheProtocolConstants.HeaderSize + sizeof(long))..], result.Version);
      writer.Advance(total);
   }

   /// <summary>Writes a <see cref="CacheOpCode.AddNumber"/> response frame.</summary>
   public static void WriteAddNumberResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      in CacheNumberResult result)
   {
      const int bodyLength = sizeof(byte) + sizeof(byte) + sizeof(ulong) + sizeof(ulong) + sizeof(long);
      var total = CacheProtocolConstants.HeaderSize + bodyLength;
      var span = writer.GetSpan(total);

      WriteHeader(span, (byte)CacheResponseStatus.Ok, correlationId, 0, bodyLength);

      var offset = CacheProtocolConstants.HeaderSize;
      span[offset++] = (byte)result.Value.Kind;
      span[offset++] = result.Value.ByteLength;

      BinaryPrimitives.WriteUInt64LittleEndian(span[offset..], result.Value.Lo);
      offset += sizeof(ulong);

      BinaryPrimitives.WriteUInt64LittleEndian(span[offset..], result.Value.Hi);
      offset += sizeof(ulong);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], result.Version);
      writer.Advance(total);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Stats"/> response frame.</summary>
   public static void WriteStatsResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      in CacheStats stats)
   {
      const int bodyLength = 10 * sizeof(long);
      var total = CacheProtocolConstants.HeaderSize + bodyLength;
      var span = writer.GetSpan(total);

      WriteHeader(span, (byte)CacheResponseStatus.Ok, correlationId, 0, bodyLength);

      var offset = CacheProtocolConstants.HeaderSize;
      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], stats.EntryCount);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], stats.MemoryBytes);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], stats.MaxMemoryBytes);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], stats.Hits);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], stats.Misses);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], stats.Sets);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], stats.Deletes);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], stats.Expirations);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], stats.Evictions);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], stats.Rejections);
      writer.Advance(total);
   }

   private static void WriteGetResponseCore(
      IBufferWriter<byte> writer,
      uint correlationId,
      CacheValueKind valueKind,
      long version,
      long expiresAtUtcTicks,
      ReadOnlySpan<byte> payload)
   {
      const int prefixSize = CacheProtocolConstants.HeaderSize + sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int);
      var bodyLengthLong = (long)sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int) + payload.Length;
      if (bodyLengthLong > int.MaxValue - CacheProtocolConstants.HeaderSize)
      {
         throw new ArgumentOutOfRangeException(nameof(payload), "Get response exceeds maximum wire length.");
      }

      var bodyLength = (int)bodyLengthLong;
      var total = prefixSize + payload.Length;
      var fitsInSingleSpan = total <= SingleSpanThreshold;

      var span = writer.GetSpan(fitsInSingleSpan ? total : prefixSize);
      WriteHeader(span, (byte)CacheResponseStatus.Ok, correlationId, 0, bodyLength);

      var offset = CacheProtocolConstants.HeaderSize;
      span[offset++] = (byte)valueKind;

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], version);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], expiresAtUtcTicks);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt32LittleEndian(span[offset..], payload.Length);

      if (fitsInSingleSpan)
      {
         payload.CopyTo(span[prefixSize..]);
         writer.Advance(total);
         return;
      }

      writer.Advance(prefixSize);
      WriteChunked(writer, payload);
   }
}
