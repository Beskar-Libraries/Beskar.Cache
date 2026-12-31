using System.Diagnostics;
using System.Globalization;
using System.Net;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Contracts.Routing;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Concurrency;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Example.QuickStart;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Validation.Engine;

Console.WriteLine("=== Beskar.Cache QuickStart ===");
Console.WriteLine();

await RunInMemoryModeAsync();
Console.WriteLine();

await RunRemoteTcpAndTieredModeAsync();
Console.WriteLine();

Console.WriteLine("All Beskar.Cache scenarios completed cleanly.");

static async Task RunInMemoryModeAsync()
{
   Console.WriteLine("[1] Direct In-Memory Mode (Zero-Alloc Inline Primitives + Generic Math + CAS/CAD)");

   var engineOptions = new CacheEngineOptions
   {
      ShardCount = 32,
      MaxMemoryBytes = 32 * 1024 * 1024,
      ExpirationScanInterval = TimeSpan.Zero
   };

   if (!engineOptions.TryValidate(out var validationFailure))
   {
      throw new InvalidOperationException($"Engine options invalid: {validationFailure.FormatSummary()}");
   }

   using var engine = new ShardedCacheEngine(engineOptions);
   await using var client = new InMemoryCacheClient(engine, ownsEngine: false);

   var set = await client.SetStringAsync("{tenant:42}:banner", "Beskar Citadel Online", CacheEntryOptions.WithTtl(TimeSpan.FromMinutes(5)));
   if (set.Failed)
   {
      throw new InvalidOperationException($"In-memory set failed: {set.Error}");
   }

   var slotA = CacheSlotCalculator.ComputeSlot("{tenant:42}:banner");
   var slotB = CacheSlotCalculator.ComputeSlot("{tenant:42}:credits");
   Console.WriteLine(string.Create(
      CultureInfo.InvariantCulture,
      $"   Hash-Tag Slot Affinity: banner={slotA}, credits={slotB} (Co-located={slotA == slotB})"));

   var casFail = await client.SetStringAsync("{tenant:42}:banner", "Stale Write", CacheEntryOptions.CompareAndSwap(expectedVersion: 999));
   var casPass = await client.SetStringAsync("{tenant:42}:banner", "Updated via CAS", CacheEntryOptions.CompareAndSwap(expectedVersion: set.Success.Version));

   if (casFail.HasValue && casPass.HasValue)
   {
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"   CAS stale={casFail.Success.Status}, CAS exact={casPass.Success.Status} (NewVersion={casPass.Success.Version})"));
   }

   var cadFail = await client.DeleteIfVersionAsync("{tenant:42}:banner", expectedVersion: set.Success.Version);
   var cadPass = await client.DeleteIfVersionAsync("{tenant:42}:banner", expectedVersion: casPass.Success.Version);
   if (cadFail.HasValue && cadPass.HasValue)
   {
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"   CAD stale={cadFail.Success.Deleted} (ConditionNotMet={cadFail.Success.ConditionNotMet}), CAD exact={cadPass.Success.Deleted}"));
   }

   _ = await client.SetNumberAsync("{tenant:42}:credits", 100.00m);
   var charged = await client.SubtractNumberAsync("{tenant:42}:credits", 12.75m);
   var score = await client.AddNumberAsync("{tenant:42}:score", 42.5d);
   var bigWei = await client.AddNumberAsync("{tenant:42}:wei", (Int128)1_000_000_000_000L);

   if (charged.HasValue && score.HasValue && bigWei.HasValue)
   {
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"   Generic Atomic Numbers: decimal={charged.Success.Value}, double={score.Success.Value}, Int128={bigWei.Success.Value}"));
   }

   var createdAt = new DateTimeOffset(2026, 12, 31, 4, 0, 0, TimeSpan.FromHours(1));
   var birthday = new DateOnly(2026, 5, 4);
   var wakeup = new TimeOnly(7, 30, 0);
   var correlation = Guid.CreateVersion7();

   _ = await client.SetValueAsync("meta:created", createdAt);
   _ = await client.SetValueAsync("meta:date", birthday);
   _ = await client.SetValueAsync("meta:time", wakeup);
   _ = await client.SetValueAsync("meta:id", correlation);

   var readCreated = await client.GetValueAsync<DateTimeOffset>("meta:created");
   var readDate = await client.GetValueAsync<DateOnly>("meta:date");
   var readTime = await client.GetValueAsync<TimeOnly>("meta:time");
   var readId = await client.GetValueAsync<Guid>("meta:id");

   if (readCreated.HasValue && readCreated.Success.Found
      && readDate.HasValue && readDate.Success.Found
      && readTime.HasValue && readTime.Success.Found
      && readId.HasValue && readId.Success.Found)
   {
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"   .NET Primitives: DateTimeOffset={readCreated.Success.Value:O}, DateOnly={readDate.Success.Value:O}, TimeOnly={readTime.Success.Value:O}, Guid={readId.Success.Value}"));
   }

   var profile = new SessionProfile("usr_01", "tenant_core", ["admin", "operator"]);
   var jsonSet = await client.SetJsonAsync("session:usr_01", profile, QuickStartJsonContext.Default.SessionProfile);
   var jsonGet = await client.GetJsonAsync("session:usr_01", QuickStartJsonContext.Default.SessionProfile);

   if (jsonSet.HasValue && jsonGet.HasValue && jsonGet.Success.Found && jsonGet.Success.Value is { } loadedProfile)
   {
      Console.WriteLine($"   NativeAOT JSON: User={loadedProfile.UserId}, Tenant={loadedProfile.TenantId}, Roles={string.Join(',', loadedProfile.Roles)}");
   }
}

