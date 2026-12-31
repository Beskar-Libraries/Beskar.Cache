using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Internal;
using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Contracts.Extensions;

/// <summary>
/// Provides strongly-typed, zero-reflection, NativeAOT-compatible extensions on <see cref="ICacheClient"/>
/// for all .NET primitives, generic numbers (<see cref="INumber{TSelf}"/>), date/time values, strings, and source-generated JSON.
/// </summary>
public static class CacheClientExtensions
{
   extension(ICacheClient client)
   {
      /// <summary>Reads and decodes a typed value using the supplied <see cref="ICacheCodec{T}"/>.</summary>
      public async ValueTask<Result<CacheTypedGetResult<T>, CacheError>> GetAsync<T>(
         string key,
         ICacheCodec<T> codec,
         CancellationToken ct = default)
      {
         ArgumentNullException.ThrowIfNull(client);
         ArgumentNullException.ThrowIfNull(codec);

         var result = await client.GetAsync(key, ct).ConfigureAwait(false);
         if (result.Failed)
         {
            return result.Error;
         }

         if (!result.Success.Found)
         {
            return CacheTypedGetResult<T>.Miss;
         }

         if (codec.ValueKind != CacheValueKind.RawBytes
            && result.Success.ValueKind != CacheValueKind.RawBytes
            && result.Success.ValueKind != codec.ValueKind)
         {
            return CacheError.Create(
               CacheErrorCode.TypeMismatch,
               string.Create(CultureInfo.InvariantCulture, $"Entry '{key}' has kind '{result.Success.ValueKind}', expected '{codec.ValueKind}'."));
         }

         bool decodedOk;
         T? decoded;
         try
         {
            decodedOk = codec.TryDecode(result.Success.Value.Span, out decoded);
         }
         catch (Exception ex)
         {
            return CacheError.Create(CacheErrorCode.SerializationFailed, ex.Message);
         }

         if (!decodedOk)
         {
            return CacheError.Create(CacheErrorCode.SerializationFailed, $"Failed to decode cached value for key '{key}'.");
         }

         return new CacheTypedGetResult<T>(
            true,
            decoded,
            result.Success.Version,
            result.Success.ExpiresAtUtcTicks);
      }

      /// <summary>Encodes and stores a typed value using the supplied <see cref="ICacheCodec{T}"/>.</summary>
      public async ValueTask<Result<CacheSetResult, CacheError>> SetAsync<T>(
         string key,
         T value,
         ICacheCodec<T> codec,
         CacheEntryOptions options = default,
         CancellationToken ct = default)
      {
         ArgumentNullException.ThrowIfNull(client);
         ArgumentNullException.ThrowIfNull(codec);

         using var buffer = new PooledByteBufferWriter();
         try
         {
            codec.Encode(in value, buffer);
         }
         catch (Exception ex)
         {
            return CacheError.Create(CacheErrorCode.SerializationFailed, ex.Message);
         }

         var stampedOptions = options.ValueKind == CacheValueKind.RawBytes && codec.ValueKind != CacheValueKind.RawBytes
            ? options with { ValueKind = codec.ValueKind }
            : options;

         return await client.SetAsync(key, buffer.WrittenMemory, stampedOptions, ct).ConfigureAwait(false);
      }

