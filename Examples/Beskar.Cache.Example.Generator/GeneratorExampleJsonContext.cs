using System.Text.Json.Serialization;

namespace Beskar.Cache.Example.Generator;

[JsonSerializable(typeof(TenantProfileDto))]
[JsonSerializable(typeof(UserSessionRecord))]
internal sealed partial class GeneratorExampleJsonContext : JsonSerializerContext;
