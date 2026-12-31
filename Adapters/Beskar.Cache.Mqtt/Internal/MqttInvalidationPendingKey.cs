namespace Beskar.Cache.Mqtt.Internal;

internal readonly record struct MqttInvalidationPendingKey(Guid OriginNodeId, byte[] Key);
