using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Example.Generator;

[CacheCodec]
public readonly partial record struct GeoLocation(
   double Latitude,
   double Longitude,
   string Region);
