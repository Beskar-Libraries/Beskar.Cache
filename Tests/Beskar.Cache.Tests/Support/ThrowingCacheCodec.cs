using System.Buffers;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;

namespace Beskar.Cache.Tests.Support;

internal sealed class ThrowingCacheCodec : ICacheCodec<string>
{
   private readonly bool _throwOnEncode;
   private readonly bool _failDecode;

   public ThrowingCacheCodec(bool throwOnEncode, bool failDecode, CacheValueKind valueKind = CacheValueKind.RawBytes)
   {
      _throwOnEncode = throwOnEncode;
      _failDecode = failDecode;
      ValueKind = valueKind;
   }

   public CacheValueKind ValueKind { get; }

   public void Encode(in string value, IBufferWriter<byte> writer)
   {
      if (_throwOnEncode)
      {
         throw new InvalidOperationException("Simulated codec encode failure.");
      }

      var span = writer.GetSpan(1);
      span[0] = 0x42;
      writer.Advance(1);
   }

   public bool TryDecode(ReadOnlySpan<byte> payload, out string value)
   {
      if (_failDecode)
      {
         value = string.Empty;
         return false;
      }

      value = "ok";
      return true;
   }
}
