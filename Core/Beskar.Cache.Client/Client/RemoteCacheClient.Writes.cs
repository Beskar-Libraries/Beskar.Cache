using System.Globalization;
using System.Text;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Contracts.Routing;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;
using Beskar.Memory.Buffers;
using Beskar.Memory.Results;

namespace Beskar.Cache.Client.Client;

public sealed partial class RemoteCacheClient
{
   /// <inheritdoc />
   public async ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      string key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      if (!TryValidateStringKey(key, out var keyError))
      {
         return keyError;
      }

      if (!TryValidateExpiration(options.TimeToLive, options.SlidingExpiration, out var ttlError))
      {
         return ttlError;
      }

      var keyBytesEstimate = Encoding.UTF8.GetByteCount(key);
      var frameBodyBytes = (long)CacheProtocolConstants.SetFixedMetadataSize + keyBytesEstimate + value.Length;
      if (frameBodyBytes > _maxFrameBodyBytes)
      {
         return CacheError.Create(
            CacheErrorCode.ValueTooLarge,
            string.Create(CultureInfo.InvariantCulture, $"Set request body ({frameBodyBytes} bytes) exceeds client MaxFrameBodyBytes ({_maxFrameBodyBytes})."));
      }

      var slot = CacheSlotCalculator.ComputeSlot(key);
      var response = await ExecuteKeyedSizedRequest(
         slot,
         CacheOpCode.Set,
         frameBodyBytes,
         (Key: key, Value: value, Options: options),
         static (writer, corrId, state) =>
         {
            Span<byte> stackKey = stackalloc byte[KeyStackThreshold];
            using var rented = RentUtf8Key(state.Key, stackKey, out var byteLen);
            var keySpan = rented.Length > 0 ? rented.Span[..byteLen] : stackKey[..byteLen];
            CacheFrameCodec.WriteSetRequest(writer, corrId, keySpan, state.Value.Span, state.Options);
         },
         ct).ConfigureAwait(false);

      return DecodeSetResponse(response);
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      ReadOnlyMemory<byte> key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      if (!TryValidateByteKey(key.Span, out var keyError))
      {
         return keyError;
      }

      if (!TryValidateExpiration(options.TimeToLive, options.SlidingExpiration, out var ttlError))
      {
         return ttlError;
      }

      var frameBodyBytes = (long)CacheProtocolConstants.SetFixedMetadataSize + key.Length + value.Length;
      if (frameBodyBytes > _maxFrameBodyBytes)
      {
         return CacheError.Create(
            CacheErrorCode.ValueTooLarge,
            string.Create(CultureInfo.InvariantCulture, $"Set request body ({frameBodyBytes} bytes) exceeds client MaxFrameBodyBytes ({_maxFrameBodyBytes})."));
      }

      var slot = CacheSlotCalculator.ComputeSlot(key.Span);
      var response = await ExecuteKeyedSizedRequest(
         slot,
         CacheOpCode.Set,
         frameBodyBytes,
         (Key: key, Value: value, Options: options),
         static (writer, corrId, state) => CacheFrameCodec.WriteSetRequest(writer, corrId, state.Key.Span, state.Value.Span, state.Options),
         ct).ConfigureAwait(false);

      return DecodeSetResponse(response);
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheSetResult, CacheError>> SetPrimitiveAsync(
      string key,
      CachePrimitiveValue value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      if (!TryValidateStringKey(key, out var keyError))
      {
         return keyError;
      }

      if (!TryValidateExpiration(options.TimeToLive, options.SlidingExpiration, out var ttlError))
      {
         return ttlError;
      }

      var stampedOptions = options with { ValueKind = value.Kind };
      var slot = CacheSlotCalculator.ComputeSlot(key);
      var response = await ExecuteKeyedRequest(
         slot,
         CacheOpCode.Set,
         decodeAsPrimitive: false,
         (Key: key, Value: value, Options: stampedOptions),
         static (writer, corrId, state) =>
         {
            Span<byte> stackKey = stackalloc byte[KeyStackThreshold];
            using var rented = RentUtf8Key(state.Key, stackKey, out var byteLen);
            var keySpan = rented.Length > 0 ? rented.Span[..byteLen] : stackKey[..byteLen];

            Span<byte> inlineBuf = stackalloc byte[CachePrimitiveValue.MaxInlineBytes];
            var valLen = state.Value.WriteBytes(inlineBuf);
            CacheFrameCodec.WriteSetRequest(writer, corrId, keySpan, inlineBuf[..valLen], state.Options);
         },
         ct).ConfigureAwait(false);

      return DecodeSetResponse(response);
   }

