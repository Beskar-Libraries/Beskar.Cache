using System.Buffers;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Models;
using Beskar.Memory.Buffers;

namespace Beskar.Cache.Protocol.Codecs;

public static partial class CacheFrameCodec
{
   /// <summary>Decodes a <see cref="CacheHelloResponse"/> body.</summary>
   public static bool TryDecodeHelloResponse(ReadOnlySpan<byte> body, out CacheHelloResponse response)
   {
      response = default;
      if (body.Length != sizeof(int) + sizeof(uint) + sizeof(byte) + sizeof(long))
      {
         return false;
      }

      var reader = new ByteReader(body);
      var maxFrame = reader.ReadLittleEndian<int>();
      var features = reader.ReadLittleEndian<uint>();
      var topologyRaw = reader.ReadByte();
      if (!IsValidTopologyMode(topologyRaw) || maxFrame < 1024)
      {
         return false;
      }

      var topologyEpoch = reader.ReadLittleEndian<long>();
      response = new CacheHelloResponse(maxFrame, features, (CacheTopologyMode)topologyRaw, topologyEpoch);
      return true;
   }

   /// <summary>Decodes a <see cref="CacheGetResult"/> body directly from a byte span without extra framing copies.</summary>
   public static bool TryDecodeGetResponse(ReadOnlySpan<byte> body, out CacheGetResult result)
   {
      result = CacheGetResult.Miss;
      if (body.Length < sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int))
      {
         return false;
      }

      var reader = new ByteReader(body);
      var kindRaw = reader.ReadByte();
      if (!IsValidValueKind(kindRaw))
      {
         return false;
      }

      var version = reader.ReadLittleEndian<long>();
      var expiresAtUtcTicks = reader.ReadLittleEndian<long>();
      var valueLength = reader.ReadLittleEndian<int>();

      if (valueLength < 0 || reader.BytesRemaining != valueLength)
      {
         return false;
      }

