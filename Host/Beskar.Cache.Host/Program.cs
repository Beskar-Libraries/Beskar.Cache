using System.Globalization;
using System.Net;
using Beskar.Cache.Mqtt.DependencyInjection;
using Beskar.Cache.Server.DependencyInjection;
using Beskar.Mqtt.Protocol.Enums;
using Microsoft.Extensions.Hosting;
using HostFactory = Microsoft.Extensions.Hosting.Host;

namespace Beskar.Cache.Host;

internal static class Program
{
   public static async Task<int> Main(string[] args)
   {
      CacheHostConfiguration config;
      try
      {
         config = CacheHostConfiguration.Parse(args);
      }
      catch (ArgumentException ex)
      {
         await Console.Error.WriteLineAsync(ex.Message).ConfigureAwait(false);
         return 2;
      }

      if (config.ShowHelp)
      {
         PrintUsage();
         return 0;
      }

      var endPoint = new IPEndPoint(config.BindAddress, config.Port);
      var builder = HostFactory.CreateApplicationBuilder(args);

      if (config.MqttHost is not null)
      {
         builder.Services.AddBeskarMqttCacheInvalidationPublisher(mqtt =>
         {
            mqtt.Host = config.MqttHost;
            mqtt.Port = config.MqttPort;
            mqtt.Topic = config.MqttTopic;
            mqtt.Username = config.MqttUsername;
            mqtt.Password = config.MqttPassword;
            mqtt.UseTls = config.MqttUseTls;
            mqtt.QualityOfService = config.MqttQos == 0
               ? QualityOfServiceType.AtMostOnce
               : QualityOfServiceType.AtLeastOnce;
         });
      }

      builder.Services.AddBeskarCacheTcpServer(
         endPoint,
         configureEngine: engine =>
         {
            engine.ShardCount = config.ShardCount;
            engine.MaxMemoryBytes = config.MaxMemoryMegabytes * 1024L * 1024L;
            engine.EvictionPolicy = config.EvictionPolicy;
            engine.EvictionTargetRatio = config.EvictionTargetRatio;
         },
         configureServer: server =>
         {
            server.MaxConnections = config.MaxConnections;
            server.MaxInFlightScratchBytes = config.MaxScratchMegabytes * 1024L * 1024L;
            server.HandshakeTimeout = TimeSpan.FromMilliseconds(config.HandshakeTimeoutMs);
            server.AllowClear = config.AllowClear;
            server.AuthToken = config.AuthToken;
         });

      using var host = builder.Build();

      var mqttSummary = config.MqttHost is not null
         ? string.Create(CultureInfo.InvariantCulture, $"Enabled ({config.MqttHost}:{config.MqttPort} '{config.MqttTopic}')")
         : "Disabled";

      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"Beskar.Cache Host starting on {endPoint} | Shards={config.ShardCount} | MaxMemory={config.MaxMemoryMegabytes} MiB | Auth={(config.AuthToken is not null ? "Enabled" : "Disabled")} | Clear={(config.AllowClear ? "Allowed" : "Disabled")} | Mqtt={mqttSummary} | Eviction={config.EvictionPolicy}"));

      await host.RunAsync().ConfigureAwait(false);
      return 0;
   }

   private static void PrintUsage()
   {
      Console.WriteLine("Beskar.Cache Standalone Host (beskar-cache)");
      Console.WriteLine("  --host <ip>                    Bind IP address (default: 127.0.0.1, env: BESKAR_CACHE_HOST)");
      Console.WriteLine("  --port <port>                  Bind TCP port (default: 6380, env: BESKAR_CACHE_PORT)");
      Console.WriteLine("  --max-memory-mb <mb>           Max engine memory in MiB (default: 256, env: BESKAR_CACHE_MAX_MEMORY_MB)");
      Console.WriteLine("  --max-scratch-mb <mb>          Max in-flight scratch bytes in MiB (default: 64, env: BESKAR_CACHE_MAX_SCRATCH_MB)");
      Console.WriteLine("  --handshake-timeout-ms <ms>    Auth handshake timeout in ms (default: 10000, env: BESKAR_CACHE_HANDSHAKE_TIMEOUT_MS)");
      Console.WriteLine("  --eviction-ratio <0.55..1.0>   SIEVE low-watermark trim ratio (default: 0.95, env: BESKAR_CACHE_EVICTION_RATIO)");
      Console.WriteLine("  --shards <count>               Lock-striped shard count (default: 4x CPU, env: BESKAR_CACHE_SHARDS)");
      Console.WriteLine("  --max-connections <count>      Maximum concurrent TCP connections (default: 4096, env: BESKAR_CACHE_MAX_CONNECTIONS)");
      Console.WriteLine("  --auth-token <secret>          Optional shared authentication token (env: BESKAR_CACHE_AUTH_TOKEN)");
      Console.WriteLine("  --allow-clear                  Permit Clear commands (default: disabled, env: BESKAR_CACHE_ALLOW_CLEAR)");
      Console.WriteLine("  --disallow-clear               Explicitly disable Clear commands");
      Console.WriteLine("  --reject-on-full               Fail closed with MemoryLimitExceeded instead of SIEVE eviction");
      Console.WriteLine("  --mqtt-host <host>             Optional MQTT v5.0 broker host for L1 invalidations (env: BESKAR_CACHE_MQTT_HOST)");
      Console.WriteLine("  --mqtt-port <port>             MQTT broker port (default: 1883, env: BESKAR_CACHE_MQTT_PORT)");
      Console.WriteLine("  --mqtt-topic <topic>           MQTT invalidation topic (default: beskar/cache/inv, env: BESKAR_CACHE_MQTT_TOPIC)");
      Console.WriteLine("  --mqtt-username <user>         Optional MQTT broker username (env: BESKAR_CACHE_MQTT_USERNAME)");
      Console.WriteLine("  --mqtt-password <pass>         Optional MQTT broker password (env: BESKAR_CACHE_MQTT_PASSWORD)");
      Console.WriteLine("  --mqtt-tls                     Enable TLS for MQTT broker connections (env: BESKAR_CACHE_MQTT_TLS)");
      Console.WriteLine("  --mqtt-qos <0|1>               MQTT QoS level for invalidations (default: 1, env: BESKAR_CACHE_MQTT_QOS)");
   }
}
