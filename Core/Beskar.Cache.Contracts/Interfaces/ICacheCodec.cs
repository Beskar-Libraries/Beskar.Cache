using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Contracts.Interfaces;

/// <summary>
/// Defines a NativeAOT-friendly binary serializer for converting strongly-typed values to and from cache byte payloads.
/// </summary>
/// <typeparam name="T">The cached value type.</typeparam>
public interface ICacheCodec<T>
{
   /// <summary>Gets the wire <see cref="CacheValueKind"/> tag stamped on entries written with this codec.</summary>
   public CacheValueKind ValueKind => CacheValueKind.RawBytes;

   /// <summary>Encodes <paramref name="value"/> into the destination buffer writer.</summary>
   public void Encode(in T value, IBufferWriter<byte> writer);

   /// <summary>Attempts to decode a value from the provided binary payload.</summary>
   public bool TryDecode(ReadOnlySpan<byte> payload, [MaybeNullWhen(false)] out T value);
}
