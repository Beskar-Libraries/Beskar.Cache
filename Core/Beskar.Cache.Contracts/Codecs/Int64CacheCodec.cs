using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;

namespace Beskar.Cache.Contracts.Codecs;

/// <summary>
/// Fixed 8-byte little-endian binary codec for <see cref="long"/> values, wire-compatible with atomic cache counters.
/// </summary>
public sealed class Int64CacheCodec : ICacheCodec<long>
{
   /// <summary>Gets the shared singleton instance of <see cref="Int64CacheCodec"/>.</summary>
   public static Int64CacheCodec Instance { get; } = new();

   private Int64CacheCodec()
   {
   }

   /// <inheritdoc />
   public CacheValueKind ValueKind => CacheValueKind.Int64;

   /// <inheritdoc />
   public void Encode(in long value, IBufferWriter<byte> writer)
   {
      ArgumentNullException.ThrowIfNull(writer);

      var span = writer.GetSpan(sizeof(long));
      BinaryPrimitives.WriteInt64LittleEndian(span, value);
      writer.Advance(sizeof(long));
   }

   /// <inheritdoc />
   public bool TryDecode(ReadOnlySpan<byte> payload, [MaybeNullWhen(false)] out long value)
   {
      if (payload.Length != sizeof(long))
      {
         value = 0;
         return false;
      }

      value = BinaryPrimitives.ReadInt64LittleEndian(payload);
      return true;
   }
}
