using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Tests.Support.Generator;

[CacheCodec(Version = 1)]
public sealed partial record TestCodecPrimitivesModel(
   bool Flag,
   decimal Amount,
   DateTime Stamp,
   DateTimeOffset OffsetStamp,
   DateOnly Day,
   TimeOnly Clock,
   string Name,
   int[] Numbers,
   TestNestedClass Nested);
