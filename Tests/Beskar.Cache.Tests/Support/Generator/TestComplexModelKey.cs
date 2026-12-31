using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheKey(
   "gen:tenant:{TenantId}:role:{Role}:model",
   typeof(TestComplexModel),
   HashTag = nameof(TenantId),
   TtlSeconds = 120)]
public readonly partial record struct TestComplexModelKey(long TenantId, TestFastRole Role);