   /// <inheritdoc />
   public async ValueTask<Result<bool, CacheError>> DeleteAsync(string key, CancellationToken ct = default)
   {
      if (!TryValidateStringKey(key, out var keyError))
      {
         return keyError;
      }

      var response = await ExecuteStringKeyRequest(CacheOpCode.Delete, key, decodeAsPrimitive: false, ct).ConfigureAwait(false);
      return DecodeDeleteResponse(response);
   }

   /// <inheritdoc />
   public async ValueTask<Result<bool, CacheError>> DeleteAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
   {
      if (!TryValidateByteKey(key.Span, out var keyError))
      {
         return keyError;
      }

      var slot = CacheSlotCalculator.ComputeSlot(key.Span);
      var response = await ExecuteKeyedRequest(
         slot,
         CacheOpCode.Delete,
         decodeAsPrimitive: false,
         key,
         static (writer, corrId, state) => CacheFrameCodec.WriteKeyRequest(writer, CacheOpCode.Delete, corrId, state.Span),
         ct).ConfigureAwait(false);

      return DecodeDeleteResponse(response);
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheDeleteResult, CacheError>> DeleteIfVersionAsync(
      string key,
      long expectedVersion,
      CancellationToken ct = default)
   {
      if (!TryValidateStringKey(key, out var keyError))
      {
         return keyError;
      }

      if (expectedVersion <= 0)
      {
         return CacheError.Create(CacheErrorCode.InvalidOperation, "ExpectedVersion must be greater than zero.");
      }

      var slot = CacheSlotCalculator.ComputeSlot(key);
      var response = await ExecuteKeyedRequest(
         slot,
         CacheOpCode.DeleteIfVersion,
         decodeAsPrimitive: false,
         (Key: key, ExpectedVersion: expectedVersion),
         static (writer, corrId, state) =>
         {
            Span<byte> stackKey = stackalloc byte[KeyStackThreshold];
            using var rented = RentUtf8Key(state.Key, stackKey, out var byteLen);
            var keySpan = rented.Length > 0 ? rented.Span[..byteLen] : stackKey[..byteLen];
            CacheFrameCodec.WriteDeleteIfVersionRequest(writer, corrId, keySpan, state.ExpectedVersion);
         },
         ct).ConfigureAwait(false);

      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.Status == CacheResponseStatus.NotFound)
      {
         return CacheDeleteResult.NotFound;
      }

      if (response.Status is not (CacheResponseStatus.Ok or CacheResponseStatus.ConditionNotMet))
      {
         return DecodeError(response);
      }

      if (response.BodyLength != sizeof(long))
      {
         return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed DeleteIfVersion response.");
      }

      var currentVersion = new ByteReader(response.BodySpan).ReadLittleEndian<long>();
      return response.Status == CacheResponseStatus.Ok
         ? new CacheDeleteResult(Deleted: true, ConditionNotMet: false, CurrentVersion: currentVersion)
         : new CacheDeleteResult(Deleted: false, ConditionNotMet: true, CurrentVersion: currentVersion);
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheTouchResult, CacheError>> TouchAsync(
      string key,
      TimeSpan? timeToLive,
      TimeSpan? slidingExpiration = null,
      CancellationToken ct = default)
   {
      if (!TryValidateStringKey(key, out var keyError))
      {
         return keyError;
      }

      if (!TryValidateExpiration(timeToLive, slidingExpiration, out var ttlError))
      {
         return ttlError;
      }

      var slot = CacheSlotCalculator.ComputeSlot(key);
      var response = await ExecuteKeyedRequest(
         slot,
         CacheOpCode.Touch,
         decodeAsPrimitive: false,
         (Key: key, Ttl: timeToLive, Sliding: slidingExpiration),
         static (writer, corrId, state) =>
         {
            Span<byte> stackKey = stackalloc byte[KeyStackThreshold];
            using var rented = RentUtf8Key(state.Key, stackKey, out var byteLen);
            var keySpan = rented.Length > 0 ? rented.Span[..byteLen] : stackKey[..byteLen];
            CacheFrameCodec.WriteTouchRequest(writer, corrId, keySpan, state.Ttl, state.Sliding);
         },
         ct).ConfigureAwait(false);

      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.Status == CacheResponseStatus.NotFound)
      {
         return CacheTouchResult.NotFound;
      }

      if (response.Status != CacheResponseStatus.Ok)
      {
         return DecodeError(response);
      }

      if (response.BodyLength != sizeof(long))
      {
         return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Touch response.");
      }

      var expiresAt = new ByteReader(response.BodySpan).ReadLittleEndian<long>();
      return new CacheTouchResult(true, expiresAt);
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheIncrementResult, CacheError>> IncrementAsync(
      string key,
      long delta = 1,
      TimeSpan? timeToLive = null,
      CancellationToken ct = default)
   {
      if (!TryValidateStringKey(key, out var keyError))
      {
         return keyError;
      }

      if (!TryValidateExpiration(timeToLive, null, out var ttlError))
      {
         return ttlError;
      }

      var slot = CacheSlotCalculator.ComputeSlot(key);
      var response = await ExecuteKeyedRequest(
         slot,
         CacheOpCode.Increment,
         decodeAsPrimitive: false,
         (Key: key, Delta: delta, Ttl: timeToLive),
         static (writer, corrId, state) =>
         {
            Span<byte> stackKey = stackalloc byte[KeyStackThreshold];
            using var rented = RentUtf8Key(state.Key, stackKey, out var byteLen);
            var keySpan = rented.Length > 0 ? rented.Span[..byteLen] : stackKey[..byteLen];
            CacheFrameCodec.WriteIncrementRequest(writer, corrId, keySpan, state.Delta, state.Ttl);
         },
         ct).ConfigureAwait(false);

      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.Status != CacheResponseStatus.Ok)
      {
         return DecodeError(response);
      }

      if (response.BodyLength != sizeof(long) * 2)
      {
         return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Increment response.");
      }

      var reader = new ByteReader(response.BodySpan);
      var value = reader.ReadLittleEndian<long>();
      var version = reader.ReadLittleEndian<long>();

      return new CacheIncrementResult(value, version);
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheNumberResult, CacheError>> AddNumberAsync(
      string key,
      CachePrimitiveValue delta,
      TimeSpan? timeToLive = null,
      CancellationToken ct = default)
   {
      if (!TryValidateStringKey(key, out var keyError))
      {
         return keyError;
      }

      if (!TryValidateExpiration(timeToLive, null, out var ttlError))
      {
         return ttlError;
      }

      var slot = CacheSlotCalculator.ComputeSlot(key);
      var response = await ExecuteKeyedRequest(
         slot,
         CacheOpCode.AddNumber,
         decodeAsPrimitive: false,
         (Key: key, Delta: delta, Ttl: timeToLive),
         static (writer, corrId, state) =>
         {
            Span<byte> stackKey = stackalloc byte[KeyStackThreshold];
            using var rented = RentUtf8Key(state.Key, stackKey, out var byteLen);
            var keySpan = rented.Length > 0 ? rented.Span[..byteLen] : stackKey[..byteLen];
            CacheFrameCodec.WriteAddNumberRequest(writer, corrId, keySpan, state.Delta, state.Ttl);
         },
         ct).ConfigureAwait(false);

      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.Status != CacheResponseStatus.Ok)
      {
         return DecodeError(response);
      }

      if (!CacheFrameCodec.TryDecodeAddNumberResponse(response.BodySpan, out var result))
      {
         return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed AddNumber response.");
      }

      return result;
   }

