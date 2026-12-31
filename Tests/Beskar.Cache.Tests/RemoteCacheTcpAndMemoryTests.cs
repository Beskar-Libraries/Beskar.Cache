using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.DependencyInjection;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Concurrency;
using Beskar.Cache.Engine.DependencyInjection;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Server.DependencyInjection;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Cache.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class RemoteCacheTcpAndMemoryTests
{
   [Test]
   public async Task TcpClientAndServerRoundTripAllOperations()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 16,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0), engine);
      var started = await server.StartAsync();
      await Assert.That(started.HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(server.LocalAddress);
      await AssertAllOperationsAsync(client, clock);
   }

   [Test]
   public async Task MemoryTransportClientAndServerRoundTripAllOperations()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 16,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var address = $"cache-test-{Guid.NewGuid():N}";
      await using var server = CacheServer.CreateMemory(address, engine);
      var started = await server.StartAsync();
      await Assert.That(started.HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateMemory(address);
      await AssertAllOperationsAsync(client, clock);
   }

   [Test]
   public async Task TcpServerEnforcesAuthenticationTokenFailClosed()
   {
      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions
         {
            AuthToken = "super-secret-beskar-token"
         });

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var unauthorizedClient = RemoteCacheClient.CreateTcp(
         server.LocalAddress,
         new RemoteCacheClientOptions
         {
            AuthToken = "wrong-token"
         });

      var badConnect = await unauthorizedClient.ConnectAsync();
      await Assert.That(badConnect.Failed).IsTrue();
      await Assert.That(badConnect.Error.Code).IsEqualTo(CacheErrorCode.Unauthorized);

      await using var noTokenClient = RemoteCacheClient.CreateTcp(server.LocalAddress);
      var missingToken = await noTokenClient.GetAsync("k");
      await Assert.That(missingToken.Failed).IsTrue();
      await Assert.That(missingToken.Error.Code).IsEqualTo(CacheErrorCode.Unauthorized);

      await using var authorizedClient = RemoteCacheClient.CreateTcp(
         server.LocalAddress,
         new RemoteCacheClientOptions
         {
            AuthToken = "super-secret-beskar-token"
         });

      var okSet = await authorizedClient.SetStringAsync("secure:key", "verified");
      await Assert.That(okSet.HasValue && okSet.Success.IsStored).IsTrue();

      var okGet = await authorizedClient.GetStringAsync("secure:key");
      await Assert.That(okGet.HasValue && okGet.Success.Found).IsTrue();
      await Assert.That(okGet.Success.Value).IsEqualTo("verified");
   }

   [Test]
   public async Task TcpClientHandlesLargePayloadsGreaterThan64Kb()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(server.LocalAddress);

      var largePayload = new byte[128 * 1024];
      new Random(1337).NextBytes(largePayload);

      var set = await client.SetAsync("blob:128k", largePayload);
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var get = await client.GetAsync("blob:128k");
      await Assert.That(get.HasValue && get.Success.Found).IsTrue();
      await Assert.That(get.Success.Value.Span.SequenceEqual(largePayload)).IsTrue();
   }

   [Test]
   public async Task TcpClientMultiplexesHighConcurrencyPipelinedRequests()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(server.LocalAddress);
      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();

      const int workers = 24;
      const int opsPerWorker = 50;

      var tasks = new Task[workers];
      for (var w = 0; w < workers; w++)
      {
         var workerId = w;
         tasks[w] = Task.Run(async () =>
         {
            for (var i = 0; i < opsPerWorker; i++)
            {
               var key = string.Create(CultureInfo.InvariantCulture, $"mux:{workerId}:{i}");
               var expected = string.Create(CultureInfo.InvariantCulture, $"val-{workerId}-{i}");

               var set = await client.SetStringAsync(key, expected);
               if (set.Failed || !set.Success.IsStored)
               {
                  throw new InvalidOperationException($"Set failed for {key}: {set}");
               }

               var get = await client.GetStringAsync(key);
               if (get.Failed || !get.Success.Found || get.Success.Value != expected)
               {
                  throw new InvalidOperationException($"Get mismatch for {key}: {get}");
               }

               var inc = await client.IncrementAsync("mux:total", 1);
               if (inc.Failed)
               {
                  throw new InvalidOperationException($"Increment failed: {inc.Error}");
               }
            }
         });
      }

      await Task.WhenAll(tasks);

      var total = await client.IncrementAsync("mux:total", 0);
      await Assert.That(total.HasValue).IsTrue();
      await Assert.That(total.Success.Value).IsEqualTo((long)(workers * opsPerWorker));
   }

   [Test]
   public async Task TcpClientReconnectsAutomaticallyAfterServerRestart()
   {
      var firstServer = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await firstServer.StartAsync()).HasValue).IsTrue();
      var boundEndPoint = (IPEndPoint)firstServer.LocalAddress;

      await using var client = RemoteCacheClient.CreateTcp(
         boundEndPoint,
         new RemoteCacheClientOptions
         {
            AutoReconnect = true
         });

      var firstSet = await client.SetStringAsync("k1", "before-restart");
      await Assert.That(firstSet.HasValue && firstSet.Success.IsStored).IsTrue();

      await firstServer.DisposeAsync();

      var secondServer = CacheServer.CreateTcp(boundEndPoint);
      try
      {
         await Assert.That((await secondServer.StartAsync()).HasValue).IsTrue();

         var afterRestart = await client.SetStringAsync("k2", "after-restart");
         if (afterRestart.Failed)
         {
            afterRestart = await client.SetStringAsync("k2", "after-restart");
         }

         await Assert.That(afterRestart.HasValue && afterRestart.Success.IsStored).IsTrue();

         var readBack = await client.GetStringAsync("k2");
         await Assert.That(readBack.HasValue && readBack.Success.Found).IsTrue();
         await Assert.That(readBack.Success.Value).IsEqualTo("after-restart");
      }
      finally
      {
         await secondServer.DisposeAsync();
      }
   }

   [Test]
   public async Task TcpServerRejectsMalformedBinaryFrameAndClosesConnection()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var endpoint = (IPEndPoint)server.LocalAddress;

      using var rawTcp = new TcpClient();
      await rawTcp.ConnectAsync(endpoint.Address, endpoint.Port);

      await using var stream = rawTcp.GetStream();
      var garbage = new byte[16];
      garbage[0] = 0xFF;
      garbage[1] = 0xFF;
      await stream.WriteAsync(garbage);
      await stream.FlushAsync();

      var readBuffer = new byte[16];
      using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
      var bytesRead = await stream.ReadAsync(readBuffer, timeoutCts.Token);
      await Assert.That(bytesRead).IsEqualTo(0);

      await using var healthyClient = RemoteCacheClient.CreateTcp(endpoint);
      var ping = await healthyClient.PingAsync();
      await Assert.That(ping.HasValue).IsTrue();
   }

   [Test]
   public async Task TcpServerHonorsAllowClearDisabled()
   {
      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions
         {
            AllowClear = false
         });

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(server.LocalAddress);
      await client.SetStringAsync("keep", "me");

      var clear = await client.ClearAsync();
      await Assert.That(clear.Failed).IsTrue();
      await Assert.That(clear.Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);

      var stillPresent = await client.GetStringAsync("keep");
      await Assert.That(stillPresent.HasValue && stillPresent.Success.Found).IsTrue();
   }

   [Test]
   public async Task TieredClientServesL1HitsAndBackfillsFromTcpL2()
   {
      var clock = new ManualTimeProvider();
      using var remoteEngine = new ShardedCacheEngine(new CacheEngineOptions
      {
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0), remoteEngine);
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var remoteClient = RemoteCacheClient.CreateTcp(server.LocalAddress);
      await remoteClient.SetStringAsync("shared:item", "from-l2", CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(60)));

      using var localEngine = new ShardedCacheEngine(new CacheEngineOptions
      {
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });
      var localClient = new InMemoryCacheClient(localEngine, ownsEngine: false);

      await using var tiered = new TieredCacheClient(
         localClient,
         remoteClient,
         new TieredCacheOptions
         {
            MaxLocalTimeToLive = TimeSpan.FromSeconds(10),
            TimeProvider = clock,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false
         });

      var firstRead = await tiered.GetStringAsync("shared:item");
      await Assert.That(firstRead.HasValue && firstRead.Success.Found).IsTrue();
      await Assert.That(firstRead.Success.Value).IsEqualTo("from-l2");
      await Assert.That(remoteEngine.GetStats().Hits).IsEqualTo(1L);

      var secondRead = await tiered.GetStringAsync("shared:item");
      await Assert.That(secondRead.HasValue && secondRead.Success.Found).IsTrue();
      await Assert.That(secondRead.Success.Value).IsEqualTo("from-l2");
      await Assert.That(localEngine.GetStats().Hits).IsEqualTo(1L);
      await Assert.That(remoteEngine.GetStats().Hits).IsEqualTo(1L);

      clock.Advance(TimeSpan.FromSeconds(11));

      var afterL1Expiry = await tiered.GetStringAsync("shared:item");
      await Assert.That(afterL1Expiry.HasValue && afterL1Expiry.Success.Found).IsTrue();
      await Assert.That(remoteEngine.GetStats().Hits).IsEqualTo(2L);
   }

   [Test]
   public async Task SingleFlightCoalescesConcurrentColdMisses()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ExpirationScanInterval = TimeSpan.Zero
      });

      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      var singleFlight = new CacheSingleFlight();
      var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
      var factoryStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
      var factoryExecutions = 0;

      var callers = new Task<string>[12];
      for (var i = 0; i < callers.Length; i++)
      {
         callers[i] = Task.Run(async () =>
         {
            var loaded = await singleFlight.GetOrCreateAsync(
               client,
               "cold:key",
               Utf8StringCacheCodec.Instance,
               async _ =>
               {
                  Interlocked.Increment(ref factoryExecutions);
                  factoryStarted.TrySetResult(true);
                  await gate.Task;
                  return "coalesced-value";
               });

            return loaded.HasValue ? loaded.Success : string.Empty;
         });
      }

      await factoryStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
      gate.TrySetResult(true);

      var values = await Task.WhenAll(callers);
      await Assert.That(factoryExecutions).IsEqualTo(1);
      for (var i = 0; i < values.Length; i++)
      {
         await Assert.That(values[i]).IsEqualTo("coalesced-value");
      }
   }

   [Test]
   public async Task DependencyInjectionRegistrationsValidateScopesAndBuild()
   {
      var providerOptions = new ServiceProviderOptions
      {
         ValidateScopes = true,
         ValidateOnBuild = true
      };

      var inMemoryServices = new ServiceCollection();
      inMemoryServices.AddBeskarInMemoryCache(o => o.ExpirationScanInterval = TimeSpan.Zero);

      await using (var sp = inMemoryServices.BuildServiceProvider(providerOptions))
      {
         var client = sp.GetRequiredService<ICacheClient>();
         var res = await client.SetStringAsync("di:mem", "ok");
         await Assert.That(res.HasValue && res.Success.IsStored).IsTrue();
      }

      var serverAndClientServices = new ServiceCollection();
      var memAddr = $"di-cache-{Guid.NewGuid():N}";
      serverAndClientServices.AddBeskarCacheMemoryServer(
         memAddr,
         configureEngine: e => e.ExpirationScanInterval = TimeSpan.Zero);
      serverAndClientServices.AddBeskarMemoryTransportCacheClient(memAddr);

      await using (var provider = serverAndClientServices.BuildServiceProvider(providerOptions))
      {
         var server = provider.GetRequiredService<CacheServer>();
         await Assert.That((await server.StartAsync()).HasValue).IsTrue();

         var clientFromDi = provider.GetRequiredService<ICacheClient>();
         var ping = await clientFromDi.PingAsync();
         await Assert.That(ping.HasValue).IsTrue();
      }

      var tcpServerServices = new ServiceCollection();
      tcpServerServices.AddBeskarCacheTcpServer(
         new IPEndPoint(IPAddress.Loopback, 0),
         configureEngine: e => e.ExpirationScanInterval = TimeSpan.Zero);

      await using var tcpServerSp = tcpServerServices.BuildServiceProvider(providerOptions);
      var tcpServer = tcpServerSp.GetRequiredService<CacheServer>();
      await Assert.That((await tcpServer.StartAsync()).HasValue).IsTrue();
      var bound = (IPEndPoint)tcpServer.LocalAddress;

      var tieredServices = new ServiceCollection();
      tieredServices.AddBeskarTieredTcpCacheClient(
         bound.Address.ToString(),
         bound.Port,
         configureLocalEngine: l1 => l1.ExpirationScanInterval = TimeSpan.Zero,
         configureRemoteClient: l2 => l2.ConnectionPoolSize = 2);

      await using var tieredSp = tieredServices.BuildServiceProvider(providerOptions);
      var tieredClient = tieredSp.GetRequiredService<ICacheClient>();
      var tieredSet = await tieredClient.SetStringAsync("di:tiered", "works");
      await Assert.That(tieredSet.HasValue && tieredSet.Success.IsStored).IsTrue();

      var tieredGet = await tieredClient.GetStringAsync("di:tiered");
      await Assert.That(tieredGet.HasValue && tieredGet.Success.Found && tieredGet.Success.Value == "works").IsTrue();
   }

   [Test]
   public async Task RemoteClientEnforcesSingleIoQueueCountOnTcpOptions()
   {
      var custom = new Beskar.Networking.Transports.Tcp.TcpTransportOptions();
      custom.SocketOptions.IoQueueCount = 8;
      custom.StreamOptions.IoQueueCount = 8;

      var configured = RemoteCacheClient.ConfigureClientTcpOptions(custom);
      await Assert.That(configured.SocketOptions.IoQueueCount).IsEqualTo(1);
      await Assert.That(configured.StreamOptions.IoQueueCount).IsEqualTo(1);
      await Assert.That(configured.NoDelay).IsTrue();
   }

   private static async Task AssertAllOperationsAsync(ICacheClient client, ManualTimeProvider clock)
   {
      var ping = await client.PingAsync();
      await Assert.That(ping.HasValue).IsTrue();

      var miss = await client.GetAsync("missing");
      await Assert.That(miss.HasValue && !miss.Success.Found).IsTrue();

      var set = await client.SetStringAsync("k1", "value-1", CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(30)));
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var hit = await client.GetStringAsync("k1");
      await Assert.That(hit.HasValue && hit.Success.Found).IsTrue();
      await Assert.That(hit.Success.Value).IsEqualTo("value-1");
      await Assert.That(hit.Success.Version).IsEqualTo(set.Success.Version);

      var exists = await client.ExistsAsync("k1");
      await Assert.That(exists.HasValue && exists.Success.Exists).IsTrue();

      var casFail = await client.SetStringAsync("k1", "bad", CacheEntryOptions.CompareAndSwap(set.Success.Version + 1));
      await Assert.That(casFail.HasValue && !casFail.Success.IsStored).IsTrue();

      var casOk = await client.SetStringAsync("k1", "value-2", CacheEntryOptions.CompareAndSwap(set.Success.Version));
      await Assert.That(casOk.HasValue && casOk.Success.IsStored).IsTrue();

      var touch = await client.TouchAsync("k1", TimeSpan.FromSeconds(10));
      await Assert.That(touch.HasValue && touch.Success.Found).IsTrue();

      clock.Advance(TimeSpan.FromSeconds(11));
      var expired = await client.GetAsync("k1");
      await Assert.That(expired.HasValue && !expired.Success.Found).IsTrue();

      var inc1 = await client.IncrementAsync("cnt", 7);
      var dec1 = await client.DecrementAsync("cnt", 2);
      await Assert.That(inc1.HasValue && inc1.Success.Value == 7).IsTrue();
      await Assert.That(dec1.HasValue && dec1.Success.Value == 5).IsTrue();

      await client.SetStringAsync("b1", "one");
      await client.SetStringAsync("b2", "two");

      var batch = await client.GetManyAsync(["b1", "b2", "b3"]);
      await Assert.That(batch.HasValue).IsTrue();
      await Assert.That(batch.Success.Count).IsEqualTo(3);
      await Assert.That(batch.Success[0].Found).IsTrue();
      await Assert.That(batch.Success[1].Found).IsTrue();
      await Assert.That(batch.Success[2].Found).IsFalse();

      var deletedBatch = await client.DeleteManyAsync(["b1", "b2", "b3"]);
      await Assert.That(deletedBatch.HasValue).IsTrue();
      await Assert.That(deletedBatch.Success).IsEqualTo(2);

      var stats = await client.GetStatsAsync();
      await Assert.That(stats.HasValue).IsTrue();
      await Assert.That(stats.Success.Hits).IsGreaterThan(0L);

      var cleared = await client.ClearAsync();
      await Assert.That(cleared.HasValue).IsTrue();

      var afterClear = await client.GetStatsAsync();
      await Assert.That(afterClear.HasValue && afterClear.Success.EntryCount == 0).IsTrue();
   }
}
