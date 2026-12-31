namespace Beskar.Cache.Generator.Models;

internal enum CodecWireKindSpec
{
   Bool = 0,
   Byte = 1,
   SByte = 2,
   Int16 = 3,
   UInt16 = 4,
   Int32 = 5,
   UInt32 = 6,
   Int64 = 7,
   UInt64 = 8,
   Int128 = 9,
   UInt128 = 10,
   Half = 11,
   Single = 12,
   Double = 13,
   Decimal = 14,
   Char = 15,
   DateTime = 16,
   DateTimeOffset = 17,
   DateOnly = 18,
   TimeOnly = 19,
   TimeSpan = 20,
   Guid = 21,
   String = 22,
   ByteArray = 23,
   NestedCodec = 24
}
