using System.Buffers;
using System.Buffers.Binary;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Mqtt.Enums;
using Beskar.Cache.Mqtt.Internal;
using Beskar.Memory.Buffers;

namespace Beskar.Cache.Mqtt.Protocol;

/// <summary>
/// Zero-reflection, span-first binary wire codec for <c>Beskar.Cache.Mqtt</c> invalidation frames.
/// </summary>
internal static class MqttInvalidationWireCodec
{
   public const byte ProtocolVersion = 1;
   public const int GuidSize = 16;
   public const int HeaderSize = sizeof(byte) + sizeof(byte) + GuidSize;
   public const int MaxOriginsPerBatch = byte.MaxValue;

   public static void WriteSingleKey(
      IBufferWriter<byte> writer,
      Guid serverInstanceId,
      Guid originNodeId,
      ReadOnlySpan<byte> key)
   {
      if (key.IsEmpty || key.Length > ushort.MaxValue)
      {
         throw new ArgumentOutOfRangeException(nameof(key), "Invalidation key length must be between 1 and 65535 bytes.");
      }

      var total = HeaderSize + GuidSize + sizeof(ushort) + key.Length;
      var span = writer.GetSpan(total);

      WriteHeader(span, MqttInvalidationFrameKind.SingleKey, serverInstanceId);

      var offset = HeaderSize;
      originNodeId.TryWriteBytes(span.Slice(offset, GuidSize));
      offset += GuidSize;

      BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)key.Length);
      offset += sizeof(ushort);

      key.CopyTo(span[offset..]);
      writer.Advance(total);
   }

   public static void WriteKeyBatch(
      IBufferWriter<byte> writer,
      Guid serverInstanceId,
      ReadOnlySpan<MqttInvalidationPendingKey> items)
   {
      if (items.IsEmpty || items.Length > ushort.MaxValue)
      {
         throw new ArgumentOutOfRangeException(nameof(items), "Batch must contain between 1 and 65535 keys.");
      }

      Span<Guid> uniqueOrigins = stackalloc Guid[MaxOriginsPerBatch];
      var originCount = 0;
      long keysPayloadBytes = 0;

      for (var i = 0; i < items.Length; i++)
      {
         var keyLen = items[i].Key.Length;
         if (keyLen == 0 || keyLen > ushort.MaxValue)
         {
            throw new ArgumentOutOfRangeException(nameof(items), "Batch key length must be between 1 and 65535 bytes.");
         }

         keysPayloadBytes += sizeof(byte) + sizeof(ushort) + keyLen;

         var origin = items[i].OriginNodeId;
         var found = false;
         for (var o = 0; o < originCount; o++)
         {
            if (uniqueOrigins[o] == origin)
            {
               found = true;
               break;
            }
         }

         if (!found)
         {
            if (originCount >= MaxOriginsPerBatch)
            {
               throw new ArgumentOutOfRangeException(nameof(items), "Batch exceeds maximum unique origin count (255).");
            }

            uniqueOrigins[originCount++] = origin;
         }
      }

      var totalLong = (long)HeaderSize + sizeof(byte) + ((long)originCount * GuidSize) + sizeof(ushort) + keysPayloadBytes;
      if (totalLong > int.MaxValue)
      {
         throw new ArgumentOutOfRangeException(nameof(items), "Batch exceeds maximum frame size.");
      }

      var total = (int)totalLong;
      var span = writer.GetSpan(total);

      WriteHeader(span, MqttInvalidationFrameKind.KeyBatch, serverInstanceId);

      var offset = HeaderSize;
      span[offset++] = (byte)originCount;

      for (var o = 0; o < originCount; o++)
      {
         uniqueOrigins[o].TryWriteBytes(span.Slice(offset, GuidSize));
         offset += GuidSize;
      }

      BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)items.Length);
      offset += sizeof(ushort);

      for (var i = 0; i < items.Length; i++)
      {
         var origin = items[i].OriginNodeId;
         byte originIdx = 0;
         for (var o = 0; o < originCount; o++)
         {
            if (uniqueOrigins[o] == origin)
            {
               originIdx = (byte)o;
               break;
            }
         }

         span[offset++] = originIdx;

         var key = items[i].Key;
         BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)key.Length);
         offset += sizeof(ushort);

         key.CopyTo(span[offset..]);
         offset += key.Length;
      }

      writer.Advance(total);
   }

   public static void WriteClear(
      IBufferWriter<byte> writer,
      Guid serverInstanceId,
      Guid originNodeId)
   {
      const int total = HeaderSize + GuidSize;
      var span = writer.GetSpan(total);

      WriteHeader(span, MqttInvalidationFrameKind.Clear, serverInstanceId);
      originNodeId.TryWriteBytes(span.Slice(HeaderSize, GuidSize));
      writer.Advance(total);
   }

   public static bool TryDispatch(ReadOnlySpan<byte> payload, ICacheInvalidationHandler handler)
   {
      ArgumentNullException.ThrowIfNull(handler);

      if (payload.Length < HeaderSize)
      {
         return false;
      }

      var reader = new ByteReader(payload);
      var version = reader.ReadByte();
      if (version != ProtocolVersion)
      {
         return false;
      }

      var kind = (MqttInvalidationFrameKind)reader.ReadByte();
      var serverInstanceId = new Guid(reader.ReadBytes(GuidSize));

      return kind switch
      {
         MqttInvalidationFrameKind.SingleKey => TryDispatchSingleKey(ref reader, serverInstanceId, handler),
         MqttInvalidationFrameKind.KeyBatch => TryDispatchKeyBatch(ref reader, serverInstanceId, handler),
         MqttInvalidationFrameKind.Clear => TryDispatchClear(ref reader, serverInstanceId, handler),
         _ => false
      };
   }

   private static void WriteHeader(Span<byte> destination, MqttInvalidationFrameKind kind, Guid serverInstanceId)
   {
      destination[0] = ProtocolVersion;
      destination[1] = (byte)kind;
      serverInstanceId.TryWriteBytes(destination.Slice(2, GuidSize));
   }

   private static bool TryDispatchSingleKey(
      ref ByteReader reader,
      Guid serverInstanceId,
      ICacheInvalidationHandler handler)
   {
      if (reader.BytesRemaining < GuidSize + sizeof(ushort))
      {
         return false;
      }

      var originNodeId = new Guid(reader.ReadBytes(GuidSize));
      var keyLen = reader.ReadLittleEndian<ushort>();
      if (keyLen == 0 || reader.BytesRemaining != keyLen)
      {
         return false;
      }

      var key = reader.ReadBytes(keyLen);
      handler.OnKeyInvalidated(serverInstanceId, originNodeId, key);
      return true;
   }

   private static bool TryDispatchKeyBatch(
      ref ByteReader reader,
      Guid serverInstanceId,
      ICacheInvalidationHandler handler)
   {
      if (reader.BytesRemaining < sizeof(byte))
      {
         return false;
      }

      var originCount = reader.ReadByte();
      if (originCount == 0)
      {
         return false;
      }

      var originsByteLen = originCount * GuidSize;
      if (reader.BytesRemaining < originsByteLen + sizeof(ushort))
      {
         return false;
      }

      var originsSpan = reader.ReadBytes(originsByteLen);
      var keyCount = reader.ReadLittleEndian<ushort>();
      if (keyCount == 0)
      {
         return false;
      }

      if (!ValidateBatchEntries(reader, originCount, keyCount))
      {
         return false;
      }

      for (var i = 0; i < keyCount; i++)
      {
         var originIdx = reader.ReadByte();
         var keyLen = reader.ReadLittleEndian<ushort>();
         var key = reader.ReadBytes(keyLen);
         var originNodeId = new Guid(originsSpan.Slice(originIdx * GuidSize, GuidSize));

         handler.OnKeyInvalidated(serverInstanceId, originNodeId, key);
      }

      return true;
   }

   private static bool ValidateBatchEntries(ByteReader validator, byte originCount, ushort keyCount)
   {
      if (validator.BytesRemaining < keyCount * (sizeof(byte) + sizeof(ushort) + 1))
      {
         return false;
      }

      for (var i = 0; i < keyCount; i++)
      {
         if (validator.BytesRemaining < sizeof(byte) + sizeof(ushort))
         {
            return false;
         }

         var originIdx = validator.ReadByte();
         if (originIdx >= originCount)
         {
            return false;
         }

         var keyLen = validator.ReadLittleEndian<ushort>();
         if (keyLen == 0 || validator.BytesRemaining < keyLen)
         {
            return false;
         }

         _ = validator.ReadBytes(keyLen);
      }

      return validator.BytesRemaining == 0;
   }

   private static bool TryDispatchClear(
      ref ByteReader reader,
      Guid serverInstanceId,
      ICacheInvalidationHandler handler)
   {
      if (reader.BytesRemaining != GuidSize)
      {
         return false;
      }

      var originNodeId = new Guid(reader.ReadBytes(GuidSize));
      handler.OnClearInvalidated(serverInstanceId, originNodeId);
      return true;
   }
}
