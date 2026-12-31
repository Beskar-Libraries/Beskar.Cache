using System.Diagnostics;
using System.Globalization;
using System.Net;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Networking.Transports.Common.Options;

namespace Beskar.Cache.ChaosSimulator;

internal static class Program
{
   private const string AuthSecret = "beskar-chaos-simulator-secret";

   public static async Task<int> Main(string[] args)
   {
      var options = ChaosSimulatorOptions.Parse(args);
      if (options.ShowHelp)
      {
         PrintUsage();
         return 0;
      }

      var transportOptions = ChaosTransportOptions.FromProfile(options.Profile);

      Console.ForegroundColor = ConsoleColor.Magenta;
      Console.WriteLine("================================================================================");
      Console.WriteLine("               BESKAR.CACHE TOTAL CHAOS & LEAK SIMULATOR");
      Console.WriteLine("================================================================================");
      Console.ResetColor();

      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Profile          : {transportOptions.ProfileName} | Seed={options.Seed}"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Workers          : {options.ConcurrentWorkers} concurrent chaos workers across 7 archetypes"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Duration         : {options.DurationSeconds}s (reporting every {options.ReportIntervalSeconds}s)"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Server Caps      : MaxMemory={options.ServerMaxMemoryMb} MiB | MaxScratch={options.ServerMaxScratchMb} MiB | HandshakeTimeout={options.HandshakeTimeoutMs} ms"));
      Console.WriteLine();

      using var telemetry = new ChaosTelemetry();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 64,
         MaxEntries = 8_192,
         MaxMemoryBytes = (long)options.ServerMaxMemoryMb * 1024 * 1024,
         EvictionTargetRatio = 0.90,
         ExpirationScanInterval = TimeSpan.FromMilliseconds(200)
      });

      var serverOptions = new CacheServerOptions
      {
         MaxConnections = 1024,
         MaxInFlightScratchBytes = options.ServerMaxScratchMb * 1024 * 1024,
         HandshakeTimeout = TimeSpan.FromMilliseconds(options.HandshakeTimeoutMs),
         AuthToken = AuthSecret,
         ShutdownDrainTimeout = TimeSpan.FromSeconds(5)
      };

      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0), engine, serverOptions);
      var started = await server.StartAsync().ConfigureAwait(false);
      if (started.Failed)
      {
         Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Failed to start server: {started.Error.Message}"));
         return 1;
      }

      var endPoint = (IPEndPoint)server.LocalAddress;
      Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[Server] Bound on {endPoint} (Auth enabled)."));

      ForceFullGc();
      var baselineHeapBytes = GC.GetTotalMemory(forceFullCollection: true);
      var baselinePool = SharedTransportMemoryPool.GetStats();
      var baselineHandles = Process.GetCurrentProcess().HandleCount;

      using var runCts = new CancellationTokenSource();
      var workerTasks = new List<Task>(options.ConcurrentWorkers);

      for (var i = 0; i < options.ConcurrentWorkers; i++)
      {
         var workerId = i;
         var archetype = AssignArchetype(i);
         var workerSeed = options.Seed + i * 7919;

         workerTasks.Add(Task.Run(() => ChaosClientBehaviors.RunWorkerLoopAsync(
            workerId,
            archetype,
            endPoint,
            AuthSecret,
            transportOptions,
            telemetry,
            workerSeed,
            runCts.Token)));
      }

      var reporterTask = Task.Run(() => ChaosStatsReporter.RunPeriodicReportAsync(
         server,
         engine,
         telemetry,
         options.ReportIntervalSeconds,
         runCts.Token));

      var totalSw = Stopwatch.StartNew();
      await Task.Delay(TimeSpan.FromSeconds(options.DurationSeconds)).ConfigureAwait(false);

      Console.ForegroundColor = ConsoleColor.Yellow;
      Console.WriteLine();
      Console.WriteLine("[Shutdown] Stopping chaos horde and draining connections for leak audit...");
      Console.ResetColor();

      await runCts.CancelAsync().ConfigureAwait(false);

      try
      {
         await Task.WhenAll(workerTasks).WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
      }
      catch (Exception ex)
      {
         Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[Shutdown] Worker drain warning: {ex.Message}"));
         for (var i = 0; i < workerTasks.Count; i++)
         {
            if (!workerTasks[i].IsCompleted)
            {
               Console.Error.WriteLine(string.Create(
                  CultureInfo.InvariantCulture,
                  $"  [StuckWorker] id={i} archetype={AssignArchetype(i)} status={workerTasks[i].Status}"));
            }
         }
      }

      try
      {
         await reporterTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }

      totalSw.Stop();

      var drainDeadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 5;
      while (server.ActiveConnectionCount > 0 && Stopwatch.GetTimestamp() < drainDeadline)
      {
         await Task.Delay(25).ConfigureAwait(false);
      }

      ChaosStatsReporter.PrintSnapshot(server, engine, telemetry, totalSw.Elapsed);

      var postChaosHealthPassed = await VerifyPostChaosServerHealthAsync(endPoint).ConfigureAwait(false);

      var postDrainDeadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3;
      while (server.ActiveConnectionCount > 0 && Stopwatch.GetTimestamp() < postDrainDeadline)
      {
         await Task.Delay(25).ConfigureAwait(false);
      }

      var activeConnsAfterDrain = server.ActiveConnectionCount;
      engine.Clear();
      ForceFullGc();

      var finalHeapBytes = GC.GetTotalMemory(forceFullCollection: true);
      var finalPool = SharedTransportMemoryPool.GetStats();
      var finalHandles = Process.GetCurrentProcess().HandleCount;
      var heapDeltaMb = (finalHeapBytes - baselineHeapBytes) / (1024.0 * 1024.0);
      var rentedDelta = finalPool.Rented - baselinePool.Rented;
      var clientsLeaked = telemetry.ClientConnectionsCreated - telemetry.ClientConnectionsDisposed;

      var passed = telemetry.DataIntegrityMismatches == 0
         && telemetry.UnhandledExceptions == 0
         && telemetry.OpsUnexpectedError == 0
         && activeConnsAfterDrain == 0
         && clientsLeaked == 0
         && rentedDelta == 0
         && postChaosHealthPassed;

      Console.WriteLine();
      Console.ForegroundColor = passed ? ConsoleColor.Green : ConsoleColor.Red;
      Console.WriteLine("================================================================================");
      Console.WriteLine(passed
         ? "                POST-CHAOS LEAK & INTEGRITY AUDIT: PASSED"
         : "                POST-CHAOS LEAK & INTEGRITY AUDIT: FAILED");
      Console.WriteLine("================================================================================");
      Console.ResetColor();

      Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Data Integrity / ABA  : Verified={telemetry.IntegrityChecksPassed:N0} | Mismatches={telemetry.DataIntegrityMismatches}"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Exceptions            : Unhandled={telemetry.UnhandledExceptions} | UnexpectedCacheErrors={telemetry.OpsUnexpectedError} ({telemetry.FormatUnexpectedErrorBreakdown()})"));
      Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Connection Drain      : ServerActive={activeConnsAfterDrain} | ClientCreated/Disposed={telemetry.ClientConnectionsCreated}/{telemetry.ClientConnectionsDisposed}"));
      Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Transport OTel        : Opened={telemetry.GetCounter("beskar.transport.connections.opened"):N0} | Closed={telemetry.GetCounter("beskar.transport.connections.closed"):N0} (Delta={telemetry.GetCounter("beskar.transport.connections.opened") - telemetry.GetCounter("beskar.transport.connections.closed")})"));
      Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Transport MemoryPool  : RentedBefore={baselinePool.Rented} | RentedAfter={finalPool.Rented} (Delta={rentedDelta:+#;-#;0}) | InStore={finalPool.InStore}"));
      Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Managed Heap          : Before={baselineHeapBytes / (1024.0 * 1024.0):F2} MiB | AfterClear+GC={finalHeapBytes / (1024.0 * 1024.0):F2} MiB (Delta={heapDeltaMb:+0.00;-0.00;0.00} MiB)"));
      Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  OS Handles            : Before={baselineHandles} | After={finalHandles} (Delta={finalHandles - baselineHandles:+#;-#;0})"));
      Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Post-Chaos Health     : {(postChaosHealthPassed ? "HEALTHY (All primitives + JSON + CAS verified)" : "FAILED")}"));

      return passed ? 0 : 1;
   }

   private static ChaosClientKind AssignArchetype(int index)
   {
      if (index < 2)
      {
         return ChaosClientKind.IntegritySentinel;
      }

      return (index % 6) switch
      {
         0 => ChaosClientKind.FastMixedChurner,
         1 => ChaosClientKind.CancellationStormer,
         2 => ChaosClientKind.SlowTrickleClient,
         3 => ChaosClientKind.ProtocolFuzzerAndAuthAbuser,
         4 => ChaosClientKind.EvictionAndScratchThrasher,
         _ => ChaosClientKind.TieredCoherenceWorker
      };
   }

   private static async Task<bool> VerifyPostChaosServerHealthAsync(IPEndPoint endPoint)
   {
      await using var probe = RemoteCacheClient.CreateTcp(
         endPoint,
         new RemoteCacheClientOptions
         {
            ConnectionPoolSize = 2,
            AuthToken = AuthSecret,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            OperationTimeout = TimeSpan.FromSeconds(3)
         });

      var conn = await probe.ConnectAsync().ConfigureAwait(false);
      if (conn.Failed)
      {
         return false;
      }

      var s1 = await probe.SetValueAsync("health:dec", 999.75m).ConfigureAwait(false);
      var a1 = await probe.AddNumberAsync("health:dec", 0.25m).ConfigureAwait(false);
      var g1 = await probe.GetValueAsync<decimal>("health:dec").ConfigureAwait(false);
      if (s1.Failed || a1.Failed || g1.Failed || !g1.Success.Found || g1.Success.Value != 1000.00m)
      {
         return false;
      }

      var model = new ChaosPayloadModel(42, "post-chaos", 77.7m, Guid.NewGuid(), DateTimeOffset.UtcNow);
      var sj = await probe.SetJsonAsync("health:json", model, ChaosJsonContext.Default.ChaosPayloadModel).ConfigureAwait(false);
      var gj = await probe.GetJsonAsync("health:json", ChaosJsonContext.Default.ChaosPayloadModel).ConfigureAwait(false);
      if (sj.Failed || gj.Failed || !gj.Success.Found || gj.Success.Value is null || gj.Success.Value.Sequence != 42)
      {
         return false;
      }

      var casSet = await probe.SetValueAsync("health:cas", 1L).ConfigureAwait(false);
      if (casSet.Failed || !casSet.Success.IsStored)
      {
         return false;
      }

      var casOk = await probe.SetValueAsync("health:cas", 2L, CacheEntryOptions.CompareAndSwap(casSet.Success.Version)).ConfigureAwait(false);
      var casStale = await probe.SetValueAsync("health:cas", 3L, CacheEntryOptions.CompareAndSwap(casSet.Success.Version)).ConfigureAwait(false);

      return casOk.HasValue && casOk.Success.IsStored && casStale.HasValue && !casStale.Success.IsStored;
   }

   private static void ForceFullGc()
   {
      for (var i = 0; i < 3; i++)
      {
         GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
         GC.WaitForPendingFinalizers();
      }
   }

   private static void PrintUsage()
   {
      Console.WriteLine("Beskar.Cache Total Chaos & Leak Simulator");
      Console.WriteLine("  --profile <1..6>             Chaos profile (default: 6 = TotalChaos)");
      Console.WriteLine("  --clients <n>                Concurrent chaos workers across 7 archetypes (default: 36)");
      Console.WriteLine("  --duration <sec>             Chaos duration in seconds (default: 15)");
      Console.WriteLine("  --interval <sec>             Telemetry snapshot interval in seconds (default: 3)");
      Console.WriteLine("  --max-memory-mb <mb>         Engine memory cap in MiB (default: 16)");
      Console.WriteLine("  --max-scratch-mb <mb>        Server in-flight scratch cap in MiB (default: 8)");
      Console.WriteLine("  --handshake-timeout-ms <ms>  Auth handshake deadline in ms (default: 350)");
      Console.WriteLine("  --seed <n>                   RNG seed (default: 20261231)");
   }
}
