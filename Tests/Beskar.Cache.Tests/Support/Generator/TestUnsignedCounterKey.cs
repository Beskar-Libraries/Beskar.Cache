using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheKey(
   "gen:tenant:{TenantId}:ucnt",
   typeof(ulong),
   HashTag = nameof(TenantId),
   TtlMilliseconds = 45_000)]
public readonly partial record struct TestUnsignedCounterKey(long TenantId);
