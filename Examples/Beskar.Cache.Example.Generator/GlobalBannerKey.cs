using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Example.Generator;

[CacheKey(
   "citadel:global:banner",
   typeof(string),
   TtlSeconds = 60)]
public readonly partial record struct GlobalBannerKey;
