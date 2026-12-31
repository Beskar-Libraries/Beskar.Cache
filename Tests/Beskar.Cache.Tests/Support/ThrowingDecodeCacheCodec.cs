using System.Buffers;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;

namespace Beskar.Cache.Tests.Support;

internal sealed class ThrowingDecodeCacheCodec : ICacheCodec<string>
{
   public CacheValueKind ValueKind => CacheValueKind.RawBytes;

   public void Encode(in string value, IBufferWriter<byte> writer)
   {
      var span = writer.GetSpan(1);
      span[0] = 0x55;
      writer.Advance(1);
   }

   public bool TryDecode(ReadOnlySpan<byte> payload, out string value)
   {
      throw new InvalidOperationException("Simulated decode exception.");
   }
}
