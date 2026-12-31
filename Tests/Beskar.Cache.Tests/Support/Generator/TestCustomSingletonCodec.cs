using System.Buffers;
using System.Text.Json;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;

namespace Beskar.Cache.Tests.Support.Generator;

internal sealed class TestCustomSingletonCodec : ICacheCodec<TestPayload>
{
   public static TestCustomSingletonCodec Instance { get; } = new();

   public CacheValueKind ValueKind => CacheValueKind.JsonUtf8;

   public void Encode(in TestPayload value, IBufferWriter<byte> writer)
   {
      using var jsonWriter = new Utf8JsonWriter(writer);
      JsonSerializer.Serialize(jsonWriter, value, TestJsonContext.Default.TestPayload);
   }

   public bool TryDecode(ReadOnlySpan<byte> payload, out TestPayload value)
   {
      var decoded = JsonSerializer.Deserialize(payload, TestJsonContext.Default.TestPayload);
      if (decoded is null)
      {
         value = null!;
         return false;
      }

      value = decoded;
      return true;
   }
}
