using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheCodec(Version = 2)]
public sealed partial record TestComplexModel(
   bool Flag,
   char Letter,
   byte ByteVal,
   sbyte SByteVal,
   short ShortVal,
   ushort UShortVal,
   int IntVal,
   uint UIntVal,
   long LongVal,
   ulong ULongVal,
   Int128 Int128Val,
   UInt128 UInt128Val,
   Half HalfVal,
   float FloatVal,
   double DoubleVal,
   decimal DecimalVal,
   Guid GuidVal,
   DateTime DateTimeVal,
   DateTimeOffset DateTimeOffsetVal,
   DateOnly DateOnlyVal,
   TimeOnly TimeOnlyVal,
   TimeSpan TimeSpanVal,
   string TextVal,
   string? NullableTextVal,
   byte[] BytesVal,
   byte[]? NullableBytesVal,
   TestFastRole RoleVal,
   TestFastRole? NullableRoleVal,
   int? NullableIntVal,
   TestGeoPoint PointVal,
   TestGeoPoint? NullablePointVal,
   TestNestedClass? NestedClassVal,
   int[] IntArrayVal,
   List<string> StringListVal,
   IReadOnlyList<TestGeoPoint> PointListVal)
{
   [CacheIgnore]
   public bool IsAdmin => RoleVal == TestFastRole.Admin;
}
