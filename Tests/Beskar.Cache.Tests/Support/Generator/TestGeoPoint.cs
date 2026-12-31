using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheCodec]
public readonly partial record struct TestGeoPoint(
   double Latitude,
   double Longitude,
   string Zone);
