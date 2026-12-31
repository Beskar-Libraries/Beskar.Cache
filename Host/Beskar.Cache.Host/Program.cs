using System.Globalization;
using System.Net;
using Beskar.Cache.Server.DependencyInjection;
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

      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"Beskar.Cache Host starting on {endPoint} | Shards={config.ShardCount} | MaxMemory={config.MaxMemoryMegabytes} MiB | Auth={(config.AuthToken is not null ? "Enabled" : "Disabled")} | Clear={(config.AllowClear ? "Allowed" : "Disabled")} | Eviction={config.EvictionPolicy}"));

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
   }
}
