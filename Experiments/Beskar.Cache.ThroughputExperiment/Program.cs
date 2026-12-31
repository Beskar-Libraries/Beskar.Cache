using System.Diagnostics;
using System.Globalization;
using System.Net;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Networking.Transports.Common.Options;

namespace Beskar.Cache.ThroughputExperiment;

internal static class Program
{
   private const string AuthSecret = "beskar-throughput-exp-secret";

   public static async Task<int> Main(string[] args)
   {
      var options = ThroughputExperimentOptions.Parse(args);
      if (options.ShowHelp)
      {
         PrintUsage();
         return 0;
      }

      var totalTcpSockets = options.ClientCount * options.PoolLanesPerClient;
      var totalWorkers = options.ClientCount * options.WorkersPerClient;
      var totalInFlightTarget = totalWorkers * options.PipelineDepth;

      Console.ForegroundColor = ConsoleColor.Cyan;
      Console.WriteLine("================================================================================");
      Console.WriteLine("         BESKAR.CACHE MAX THROUGHPUT EXPERIMENT (1 SERVER, N CLIENTS)");
      Console.WriteLine("================================================================================");
      Console.ResetColor();

      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Transport       : {(options.UseMemoryTransport ? "In-Memory" : "TCP Binary v1")} | Auth={(options.UseAuth ? "On" : "Off")}"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Topology        : 1 Server <- {options.ClientCount} Clients x {options.PoolLanesPerClient} Lane(s) = {totalTcpSockets} Connections"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Concurrency     : {totalWorkers} Workers x {options.PipelineDepth} Pipeline = {totalInFlightTarget} Max Concurrent Ops"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Workload Mix    : {options.ReadRatioPercent}% Reads / {100 - options.ReadRatioPercent}% Writes across All Value Kinds"));
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Duration        : {options.WarmupSeconds}s Warmup + {options.DurationSeconds}s Measured Run | Keys/Cat={options.KeysPerCategory}"));
      Console.WriteLine();

      using var telemetry = new ThroughputTelemetry();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 256,
         MaxEntries = 500_000,
         MaxMemoryBytes = 512L * 1024 * 1024,
         ExpirationScanInterval = TimeSpan.FromSeconds(5)
      });

      var serverOptions = new CacheServerOptions
      {
         MaxConnections = Math.Max(1024, totalTcpSockets + 128),
         MaxInFlightScratchBytes = 128 * 1024 * 1024,
         AuthToken = options.UseAuth ? AuthSecret : null
      };

      var memoryAddress = string.Create(CultureInfo.InvariantCulture, $"beskar-cache-tp-{Guid.NewGuid():N}");
      await using var server = options.UseMemoryTransport
         ? CacheServer.CreateMemory(memoryAddress, engine, serverOptions)
         : CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0), engine, serverOptions);

      var startResult = await server.StartAsync().ConfigureAwait(false);
      if (startResult.Failed)
      {
         Console.Error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Server start failed: {startResult.Error.Message}"));
         return 1;
      }

      Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[Server] Listening on {server.LocalAddress} (Shards=256)"));

      var clients = new RemoteCacheClient[options.ClientCount];
      var connectTasks = new Task[options.ClientCount];
      var clientOptions = new RemoteCacheClientOptions
      {
         ConnectionPoolSize = options.PoolLanesPerClient,
         MaxWriteBatchSize = Math.Clamp(options.PipelineDepth * 2, 32, 256),
         MaxInFlightRequests = Math.Max(1024, options.WorkersPerClient * options.PipelineDepth * 4),
         OperationTimeout = TimeSpan.FromSeconds(10),
         AuthToken = options.UseAuth ? AuthSecret : null
      };

      for (var i = 0; i < options.ClientCount; i++)
      {
         var idx = i;
         var client = options.UseMemoryTransport
            ? RemoteCacheClient.CreateMemory(memoryAddress, clientOptions)
            : RemoteCacheClient.CreateTcp(server.LocalAddress, clientOptions);

         clients[idx] = client;
         connectTasks[idx] = Task.Run(async () =>
         {
            var connected = await client.ConnectAsync().ConfigureAwait(false);
            if (connected.Failed)
            {
               throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Client {idx} connect failed: {connected.Error.Message}"));
            }
         });
      }

      try
      {
         await Task.WhenAll(connectTasks).ConfigureAwait(false);
         Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"[Clients] {options.ClientCount} clients connected ({server.ActiveConnectionCount} active server sessions)."));

         var workload = new ThroughputWorkloadRunner(options, telemetry);
         var seedSw = Stopwatch.StartNew();
         await workload.SeedAsync(clients[0], CancellationToken.None).ConfigureAwait(false);
         seedSw.Stop();
         var seededStats = engine.GetStats();
         Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"[Seed] Populated {seededStats.EntryCount:N0} entries ({seededStats.MemoryBytes / (1024.0 * 1024.0):F2} MiB) in {seedSw.ElapsedMilliseconds:N0} ms."));

         using var runCts = new CancellationTokenSource();
         var workerTasks = new List<Task>(totalWorkers);
         for (var c = 0; c < options.ClientCount; c++)
         {
            var client = clients[c];
            for (var w = 0; w < options.WorkersPerClient; w++)
            {
               var seed = 10_000 + c * 97 + w * 13;
               workerTasks.Add(Task.Run(() => workload.RunWorkerAsync(client, seed, runCts.Token)));
            }
         }

         if (options.WarmupSeconds > 0)
         {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[Warmup] Running {options.WarmupSeconds}s warmup..."));
            await Task.Delay(TimeSpan.FromSeconds(options.WarmupSeconds)).ConfigureAwait(false);
         }

         telemetry.ResetCounters();
         var allocBefore = GC.GetTotalAllocatedBytes(precise: false);
         var gen0Before = GC.CollectionCount(0);
         var gen1Before = GC.CollectionCount(1);
         var gen2Before = GC.CollectionCount(2);

         Console.WriteLine();
         Console.WriteLine("  Sec |     Ops/s |    Gets/s |    Sets/s |   Math/s |  p50 us |  p99 us | Heap MiB | PoolRented | Err");
         Console.WriteLine("  ----+-----------+-----------+-----------+----------+---------+---------+----------+------------+----");

         var measureSw = Stopwatch.StartNew();
         long prevTotal = 0;
         long prevGets = 0;
         long prevSets = 0;
         long prevMath = 0;
         double peakOpsPerSec = 0;

         for (var sec = 1; sec <= options.DurationSeconds; sec++)
         {
            var tickStart = Stopwatch.GetTimestamp();
            await Task.Delay(1000).ConfigureAwait(false);
            var dt = Stopwatch.GetElapsedTime(tickStart).TotalSeconds;

            var curTotal = telemetry.TotalOps;
            var curGets = telemetry.GetOps;
            var curSets = telemetry.SetOps;
            var curMath = telemetry.MathOps;

            var opsRate = (curTotal - prevTotal) / dt;
            var getRate = (curGets - prevGets) / dt;
            var setRate = (curSets - prevSets) / dt;
            var mathRate = (curMath - prevMath) / dt;
            if (opsRate > peakOpsPerSec)
            {
               peakOpsPerSec = opsRate;
            }

            prevTotal = curTotal;
            prevGets = curGets;
            prevSets = curSets;
            prevMath = curMath;

            var heapMb = GC.GetTotalMemory(forceFullCollection: false) / (1024.0 * 1024.0);
            var poolStats = SharedTransportMemoryPool.GetStats();
            var p50 = telemetry.WaveLatency.GetPercentileMicroseconds(0.50);
            var p99 = telemetry.WaveLatency.GetPercentileMicroseconds(0.99);

            Console.WriteLine(string.Create(
               CultureInfo.InvariantCulture,
               $"  {sec,3} | {opsRate,9:N0} | {getRate,9:N0} | {setRate,9:N0} | {mathRate,8:N0} | {p50,7:N0} | {p99,7:N0} | {heapMb,8:F1} | {poolStats.Rented,10:N0} | {telemetry.Errors,3}"));
         }

         measureSw.Stop();
         var totalOps = telemetry.TotalOps;
         var totalGets = telemetry.GetOps;
         var totalSets = telemetry.SetOps;
         var totalMath = telemetry.MathOps;
         var totalBatchCalls = telemetry.BatchCalls;
         var totalBatchItems = telemetry.BatchItems;
         var totalPrimitives = telemetry.PrimitiveOps;
         var totalStrings = telemetry.StringOps;
         var totalBytes = telemetry.BytesOps;
         var totalJson = telemetry.JsonOps;
         var totalErrors = telemetry.Errors;
         var totalMismatches = telemetry.IntegrityMismatches;
         var p50Final = telemetry.WaveLatency.GetPercentileMicroseconds(0.50);
         var p95Final = telemetry.WaveLatency.GetPercentileMicroseconds(0.95);
         var p99Final = telemetry.WaveLatency.GetPercentileMicroseconds(0.99);
         var maxFinal = telemetry.WaveLatency.MaxMicroseconds;

         var allocAfter = GC.GetTotalAllocatedBytes(precise: false);
         var gen0Delta = GC.CollectionCount(0) - gen0Before;
         var gen1Delta = GC.CollectionCount(1) - gen1Before;
         var gen2Delta = GC.CollectionCount(2) - gen2Before;

         await runCts.CancelAsync().ConfigureAwait(false);
         try
         {
            await Task.WhenAll(workerTasks).ConfigureAwait(false);
         }
         catch (OperationCanceledException)
         {
            // ignored
         }

         var elapsedSec = measureSw.Elapsed.TotalSeconds;
         var avgOpsPerSec = totalOps / elapsedSec;
         var logicalItemOps = totalOps - totalBatchCalls + totalBatchItems;
         var avgLogicalPerSec = logicalItemOps / elapsedSec;
         var bytesPerOp = totalOps > 0 ? (double)(allocAfter - allocBefore) / totalOps : 0;
         var engineStats = engine.GetStats();
         var finalPool = SharedTransportMemoryPool.GetStats();

         Console.WriteLine();
         Console.ForegroundColor = ConsoleColor.Green;
         Console.WriteLine("================================================================================");
         Console.WriteLine("                          THROUGHPUT SUMMARY");
         Console.WriteLine("================================================================================");
         Console.ResetColor();
         Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Elapsed Time          : {elapsedSec:F2} s"));
         Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Total RPCs            : {totalOps:N0} ({avgOpsPerSec:N0} RPCs/s | Peak: {peakOpsPerSec:N0} RPCs/s)"));
         Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Logical Key Ops       : {logicalItemOps:N0} ({avgLogicalPerSec:N0} key-ops/s incl. GetMany)"));
         Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Operation Mix         : Gets={totalGets:N0} | Sets={totalSets:N0} | AtomicMath={totalMath:N0} | GetMany={totalBatchCalls:N0} ({totalBatchItems:N0} keys)"));
         Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Value Kind Mix        : Primitives={totalPrimitives:N0} | Strings={totalStrings:N0} | RawBytes={totalBytes:N0} | NativeAotJson={totalJson:N0}"));
         Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Per-Op Wave Latency   : p50={p50Final:N0} us | p95={p95Final:N0} us | p99={p99Final:N0} us | max={maxFinal:N0} us"));
         Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Memory & GC           : {bytesPerOp:F0} B/RPC allocated (client+server) | GC Gen0={gen0Delta}, Gen1={gen1Delta}, Gen2={gen2Delta}"));
         Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Engine Stats          : Entries={engineStats.EntryCount:N0} | Mem={engineStats.MemoryBytes / (1024.0 * 1024.0):F2} MiB | Hits={engineStats.Hits:N0} | Misses={engineStats.Misses:N0}"));
         Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Transport OTel Bytes  : Sent={telemetry.GetCounter("beskar.transport.bytes.sent") / (1024.0 * 1024.0):F1} MiB | Recv={telemetry.GetCounter("beskar.transport.bytes.received") / (1024.0 * 1024.0):F1} MiB"));
         Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  SharedMemPool Blocks  : Rented={finalPool.Rented} | InStore={finalPool.InStore} | Created={finalPool.Created}"));
         Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Errors / Mismatches   : Errors={totalErrors} | IntegrityMismatches={totalMismatches}"));

         return totalErrors == 0 && totalMismatches == 0 ? 0 : 1;
      }
      finally
      {
         for (var i = 0; i < clients.Length; i++)
         {
            if (clients[i] is not null)
            {
               await clients[i].DisposeAsync().ConfigureAwait(false);
            }
         }
      }
   }

   private static void PrintUsage()
   {
      Console.WriteLine("Beskar.Cache Max Throughput Experiment");
      Console.WriteLine("  --clients <n>      Number of RemoteCacheClient instances (default: 16)");
      Console.WriteLine("  --lanes <n>        TCP pool lanes per client (default: 2)");
      Console.WriteLine("  --workers <n>      Worker tasks per client (default: 2)");
      Console.WriteLine("  --pipeline <n>     Pipelined operations per worker wave (default: 16)");
      Console.WriteLine("  --duration <sec>   Measured duration in seconds (default: 12)");
      Console.WriteLine("  --warmup <sec>     Warmup duration in seconds (default: 2)");
      Console.WriteLine("  --read-ratio <%>   Read ratio 0-100 (default: 70)");
      Console.WriteLine("  --keys <n>         Keys per value category (default: 1024)");
      Console.WriteLine("  --batch-size <n>   Keys per GetMany batch (default: 16)");
      Console.WriteLine("  --memory           Use in-memory transport instead of TCP");
      Console.WriteLine("  --no-auth          Disable Hello token authentication");
   }
}
