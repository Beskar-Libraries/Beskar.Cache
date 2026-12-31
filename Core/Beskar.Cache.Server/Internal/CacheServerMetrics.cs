using System.Diagnostics.Metrics;

namespace Beskar.Cache.Server.Internal;

internal static class CacheServerMetrics
{
   public static readonly Meter Meter = new("Beskar.Cache.Server", "1.0.0");

   private static readonly UpDownCounter<long> ActiveConnectionsCounter = Meter.CreateUpDownCounter<long>(
      "beskar.cache.server.connections.active",
      unit: "{connection}",
      description: "Currently active client sessions.");

   private static readonly Counter<long> RequestsProcessedCounter = Meter.CreateCounter<long>(
      "beskar.cache.server.requests",
      unit: "{request}",
      description: "Total binary cache requests processed.");

   private static readonly Counter<long> ProtocolErrorsCounter = Meter.CreateCounter<long>(
      "beskar.cache.server.protocol_errors",
      unit: "{error}",
      description: "Total connections terminated due to binary protocol violations.");

   private static readonly Counter<long> AuthFailuresCounter = Meter.CreateCounter<long>(
      "beskar.cache.server.auth_failures",
      unit: "{failure}",
      description: "Total rejected authentication attempts.");

   public static void RecordConnectionOpened() => ActiveConnectionsCounter.Add(1);

   public static void RecordConnectionClosed() => ActiveConnectionsCounter.Add(-1);

   public static void RecordRequestProcessed() => RequestsProcessedCounter.Add(1);

   public static void RecordProtocolError() => ProtocolErrorsCounter.Add(1);

   public static void RecordAuthFailure() => AuthFailuresCounter.Add(1);
}