      /// <summary>Reads a built-in .NET primitive (bool, char, byte..UInt128, Half/float/double/decimal, Guid, DateTime, DateTimeOffset, TimeSpan, DateOnly, TimeOnly).</summary>
      public async ValueTask<Result<CacheTypedGetResult<T>, CacheError>> GetValueAsync<T>(
         string key,
         CancellationToken ct = default)
         where T : struct
      {
         ArgumentNullException.ThrowIfNull(client);

         if (!CachePrimitiveCodec.IsSupportedPrimitive<T>())
         {
            return CacheError.Create(
               CacheErrorCode.SerializationFailed,
               $"Type '{typeof(T).Name}' is not a built-in primitive. Pass an ICacheCodec<T> or JsonTypeInfo<T>.");
         }

         var expectedKind = CachePrimitiveCodec.GetValueKind<T>();

         if (client is IInlinePrimitiveCacheClient inlineClient)
         {
            var inlineResult = await inlineClient.GetPrimitiveAsync(key, ct).ConfigureAwait(false);
            if (inlineResult.Failed)
            {
               return inlineResult.Error;
            }

            if (!inlineResult.Success.Found)
            {
               return CacheTypedGetResult<T>.Miss;
            }

            if (inlineResult.Success.ValueKind != CacheValueKind.RawBytes
               && inlineResult.Success.ValueKind != expectedKind)
            {
               return CacheError.Create(
                  CacheErrorCode.TypeMismatch,
                  string.Create(CultureInfo.InvariantCulture, $"Entry '{key}' has kind '{inlineResult.Success.ValueKind}', expected '{expectedKind}'."));
            }

            if (!CachePrimitiveCodec.TryDecode<T>(inlineResult.Success.Value, out var inlineDecoded))
            {
               return CacheError.Create(CacheErrorCode.SerializationFailed, $"Failed to decode '{typeof(T).Name}' for key '{key}'.");
            }

            return new CacheTypedGetResult<T>(
               true,
               inlineDecoded,
               inlineResult.Success.Version,
               inlineResult.Success.ExpiresAtUtcTicks);
         }

         var result = await client.GetAsync(key, ct).ConfigureAwait(false);
         if (result.Failed)
         {
            return result.Error;
         }

         if (!result.Success.Found)
         {
            return CacheTypedGetResult<T>.Miss;
         }

         if (result.Success.ValueKind != CacheValueKind.RawBytes && result.Success.ValueKind != expectedKind)
         {
            return CacheError.Create(
               CacheErrorCode.TypeMismatch,
               string.Create(CultureInfo.InvariantCulture, $"Entry '{key}' has kind '{result.Success.ValueKind}', expected '{expectedKind}'."));
         }

         if (!CachePrimitiveCodec.TryDecode<T>(result.Success.Value.Span, result.Success.ValueKind, out var decoded))
         {
            return CacheError.Create(CacheErrorCode.SerializationFailed, $"Failed to decode '{typeof(T).Name}' for key '{key}'.");
         }

         return new CacheTypedGetResult<T>(
            true,
            decoded,
            result.Success.Version,
            result.Success.ExpiresAtUtcTicks);
      }

      /// <summary>Stores a built-in .NET primitive (bool, char, byte..UInt128, Half/float/double/decimal, Guid, DateTime, DateTimeOffset, TimeSpan, DateOnly, TimeOnly) in compact binary form.</summary>
      public ValueTask<Result<CacheSetResult, CacheError>> SetValueAsync<T>(
         string key,
         T value,
         CacheEntryOptions options = default,
         CancellationToken ct = default)
         where T : struct
      {
         ArgumentNullException.ThrowIfNull(client);

         if (!CachePrimitiveCodec.TryEncode(in value, out var encoded))
         {
            return ValueTask.FromResult<Result<CacheSetResult, CacheError>>(CacheError.Create(
               CacheErrorCode.SerializationFailed,
               $"Type '{typeof(T).Name}' is not a built-in primitive. Pass an ICacheCodec<T> or JsonTypeInfo<T>."));
         }

         var stampedOptions = options with { ValueKind = encoded.Kind };

         if (client is IInlinePrimitiveCacheClient inlineClient)
         {
            return inlineClient.SetPrimitiveAsync(key, encoded, stampedOptions, ct);
         }

         return SetPrimitiveBufferedAsync(client, key, encoded, stampedOptions, ct);
      }

      /// <summary>Reads a generic .NET number (<see cref="INumber{TSelf}"/>) from the cache.</summary>
      public ValueTask<Result<CacheTypedGetResult<T>, CacheError>> GetNumberAsync<T>(
         string key,
         CancellationToken ct = default)
         where T : struct, INumber<T>
      {
         return client.GetValueAsync<T>(key, ct);
      }

      /// <summary>Stores a generic .NET number (<see cref="INumber{TSelf}"/>) in exact compact binary form.</summary>
      public ValueTask<Result<CacheSetResult, CacheError>> SetNumberAsync<T>(
         string key,
         T value,
         CacheEntryOptions options = default,
         CancellationToken ct = default)
         where T : struct, INumber<T>
      {
         return client.SetValueAsync(key, value, options, ct);
      }

