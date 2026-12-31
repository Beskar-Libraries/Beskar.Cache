using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheKey(
   "gen:tenant:{TenantId}:json",
   typeof(TestPayload),
   HashTag = nameof(TenantId),
   JsonContext = typeof(TestJsonContext))]
internal readonly partial record struct TestJsonKey(long TenantId);