static async Task RunRemoteTcpAndTieredModeAsync()
{
   Console.WriteLine("[2] Remote Binary TCP Mode (4-Lane Slot-Affinitized Pool + Auto-Batching + Auth)");

   const string sharedSecret = "beskar-citadel-dev-secret";

   await using var server = CacheServer.CreateTcp(
      new IPEndPoint(IPAddress.Loopback, 0),
      serverOptions: new CacheServerOptions
      {
         AuthToken = sharedSecret,
         MaxConnections = 1024
      },
      engineOptions: new CacheEngineOptions
      {
         ShardCount = 64,
         MaxMemoryBytes = 64 * 1024 * 1024
      });

   var started = await server.StartAsync();
   if (started.Failed)
   {
      throw new InvalidOperationException($"Failed to start TCP cache server: {started.Error}");
   }

   Console.WriteLine($"   Server bound on {server.LocalAddress} (Binary Protocol v1)");

   await using var remoteClient = RemoteCacheClient.CreateTcp(
      server.LocalAddress,
      new RemoteCacheClientOptions
      {
         AuthToken = sharedSecret,
         AutoReconnect = true,
         ConnectionPoolSize = 4,
         MaxWriteBatchSize = 64
      });

   var connected = await remoteClient.ConnectAsync();
   if (connected.Failed)
   {
      throw new InvalidOperationException($"Failed to connect TCP cache client: {connected.Error}");
   }

   if (remoteClient.NodeMetadata is { } meta)
   {
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"   Handshake Metadata: Topology={meta.TopologyMode}, Epoch={meta.TopologyEpoch}, MaxFrame={meta.MaxFrameBodyBytes} B, Features=0x{meta.Features:X}"));
   }

   var ping = await remoteClient.PingAsync();
   if (ping.HasValue)
   {
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"   Ping RTT: {ping.Success.TotalMicroseconds:F1} us"));
   }

   var payload = "binary-cached-payload-for-citadel-node"u8.ToArray();
   _ = await remoteClient.SetAsync("hot:key:1", payload, CacheEntryOptions.WithTtl(TimeSpan.FromMinutes(10)));
   _ = await remoteClient.SetAsync("hot:key:2", payload, CacheEntryOptions.WithTtl(TimeSpan.FromMinutes(10)));

   var tcpDecimal = await remoteClient.AddNumberAsync("billing:balance", 250.50m);
   var tcpDecimal2 = await remoteClient.SubtractNumberAsync("billing:balance", 50.25m);
   if (tcpDecimal.HasValue && tcpDecimal2.HasValue)
   {
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"   TCP Atomic Decimal: {tcpDecimal.Success.Value} -> {tcpDecimal2.Success.Value}"));
   }

   const int concurrency = 32;
   const int opsPerWorker = 500;
   var totalOps = concurrency * opsPerWorker;
   var sw = Stopwatch.StartNew();

   var workers = new Task[concurrency];
   for (var w = 0; w < concurrency; w++)
   {
      var workerId = w;
      workers[w] = Task.Run(async () =>
      {
         var key = string.Create(CultureInfo.InvariantCulture, $"bench:worker:{workerId}");
         var writeResult = await remoteClient.SetAsync(key, payload);
         if (writeResult.Failed)
         {
            throw new InvalidOperationException($"Worker write failed: {writeResult.Error}");
         }

         for (var i = 0; i < opsPerWorker; i++)
         {
            var readResult = await remoteClient.GetAsync(key);
            if (readResult.Failed || !readResult.Success.Found)
            {
               throw new InvalidOperationException($"Worker read failed: {readResult}");
            }
         }
      });
   }

   await Task.WhenAll(workers);
   sw.Stop();

   var opsPerSecond = totalOps / sw.Elapsed.TotalSeconds;
   Console.WriteLine(string.Create(
      CultureInfo.InvariantCulture,
      $"   4-Lane Pooled TCP Load ({concurrency} workers x {opsPerWorker} GETs = {totalOps} ops): {sw.Elapsed.TotalMilliseconds:F1} ms ({opsPerSecond:N0} ops/s)"));

   Console.WriteLine();
   Console.WriteLine("[3] Tiered L1 (Epoch-Fenced In-Memory) + L2 (Remote TCP) + Stampede Single-Flight");

   var localEngine = new ShardedCacheEngine(new CacheEngineOptions
   {
      ShardCount = 16,
      MaxMemoryBytes = 16 * 1024 * 1024,
      ExpirationScanInterval = TimeSpan.Zero
   });
   var localClient = new InMemoryCacheClient(localEngine, ownsEngine: true);

   await using var tiered = new TieredCacheClient(
      localClient,
      remoteClient,
      new TieredCacheOptions
      {
         MaxLocalTimeToLive = TimeSpan.FromSeconds(15),
         DisposeLocalOnDispose = true,
         DisposeRemoteOnDispose = false
      });

   var singleFlight = new CacheSingleFlight();
   var factoryCalls = 0;

   var stampedeTasks = new Task[16];
   for (var i = 0; i < stampedeTasks.Length; i++)
   {
      stampedeTasks[i] = Task.Run(async () =>
      {
         var loaded = await singleFlight.GetOrCreateAsync(
            tiered,
            "tenant:42:config",
            Utf8StringCacheCodec.Instance,
            async ct =>
            {
               Interlocked.Increment(ref factoryCalls);
               await Task.Delay(25, ct);
               return "computed-once-from-database";
            },
            CacheEntryOptions.WithTtl(TimeSpan.FromMinutes(2)));

         if (loaded.Failed)
         {
            throw new InvalidOperationException($"Single-flight load failed: {loaded.Error}");
         }
      });
   }

   await Task.WhenAll(stampedeTasks);

   var l1Stats = localEngine.GetStats();
   var l2Stats = await remoteClient.GetStatsAsync();

   Console.WriteLine(string.Create(
      CultureInfo.InvariantCulture,
      $"   16 concurrent cold callers -> factory executed {factoryCalls} time(s)"));

   if (l2Stats.HasValue)
   {
      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"   L1 Entries={l1Stats.EntryCount}, Hits={l1Stats.Hits} | L2 Entries={l2Stats.Success.EntryCount}, Hits={l2Stats.Success.Hits}, Sets={l2Stats.Success.Sets}"));
   }
}