      /// <summary>Atomically adds <paramref name="delta"/> to a numeric entry of type <typeparamref name="T"/> on the engine or remote host.</summary>
      public async ValueTask<Result<CacheTypedNumberResult<T>, CacheError>> AddNumberAsync<T>(
         string key,
         T delta,
         TimeSpan? timeToLive = null,
         CancellationToken ct = default)
         where T : struct, INumber<T>
      {
         ArgumentNullException.ThrowIfNull(client);

         if (!CachePrimitiveCodec.TryEncode(in delta, out var encodedDelta)
            || !CachePrimitiveCodec.IsNumericKind(encodedDelta.Kind))
         {
            return CacheError.Create(
               CacheErrorCode.InvalidOperation,
               $"Numeric type '{typeof(T).Name}' is not supported for server-side atomic arithmetic.");
         }

         var raw = await client.AddNumberAsync(key, encodedDelta, timeToLive, ct).ConfigureAwait(false);
         if (raw.Failed)
         {
            return raw.Error;
         }

         if (!CachePrimitiveCodec.TryDecode<T>(raw.Success.Value, out var decoded))
         {
            return CacheError.Create(
               CacheErrorCode.TypeMismatch,
               string.Create(CultureInfo.InvariantCulture, $"Server returned '{raw.Success.Kind}', expected '{typeof(T).Name}'."));
         }

         return new CacheTypedNumberResult<T>(decoded, raw.Success.Version);
      }

      /// <summary>Atomically subtracts <paramref name="delta"/> from a signed numeric entry of type <typeparamref name="T"/>.</summary>
      public ValueTask<Result<CacheTypedNumberResult<T>, CacheError>> SubtractNumberAsync<T>(
         string key,
         T delta,
         TimeSpan? timeToLive = null,
         CancellationToken ct = default)
         where T : struct, INumber<T>, ISignedNumber<T>
      {
         ArgumentNullException.ThrowIfNull(client);

         T negated;
         try
         {
            negated = checked(-delta);
         }
         catch (OverflowException)
         {
            return ValueTask.FromResult<Result<CacheTypedNumberResult<T>, CacheError>>(
               CacheError.Create(CacheErrorCode.InvalidOperation, $"Arithmetic overflow negating '{typeof(T).Name}' delta."));
         }

         return client.AddNumberAsync(key, negated, timeToLive, ct);
      }

      /// <summary>Reads a typed value or invokes <paramref name="factory"/> on a miss and stores the produced value.</summary>
      public async ValueTask<Result<T, CacheError>> GetOrCreateAsync<T>(
         string key,
         ICacheCodec<T> codec,
         Func<CancellationToken, ValueTask<T>> factory,
         CacheEntryOptions options = default,
         CancellationToken ct = default)
      {
         ArgumentNullException.ThrowIfNull(client);
         ArgumentNullException.ThrowIfNull(codec);
         ArgumentNullException.ThrowIfNull(factory);

         var existing = await client.GetAsync(key, codec, ct).ConfigureAwait(false);
         if (existing.Failed)
         {
            return existing.Error;
         }

         if (existing.Success.Found)
         {
            return existing.Success.Value;
         }

         var produced = await factory(ct).ConfigureAwait(false);

         var setResult = await client.SetAsync(key, produced, codec, options, ct).ConfigureAwait(false);
         if (setResult.Failed)
         {
            return setResult.Error;
         }

         return produced;
      }

      /// <summary>Reads a UTF-8 string value from the cache.</summary>
      public ValueTask<Result<CacheTypedGetResult<string>, CacheError>> GetStringAsync(
         string key,
         CancellationToken ct = default)
      {
         return client.GetAsync(key, Utf8StringCacheCodec.Instance, ct);
      }

      /// <summary>Stores a UTF-8 string value in the cache.</summary>
      public ValueTask<Result<CacheSetResult, CacheError>> SetStringAsync(
         string key,
         string value,
         CacheEntryOptions options = default,
         CancellationToken ct = default)
      {
         return client.SetAsync(key, value, Utf8StringCacheCodec.Instance, options, ct);
      }

      /// <summary>Reads a NativeAOT JSON value using a source-generated <see cref="JsonTypeInfo{T}"/> without allocating a codec wrapper.</summary>
      public async ValueTask<Result<CacheTypedGetResult<T>, CacheError>> GetJsonAsync<T>(
         string key,
         JsonTypeInfo<T> typeInfo,
         CancellationToken ct = default)
      {
         ArgumentNullException.ThrowIfNull(client);
         ArgumentNullException.ThrowIfNull(typeInfo);

         var result = await client.GetAsync(key, ct).ConfigureAwait(false);
         if (result.Failed)
         {
            return result.Error;
         }

         if (!result.Success.Found)
         {
            return CacheTypedGetResult<T>.Miss;
         }

         if (result.Success.ValueKind != CacheValueKind.RawBytes
            && result.Success.ValueKind != CacheValueKind.JsonUtf8)
         {
            return CacheError.Create(
               CacheErrorCode.TypeMismatch,
               string.Create(CultureInfo.InvariantCulture, $"Entry '{key}' has kind '{result.Success.ValueKind}', expected '{CacheValueKind.JsonUtf8}'."));
         }

         var payload = result.Success.Value.Span;
         if (payload.IsEmpty)
         {
            return CacheError.Create(CacheErrorCode.SerializationFailed, $"Failed to decode JSON value for key '{key}'.");
         }

         try
         {
            var decoded = JsonSerializer.Deserialize(payload, typeInfo);
            if (decoded is null)
            {
               return CacheError.Create(CacheErrorCode.SerializationFailed, $"Failed to decode JSON value for key '{key}'.");
            }

            return new CacheTypedGetResult<T>(
               true,
               decoded,
               result.Success.Version,
               result.Success.ExpiresAtUtcTicks);
         }
         catch (JsonException ex)
         {
            return CacheError.Create(CacheErrorCode.SerializationFailed, ex.Message);
         }
      }

