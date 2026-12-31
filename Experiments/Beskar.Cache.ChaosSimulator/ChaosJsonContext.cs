using System.Text.Json.Serialization;

namespace Beskar.Cache.ChaosSimulator;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ChaosPayloadModel))]
internal sealed partial class ChaosJsonContext : JsonSerializerContext;
