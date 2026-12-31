using System.Globalization;
using System.Net;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Protocol.Enums;
using Beskar.Cache.Server.Server;
using Beskar.Cache.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class ConcurrencyAndConsistencyTests
{
   [Test]
   public async Task CompareAndDeleteEnforcesExactVersionInMemoryAndTcp()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(server.LocalAddress);

      var missing = await client.DeleteIfVersionAsync("cad:key", 1);
      await Assert.That(missing.HasValue && !missing.Success.Deleted && !missing.Success.ConditionNotMet).IsTrue();

      var set = await client.SetStringAsync("cad:key", "v1");
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var mismatch = await client.DeleteIfVersionAsync("cad:key", set.Success.Version + 1);
      await Assert.That(mismatch.HasValue).IsTrue();
      await Assert.That(mismatch.Success.Deleted).IsFalse();
      await Assert.That(mismatch.Success.ConditionNotMet).IsTrue();
      await Assert.That(mismatch.Success.CurrentVersion).IsEqualTo(set.Success.Version);

      var exact = await client.DeleteIfVersionAsync("cad:key", set.Success.Version);
      await Assert.That(exact.HasValue && exact.Success.Deleted && !exact.Success.ConditionNotMet).IsTrue();

      var afterDelete = await client.ExistsAsync("cad:key");
      await Assert.That(afterDelete.HasValue && !afterDelete.Success.Exists).IsTrue();
   }

   [Test]
   public async Task PooledTcpClientMaintainsExactConsistencyAcrossParallelLanes()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(
         server.LocalAddress,
         new RemoteCacheClientOptions
         {
            ConnectionPoolSize = 4,
            MaxWriteBatchSize = 32
         });

      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();
      await Assert.That(server.ActiveConnectionCount).IsEqualTo(4);

      const int workers = 24;
      const int iterations = 60;

      var tasks = new Task[workers];
      for (var w = 0; w < workers; w++)
      {
         var workerId = w;
         tasks[w] = Task.Run(async () =>
         {
            for (var i = 0; i < iterations; i++)
            {
               var key = string.Create(CultureInfo.InvariantCulture, $"pool:w:{workerId}:i:{i}");
               var created = await client.SetValueAsync(key, i);
               if (created.Failed || !created.Success.IsStored)
               {
                  throw new InvalidOperationException($"Write failed for {key}: {created}");
               }

               var updated = await client.SetValueAsync(key, i + 1, CacheEntryOptions.CompareAndSwap(created.Success.Version));
               if (updated.Failed || !updated.Success.IsStored)
               {
                  throw new InvalidOperationException($"CAS failed for {key}: {updated}");
               }

               var read = await client.GetValueAsync<int>(key);
               if (read.Failed || !read.Success.Found || read.Success.Value != i + 1)
               {
                  throw new InvalidOperationException($"Read mismatch for {key}: {read}");
               }

               var ledger = await client.AddNumberAsync("{ledger:shared}:balance", 0.50m);
               if (ledger.Failed)
               {
                  throw new InvalidOperationException($"Decimal add failed: {ledger.Error}");
               }
            }
         });
      }

      await Task.WhenAll(tasks);

      var finalBalance = await client.GetNumberAsync<decimal>("{ledger:shared}:balance");
      await Assert.That(finalBalance.HasValue && finalBalance.Success.Found).IsTrue();
      await Assert.That(finalBalance.Success.Value).IsEqualTo(workers * iterations * 0.50m);
   }

   [Test]
   public async Task TieredClientEpochFencePreventsStaleBackfillAfterConcurrentMutation()
   {
      using var localEngine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      using var remoteEngine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });

      await using var localClient = new InMemoryCacheClient(localEngine, ownsEngine: false);
      await using var rawRemote = new InMemoryCacheClient(remoteEngine, ownsEngine: false);
      await rawRemote.SetStringAsync("race:key", "stale-v1");

      await using var delayedRemote = new DelayedL2CacheClient(rawRemote, interceptGetCount: 1);
      await using var tiered = new TieredCacheClient(
         localClient,
         delayedRemote,
         new TieredCacheOptions
         {
            MaxLocalTimeToLive = TimeSpan.FromMinutes(1),
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false
         });

      var slowReadTask = tiered.GetStringAsync("race:key").AsTask();
      await delayedRemote.GetEnteredTask.WaitAsync(TimeSpan.FromSeconds(3));

      var overwrite = await tiered.SetStringAsync("race:key", "fresh-v2");
      await Assert.That(overwrite.HasValue && overwrite.Success.IsStored).IsTrue();

      delayedRemote.ReleaseInterceptedGet();
      var slowReadResult = await slowReadTask;
      await Assert.That(slowReadResult.HasValue && slowReadResult.Success.Found).IsTrue();

      var localAfterRace = await localClient.GetStringAsync("race:key");
      await Assert.That(localAfterRace.HasValue && localAfterRace.Success.Found).IsTrue();
      await Assert.That(localAfterRace.Success.Value).IsEqualTo("fresh-v2");
   }

   [Test]
   public async Task TieredClientEpochFencePreventsDeleteResurrection()
   {
      using var localEngine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      using var remoteEngine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });

      await using var localClient = new InMemoryCacheClient(localEngine, ownsEngine: false);
      await using var rawRemote = new InMemoryCacheClient(remoteEngine, ownsEngine: false);
      await rawRemote.SetStringAsync("ghost:key", "about-to-be-deleted");

      await using var delayedRemote = new DelayedL2CacheClient(rawRemote, interceptGetCount: 1);
      await using var tiered = new TieredCacheClient(
         localClient,
         delayedRemote,
         new TieredCacheOptions
         {
            MaxLocalTimeToLive = TimeSpan.FromMinutes(1),
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false
         });

      var slowReadTask = tiered.GetStringAsync("ghost:key").AsTask();
      await delayedRemote.GetEnteredTask.WaitAsync(TimeSpan.FromSeconds(3));

      var deleted = await tiered.DeleteAsync("ghost:key");
      await Assert.That(deleted.HasValue && deleted.Success).IsTrue();

      delayedRemote.ReleaseInterceptedGet();
      _ = await slowReadTask;

      var localAfterDelete = await localClient.GetStringAsync("ghost:key");
      await Assert.That(localAfterDelete.HasValue && !localAfterDelete.Success.Found).IsTrue();
   }

   [Test]
   public async Task RemoteClientNegotiatesStandaloneNodeMetadataAndClusterReadyFeatures()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(server.LocalAddress);
      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();

      var meta = client.NodeMetadata;
      await Assert.That(meta.HasValue).IsTrue();

      if (meta.HasValue)
      {
         await Assert.That(meta.Value.TopologyMode).IsEqualTo(CacheTopologyMode.Standalone);
         await Assert.That(meta.Value.TopologyEpoch).IsEqualTo(0L);

         var features = (CacheServerFeatures)meta.Value.Features;
         await Assert.That(features.HasFlag(CacheServerFeatures.TypedPrimitives)).IsTrue();
         await Assert.That(features.HasFlag(CacheServerFeatures.AtomicGenericNumbers)).IsTrue();
         await Assert.That(features.HasFlag(CacheServerFeatures.CompareAndDelete)).IsTrue();
         await Assert.That(features.HasFlag(CacheServerFeatures.BatchCommands)).IsTrue();
         await Assert.That(features.HasFlag(CacheServerFeatures.ClusterRouting)).IsFalse();
      }
   }
}
