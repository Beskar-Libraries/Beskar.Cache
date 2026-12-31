using System.Text.Json.Serialization;

namespace Beskar.Cache.Benchmarks;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BenchmarkSessionDto))]
internal sealed partial class BenchmarkJsonContext : JsonSerializerContext;
