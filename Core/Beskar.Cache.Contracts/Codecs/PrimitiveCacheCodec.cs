using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;

namespace Beskar.Cache.Contracts.Codecs;

/// <summary>
/// Generic, zero-reflection <see cref="ICacheCodec{T}"/> supporting all built-in .NET primitives, numeric types, and date/time structs.
/// </summary>
/// <typeparam name="T">A supported .NET primitive value type.</typeparam>
public sealed class PrimitiveCacheCodec<T> : ICacheCodec<T>
   where T : struct
{
   /// <summary>Gets the shared singleton codec instance for <typeparamref name="T"/>.</summary>
   public static PrimitiveCacheCodec<T> Instance { get; } = new();

   private PrimitiveCacheCodec()
   {
      if (!CachePrimitiveCodec.IsSupportedPrimitive<T>())
      {
         throw new NotSupportedException($"Type '{typeof(T).Name}' is not a supported Beskar.Cache built-in binary primitive.");
      }
   }

   /// <inheritdoc />
   public CacheValueKind ValueKind => CachePrimitiveCodec.GetValueKind<T>();

   /// <inheritdoc />
   public void Encode(in T value, IBufferWriter<byte> writer)
   {
      ArgumentNullException.ThrowIfNull(writer);

      if (!CachePrimitiveCodec.TryEncode(in value, out var primitive))
      {
         throw new NotSupportedException($"Type '{typeof(T).Name}' cannot be encoded as a primitive.");
      }

      var span = writer.GetSpan(primitive.ByteLength);
      var written = primitive.WriteBytes(span);
      writer.Advance(written);
   }

   /// <inheritdoc />
   public bool TryDecode(ReadOnlySpan<byte> payload, [MaybeNullWhen(false)] out T value)
   {
      return CachePrimitiveCodec.TryDecode(payload, ValueKind, out value);
   }
}
