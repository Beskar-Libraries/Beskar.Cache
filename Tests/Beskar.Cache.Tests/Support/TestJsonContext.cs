using System.Text.Json.Serialization;

namespace Beskar.Cache.Tests.Support;

[JsonSerializable(typeof(TestPayload))]
internal sealed partial class TestJsonContext : JsonSerializerContext;
