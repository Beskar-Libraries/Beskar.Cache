using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheKey(
   "gen:custom:new:{Id}",
   typeof(TestPayload),
   Codec = typeof(TestCustomNewCodec))]
internal readonly partial record struct TestNewCodecKey(string Id);
