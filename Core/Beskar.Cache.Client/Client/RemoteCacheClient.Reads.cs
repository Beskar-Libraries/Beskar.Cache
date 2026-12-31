using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Contracts.Routing;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Enums;
using Beskar.Memory.Results;

namespace Beskar.Cache.Client.Client;

public sealed partial class RemoteCacheClient
{
   /// <inheritdoc />
   public async ValueTask<Result<CacheGetResult, CacheError>> GetAsync(string key, CancellationToken ct = default)
   {
      if (!TryValidateStringKey(key, out var keyError))
      {
         return keyError;
      }

      var response = await ExecuteStringKeyRequest(CacheOpCode.Get, key, decodeAsPrimitive: false, ct).ConfigureAwait(false);
      return DecodeGetResponse(response);
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheGetResult, CacheError>> GetAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
   {
      if (!TryValidateByteKey(key.Span, out var keyError))
      {
         return keyError;
      }

      var slot = CacheSlotCalculator.ComputeSlot(key.Span);
      var response = await ExecuteKeyedRequest(
         slot,
         CacheOpCode.Get,
         decodeAsPrimitive: false,
         key,
         static (writer, corrId, state) => CacheFrameCodec.WriteKeyRequest(writer, CacheOpCode.Get, corrId, state.Span),
         ct).ConfigureAwait(false);

      return DecodeGetResponse(response);
   }

   /// <inheritdoc />
   public async ValueTask<Result<CachePrimitiveGetResult, CacheError>> GetPrimitiveAsync(string key, CancellationToken ct = default)
   {
      if (!TryValidateStringKey(key, out var keyError))
      {
         return keyError;
      }

      var response = await ExecuteStringKeyRequest(CacheOpCode.Get, key, decodeAsPrimitive: true, ct).ConfigureAwait(false);
      return DecodePrimitiveGetResponse(response);
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(string key, CancellationToken ct = default)
   {
      if (!TryValidateStringKey(key, out var keyError))
      {
         return keyError;
      }

      var response = await ExecuteStringKeyRequest(CacheOpCode.Exists, key, decodeAsPrimitive: false, ct).ConfigureAwait(false);
      return DecodeExistsResponse(response);
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
   {
      if (!TryValidateByteKey(key.Span, out var keyError))
      {
         return keyError;
      }

      var slot = CacheSlotCalculator.ComputeSlot(key.Span);
      var response = await ExecuteKeyedRequest(
         slot,
         CacheOpCode.Exists,
         decodeAsPrimitive: false,
         key,
         static (writer, corrId, state) => CacheFrameCodec.WriteKeyRequest(writer, CacheOpCode.Exists, corrId, state.Span),
         ct).ConfigureAwait(false);

      return DecodeExistsResponse(response);
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheGetManyResult, CacheError>> GetManyAsync(
      IReadOnlyList<string> keys,
      CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(keys);

      if (keys.Count == 0)
      {
         return CacheGetManyResult.Empty;
      }

      if (!CacheFrameCodec.TryMeasureKeyBatchBody(keys, _maxKeyLengthBytes, _maxFrameBodyBytes, out var bodyLength, out var batchError))
      {
         return batchError;
      }

      var response = await ExecuteControlSizedRequest(
         CacheOpCode.GetMany,
         bodyLength,
         (Keys: keys, MaxKeyLen: _maxKeyLengthBytes, MaxFrameLen: _maxFrameBodyBytes),
         static (writer, corrId, state) =>
         {
            CacheFrameCodec.TryWriteKeyBatchRequest(
               writer,
               CacheOpCode.GetMany,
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

      if (!CacheFrameCodec.TryDecodeGetManyResponse(response.BodySpan, out var result))
      {
         return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed GetMany response.");
      }

      return result;
   }
}
