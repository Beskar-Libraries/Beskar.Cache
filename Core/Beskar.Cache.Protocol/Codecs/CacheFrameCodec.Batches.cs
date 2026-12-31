using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;
using Beskar.Memory.Owners;

namespace Beskar.Cache.Protocol.Codecs;

public static partial class CacheFrameCodec
{
   /// <summary>Computes and validates the exact wire body length of a batch key request.</summary>
   public static bool TryMeasureKeyBatchBody(
      IReadOnlyList<string> keys,
      int maxKeyLengthBytes,
      int maxFrameBodyBytes,
      out int bodyLength,
      out CacheError error)
   {
      bodyLength = sizeof(ushort);
      error = default;

      if (keys.Count > CacheProtocolConstants.MaxBatchKeyCount)
      {
         error = CacheError.Create(
            CacheErrorCode.InvalidOperation,
            string.Create(CultureInfo.InvariantCulture, $"Batch key count {keys.Count} exceeds maximum {CacheProtocolConstants.MaxBatchKeyCount}."));
         return false;
      }

      long totalBody = sizeof(ushort);
      for (var i = 0; i < keys.Count; i++)
      {
         var key = keys[i];
         if (string.IsNullOrEmpty(key))
         {
            error = CacheError.Create(CacheErrorCode.InvalidKey, "Cache key in batch cannot be null or empty.");
            return false;
         }

         var keyBytes = Encoding.UTF8.GetByteCount(key);
         if (keyBytes > maxKeyLengthBytes || keyBytes > ushort.MaxValue)
         {
            error = CacheError.Create(
               CacheErrorCode.KeyTooLong,
               string.Create(CultureInfo.InvariantCulture, $"Cache key at index {i} exceeds max length."));
            return false;
         }

         totalBody += sizeof(ushort) + keyBytes;
         if (totalBody > maxFrameBodyBytes)
         {
            error = CacheError.Create(
               CacheErrorCode.ValueTooLarge,
               string.Create(CultureInfo.InvariantCulture, $"Batch request body exceeds maximum frame size ({maxFrameBodyBytes} bytes)."));
            return false;
         }
      }

      bodyLength = (int)totalBody;
      return true;
   }

