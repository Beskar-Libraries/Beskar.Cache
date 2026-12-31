using System.Runtime.InteropServices;

namespace Beskar.Cache.Engine.Internal;

[StructLayout(LayoutKind.Explicit, Size = 64)]
internal struct PaddedCounter
{
   [FieldOffset(0)]
   public long Hits;

   [FieldOffset(8)]
   public long Misses;
}
