using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheCodec]
public sealed partial class TestNestedClass
{
   public string Label { get; set; } = string.Empty;

   public int Code { get; init; }
}
