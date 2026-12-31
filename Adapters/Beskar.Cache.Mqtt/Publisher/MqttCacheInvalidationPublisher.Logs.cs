using Microsoft.Extensions.Logging;

namespace Beskar.Cache.Mqtt.Publisher;

public sealed partial class MqttCacheInvalidationPublisher
{
   [LoggerMessage(EventId = 3101, Level = LogLevel.Information, Message = "MQTT cache invalidation publisher connected to {Host}:{Port} on topic '{Topic}' (ServerInstanceId={ServerInstanceId})")]
   private static partial void LogConnected(ILogger logger, string host, int port, string topic, Guid serverInstanceId);

   [LoggerMessage(EventId = 3102, Level = LogLevel.Warning, Message = "MQTT cache invalidation publisher disconnected from {Host}:{Port}: {Reason}")]
   private static partial void LogDisconnected(ILogger logger, string host, int port, string reason);

   [LoggerMessage(EventId = 3103, Level = LogLevel.Warning, Message = "MQTT cache invalidation publisher connect attempt failed for {Host}:{Port}: {Reason}")]
   private static partial void LogConnectFailed(ILogger logger, string host, int port, string reason);

   [LoggerMessage(EventId = 3104, Level = LogLevel.Warning, Message = "MQTT cache invalidation publish failed on topic '{Topic}': {Reason}")]
   private static partial void LogPublishFailed(ILogger logger, string topic, string reason);

   [LoggerMessage(EventId = 3105, Level = LogLevel.Warning, Message = "MQTT cache invalidation queue overflowed; collapsing pending keys into a fail-safe Clear frame")]
   private static partial void LogQueueOverflow(ILogger logger);
}