      var payload = valueLength == 0 ? [] : reader.ReadBytes(valueLength).ToArray();
      result = new CacheGetResult(true, payload, version, expiresAtUtcTicks, (CacheValueKind)kindRaw);
      return true;
   }

   /// <summary>Decodes a <see cref="CacheGetResult"/> body directly from a <see cref="ReadOnlySequence{T}"/> in a single copy.</summary>
   public static bool TryDecodeGetResponse(ReadOnlySequence<byte> body, out CacheGetResult result)
   {
      if (body.IsSingleSegment)
      {
         return TryDecodeGetResponse(body.FirstSpan, out result);
      }

      result = CacheGetResult.Miss;
      if (body.Length < sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int))
      {
         return false;
      }

      var reader = new ByteReader(body);
      var kindRaw = reader.ReadByte();
      if (!IsValidValueKind(kindRaw))
      {
         return false;
      }

      var version = reader.ReadLittleEndian<long>();
      var expiresAtUtcTicks = reader.ReadLittleEndian<long>();
      var valueLength = reader.ReadLittleEndian<int>();

      if (valueLength < 0 || reader.BytesRemaining != valueLength)
      {
         return false;
      }

      byte[] payload;
      if (valueLength == 0)
      {
         payload = [];
      }
      else
      {
         payload = new byte[valueLength];
         reader.ReadBytes(payload);
      }

      result = new CacheGetResult(true, payload, version, expiresAtUtcTicks, (CacheValueKind)kindRaw);
      return true;
   }

   /// <summary>Decodes a <see cref="CachePrimitiveGetResult"/> body directly from a <see cref="ReadOnlySequence{T}"/> with zero payload array allocation.</summary>
   public static bool TryDecodeGetPrimitiveResponse(
      ReadOnlySequence<byte> body,
      out CachePrimitiveGetResult result,
      out bool payloadTooLargeForPrimitive)
   {
      result = CachePrimitiveGetResult.Miss;
      payloadTooLargeForPrimitive = false;

      const int metadataSize = sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int);
      if (body.Length < metadataSize)
      {
         return false;
      }

      var reader = new ByteReader(body);
      var kindRaw = reader.ReadByte();
      if (!IsValidValueKind(kindRaw))
      {
         return false;
      }

      var version = reader.ReadLittleEndian<long>();
      var expiresAtUtcTicks = reader.ReadLittleEndian<long>();
      var valueLength = reader.ReadLittleEndian<int>();

      if (valueLength < 0 || reader.BytesRemaining != valueLength)
      {
         return false;
      }

      if (valueLength > CachePrimitiveValue.MaxInlineBytes)
      {
         payloadTooLargeForPrimitive = true;
         return false;
      }

      Span<byte> stackPayload = stackalloc byte[CachePrimitiveValue.MaxInlineBytes];
      if (valueLength > 0)
      {
         body.Slice(metadataSize, valueLength).CopyTo(stackPayload);
      }

      var primitive = CachePrimitiveValue.FromSpan((CacheValueKind)kindRaw, stackPayload[..valueLength]);
      result = new CachePrimitiveGetResult(true, primitive, version, expiresAtUtcTicks);
      return true;
   }

   /// <summary>Decodes a <see cref="CacheNumberResult"/> body.</summary>
   public static bool TryDecodeAddNumberResponse(ReadOnlySpan<byte> body, out CacheNumberResult result)
   {
      result = default;
      if (body.Length != sizeof(byte) + sizeof(byte) + sizeof(ulong) + sizeof(ulong) + sizeof(long))
      {
         return false;
      }

      var reader = new ByteReader(body);
      var kindRaw = reader.ReadByte();
      var byteLength = reader.ReadByte();
      if (!IsValidValueKind(kindRaw))
      {
         return false;
      }

      var kind = (CacheValueKind)kindRaw;
      if (!CachePrimitiveCodec.IsNumericKind(kind) || byteLength != CachePrimitiveCodec.GetFixedByteLength(kind))
      {
         return false;
      }

      var lo = reader.ReadLittleEndian<ulong>();
      var hi = reader.ReadLittleEndian<ulong>();
      var version = reader.ReadLittleEndian<long>();

      result = new CacheNumberResult(new CachePrimitiveValue(kind, lo, hi, byteLength), version);
      return true;
   }

   /// <summary>Decodes a <see cref="CacheGetManyResult"/> body.</summary>
   public static bool TryDecodeGetManyResponse(ReadOnlySpan<byte> body, out CacheGetManyResult result)
   {
      result = CacheGetManyResult.Empty;
      if (body.Length < sizeof(ushort))
      {
         return false;
      }

      var reader = new ByteReader(body);
      var count = reader.ReadLittleEndian<ushort>();
      if (count > CacheProtocolConstants.MaxBatchKeyCount)
      {
         return false;
      }

      if (count == 0)
      {
         return reader.BytesRemaining == 0;
      }

      if (reader.BytesRemaining < count)
      {
         return false;
      }

      var items = new CacheGetResult[count];
      for (var i = 0; i < count; i++)
      {
         if (reader.BytesRemaining < sizeof(byte))
         {
            return false;
         }

         var found = reader.ReadByte();
         if (found == 0)
         {
            items[i] = CacheGetResult.Miss;
            continue;
         }

         if (found != 1 || reader.BytesRemaining < sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int))
         {
            return false;
         }

         var kindRaw = reader.ReadByte();
         if (!IsValidValueKind(kindRaw))
         {
            return false;
         }

         var version = reader.ReadLittleEndian<long>();
         var expiresAtUtcTicks = reader.ReadLittleEndian<long>();
         var valueLength = reader.ReadLittleEndian<int>();

         if (valueLength < 0 || reader.BytesRemaining < valueLength)
         {
            return false;
         }

         var payload = valueLength == 0 ? [] : reader.ReadBytes(valueLength).ToArray();
         items[i] = new CacheGetResult(true, payload, version, expiresAtUtcTicks, (CacheValueKind)kindRaw);
      }

      if (reader.BytesRemaining != 0)
      {
         return false;
      }

      result = new CacheGetManyResult(items);
      return true;
   }

   /// <summary>Decodes a <see cref="CacheStats"/> body.</summary>
   public static bool TryDecodeStatsResponse(ReadOnlySpan<byte> body, out CacheStats stats)
   {
      stats = default;
      if (body.Length != 10 * sizeof(long))
      {
         return false;
      }

      var reader = new ByteReader(body);
      stats = new CacheStats(
         reader.ReadLittleEndian<long>(),
         reader.ReadLittleEndian<long>(),
         reader.ReadLittleEndian<long>(),
         reader.ReadLittleEndian<long>(),
         reader.ReadLittleEndian<long>(),
         reader.ReadLittleEndian<long>(),
         reader.ReadLittleEndian<long>(),
         reader.ReadLittleEndian<long>(),
         reader.ReadLittleEndian<long>(),
         reader.ReadLittleEndian<long>());

      return true;
   }
}
