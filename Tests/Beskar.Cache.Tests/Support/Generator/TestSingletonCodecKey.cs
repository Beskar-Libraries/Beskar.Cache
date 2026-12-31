using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheKey(
   "gen:custom:singleton:{Id}",
   typeof(TestPayload),
   Codec = typeof(TestCustomSingletonCodec))]
internal readonly partial record struct TestSingletonCodecKey(string Id);
