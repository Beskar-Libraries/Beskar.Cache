using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheKey(
   "gen:raw:{Id}",
   typeof(ReadOnlyMemory<byte>))]
public readonly partial record struct TestRawBytesKey(Guid Id);
