using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheCodec]
public sealed partial class TestAuditCodecModel
{
   public List<Guid> Ids { get; init; } = [];

   public TestEmptyStruct[] Markers { get; init; } = [];

   public string Name { get; init; } = string.Empty;
}
