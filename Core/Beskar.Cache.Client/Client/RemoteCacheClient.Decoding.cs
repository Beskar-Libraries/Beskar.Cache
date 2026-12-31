using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Beskar.Cache.Client.Internal;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Enums;
using Beskar.Memory.Buffers;
using Beskar.Memory.Owners;
using Beskar.Memory.Results;

namespace Beskar.Cache.Client.Client;

public sealed partial class RemoteCacheClient
{
   private static Result<CacheGetResult, CacheError> DecodeGetResponse(RawCacheResponse response)
   {
      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.HasDecodedGet)
      {
         return response.DecodedGet;
      }

      if (response.Status == CacheResponseStatus.NotFound)
      {
         return CacheGetResult.Miss;
      }

      if (response.Status != CacheResponseStatus.Ok)
      {
         return DecodeError(response);
      }

      if (!CacheFrameCodec.TryDecodeGetResponse(response.BodySpan, out var result))
      {
         return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Get response.");
      }

      return result;
   }

   private static Result<CachePrimitiveGetResult, CacheError> DecodePrimitiveGetResponse(RawCacheResponse response)
   {
      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.HasDecodedPrimitive)
      {
         return response.DecodedPrimitive;
      }

      if (response.Status == CacheResponseStatus.NotFound)
      {
         return CachePrimitiveGetResult.Miss;
      }

      if (response.Status != CacheResponseStatus.Ok)
      {
         return DecodeError(response);
      }

      return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed primitive Get response.");
   }

   private static Result<CacheSetResult, CacheError> DecodeSetResponse(RawCacheResponse response)
   {
      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.Status is not (CacheResponseStatus.Ok or CacheResponseStatus.ConditionNotMet))
      {
         return DecodeError(response);
      }

      if (response.BodyLength != sizeof(long))
      {
         return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Set response.");
      }

      var version = new ByteReader(response.BodySpan).ReadLittleEndian<long>();
      var status = response.Status == CacheResponseStatus.Ok
         ? CacheWriteStatus.Stored
         : CacheWriteStatus.ConditionNotMet;

      return new CacheSetResult(status, version);
   }

   private static Result<bool, CacheError> DecodeDeleteResponse(RawCacheResponse response)
   {
      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.Status == CacheResponseStatus.Ok)
      {
         if (response.BodyLength != 0)
         {
            return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Delete response.");
         }

         return true;
      }

      if (response.Status == CacheResponseStatus.NotFound)
      {
         if (response.BodyLength != 0)
         {
            return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Delete response.");
         }

         return false;
      }

      return DecodeError(response);
   }

   private static Result<CacheExistsResult, CacheError> DecodeExistsResponse(RawCacheResponse response)
   {
      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.Status == CacheResponseStatus.NotFound)
      {
         return CacheExistsResult.NotFound;
      }

      if (response.Status != CacheResponseStatus.Ok)
      {
         return DecodeError(response);
      }

      if (response.BodyLength != sizeof(long) * 2)
      {
         return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Exists response.");
      }

      var reader = new ByteReader(response.BodySpan);
      var version = reader.ReadLittleEndian<long>();
      var expiresAt = reader.ReadLittleEndian<long>();

      return new CacheExistsResult(true, version, expiresAt);
   }

   private static CacheError DecodeError(RawCacheResponse response)
   {
      var code = CacheFrameCodec.MapStatusToErrorCode(response.Status);
      var message = response.BodyLength > 0
         ? Encoding.UTF8.GetString(response.BodySpan)
         : response.Status.ToString();

      return CacheError.Create(code, message);
   }

   private static void WriteStringKeyFrame(IBufferWriter<byte> writer, CacheOpCode opCode, uint correlationId, string key)
   {
      Span<byte> stackKey = stackalloc byte[KeyStackThreshold];
      using var rented = RentUtf8Key(key, stackKey, out var byteLen);
      var keySpan = rented.Length > 0 ? rented.Span[..byteLen] : stackKey[..byteLen];
      CacheFrameCodec.WriteKeyRequest(writer, opCode, correlationId, keySpan);
   }

   private static SpanOwner<byte> RentUtf8Key(string key, Span<byte> stackBuffer, out int byteLength)
   {
      var maxBytes = Encoding.UTF8.GetMaxByteCount(key.Length);
      if (maxBytes <= stackBuffer.Length)
      {
         byteLength = Encoding.UTF8.GetBytes(key, stackBuffer);
         return default;
      }

      var exactBytes = Encoding.UTF8.GetByteCount(key);
      if (exactBytes <= stackBuffer.Length)
      {
         byteLength = Encoding.UTF8.GetBytes(key, stackBuffer);
         return default;
      }

      var owner = new SpanOwner<byte>(exactBytes, clearArray: false);
      byteLength = Encoding.UTF8.GetBytes(key, owner.Span);
      return owner;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private bool TryValidateStringKey(string key, out CacheError error)
   {
      if (string.IsNullOrEmpty(key))
      {
         error = CreateEmptyKeyError();
         return false;
      }

      if ((long)key.Length * 3 <= _maxKeyLengthBytes)
      {
         error = default;
         return true;
      }

      return TryValidateStringKeySlow(key, out error);
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private bool TryValidateStringKeySlow(string key, out CacheError error)
   {
      var byteCount = Encoding.UTF8.GetByteCount(key);
      if (byteCount > _maxKeyLengthBytes)
      {
         error = CacheError.Create(
            CacheErrorCode.KeyTooLong,
            string.Create(CultureInfo.InvariantCulture, $"Cache key length {byteCount} exceeds maximum {_maxKeyLengthBytes} bytes."));
         return false;
      }

      error = default;
      return true;
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private static CacheError CreateEmptyKeyError()
   {
      return CacheError.Create(CacheErrorCode.InvalidKey, "Cache key cannot be null or empty.");
   }

   private bool TryValidateByteKey(ReadOnlySpan<byte> key, out CacheError error)
   {
      if (key.IsEmpty)
      {
         error = CacheError.Create(CacheErrorCode.InvalidKey, "Cache key cannot be empty.");
         return false;
      }

      if (key.Length > _maxKeyLengthBytes)
      {
         error = CacheError.Create(
            CacheErrorCode.KeyTooLong,
            string.Create(CultureInfo.InvariantCulture, $"Cache key length {key.Length} exceeds maximum {_maxKeyLengthBytes} bytes."));
         return false;
      }

      error = default;
      return true;
   }

   private static bool TryValidateExpiration(
      TimeSpan? timeToLive,
      TimeSpan? slidingExpiration,
      out CacheError error)
   {
      if (timeToLive.HasValue && timeToLive.Value <= TimeSpan.Zero)
      {
         error = CacheError.Create(CacheErrorCode.InvalidTtl, "TimeToLive must be greater than zero.");
         return false;
      }

      if (slidingExpiration.HasValue && slidingExpiration.Value <= TimeSpan.Zero)
      {
         error = CacheError.Create(CacheErrorCode.InvalidTtl, "SlidingExpiration must be greater than zero.");
         return false;
      }

      error = default;
      return true;
   }
}
