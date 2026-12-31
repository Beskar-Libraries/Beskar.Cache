using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Example.Generator;

[CacheKey(
   "citadel:tenant:{TenantId}:profile",
   typeof(TenantProfileDto),
   HashTag = nameof(TenantId),
   TtlSeconds = 300,
   JsonContext = typeof(GeneratorExampleJsonContext))]
public readonly partial record struct TenantProfileKey(long TenantId);
