using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Stack-allocated, fixed-size binary container holding up to 16 bytes of any .NET primitive value with its <see cref="CacheValueKind"/> tag.
/// Enables zero-allocation primitive reads, writes, and atomic server-side arithmetic.
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct CachePrimitiveValue
{
   /// <summary>Maximum byte width supported inline (16 bytes covers Int128, UInt128, Decimal, Guid, and DateTimeOffset).</summary>
   public const int MaxInlineBytes = 16;

   /// <summary>Gets the semantic primitive kind tag.</summary>
   public CacheValueKind Kind { get; }

   /// <summary>Gets the lower 8 bytes of little-endian binary payload.</summary>
   public ulong Lo { get; }

   /// <summary>Gets the upper 8 bytes of little-endian binary payload.</summary>
   public ulong Hi { get; }

   /// <summary>Gets the active payload byte length (0..16).</summary>
   public byte ByteLength { get; }

   /// <summary>Initializes a new <see cref="CachePrimitiveValue"/> from raw 128-bit inline storage.</summary>
   public CachePrimitiveValue(CacheValueKind kind, ulong lo, ulong hi, byte byteLength)
   {
      ArgumentOutOfRangeException.ThrowIfGreaterThan(byteLength, (byte)MaxInlineBytes);

      Kind = kind;
      Lo = lo;
      Hi = hi;
      ByteLength = byteLength;
   }

   /// <summary>Creates a <see cref="CachePrimitiveValue"/> from a tagged binary span of length 0..16.</summary>
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static CachePrimitiveValue FromSpan(CacheValueKind kind, ReadOnlySpan<byte> bytes)
   {
      var length = bytes.Length;
      if (length > MaxInlineBytes)
      {
         throw new ArgumentOutOfRangeException(nameof(bytes), "Primitive payload cannot exceed 16 bytes.");
      }

      if (length == 8)
      {
         return new CachePrimitiveValue(kind, BinaryPrimitives.ReadUInt64LittleEndian(bytes), 0UL, 8);
      }

      if (length == 16)
      {
         return new CachePrimitiveValue(
            kind,
            BinaryPrimitives.ReadUInt64LittleEndian(bytes),
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]),
            16);
      }

      if (length == 4)
      {
         return new CachePrimitiveValue(kind, BinaryPrimitives.ReadUInt32LittleEndian(bytes), 0UL, 4);
      }

      if (length == 0)
      {
         return new CachePrimitiveValue(kind, 0UL, 0UL, 0);
      }

      Span<byte> padded = stackalloc byte[MaxInlineBytes];
      padded.Clear();
      bytes.CopyTo(padded);

      var lo = BinaryPrimitives.ReadUInt64LittleEndian(padded);
      var hi = BinaryPrimitives.ReadUInt64LittleEndian(padded[8..]);

      return new CachePrimitiveValue(kind, lo, hi, (byte)length);
   }

   /// <summary>Writes the active binary bytes of this primitive value into <paramref name="destination"/>.</summary>
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public int WriteBytes(Span<byte> destination)
   {
      var length = ByteLength;
      if (length == 0)
      {
         return 0;
      }

      if (destination.Length < length)
      {
         throw new ArgumentException("Destination span is too small.", nameof(destination));
      }

      if (length == 8)
      {
         BinaryPrimitives.WriteUInt64LittleEndian(destination, Lo);
         return 8;
      }

      if (length == 16)
      {
         BinaryPrimitives.WriteUInt64LittleEndian(destination, Lo);
         BinaryPrimitives.WriteUInt64LittleEndian(destination[8..], Hi);
         return 16;
      }

      if (length == 4)
      {
         BinaryPrimitives.WriteUInt32LittleEndian(destination, (uint)Lo);
         return 4;
      }

      Span<byte> buffer = stackalloc byte[MaxInlineBytes];
      BinaryPrimitives.WriteUInt64LittleEndian(buffer, Lo);
      BinaryPrimitives.WriteUInt64LittleEndian(buffer[8..], Hi);

      buffer[..length].CopyTo(destination);
      return length;
   }

   /// <summary>Copies the active binary bytes into a newly allocated array.</summary>
   public byte[] ToByteArray()
   {
      if (ByteLength == 0)
      {
         return [];
      }

      var result = new byte[ByteLength];
      WriteBytes(result);
      return result;
   }
}
