using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheKey(
   "gen:static:banner",
   typeof(string),
   TtlSeconds = 30)]
public readonly partial record struct TestStaticKey;
