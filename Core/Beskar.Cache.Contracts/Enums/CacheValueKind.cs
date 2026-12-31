using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Cache.Contracts.Enums;

/// <summary>
/// Identifies the binary payload representation stored with a cache entry for zero-reflection .NET primitive and JSON interoperability.
/// </summary>
[FastEnum]
public enum CacheValueKind : byte
{
   /// <summary>Arbitrary untyped binary bytes.</summary>
   RawBytes = 0,

   /// <summary>UTF-8 encoded string.</summary>
   Utf8String = 1,

   /// <summary>1-byte boolean (0 or 1).</summary>
   Boolean = 2,

   /// <summary>2-byte little-endian UTF-16 character.</summary>
   Char = 3,

   /// <summary>1-byte unsigned integer.</summary>
   Byte = 4,

   /// <summary>1-byte signed integer.</summary>
   SByte = 5,

   /// <summary>2-byte little-endian signed integer.</summary>
   Int16 = 6,

   /// <summary>2-byte little-endian unsigned integer.</summary>
   UInt16 = 7,

   /// <summary>4-byte little-endian signed integer.</summary>
   Int32 = 8,

   /// <summary>4-byte little-endian unsigned integer.</summary>
   UInt32 = 9,

   /// <summary>8-byte little-endian signed integer.</summary>
   Int64 = 10,

   /// <summary>8-byte little-endian unsigned integer.</summary>
   UInt64 = 11,

   /// <summary>16-byte little-endian signed integer.</summary>
   Int128 = 12,

   /// <summary>16-byte little-endian unsigned integer.</summary>
   UInt128 = 13,

   /// <summary>2-byte little-endian IEEE 754 half-precision floating-point value.</summary>
   Half = 14,

   /// <summary>4-byte little-endian IEEE 754 single-precision floating-point value.</summary>
   Single = 15,

   /// <summary>8-byte little-endian IEEE 754 double-precision floating-point value.</summary>
   Double = 16,

   /// <summary>16-byte little-endian 128-bit .NET decimal value.</summary>
   Decimal = 17,

   /// <summary>16-byte binary GUID.</summary>
   Guid = 18,

   /// <summary>8-byte little-endian <see cref="DateTime.ToBinary"/> value preserving ticks and kind.</summary>
   DateTime = 19,

   /// <summary>10-byte little-endian <see cref="DateTimeOffset"/> (8-byte UTC ticks + 2-byte offset minutes).</summary>
   DateTimeOffset = 20,

   /// <summary>8-byte little-endian <see cref="TimeSpan.Ticks"/> value.</summary>
   TimeSpan = 21,

   /// <summary>4-byte little-endian <see cref="DateOnly.DayNumber"/> value.</summary>
   DateOnly = 22,

   /// <summary>8-byte little-endian <see cref="TimeOnly.Ticks"/> value.</summary>
   TimeOnly = 23,

   /// <summary>UTF-8 encoded NativeAOT JSON payload.</summary>
   JsonUtf8 = 24
}
