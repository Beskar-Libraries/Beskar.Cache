using System.Buffers;
using System.Buffers.Binary;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;

namespace Beskar.Cache.Protocol.Codecs;

public static partial class CacheFrameCodec
{
   /// <summary>Writes an empty request frame such as <see cref="CacheOpCode.Stats"/> or <see cref="CacheOpCode.Clear"/>.</summary>
   public static void WriteEmptyRequest(IBufferWriter<byte> writer, CacheOpCode opCode, uint correlationId)
   {
      var span = writer.GetSpan(CacheProtocolConstants.HeaderSize);
      WriteHeader(span, (byte)opCode, correlationId, 0, 0);
      writer.Advance(CacheProtocolConstants.HeaderSize);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Ping"/> request carrying an 8-byte timestamp.</summary>
   public static void WritePingRequest(IBufferWriter<byte> writer, uint correlationId, long timestamp)
   {
      const int bodyLength = sizeof(long);
      var total = CacheProtocolConstants.HeaderSize + bodyLength;
      var span = writer.GetSpan(total);

      WriteHeader(span, (byte)CacheOpCode.Ping, correlationId, 0, bodyLength);
      BinaryPrimitives.WriteInt64LittleEndian(span[CacheProtocolConstants.HeaderSize..], timestamp);
      writer.Advance(total);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Hello"/> handshake frame with an optional authentication token.</summary>
   public static void WriteHelloRequest(
      IBufferWriter<byte> writer,
      uint correlationId,
      uint clientFlags,
      ReadOnlySpan<byte> authToken)
   {
      WriteHelloRequest(writer, correlationId, clientFlags, authToken, Guid.Empty);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Hello"/> handshake frame with an optional authentication token and 16-byte client node identifier.</summary>
   public static void WriteHelloRequest(
      IBufferWriter<byte> writer,
      uint correlationId,
      uint clientFlags,
      ReadOnlySpan<byte> authToken,
      Guid clientNodeId)
   {
      if (authToken.Length > ushort.MaxValue)
      {
         throw new ArgumentOutOfRangeException(nameof(authToken), "Authentication token exceeds maximum wire length.");
      }

      const int nodeIdSize = 16;
      var hasNodeId = clientNodeId != Guid.Empty;
      var effectiveFlags = hasNodeId
         ? clientFlags | (uint)CacheClientFeatures.NodeIdentity
         : clientFlags & ~(uint)CacheClientFeatures.NodeIdentity;

      const int prefixSize = CacheProtocolConstants.HeaderSize + sizeof(uint) + sizeof(ushort);
      var trailingSize = hasNodeId ? nodeIdSize : 0;
      var bodyLength = sizeof(uint) + sizeof(ushort) + authToken.Length + trailingSize;
      var total = prefixSize + authToken.Length + trailingSize;
      var fitsInSingleSpan = total <= SingleSpanThreshold;

      var span = writer.GetSpan(fitsInSingleSpan ? total : prefixSize);
      WriteHeader(span, (byte)CacheOpCode.Hello, correlationId, 0, bodyLength);

      var offset = CacheProtocolConstants.HeaderSize;
      BinaryPrimitives.WriteUInt32LittleEndian(span[offset..], effectiveFlags);
      offset += sizeof(uint);

      BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)authToken.Length);

      if (fitsInSingleSpan)
      {
         authToken.CopyTo(span[prefixSize..]);
         if (hasNodeId)
         {
            clientNodeId.TryWriteBytes(span[(prefixSize + authToken.Length)..]);
         }

         writer.Advance(total);
         return;
      }

      writer.Advance(prefixSize);
      WriteChunked(writer, authToken);

      if (hasNodeId)
      {
         var nodeSpan = writer.GetSpan(nodeIdSize);
         clientNodeId.TryWriteBytes(nodeSpan);
         writer.Advance(nodeIdSize);
      }
   }

   /// <summary>Writes a single-key request (<see cref="CacheOpCode.Get"/>, <see cref="CacheOpCode.Delete"/>, or <see cref="CacheOpCode.Exists"/>).</summary>
   public static void WriteKeyRequest(
      IBufferWriter<byte> writer,
      CacheOpCode opCode,
      uint correlationId,
      ReadOnlySpan<byte> key)
   {
      ValidateKeyWireLength(key.Length);

      const int prefixSize = CacheProtocolConstants.HeaderSize + sizeof(ushort);
      var bodyLength = sizeof(ushort) + key.Length;
      var total = prefixSize + key.Length;
      var fitsInSingleSpan = total <= SingleSpanThreshold;

      var span = writer.GetSpan(fitsInSingleSpan ? total : prefixSize);
      WriteHeader(span, (byte)opCode, correlationId, 0, bodyLength);
      BinaryPrimitives.WriteUInt16LittleEndian(span[CacheProtocolConstants.HeaderSize..], (ushort)key.Length);

      if (fitsInSingleSpan)
      {
         key.CopyTo(span[prefixSize..]);
         writer.Advance(total);
         return;
      }

      writer.Advance(prefixSize);
      WriteChunked(writer, key);
   }

   /// <summary>Writes a <see cref="CacheOpCode.DeleteIfVersion"/> request frame.</summary>
   public static void WriteDeleteIfVersionRequest(
      IBufferWriter<byte> writer,
      uint correlationId,
      ReadOnlySpan<byte> key,
      long expectedVersion)
   {
      ValidateKeyWireLength(key.Length);

      const int prefixSize = CacheProtocolConstants.HeaderSize + sizeof(long) + sizeof(ushort);
      var bodyLength = sizeof(long) + sizeof(ushort) + key.Length;
      var total = prefixSize + key.Length;
      var fitsInSingleSpan = total <= SingleSpanThreshold;

      var span = writer.GetSpan(fitsInSingleSpan ? total : prefixSize);
      WriteHeader(span, (byte)CacheOpCode.DeleteIfVersion, correlationId, (uint)CacheProtocolFlags.FencedMutation, bodyLength);

      var offset = CacheProtocolConstants.HeaderSize;
      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], expectedVersion);
      offset += sizeof(long);

      BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)key.Length);

      if (fitsInSingleSpan)
      {
         key.CopyTo(span[prefixSize..]);
         writer.Advance(total);
         return;
      }

      writer.Advance(prefixSize);
      WriteChunked(writer, key);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Set"/> request frame including the 1-byte <see cref="CacheValueKind"/> tag.</summary>
   public static void WriteSetRequest(
      IBufferWriter<byte> writer,
      uint correlationId,
      ReadOnlySpan<byte> key,
      ReadOnlySpan<byte> value,
      CacheEntryOptions options)
   {
      ValidateKeyWireLength(key.Length);

      const int prefixSize = CacheProtocolConstants.HeaderSize + sizeof(byte) + sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(long) + sizeof(ushort);
      var bodyLengthLong = (long)CacheProtocolConstants.SetFixedMetadataSize + key.Length + value.Length;
      if (bodyLengthLong > int.MaxValue - CacheProtocolConstants.HeaderSize)
      {
         throw new ArgumentOutOfRangeException(nameof(value), "Set frame exceeds maximum wire length.");
      }

      var bodyLength = (int)bodyLengthLong;
      var flags = options.ExpectedVersion > 0 ? (uint)CacheProtocolFlags.FencedMutation : 0u;
      var total = CacheProtocolConstants.HeaderSize + bodyLength;
      var fitsInSingleSpan = total <= SingleSpanThreshold;

      var span = writer.GetSpan(fitsInSingleSpan ? total : prefixSize);
      WriteHeader(span, (byte)CacheOpCode.Set, correlationId, flags, bodyLength);

      var offset = CacheProtocolConstants.HeaderSize;
      span[offset++] = (byte)options.Condition;
      span[offset++] = (byte)options.ValueKind;

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], options.TimeToLive.HasValue ? options.TimeToLive.Value.Ticks : 0L);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], options.SlidingExpiration.HasValue ? options.SlidingExpiration.Value.Ticks : 0L);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], options.ExpectedVersion);
      offset += sizeof(long);

      BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)key.Length);

      if (fitsInSingleSpan)
      {
         key.CopyTo(span[prefixSize..]);
         var valueOffset = prefixSize + key.Length;

         BinaryPrimitives.WriteInt32LittleEndian(span[valueOffset..], value.Length);
         value.CopyTo(span[(valueOffset + sizeof(int))..]);
         writer.Advance(total);
         return;
      }

      writer.Advance(prefixSize);
      WriteChunked(writer, key);

      var lenSpan = writer.GetSpan(sizeof(int));
      BinaryPrimitives.WriteInt32LittleEndian(lenSpan, value.Length);
      writer.Advance(sizeof(int));

      WriteChunked(writer, value);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Touch"/> request frame.</summary>
   public static void WriteTouchRequest(
      IBufferWriter<byte> writer,
      uint correlationId,
      ReadOnlySpan<byte> key,
      TimeSpan? timeToLive,
      TimeSpan? slidingExpiration)
   {
      ValidateKeyWireLength(key.Length);

      const int prefixSize = CacheProtocolConstants.HeaderSize + sizeof(long) + sizeof(long) + sizeof(ushort);
      var bodyLength = sizeof(long) + sizeof(long) + sizeof(ushort) + key.Length;
      var total = prefixSize + key.Length;
      var fitsInSingleSpan = total <= SingleSpanThreshold;

      var span = writer.GetSpan(fitsInSingleSpan ? total : prefixSize);
      WriteHeader(span, (byte)CacheOpCode.Touch, correlationId, 0, bodyLength);

      var offset = CacheProtocolConstants.HeaderSize;
      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], timeToLive.HasValue ? timeToLive.Value.Ticks : 0L);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], slidingExpiration.HasValue ? slidingExpiration.Value.Ticks : 0L);
      offset += sizeof(long);

      BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)key.Length);

      if (fitsInSingleSpan)
      {
         key.CopyTo(span[prefixSize..]);
         writer.Advance(total);
         return;
      }

      writer.Advance(prefixSize);
      WriteChunked(writer, key);
   }

   /// <summary>Writes a <see cref="CacheOpCode.Increment"/> request frame.</summary>
   public static void WriteIncrementRequest(
      IBufferWriter<byte> writer,
      uint correlationId,
      ReadOnlySpan<byte> key,
      long delta,
      TimeSpan? timeToLive)
   {
      ValidateKeyWireLength(key.Length);

      const int prefixSize = CacheProtocolConstants.HeaderSize + sizeof(long) + sizeof(long) + sizeof(ushort);
      var bodyLength = sizeof(long) + sizeof(long) + sizeof(ushort) + key.Length;
      var total = prefixSize + key.Length;
      var fitsInSingleSpan = total <= SingleSpanThreshold;

      var span = writer.GetSpan(fitsInSingleSpan ? total : prefixSize);
      WriteHeader(span, (byte)CacheOpCode.Increment, correlationId, 0, bodyLength);

      var offset = CacheProtocolConstants.HeaderSize;
      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], delta);
      offset += sizeof(long);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], timeToLive.HasValue ? timeToLive.Value.Ticks : 0L);
      offset += sizeof(long);

      BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)key.Length);

      if (fitsInSingleSpan)
      {
         key.CopyTo(span[prefixSize..]);
         writer.Advance(total);
         return;
      }

      writer.Advance(prefixSize);
      WriteChunked(writer, key);
   }

   /// <summary>Writes a <see cref="CacheOpCode.AddNumber"/> request frame for any supported .NET numeric kind.</summary>
   public static void WriteAddNumberRequest(
      IBufferWriter<byte> writer,
      uint correlationId,
      ReadOnlySpan<byte> key,
      in CachePrimitiveValue delta,
      TimeSpan? timeToLive)
   {
      ValidateKeyWireLength(key.Length);

      const int fixedSize = sizeof(byte) + sizeof(byte) + sizeof(ulong) + sizeof(ulong) + sizeof(long) + sizeof(ushort);
      const int prefixSize = CacheProtocolConstants.HeaderSize + fixedSize;
      var bodyLength = fixedSize + key.Length;
      var total = prefixSize + key.Length;
      var fitsInSingleSpan = total <= SingleSpanThreshold;

      var span = writer.GetSpan(fitsInSingleSpan ? total : prefixSize);
      WriteHeader(span, (byte)CacheOpCode.AddNumber, correlationId, 0, bodyLength);

      var offset = CacheProtocolConstants.HeaderSize;
      span[offset++] = (byte)delta.Kind;
      span[offset++] = delta.ByteLength;

      BinaryPrimitives.WriteUInt64LittleEndian(span[offset..], delta.Lo);
      offset += sizeof(ulong);

      BinaryPrimitives.WriteUInt64LittleEndian(span[offset..], delta.Hi);
      offset += sizeof(ulong);

      BinaryPrimitives.WriteInt64LittleEndian(span[offset..], timeToLive.HasValue ? timeToLive.Value.Ticks : 0L);
      offset += sizeof(long);

      BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)key.Length);

      if (fitsInSingleSpan)
      {
         key.CopyTo(span[prefixSize..]);
         writer.Advance(total);
         return;
      }

      writer.Advance(prefixSize);
      WriteChunked(writer, key);
   }
}