      /// <summary>Stores a NativeAOT JSON value using a source-generated <see cref="JsonTypeInfo{T}"/> without allocating a codec wrapper.</summary>
      public async ValueTask<Result<CacheSetResult, CacheError>> SetJsonAsync<T>(
         string key,
         T value,
         JsonTypeInfo<T> typeInfo,
         CacheEntryOptions options = default,
         CancellationToken ct = default)
      {
         ArgumentNullException.ThrowIfNull(client);
         ArgumentNullException.ThrowIfNull(typeInfo);

         using var buffer = new PooledByteBufferWriter();
         try
         {
            using var jsonWriter = new Utf8JsonWriter(buffer);
            JsonSerializer.Serialize(jsonWriter, value, typeInfo);
            jsonWriter.Flush();
         }
         catch (Exception ex)
         {
            return CacheError.Create(CacheErrorCode.SerializationFailed, ex.Message);
         }

         var stampedOptions = options.ValueKind == CacheValueKind.RawBytes
            ? options with { ValueKind = CacheValueKind.JsonUtf8 }
            : options;

         return await client.SetAsync(key, buffer.WrittenMemory, stampedOptions, ct).ConfigureAwait(false);
      }

      /// <summary>Reads a NativeAOT JSON value or computes and caches it on a miss.</summary>
      public async ValueTask<Result<T, CacheError>> GetOrCreateJsonAsync<T>(
         string key,
         JsonTypeInfo<T> typeInfo,
         Func<CancellationToken, ValueTask<T>> factory,
         CacheEntryOptions options = default,
         CancellationToken ct = default)
      {
         ArgumentNullException.ThrowIfNull(client);
         ArgumentNullException.ThrowIfNull(typeInfo);
         ArgumentNullException.ThrowIfNull(factory);

         var existing = await client.GetJsonAsync(key, typeInfo, ct).ConfigureAwait(false);
         if (existing.Failed)
         {
            return existing.Error;
         }

         if (existing.Success.Found)
         {
            return existing.Success.Value;
         }

         var produced = await factory(ct).ConfigureAwait(false);

         var setResult = await client.SetJsonAsync(key, produced, typeInfo, options, ct).ConfigureAwait(false);
         if (setResult.Failed)
         {
            return setResult.Error;
         }

         return produced;
      }

      /// <summary>Atomically decrements a 64-bit integer counter by <paramref name="delta"/>.</summary>
      public ValueTask<Result<CacheIncrementResult, CacheError>> DecrementAsync(
         string key,
         long delta = 1,
         TimeSpan? timeToLive = null,
         CancellationToken ct = default)
      {
         ArgumentNullException.ThrowIfNull(client);

         long negated;
         try
         {
            negated = checked(-delta);
         }
         catch (OverflowException)
         {
            return ValueTask.FromResult<Result<CacheIncrementResult, CacheError>>(
               CacheError.Create(CacheErrorCode.InvalidOperation, "Arithmetic overflow negating Int64 delta."));
         }

         return client.IncrementAsync(key, negated, timeToLive, ct);
      }
   }

   private static async ValueTask<Result<CacheSetResult, CacheError>> SetPrimitiveBufferedAsync(
      ICacheClient client,
      string key,
      CachePrimitiveValue encoded,
      CacheEntryOptions stampedOptions,
      CancellationToken ct)
   {
      using var buffer = new PooledByteBufferWriter(CachePrimitiveValue.MaxInlineBytes);
      var span = buffer.GetSpan(encoded.ByteLength);
      var written = encoded.WriteBytes(span);
      buffer.Advance(written);

      return await client.SetAsync(key, buffer.WrittenMemory, stampedOptions, ct).ConfigureAwait(false);
   }
}