   /// <summary>Writes a batch key request (<see cref="CacheOpCode.GetMany"/> or <see cref="CacheOpCode.DeleteMany"/>).</summary>
   public static bool TryWriteKeyBatchRequest(
      IBufferWriter<byte> writer,
      CacheOpCode opCode,
      uint correlationId,
      IReadOnlyList<string> keys,
      int maxKeyLengthBytes,
      out CacheError error,
      int maxFrameBodyBytes = CacheProtocolConstants.DefaultMaxFrameBodyBytes)
   {
      error = default;

      if (keys.Count > CacheProtocolConstants.MaxBatchKeyCount)
      {
         error = CacheError.Create(
            CacheErrorCode.InvalidOperation,
            string.Create(CultureInfo.InvariantCulture, $"Batch key count {keys.Count} exceeds maximum {CacheProtocolConstants.MaxBatchKeyCount}."));
         return false;
      }

      var count = keys.Count;
      Span<int> stackLengths = stackalloc int[64];
      using var rentedLengths = count > stackLengths.Length ? new SpanOwner<int>(count, clearArray: false) : default;
      var lengths = count > stackLengths.Length ? rentedLengths.Span[..count] : stackLengths[..count];

      long totalBody = sizeof(ushort);
      for (var i = 0; i < count; i++)
      {
         var key = keys[i];
         if (string.IsNullOrEmpty(key))
         {
            error = CacheError.Create(CacheErrorCode.InvalidKey, "Cache key in batch cannot be null or empty.");
            return false;
         }

         var keyBytes = Encoding.UTF8.GetByteCount(key);
         if (keyBytes > maxKeyLengthBytes || keyBytes > ushort.MaxValue)
         {
            error = CacheError.Create(
               CacheErrorCode.KeyTooLong,
               string.Create(CultureInfo.InvariantCulture, $"Cache key at index {i} exceeds max length."));
            return false;
         }

         lengths[i] = keyBytes;
         totalBody += sizeof(ushort) + keyBytes;
         if (totalBody > maxFrameBodyBytes)
         {
            error = CacheError.Create(
               CacheErrorCode.ValueTooLarge,
               string.Create(CultureInfo.InvariantCulture, $"Batch request body exceeds maximum frame size ({maxFrameBodyBytes} bytes)."));
            return false;
         }
      }

      var headerSpan = writer.GetSpan(CacheProtocolConstants.HeaderSize + sizeof(ushort));
      WriteHeader(headerSpan, (byte)opCode, correlationId, 0, (int)totalBody);
      BinaryPrimitives.WriteUInt16LittleEndian(headerSpan[CacheProtocolConstants.HeaderSize..], (ushort)count);
      writer.Advance(CacheProtocolConstants.HeaderSize + sizeof(ushort));

      Span<byte> keyStack = stackalloc byte[256];
      for (var i = 0; i < count; i++)
      {
         var key = keys[i];
         var keyByteCount = lengths[i];

         if (sizeof(ushort) + keyByteCount <= SingleSpanThreshold)
         {
            var entrySpan = writer.GetSpan(sizeof(ushort) + keyByteCount);
            BinaryPrimitives.WriteUInt16LittleEndian(entrySpan, (ushort)keyByteCount);
            Encoding.UTF8.GetBytes(key, entrySpan.Slice(sizeof(ushort), keyByteCount));
            writer.Advance(sizeof(ushort) + keyByteCount);
            continue;
         }

         var lenSpan = writer.GetSpan(sizeof(ushort));
         BinaryPrimitives.WriteUInt16LittleEndian(lenSpan, (ushort)keyByteCount);
         writer.Advance(sizeof(ushort));

         if (keyByteCount <= keyStack.Length)
         {
            Encoding.UTF8.GetBytes(key, keyStack);
            WriteChunked(writer, keyStack[..keyByteCount]);
         }
         else
         {
            using var rented = new SpanOwner<byte>(keyByteCount, clearArray: false);
            var keySpan = rented.Span[..keyByteCount];
            Encoding.UTF8.GetBytes(key, keySpan);
            WriteChunked(writer, keySpan);
         }
      }

      return true;
   }

