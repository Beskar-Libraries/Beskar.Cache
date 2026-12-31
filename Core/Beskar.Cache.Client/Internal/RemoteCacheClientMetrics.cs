using System.Diagnostics.Metrics;

namespace Beskar.Cache.Client.Internal;

internal static class RemoteCacheClientMetrics
{
   public static readonly Meter Meter = new("Beskar.Cache.Client", "1.0.0");

   private static readonly Counter<long> RequestsSentCounter = Meter.CreateCounter<long>(
      "beskar.cache.client.requests",
      unit: "{request}",
      description: "Total binary cache requests sent by the client.");

   private static readonly Counter<long> ReconnectsCounter = Meter.CreateCounter<long>(
      "beskar.cache.client.reconnects",
      unit: "{reconnect}",
      description: "Total transport connections established by the client.");

   private static readonly Counter<long> TimeoutsCounter = Meter.CreateCounter<long>(
      "beskar.cache.client.timeouts",
      unit: "{timeout}",
      description: "Total client operations that timed out.");

   public static void RecordRequestSent() => RequestsSentCounter.Add(1);

   public static void RecordConnected() => ReconnectsCounter.Add(1);

   public static void RecordTimeout() => TimeoutsCounter.Add(1);
}
