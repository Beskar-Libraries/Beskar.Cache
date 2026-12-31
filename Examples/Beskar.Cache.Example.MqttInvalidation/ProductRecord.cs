using Beskar.Cache.Contracts.Attributes;

namespace Beskar.Cache.Example.MqttInvalidation;

[CacheCodec]
public sealed partial record ProductRecord(int Id, string Name, decimal Price);
