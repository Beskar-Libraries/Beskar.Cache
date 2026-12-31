using System.Buffers;
using System.Text;
using Beskar.Memory.Owners;

namespace Beskar.Cache.Engine.Internal;

internal static class KeyEncodingHelper
{
   public const int StackAllocThreshold = 256;

   public static byte[] EncodeToByteArray(string key)
   {
      if (key.Length == 0)
      {
         return [];
      }

      return Encoding.UTF8.GetBytes(key);
   }

   public static SpanOwner<byte> RentUtf8Key(string key, Span<byte> stackBuffer, out int byteLength)
   {
      if (key.Length == 0)
      {
         byteLength = 0;
         return default;
      }

      var maxBytes = Encoding.UTF8.GetMaxByteCount(key.Length);
      if (maxBytes <= stackBuffer.Length)
      {
         byteLength = Encoding.UTF8.GetBytes(key, stackBuffer);
         return default;
      }

      var exactBytes = Encoding.UTF8.GetByteCount(key);
      if (exactBytes <= stackBuffer.Length)
      {
         byteLength = Encoding.UTF8.GetBytes(key, stackBuffer);
         return default;
      }

      var owner = new SpanOwner<byte>(exactBytes, clearArray: false);
      byteLength = Encoding.UTF8.GetBytes(key, owner.Span);
      return owner;
   }
}
