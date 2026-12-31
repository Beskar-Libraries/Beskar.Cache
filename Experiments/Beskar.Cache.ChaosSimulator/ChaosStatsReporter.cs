using System.Diagnostics;
using System.Globalization;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Server.Server;
using Beskar.Networking.Transports.Common.Options;

namespace Beskar.Cache.ChaosSimulator;

internal static class ChaosStatsReporter
{
   public static async Task RunPeriodicReportAsync(
      CacheServer server,
      ShardedCacheEngine engine,
      ChaosTelemetry telemetry,
      int intervalSeconds,
      CancellationToken ct)
   {
      var sw = Stopwatch.StartNew();

      while (!ct.IsCancellationRequested)
      {
         try
         {
            await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), ct).ConfigureAwait(false);
         }
         catch (OperationCanceledException)
         {
            break;
         }

         PrintSnapshot(server, engine, telemetry, sw.Elapsed);
      }
   }

   public static void PrintSnapshot(
      CacheServer server,
      ShardedCacheEngine engine,
      ChaosTelemetry telemetry,
      TimeSpan elapsed)
   {
      var engineStats = engine.GetStats();
      var poolStats = SharedTransportMemoryPool.GetStats();
      var managedMb = GC.GetTotalMemory(forceFullCollection: false) / (1024.0 * 1024.0);
      var workingSetMb = Environment.WorkingSet / (1024.0 * 1024.0);
      var handles = Process.GetCurrentProcess().HandleCount;

      Console.ForegroundColor = ConsoleColor.Cyan;
      Console.WriteLine("--------------------------------------------------------------------------------");
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  CHAOS TELEMETRY SNAPSHOT  |  Elapsed: {elapsed:hh\\:mm\\:ss}  |  Active Server Conns: {server.ActiveConnectionCount}"));
      Console.WriteLine("--------------------------------------------------------------------------------");
      Console.ResetColor();

      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Operations    : Ok={telemetry.OpsSucceeded:N0} | ExpectedChaosErr={telemetry.OpsExpectedError:N0} | UnexpectedErr={telemetry.OpsUnexpectedError} | Unhandled={telemetry.UnhandledExceptions}"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Integrity/ABA : Verified={telemetry.IntegrityChecksPassed:N0} | MISMATCHES={telemetry.DataIntegrityMismatches} | Cancels={telemetry.CancellationsTriggered:N0}"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Hostile Chaos : AbruptKills={telemetry.AbruptSessionKills:N0} | SlowlorisRej={telemetry.SlowlorisRejected:N0} | FuzzFrames={telemetry.HostileFramesSent:N0} | AuthRej={telemetry.AuthFailuresTriggered:N0}"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Churn & Cache : ClientsCreated/Disposed={telemetry.ClientConnectionsCreated:N0}/{telemetry.ClientConnectionsDisposed:N0} | ThrashWr={telemetry.EvictionThrashWrites:N0} | TieredOk={telemetry.TieredOpsSucceeded:N0}"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Engine State  : Entries={engineStats.EntryCount:N0} | Mem={engineStats.MemoryBytes / (1024.0 * 1024.0):F2} MiB | Evictions={engineStats.Evictions:N0} | Expirations={engineStats.Expirations:N0}"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Server OTel   : Reqs={telemetry.GetCounter("beskar.cache.server.requests"):N0} | ProtoErr={telemetry.GetCounter("beskar.cache.server.protocol_errors"):N0} | AuthFail={telemetry.GetCounter("beskar.cache.server.auth_failures"):N0}"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Transport     : Opened={telemetry.GetCounter("beskar.transport.connections.opened"):N0} | Closed={telemetry.GetCounter("beskar.transport.connections.closed"):N0} | PoolRented={poolStats.Rented} | PoolInStore={poolStats.InStore} | Created={poolStats.Created}"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Memory & OS   : Managed={managedMb:F1} MiB | WorkSet={workingSetMb:F1} MiB | Gen0/1/2={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} | Threads={ThreadPool.ThreadCount} | Handles={handles}"));
   }
}
