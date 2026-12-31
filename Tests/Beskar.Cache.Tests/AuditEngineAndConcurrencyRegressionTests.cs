using System.Globalization;
using System.Text;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Internal;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Concurrency;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Protocol.Enums;
using Beskar.Cache.Server.Server;
using Beskar.Cache.Tests.Support;
using Beskar.Memory.Pools;
using Beskar.Networking.Transports.Memory;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class AuditEngineAndConcurrencyRegressionTests
{
   [Test]
   public async Task ShardedCacheEngineDisposeClearsAllEntriesAndReclaimsTrackedMemory()
   {
      var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         ExpirationScanInterval = TimeSpan.Zero
      });

      for (var i = 0; i < 32; i++)
      {
         var key = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"disp:k:{i}"));
         var payload = new byte[1024];
         var set = engine.Set(key, payload);
         await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();
      }

      var beforeStats = engine.GetStats();
      await Assert.That(beforeStats.EntryCount).IsEqualTo(32L);
      await Assert.That(beforeStats.MemoryBytes).IsGreaterThan(32_000L);

      engine.Dispose();

      var afterStats = engine.GetStats();
      await Assert.That(afterStats.EntryCount).IsEqualTo(0L);
      await Assert.That(afterStats.MemoryBytes).IsEqualTo(0L);
   }

   [Test]
   public async Task ShardedCacheEngineRejectsNegativeExpectedVersionInvalidConditionInvalidValueKindAndOversizedPrimitive()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 2,
         MaxValueLengthBytes = 4,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var seeded = engine.Set("k"u8, "abcd"u8);
      await Assert.That(seeded.HasValue && seeded.Success.IsStored).IsTrue();

      var negVersion = engine.Set("k"u8, "xxxx"u8, new CacheEntryOptions { ExpectedVersion = -1 });
      await Assert.That(negVersion.Failed).IsTrue();
      await Assert.That(negVersion.Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);

      var badCondition = engine.Set("k"u8, "xxxx"u8, new CacheEntryOptions { Condition = (CacheSetCondition)99 });
      await Assert.That(badCondition.Failed).IsTrue();
      await Assert.That(badCondition.Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);

      var badKind = engine.Set("k"u8, "xxxx"u8, new CacheEntryOptions { ValueKind = (CacheValueKind)255 });
      await Assert.That(badKind.Failed).IsTrue();
      await Assert.That(badKind.Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);

      var preserved = engine.Get("k"u8);
      await Assert.That(preserved.HasValue && Encoding.UTF8.GetString(preserved.Success.Value.Span) == "abcd").IsTrue();

      CachePrimitiveCodec.TryEncode(1234567890123L, out var int64Val);
      var oversizedPrim = engine.SetPrimitive("p"u8, int64Val);
      await Assert.That(oversizedPrim.Failed).IsTrue();
      await Assert.That(oversizedPrim.Error.Code).IsEqualTo(CacheErrorCode.ValueTooLarge);

      var oversizedAdd = engine.AddNumber("n"u8, int64Val);
      await Assert.That(oversizedAdd.Failed).IsTrue();
      await Assert.That(oversizedAdd.Error.Code).IsEqualTo(CacheErrorCode.ValueTooLarge);
   }

   [Test]
   public async Task InMemoryClientDeleteManyValidatesAllKeysBeforeMutatingAnyEntry()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);

      await Assert.That((await client.SetStringAsync("live:1", "v1")).HasValue).IsTrue();
      await Assert.That((await client.SetStringAsync("live:2", "v2")).HasValue).IsTrue();

      var invalidBatch = await client.DeleteManyAsync(["live:1", string.Empty, "live:2"]);
      await Assert.That(invalidBatch.Failed).IsTrue();
      await Assert.That(invalidBatch.Error.Code).IsEqualTo(CacheErrorCode.InvalidKey);

      await Assert.That((await client.ExistsAsync("live:1")).Success.Exists).IsTrue();
      await Assert.That((await client.ExistsAsync("live:2")).Success.Exists).IsTrue();
   }

   [Test]
   public async Task TieredCacheClientOutOfOrderConcurrentWritesNeverLeaveStaleL1Value()
   {
      var clock = new ManualTimeProvider();
      using var l1Engine = new ShardedCacheEngine(new CacheEngineOptions { ShardCount = 4, TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });
      using var l2Engine = new ShardedCacheEngine(new CacheEngineOptions { ShardCount = 4, TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });

      var writerAL2Committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var releaseWriterA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      await using var rawL1 = new InMemoryCacheClient(l1Engine, ownsEngine: false);
      await using var rawL2 = new InMemoryCacheClient(l2Engine, ownsEngine: false);
      await using var interceptedL2 = new InterceptingCacheClient(
         rawL2,
         onAfterSet: async (_, value, _) =>
         {
            if (Encoding.UTF8.GetString(value.Span) == "v1")
            {
               writerAL2Committed.TrySetResult();
               await releaseWriterA.Task.ConfigureAwait(false);
            }
         });

      await using var tiered = new TieredCacheClient(
         rawL1,
         interceptedL2,
         new TieredCacheOptions
         {
            PopulateLocalOnWrite = true,
            TimeProvider = clock,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false
         });

      var writerATask = tiered.SetStringAsync("ooo:key", "v1").AsTask();
      await writerAL2Committed.Task.WaitAsync(TimeSpan.FromSeconds(3));

      var writerBResult = await tiered.SetStringAsync("ooo:key", "v2");
      await Assert.That(writerBResult.HasValue && writerBResult.Success.IsStored).IsTrue();

      releaseWriterA.TrySetResult();
      var writerAResult = await writerATask.WaitAsync(TimeSpan.FromSeconds(3));
      await Assert.That(writerAResult.HasValue && writerAResult.Success.IsStored).IsTrue();

      var observed = await tiered.GetStringAsync("ooo:key");
      await Assert.That(observed.HasValue && observed.Success.Found).IsTrue();
      await Assert.That(observed.Success.Value).IsEqualTo("v2");
   }

   [Test]
   public async Task TieredCacheClientCancelledTokenStillInvalidatesStaleL1AfterL2Mutation()
   {
      var clock = new ManualTimeProvider();
      using var l1Engine = new ShardedCacheEngine(new CacheEngineOptions { ShardCount = 4, TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });
      using var l2Engine = new ShardedCacheEngine(new CacheEngineOptions { ShardCount = 4, TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });

      using var cts = new CancellationTokenSource();
      await using var rawL1 = new InMemoryCacheClient(l1Engine, ownsEngine: false);
      await using var rawL2 = new InMemoryCacheClient(l2Engine, ownsEngine: false);
      await using var interceptedL2 = new InterceptingCacheClient(
         rawL2,
         onAfterDelete: async _ =>
         {
            await rawL1.SetStringAsync("cancel:inv", "repopulated-during-delete");
            await cts.CancelAsync();
         });

      await rawL1.SetStringAsync("cancel:inv", "initial");
      await rawL2.SetStringAsync("cancel:inv", "initial");

      await using var tiered = new TieredCacheClient(
         rawL1,
         interceptedL2,
         new TieredCacheOptions
         {
            TimeProvider = clock,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false
         });

      _ = await tiered.DeleteAsync("cancel:inv", cts.Token);

      var l1After = await rawL1.GetStringAsync("cancel:inv");
      await Assert.That(l1After.HasValue && !l1After.Success.Found).IsTrue();
   }

   [Test]
   public async Task TieredCacheClientDeleteIfVersionConditionNotMetInvalidatesStaleL1()
   {
      var clock = new ManualTimeProvider();
      using var l1Engine = new ShardedCacheEngine(new CacheEngineOptions { ShardCount = 4, TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });
      using var l2Engine = new ShardedCacheEngine(new CacheEngineOptions { ShardCount = 4, TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });

      await using var l1 = new InMemoryCacheClient(l1Engine, ownsEngine: false);
      await using var l2 = new InMemoryCacheClient(l2Engine, ownsEngine: false);
      await using var tiered = new TieredCacheClient(
         l1,
         l2,
         new TieredCacheOptions
         {
            TimeProvider = clock,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false
         });

      var first = await tiered.SetStringAsync("cad:stale", "v1");
      await Assert.That(first.HasValue && first.Success.IsStored).IsTrue();

      await l2.SetStringAsync("cad:stale", "v2-remote");

      var cad = await tiered.DeleteIfVersionAsync("cad:stale", first.Success.Version);
      await Assert.That(cad.HasValue && cad.Success.ConditionNotMet).IsTrue();

      var readAfter = await tiered.GetStringAsync("cad:stale");
      await Assert.That(readAfter.HasValue && readAfter.Success.Found).IsTrue();
      await Assert.That(readAfter.Success.Value).IsEqualTo("v2-remote");
   }

   [Test]
   public async Task TieredCacheClientDisposeDisposesRemoteEvenWhenLocalDisposeThrows()
   {
      using var l1Engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      using var l2Engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      var rawL1 = new InMemoryCacheClient(l1Engine, ownsEngine: false);
      var throwingL1 = new InterceptingCacheClient(rawL1, throwOnDispose: true);
      var l2 = new InMemoryCacheClient(l2Engine, ownsEngine: false);

      var tiered = new TieredCacheClient(
         throwingL1,
         l2,
         new TieredCacheOptions
         {
            DisposeLocalOnDispose = true,
            DisposeRemoteOnDispose = true
         });

      await Assert.That(async () => await tiered.DisposeAsync()).Throws<InvalidOperationException>();

      var l2After = await l2.PingAsync();
      await Assert.That(l2After.Failed && l2After.Error.Code == CacheErrorCode.Disposed).IsTrue();
   }

   [Test]
   public async Task CacheSingleFlightNewNonCancelledWaiterNeverJoinsCancelledLeader()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      var singleFlight = new CacheSingleFlight();

      var firstFactoryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var firstFactoryObservedCancel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var releaseFirstFactoryExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      using var cts1 = new CancellationTokenSource();
      var call1 = singleFlight.GetOrCreateAsync(
         client,
         "sf:rejoin-race",
         Utf8StringCacheCodec.Instance,
         async ct =>
         {
            firstFactoryStarted.TrySetResult();
            try
            {
               await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
               firstFactoryObservedCancel.TrySetResult();
               await releaseFirstFactoryExit.Task.ConfigureAwait(false);
               throw;
            }

            return "stale";
         },
         ct: cts1.Token).AsTask();

      await firstFactoryStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
      await cts1.CancelAsync();

      var res1 = await call1.WaitAsync(TimeSpan.FromSeconds(3));
      await Assert.That(res1.Failed && res1.Error.Code == CacheErrorCode.Cancelled).IsTrue();
      await firstFactoryObservedCancel.Task.WaitAsync(TimeSpan.FromSeconds(3));

      var call2 = singleFlight.GetOrCreateAsync(
         client,
         "sf:rejoin-race",
         Utf8StringCacheCodec.Instance,
         _ => ValueTask.FromResult("fresh-value"),
         ct: CancellationToken.None).AsTask();

      var res2 = await call2.WaitAsync(TimeSpan.FromSeconds(3));
      releaseFirstFactoryExit.TrySetResult();

      await Assert.That(res2.HasValue).IsTrue();
      await Assert.That(res2.Success).IsEqualTo("fresh-value");
   }

   [Test]
   public async Task CacheSingleFlightSynchronousFactoryDoesNotBlockSecondWaiterCancellation()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      var singleFlight = new CacheSingleFlight();

      using var factoryEntered = new ManualResetEventSlim(false);
      using var releaseFactory = new ManualResetEventSlim(false);

      var leaderTask = Task.Run(() => singleFlight.GetOrCreateAsync(
         client,
         "sf:sync-block",
         Utf8StringCacheCodec.Instance,
         _ =>
         {
            factoryEntered.Set();
            releaseFactory.Wait(TimeSpan.FromSeconds(5));
            return ValueTask.FromResult("done");
         }).AsTask());

      await Assert.That(factoryEntered.Wait(TimeSpan.FromSeconds(3))).IsTrue();

      using var cts2 = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
      var secondTask = Task.Run(() => singleFlight.GetOrCreateAsync(
         client,
         "sf:sync-block",
         Utf8StringCacheCodec.Instance,
         _ => ValueTask.FromResult("nope"),
         ct: cts2.Token).AsTask());

      try
      {
         var secondResult = await secondTask.WaitAsync(TimeSpan.FromSeconds(2));
         await Assert.That(secondResult.Failed && secondResult.Error.Code == CacheErrorCode.Cancelled).IsTrue();
      }
      finally
      {
         releaseFactory.Set();
         await leaderTask.WaitAsync(TimeSpan.FromSeconds(3));
      }
   }

   [Test]
   public async Task PendingCacheRequestReleaseBeforeAwaitFalseStillUnregistersCancellation()
   {
      var pool = new CoreShardedObjectPool<PendingCacheRequest>(
         new ObjectPoolOptions<PendingCacheRequest>
         {
            FactoryFunc = static () => new PendingCacheRequest(),
            ReturnFunc = static r => r.ResetForPool(),
            MaxSize = 4
         },
         shardCount: 1);

      using var gate = new SemaphoreSlim(0, 1);
      using var cts = new CancellationTokenSource();
      var callbackInvoked = 0;

      var req = pool.Get(null);
      req.Prepare(null, 500, CacheOpCode.Get, decodeAsPrimitive: false, deadlineUtcTicks: 0, gate, pool);
      req.AttachCancellation(cts.Token.UnsafeRegister(
         static state =>
         {
            if (state is int[] counter)
            {
               Interlocked.Increment(ref counter[0]);
            }
         },
         new int[1]));

      var counterBox = new int[1];
      var req2 = pool.Get(null);
      req2.Prepare(null, 501, CacheOpCode.Get, decodeAsPrimitive: false, deadlineUtcTicks: 0, gate, pool);
      req2.AttachCancellation(cts.Token.UnsafeRegister(
         static state =>
         {
            if (state is int[] counter)
            {
               Interlocked.Increment(ref counter[0]);
            }
         },
         counterBox));

      req2.ReleaseBeforeAwait(returnToPool: false);
      await cts.CancelAsync();

      callbackInvoked = Volatile.Read(ref counterBox[0]);
      await Assert.That(callbackInvoked).IsEqualTo(0);
   }

   [Test]
   public async Task RemoteCacheClientDirectWriteDoesNotStarveBehindBlockedSecondFlush()
   {
      var address = $"audit-hol-{Guid.NewGuid():N}";
      await using var server = CacheServer.CreateMemory(address);
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      var flush2Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var releaseFlush2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var flush3Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var releaseFlush3 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var client = new RemoteCacheClient(
         new MemoryEndPoint(address),
         () => new GatedFlushNetworkClient(
            new MemoryNetworkClient(new MemoryTransportOptions()),
            async (flushNum, ct) =>
            {
               if (flushNum == 2)
               {
                  flush2Entered.TrySetResult();
                  await releaseFlush2.Task.WaitAsync(ct).ConfigureAwait(false);
               }
               else if (flushNum == 3)
               {
                  flush3Entered.TrySetResult();
                  await releaseFlush3.Task.WaitAsync(ct).ConfigureAwait(false);
               }
            }),
         new RemoteCacheClientOptions
         {
            ConnectionPoolSize = 1,
            AutoReconnect = false,
            OperationTimeout = TimeSpan.FromSeconds(5)
         });

      await using (client)
      {
         await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();

         var req1Task = client.SetStringAsync("hol:k1", "v1").AsTask();
         await flush2Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

         var req2Task = client.SetStringAsync("hol:k2", "v2").AsTask();

         releaseFlush2.TrySetResult();
         await flush3Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

         try
         {
            var req1Result = await req1Task.WaitAsync(TimeSpan.FromSeconds(2));
            await Assert.That(req1Result.HasValue && req1Result.Success.IsStored).IsTrue();
         }
         finally
         {
            releaseFlush3.TrySetResult();
            _ = await req2Task.WaitAsync(TimeSpan.FromSeconds(3));
         }
      }
   }
}
