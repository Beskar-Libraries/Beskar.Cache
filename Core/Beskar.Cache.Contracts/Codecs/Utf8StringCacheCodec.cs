using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Unicode;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;

namespace Beskar.Cache.Contracts.Codecs;

/// <summary>
/// Zero-reflection UTF-8 binary codec for caching <see cref="string"/> values.
/// </summary>
public sealed class Utf8StringCacheCodec : ICacheCodec<string>
{
   /// <summary>Gets the shared singleton instance of <see cref="Utf8StringCacheCodec"/>.</summary>
   public static Utf8StringCacheCodec Instance { get; } = new();

   private Utf8StringCacheCodec()
   {
   }

   /// <inheritdoc />
   public CacheValueKind ValueKind => CacheValueKind.Utf8String;

   /// <inheritdoc />
   public void Encode(in string value, IBufferWriter<byte> writer)
   {
      ArgumentNullException.ThrowIfNull(value);
      ArgumentNullException.ThrowIfNull(writer);

      if (value.Length == 0)
      {
         return;
      }

      var byteCount = Encoding.UTF8.GetByteCount(value);
      var span = writer.GetSpan(byteCount);
      var written = Encoding.UTF8.GetBytes(value, span);

      writer.Advance(written);
   }

   /// <inheritdoc />
   public bool TryDecode(ReadOnlySpan<byte> payload, [MaybeNullWhen(false)] out string value)
   {
      if (payload.IsEmpty)
      {
         value = string.Empty;
         return true;
      }

      if (!Utf8.IsValid(payload))
      {
         value = null;
         return false;
      }

      value = Encoding.UTF8.GetString(payload);
      return true;
   }
}
