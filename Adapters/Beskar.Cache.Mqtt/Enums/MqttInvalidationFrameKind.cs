namespace Beskar.Cache.Mqtt.Enums;

internal enum MqttInvalidationFrameKind : byte
{
   SingleKey = 1,
   KeyBatch = 2,
   Clear = 3
}