   /// <inheritdoc />
   public async ValueTask<Result<int, CacheError>> DeleteManyAsync(
      IReadOnlyList<string> keys,
      CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(keys);

      if (keys.Count == 0)
      {
         return 0;
      }

      if (!CacheFrameCodec.TryMeasureKeyBatchBody(keys, _maxKeyLengthBytes, _maxFrameBodyBytes, out var bodyLength, out var batchError))
      {
         return batchError;
      }

      var response = await ExecuteControlSizedRequest(
         CacheOpCode.DeleteMany,
         bodyLength,
         (Keys: keys, MaxKeyLen: _maxKeyLengthBytes, MaxFrameLen: _maxFrameBodyBytes),
         static (writer, corrId, state) =>
         {
            CacheFrameCodec.TryWriteKeyBatchRequest(
               writer,
               CacheOpCode.DeleteMany,
               corrId,
               state.Keys,
               state.MaxKeyLen,
               out _,
               state.MaxFrameLen);
         },
         ct).ConfigureAwait(false);

      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.Status != CacheResponseStatus.Ok)
      {
         return DecodeError(response);
      }

      if (response.BodyLength != sizeof(int))
      {
         return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed DeleteMany response.");
      }

      var deletedCount = new ByteReader(response.BodySpan).ReadLittleEndian<int>();
      return deletedCount;
   }
}
