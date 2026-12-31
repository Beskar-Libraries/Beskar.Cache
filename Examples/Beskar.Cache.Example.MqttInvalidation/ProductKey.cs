using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Example.MqttInvalidation;

[CacheKey("shop:product:{Id}", typeof(ProductRecord), HashTag = nameof(Id), TtlSeconds = 120)]
public readonly partial record struct ProductKey(int Id);
