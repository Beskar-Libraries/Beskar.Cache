using System.Runtime.CompilerServices;

namespace Beskar.Cache.Client.Internal;

[InlineArray(Length)]
internal struct InlineResponseBytes
{
   public const int Length = 32;

   private byte _element0;
}
