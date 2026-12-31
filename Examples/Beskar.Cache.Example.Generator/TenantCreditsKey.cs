using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Example.Generator;

[CacheKey(
   "citadel:tenant:{TenantId}:credits",
   typeof(decimal),
   HashTag = nameof(TenantId),
   TtlSeconds = 300)]
public readonly partial record struct TenantCreditsKey(long TenantId);
