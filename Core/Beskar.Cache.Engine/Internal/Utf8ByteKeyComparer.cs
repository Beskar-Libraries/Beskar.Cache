using System.Runtime.CompilerServices;

namespace Beskar.Cache.Engine.Internal;

internal sealed class Utf8ByteKeyComparer : IEqualityComparer<byte[]>, IAlternateEqualityComparer<ReadOnlySpan<byte>, byte[]>
{
   public static Utf8ByteKeyComparer Instance { get; } = new();

   private Utf8ByteKeyComparer()
   {
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static int ComputeHash(ReadOnlySpan<byte> key)
   {
      var hash = new HashCode();
      hash.AddBytes(key);
      return hash.ToHashCode();
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public bool Equals(byte[]? x, byte[]? y)
   {
      if (ReferenceEquals(x, y))
      {
         return true;
      }

      if (x is null || y is null)
      {
         return false;
      }

      return x.AsSpan().SequenceEqual(y);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public int GetHashCode(byte[] obj)
   {
      return ComputeHash(obj);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public bool Equals(ReadOnlySpan<byte> alternate, byte[] other)
   {
      return alternate.SequenceEqual(other);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public int GetHashCode(ReadOnlySpan<byte> alternate)
   {
      return ComputeHash(alternate);
   }

   public byte[] Create(ReadOnlySpan<byte> alternate)
   {
      return alternate.ToArray();
   }
}
