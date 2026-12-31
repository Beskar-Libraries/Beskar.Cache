using Microsoft.Extensions.Logging;

namespace Beskar.Cache.Mqtt.Subscriber;

public sealed partial class MqttCacheInvalidationSubscriber
{
   [LoggerMessage(EventId = 3201, Level = LogLevel.Information, Message = "MQTT cache invalidation subscriber connected to {Host}:{Port} and subscribed to '{Topic}'")]
   private static partial void LogConnected(ILogger logger, string host, int port, string topic);

   [LoggerMessage(EventId = 3202, Level = LogLevel.Warning, Message = "MQTT cache invalidation subscriber disconnected from {Host}:{Port}: {Reason}")]
   private static partial void LogDisconnected(ILogger logger, string host, int port, string reason);

   [LoggerMessage(EventId = 3203, Level = LogLevel.Warning, Message = "MQTT cache invalidation subscriber connect/subscribe failed for {Host}:{Port}: {Reason}")]
   private static partial void LogConnectFailed(ILogger logger, string host, int port, string reason);

   [LoggerMessage(EventId = 3204, Level = LogLevel.Warning, Message = "Ignored malformed or retained MQTT invalidation payload on topic '{Topic}'")]
   private static partial void LogIgnoredPayload(ILogger logger, string topic);

   [LoggerMessage(EventId = 3205, Level = LogLevel.Warning, Message = "Unhandled exception in invalidation handler: {Message}")]
   private static partial void LogHandlerError(ILogger logger, string message);
}
