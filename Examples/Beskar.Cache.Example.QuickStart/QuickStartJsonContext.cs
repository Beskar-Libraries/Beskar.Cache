using System.Text.Json.Serialization;

namespace Beskar.Cache.Example.QuickStart;

[JsonSerializable(typeof(SessionProfile))]
internal sealed partial class QuickStartJsonContext : JsonSerializerContext;
