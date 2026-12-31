using System.Text.Json.Serialization;

namespace Beskar.Cache.ThroughputExperiment;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ThroughputPayloadModel))]
internal sealed partial class ThroughputJsonContext : JsonSerializerContext;