   /// <summary>Writes a <see cref="CacheOpCode.DeleteMany"/> response frame.</summary>
   public static void WriteDeleteManyResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      int deletedCount)
   {
      const int bodyLength = sizeof(int);
      var total = CacheProtocolConstants.HeaderSize + bodyLength;
      var span = writer.GetSpan(total);

      WriteHeader(span, (byte)CacheResponseStatus.Ok, correlationId, 0, bodyLength);
      BinaryPrimitives.WriteInt32LittleEndian(span[CacheProtocolConstants.HeaderSize..], deletedCount);
      writer.Advance(total);
   }

   /// <summary>Writes a <see cref="CacheOpCode.GetMany"/> response frame.</summary>
   public static void WriteGetManyResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      ReadOnlySpan<CacheGetResult> results)
   {
      if (results.Length > CacheProtocolConstants.MaxBatchKeyCount)
      {
         throw new ArgumentOutOfRangeException(
            nameof(results),
            string.Create(CultureInfo.InvariantCulture, $"Batch result count {results.Length} exceeds maximum {CacheProtocolConstants.MaxBatchKeyCount}."));
      }

      long bodyLengthLong = sizeof(ushort);
      for (var i = 0; i < results.Length; i++)
      {
         bodyLengthLong += sizeof(byte);
         if (results[i].Found)
         {
            bodyLengthLong += sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int) + results[i].Value.Length;
         }
      }

      if (bodyLengthLong > int.MaxValue - CacheProtocolConstants.HeaderSize)
      {
         throw new ArgumentOutOfRangeException(nameof(results), "GetMany response exceeds maximum wire frame size.");
      }

      var bodyLength = (int)bodyLengthLong;

      var headerSpan = writer.GetSpan(CacheProtocolConstants.HeaderSize + sizeof(ushort));
      WriteHeader(headerSpan, (byte)CacheResponseStatus.Ok, correlationId, 0, bodyLength);
      BinaryPrimitives.WriteUInt16LittleEndian(headerSpan[CacheProtocolConstants.HeaderSize..], (ushort)results.Length);
      writer.Advance(CacheProtocolConstants.HeaderSize + sizeof(ushort));

      for (var i = 0; i < results.Length; i++)
      {
         ref readonly var item = ref results[i];
         if (!item.Found)
         {
            var missSpan = writer.GetSpan(1);
            missSpan[0] = 0;
            writer.Advance(1);
            continue;
         }

         WriteGetManyItem(writer, item.ValueKind, item.Version, item.ExpiresAtUtcTicks, item.Value.Span);
      }
   }

   /// <summary>Writes a <see cref="CacheOpCode.GetMany"/> response frame from zero-allocation <see cref="CacheEntrySnapshot"/> items.</summary>
   public static void WriteGetManyResponse(
      IBufferWriter<byte> writer,
      uint correlationId,
      ReadOnlySpan<CacheEntrySnapshot> results)
   {
      if (results.Length > CacheProtocolConstants.MaxBatchKeyCount)
      {
         throw new ArgumentOutOfRangeException(
            nameof(results),
            string.Create(CultureInfo.InvariantCulture, $"Batch result count {results.Length} exceeds maximum {CacheProtocolConstants.MaxBatchKeyCount}."));
      }

      long bodyLengthLong = sizeof(ushort);
      for (var i = 0; i < results.Length; i++)
      {
         bodyLengthLong += sizeof(byte);
         if (results[i].Found)
         {
            var payloadLen = results[i].IsInlinePrimitive ? results[i].InlineValue.ByteLength : results[i].Value.Length;
            bodyLengthLong += sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int) + payloadLen;
         }
      }

      if (bodyLengthLong > int.MaxValue - CacheProtocolConstants.HeaderSize)
      {
         throw new ArgumentOutOfRangeException(nameof(results), "GetMany response exceeds maximum wire frame size.");
      }

      var bodyLength = (int)bodyLengthLong;

      var headerSpan = writer.GetSpan(CacheProtocolConstants.HeaderSize + sizeof(ushort));
      WriteHeader(headerSpan, (byte)CacheResponseStatus.Ok, correlationId, 0, bodyLength);
      BinaryPrimitives.WriteUInt16LittleEndian(headerSpan[CacheProtocolConstants.HeaderSize..], (ushort)results.Length);
      writer.Advance(CacheProtocolConstants.HeaderSize + sizeof(ushort));

      Span<byte> inlineBuf = stackalloc byte[CachePrimitiveValue.MaxInlineBytes];

      for (var i = 0; i < results.Length; i++)
      {
         ref readonly var item = ref results[i];
         if (!item.Found)
         {
            var missSpan = writer.GetSpan(1);
            missSpan[0] = 0;
            writer.Advance(1);
            continue;
         }

         if (item.IsInlinePrimitive)
         {
            var len = item.InlineValue.WriteBytes(inlineBuf);
            WriteGetManyItem(writer, item.ValueKind, item.Version, item.ExpiresAtUtcTicks, inlineBuf[..len]);
         }
         else
         {
            WriteGetManyItem(writer, item.ValueKind, item.Version, item.ExpiresAtUtcTicks, item.Value.Span);
         }
      }
   }

   private static void WriteGetManyItem(
      IBufferWriter<byte> writer,
      CacheValueKind valueKind,
      long version,
      long expiresAtUtcTicks,
      ReadOnlySpan<byte> payload)
   {
      const int itemHeaderSize = sizeof(byte) + sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int);
      var total = itemHeaderSize + payload.Length;
      var fitsInSingleSpan = total <= SingleSpanThreshold;

      var span = writer.GetSpan(fitsInSingleSpan ? total : itemHeaderSize);
      span[0] = 1;
      span[1] = (byte)valueKind;
      BinaryPrimitives.WriteInt64LittleEndian(span[2..], version);
      BinaryPrimitives.WriteInt64LittleEndian(span[(2 + sizeof(long))..], expiresAtUtcTicks);
      BinaryPrimitives.WriteInt32LittleEndian(span[(2 + (2 * sizeof(long)))..], payload.Length);

      if (fitsInSingleSpan)
      {
         payload.CopyTo(span[itemHeaderSize..]);
         writer.Advance(total);
         return;
      }

      writer.Advance(itemHeaderSize);
      WriteChunked(writer, payload);
   }
}
