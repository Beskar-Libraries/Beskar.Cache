using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheKey(
   "gen:tenant:{TenantId}:bal",
   typeof(decimal),
   HashTag = nameof(TenantId),
   SlidingMilliseconds = 60_000)]
public readonly partial record struct TestSignedBalanceKey(long TenantId);
