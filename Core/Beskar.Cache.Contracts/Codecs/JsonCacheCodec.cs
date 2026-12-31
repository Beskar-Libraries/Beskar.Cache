using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;

namespace Beskar.Cache.Contracts.Codecs;

/// <summary>
/// NativeAOT-compatible UTF-8 JSON codec backed by a source-generated <see cref="JsonTypeInfo{T}"/>.
/// </summary>
/// <typeparam name="T">The cached value type.</typeparam>
public sealed class JsonCacheCodec<T> : ICacheCodec<T>
{
   private readonly JsonTypeInfo<T> _typeInfo;

   /// <summary>Initializes a new <see cref="JsonCacheCodec{T}"/> using the provided source-generated JSON metadata.</summary>
   public JsonCacheCodec(JsonTypeInfo<T> typeInfo)
   {
      ArgumentNullException.ThrowIfNull(typeInfo);
      _typeInfo = typeInfo;
   }

   /// <inheritdoc />
   public CacheValueKind ValueKind => CacheValueKind.JsonUtf8;

   /// <inheritdoc />
   public void Encode(in T value, IBufferWriter<byte> writer)
   {
      ArgumentNullException.ThrowIfNull(writer);

      using var jsonWriter = new Utf8JsonWriter(writer);
      JsonSerializer.Serialize(jsonWriter, value, _typeInfo);
      jsonWriter.Flush();
   }

   /// <inheritdoc />
   public bool TryDecode(ReadOnlySpan<byte> payload, [MaybeNullWhen(false)] out T value)
   {
      if (payload.IsEmpty)
      {
         value = default;
         return false;
      }

      try
      {
         var decoded = JsonSerializer.Deserialize(payload, _typeInfo);
         if (decoded is null)
         {
            value = default;
            return false;
         }

         value = decoded;
         return true;
      }
      catch (JsonException)
      {
         value = default;
         return false;
      }
   }
}
