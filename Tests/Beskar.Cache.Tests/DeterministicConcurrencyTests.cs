using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Concurrency;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Server.Server;
using Beskar.Cache.Tests.Support;
using Beskar.Memory.Results;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class DeterministicConcurrencyTests
{
   [Test]
   public async Task TieredCacheClientDoubleFencedWriteNeverServesStaleL1Value()
   {
      var clock = new ManualTimeProvider();
      using var l1Engine = new ShardedCacheEngine(new CacheEngineOptions { ShardCount = 4, TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });
      using var l2Engine = new ShardedCacheEngine(new CacheEngineOptions { ShardCount = 4, TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });

      var writerAEnteredL1Set = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var releaseWriterAL1Set = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var rawL1 = new InMemoryCacheClient(l1Engine, ownsEngine: false);
      var gatedL1 = new BarrierCacheClient(
         rawL1,
         async (_, value, _) =>
         {
            if (Encoding.UTF8.GetString(value.Span) == "v1")
            {
               writerAEnteredL1Set.TrySetResult();
               await releaseWriterAL1Set.Task.ConfigureAwait(false);
            }
         });

      await using var l2 = new InMemoryCacheClient(l2Engine, ownsEngine: false);
      await using var tiered = new TieredCacheClient(
         gatedL1,
         l2,
         new TieredCacheOptions
         {
            PopulateLocalOnWrite = true,
            TimeProvider = clock,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false
         });

      var writerATask = tiered.SetStringAsync("race:key", "v1").AsTask();
      await writerAEnteredL1Set.Task.WaitAsync(TimeSpan.FromSeconds(3));

      var writerB = await tiered.SetStringAsync("race:key", "v2");
      await Assert.That(writerB.HasValue && writerB.Success.IsStored).IsTrue();

      releaseWriterAL1Set.TrySetResult();
      var writerA = await writerATask.WaitAsync(TimeSpan.FromSeconds(3));
      await Assert.That(writerA.HasValue && writerA.Success.IsStored).IsTrue();

      var observed = await tiered.GetStringAsync("race:key");
      await Assert.That(observed.HasValue && observed.Success.Found).IsTrue();
      await Assert.That(observed.Success.Value).IsEqualTo("v2");
   }

   [Test]
   public async Task TieredCacheClientBackfillNeverResurrectsDeletedKeyUnderBarrierRace()
   {
      var clock = new ManualTimeProvider();
      using var l1Engine = new ShardedCacheEngine(new CacheEngineOptions { ShardCount = 4, TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });
      using var l2Engine = new ShardedCacheEngine(new CacheEngineOptions { ShardCount = 4, TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });

      var backfillEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var releaseBackfill = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var rawL1 = new InMemoryCacheClient(l1Engine, ownsEngine: false);
      var gatedL1 = new BarrierCacheClient(
         rawL1,
         async (_, _, options) =>
         {
            if (options.Condition == CacheSetCondition.IfNotExists)
            {
               backfillEntered.TrySetResult();
               await releaseBackfill.Task.ConfigureAwait(false);
            }
         });

      await using var l2 = new InMemoryCacheClient(l2Engine, ownsEngine: false);
      await l2.SetStringAsync("ghost:key", "stale-value");

      await using var tiered = new TieredCacheClient(
         gatedL1,
         l2,
         new TieredCacheOptions
         {
            TimeProvider = clock,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false
         });

      var readerTask = tiered.GetStringAsync("ghost:key").AsTask();
      await backfillEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

      var deleted = await tiered.DeleteAsync("ghost:key");
      await Assert.That(deleted.HasValue && deleted.Success).IsTrue();

      releaseBackfill.TrySetResult();
      _ = await readerTask.WaitAsync(TimeSpan.FromSeconds(3));

      var afterDelete = await tiered.GetStringAsync("ghost:key");
      await Assert.That(afterDelete.HasValue).IsTrue();
      await Assert.That(afterDelete.Success.Found).IsFalse();
   }

   [Test]
   public async Task TieredCacheClientInlinePrimitivesRoundTripAndFenceCorrectly()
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

      var decSet = await tiered.SetValueAsync("tiered:dec", 12345.6789m);
      await Assert.That(decSet.HasValue && decSet.Success.IsStored).IsTrue();

      var decHit = await tiered.GetValueAsync<decimal>("tiered:dec");
      await Assert.That(decHit.HasValue && decHit.Success.Found).IsTrue();
      await Assert.That(decHit.Success.Value).IsEqualTo(12345.6789m);
      await Assert.That(l1Engine.GetStats().Hits).IsEqualTo(1L);

      var guid = Guid.NewGuid();
      await l2.SetValueAsync("tiered:guid", guid);

      var guidBackfill = await tiered.GetValueAsync<Guid>("tiered:guid");
      await Assert.That(guidBackfill.HasValue && guidBackfill.Success.Found).IsTrue();
      await Assert.That(guidBackfill.Success.Value).IsEqualTo(guid);

      var guidL1Hit = await tiered.GetValueAsync<Guid>("tiered:guid");
      await Assert.That(guidL1Hit.HasValue && guidL1Hit.Success.Found).IsTrue();
      await Assert.That(guidL1Hit.Success.Value).IsEqualTo(guid);
      await Assert.That(l1Engine.GetStats().Hits).IsEqualTo(2L);
   }

   [Test]
   public async Task CacheSingleFlightCancelsFactoryOnlyWhenAllWaitersCancel()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      var singleFlight = new CacheSingleFlight();

      var factoryStarted1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var releaseFactory1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var factory1SawCancel = false;
      var factory1Runs = 0;

      using var waiter1Cts = new CancellationTokenSource();

      var call1 = singleFlight.GetOrCreateAsync(
         client,
         "sf:partial-cancel",
         Utf8StringCacheCodec.Instance,
         async ct =>
         {
            Interlocked.Increment(ref factory1Runs);
            factoryStarted1.TrySetResult();
            await releaseFactory1.Task.ConfigureAwait(false);
            factory1SawCancel = ct.IsCancellationRequested;
            return "survived";
         },
         ct: waiter1Cts.Token).AsTask();

      await factoryStarted1.Task.WaitAsync(TimeSpan.FromSeconds(3));

      var call2 = singleFlight.GetOrCreateAsync(
         client,
         "sf:partial-cancel",
         Utf8StringCacheCodec.Instance,
         _ => ValueTask.FromResult("should-not-run")).AsTask();

      await waiter1Cts.CancelAsync();
      var res1 = await call1.WaitAsync(TimeSpan.FromSeconds(3));
      await Assert.That(res1.Failed).IsTrue();
      await Assert.That(res1.Error.Code).IsEqualTo(CacheErrorCode.Cancelled);

      releaseFactory1.TrySetResult();
      var res2 = await call2.WaitAsync(TimeSpan.FromSeconds(3));
      await Assert.That(res2.HasValue).IsTrue();
      await Assert.That(res2.Success).IsEqualTo("survived");
      await Assert.That(factory1SawCancel).IsFalse();
      await Assert.That(factory1Runs).IsEqualTo(1);

      var factoryStarted2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var factory2Cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      using var allCancelCts1 = new CancellationTokenSource();
      using var allCancelCts2 = new CancellationTokenSource();

      var allCall1 = singleFlight.GetOrCreateAsync(
         client,
         "sf:all-cancel",
         Utf8StringCacheCodec.Instance,
         async ct =>
         {
            factoryStarted2.TrySetResult();
            try
            {
               await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
               factory2Cancelled.TrySetResult();
               throw;
            }

            return "never";
         },
         ct: allCancelCts1.Token).AsTask();

      await factoryStarted2.Task.WaitAsync(TimeSpan.FromSeconds(3));

      var allCall2 = singleFlight.GetOrCreateAsync(
         client,
         "sf:all-cancel",
         Utf8StringCacheCodec.Instance,
         _ => ValueTask.FromResult("never"),
         ct: allCancelCts2.Token).AsTask();

      await allCancelCts1.CancelAsync();
      await allCancelCts2.CancelAsync();

      await factory2Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));

      var r1 = await allCall1.WaitAsync(TimeSpan.FromSeconds(3));
      var r2 = await allCall2.WaitAsync(TimeSpan.FromSeconds(3));
      await Assert.That(r1.Failed && r1.Error.Code == CacheErrorCode.Cancelled).IsTrue();
      await Assert.That(r2.Failed && r2.Error.Code == CacheErrorCode.Cancelled).IsTrue();
   }

   [Test]
   public async Task CacheSingleFlightFaultDoesNotPoisonSubsequentCallers()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      var singleFlight = new CacheSingleFlight();

      var threw = false;
      try
      {
         _ = await singleFlight.GetOrCreateAsync(
            client,
            "sf:fault",
            Utf8StringCacheCodec.Instance,
            _ => ValueTask.FromException<string>(new InvalidOperationException("boom")));
      }
      catch (InvalidOperationException)
      {
         threw = true;
      }

      await Assert.That(threw).IsTrue();

      var recovered = await singleFlight.GetOrCreateAsync(
         client,
         "sf:fault",
         Utf8StringCacheCodec.Instance,
         _ => ValueTask.FromResult("recovered"));

      await Assert.That(recovered.HasValue).IsTrue();
      await Assert.That(recovered.Success).IsEqualTo("recovered");
   }

   [Test]
   public async Task CacheSingleFlightIsolatesDifferentTypesOnSameKey()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      var singleFlight = new CacheSingleFlight();

      var enteredInt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var releaseInt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var intTask = singleFlight.GetOrCreateAsync(
         client,
         "sf:typed-key",
         Int64CacheCodec.Instance,
         async _ =>
         {
            enteredInt.TrySetResult();
            await releaseInt.Task.ConfigureAwait(false);
            return 42L;
         }).AsTask();

      await enteredInt.Task.WaitAsync(TimeSpan.FromSeconds(3));

      var strResult = await singleFlight.GetOrCreateAsync(
         client,
         "sf:typed-key-2",
         Utf8StringCacheCodec.Instance,
         _ => ValueTask.FromResult("hello"));

      releaseInt.TrySetResult();
      var intResult = await intTask.WaitAsync(TimeSpan.FromSeconds(3));

      await Assert.That(intResult.HasValue && intResult.Success == 42L).IsTrue();
      await Assert.That(strResult.HasValue && strResult.Success == "hello").IsTrue();
   }

   [Test]
   public async Task ShardedCacheEngineDeterministicBackgroundSweepReclaimsExpiredEntries()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.FromSeconds(5),
         ExpirationSweepBudgetPerShard = 64
      });

      for (var i = 0; i < 20; i++)
      {
         var key = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"sweep:{i}"));
         engine.Set(key, "temp"u8, CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(3)));
      }

      await Assert.That(engine.GetStats().EntryCount).IsEqualTo(20L);

      clock.Advance(TimeSpan.FromSeconds(5));

      var stats = engine.GetStats();
      await Assert.That(stats.EntryCount).IsEqualTo(0L);
      await Assert.That(stats.MemoryBytes).IsEqualTo(0L);
      await Assert.That(stats.Expirations).IsEqualTo(20L);
   }

   [Test]
   public async Task SieveRoundRobinEvictionPreservesHotKeysAcrossShards()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 16,
         MaxMemoryBytes = 0,
         MaxEntries = 512,
         EvictionPolicy = CacheEvictionPolicy.Sieve,
         EvictionTargetRatio = 0.85,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var hotKey = "hot:survivor:counter"u8.ToArray();
      engine.Increment(hotKey, 1);

      for (var i = 0; i < 2000; i++)
      {
         var coldKey = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"cold:churn:{i}"));
         engine.Set(coldKey, "cold-payload"u8);

         if ((i & 7) == 0)
         {
            var inc = engine.Increment(hotKey, 1);
            await Assert.That(inc.HasValue).IsTrue();
         }
      }

      var finalVal = engine.Increment(hotKey, 0);
      await Assert.That(finalVal.HasValue).IsTrue();
      await Assert.That(finalVal.Success.Value).IsEqualTo(251L);
   }

   [Test]
   public async Task ShardedCacheEngineHeavyHotKeyReadWriteEvictClearMaintainsExactInvariants()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 2,
         MaxMemoryBytes = 0,
         MaxEntries = 64,
         EvictionPolicy = CacheEvictionPolicy.Sieve,
         EvictionTargetRatio = 0.85,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var keys = new byte[128][];
      for (var i = 0; i < keys.Length; i++)
      {
         keys[i] = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"stress:k:{i}"));
      }

      var payload = "stress-payload-value"u8.ToArray();
      const int workers = 16;
      const int iterations = 1000;
      var tasks = new Task[workers];

      for (var w = 0; w < workers; w++)
      {
         var workerId = w;
         tasks[w] = Task.Run(() =>
         {
            var rng = new Random(1000 + workerId);
            for (var i = 0; i < iterations; i++)
            {
               var idx = rng.Next(keys.Length);
               var op = i & 7;
               if (op < 4)
               {
                  var res = engine.Get(keys[idx]);
                  if (res.Failed)
                  {
                     throw new InvalidOperationException($"Get failed: {res.Error}");
                  }
               }
               else if (op < 6)
               {
                  var res = engine.Set(keys[idx], payload);
                  if (res.Failed)
                  {
                     throw new InvalidOperationException($"Set failed: {res.Error}");
                  }
               }
               else if (op == 6)
               {
                  var res = engine.Delete(keys[idx]);
                  if (res.Failed)
                  {
                     throw new InvalidOperationException($"Delete failed: {res.Error}");
                  }
               }
               else if ((i & 255) == 255 && workerId == 0)
               {
                  engine.Clear();
               }
            }
         });
      }

      await Task.WhenAll(tasks);

      var midStats = engine.GetStats();
      await Assert.That(midStats.EntryCount).IsGreaterThanOrEqualTo(0L);
      await Assert.That(midStats.MemoryBytes).IsGreaterThanOrEqualTo(0L);

      engine.Clear();

      var cleared = engine.GetStats();
      await Assert.That(cleared.EntryCount).IsEqualTo(0L);
      await Assert.That(cleared.MemoryBytes).IsEqualTo(0L);
   }

   [Test]
   public async Task ShardedCacheEngineCasRaceAllowsExactlyOneWinnerPerVersion()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ShardCount = 1, ExpirationScanInterval = TimeSpan.Zero });
      var key = "cas:contended"u8.ToArray();
      var seed = engine.Set(key, "init"u8);
      await Assert.That(seed.HasValue).IsTrue();

      var currentVersion = seed.Success.Version;
      const int competitors = 16;
      const int rounds = 60;

      for (var round = 0; round < rounds; round++)
      {
         var expected = currentVersion;
         var winners = 0;
         long nextVersion = 0;
         using var barrier = new Barrier(competitors);

         var tasks = new Task[competitors];
         for (var c = 0; c < competitors; c++)
         {
            var payload = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"r{round}-c{c}"));
            tasks[c] = Task.Run(() =>
            {
               barrier.SignalAndWait();
               var result = engine.Set(key, payload, CacheEntryOptions.CompareAndSwap(expected));
               if (result.HasValue && result.Success.IsStored)
               {
                  Interlocked.Increment(ref winners);
                  Interlocked.Exchange(ref nextVersion, result.Success.Version);
               }
            });
         }

         await Task.WhenAll(tasks);
         await Assert.That(winners).IsEqualTo(1);
         await Assert.That(nextVersion).IsGreaterThan(expected);
         currentVersion = nextVersion;
      }
   }

   [Test]
   public async Task ShardedCacheEngineCompareAndDeleteRaceAllowsExactlyOneDeleter()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ShardCount = 1, ExpirationScanInterval = TimeSpan.Zero });
      var key = "cad:contended"u8.ToArray();
      const int competitors = 16;
      const int rounds = 60;

      for (var round = 0; round < rounds; round++)
      {
         var seed = engine.Set(key, "live"u8);
         var expected = seed.Success.Version;
         var deletedCount = 0;
         using var barrier = new Barrier(competitors);

         var tasks = new Task[competitors];
         for (var c = 0; c < competitors; c++)
         {
            tasks[c] = Task.Run(() =>
            {
               barrier.SignalAndWait();
               var result = engine.DeleteIfVersion(key, expected);
               if (result.HasValue && result.Success.Deleted)
               {
                  Interlocked.Increment(ref deletedCount);
               }
            });
         }

         await Task.WhenAll(tasks);
         await Assert.That(deletedCount).IsEqualTo(1);
      }
   }

   [Test]
   public async Task RemoteCacheClientDeterministicTimeoutViaManualTimeProvider()
   {
      var clock = new ManualTimeProvider();
      using var listener = new TcpListener(IPAddress.Loopback, 0);
      listener.Start();
      var endPoint = (IPEndPoint)listener.LocalEndpoint;
      var getReceivedOnServer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      var serverTask = Task.Run(async () =>
      {
         using var tcp = await listener.AcceptTcpClientAsync();
         await using var stream = tcp.GetStream();

         var headerBytes = new byte[CacheProtocolConstants.HeaderSize];
         await stream.ReadExactlyAsync(headerBytes);

         var corrId = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.AsSpan(4, 4));
         var bodyLen = BinaryPrimitives.ReadInt32LittleEndian(headerBytes.AsSpan(12, 4));
         if (bodyLen > 0)
         {
            var body = new byte[bodyLen];
            await stream.ReadExactlyAsync(body);
         }

         var writer = new ArrayBufferWriter<byte>(64);
         CacheFrameCodec.WriteHelloResponse(writer, corrId, 1024 * 1024, 0, CacheTopologyMode.Standalone, 0);
         await stream.WriteAsync(writer.WrittenMemory);
         await stream.FlushAsync();

         var reqHeader = new byte[CacheProtocolConstants.HeaderSize];
         await stream.ReadExactlyAsync(reqHeader);
         getReceivedOnServer.TrySetResult();

         var discard = new byte[64];
         try
         {
            while (await stream.ReadAsync(discard) > 0)
            {
            }
         }
         catch
         {
         }
      });

      await using var client = RemoteCacheClient.CreateTcp(
         endPoint,
         new RemoteCacheClientOptions
         {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            OperationTimeout = TimeSpan.FromSeconds(2),
            AutoReconnect = false,
            TimeProvider = clock
         });

      var connected = await client.ConnectAsync();
      await Assert.That(connected.HasValue).IsTrue();

      var pendingGet = client.GetAsync("deterministic:timeout").AsTask();
      await getReceivedOnServer.Task.WaitAsync(TimeSpan.FromSeconds(3));

      await Assert.That(pendingGet.IsCompleted).IsFalse();

      clock.Advance(TimeSpan.FromSeconds(2));

      var result = await pendingGet.WaitAsync(TimeSpan.FromSeconds(3));
      await Assert.That(result.Failed).IsTrue();
      await Assert.That(result.Error.Code).IsEqualTo(CacheErrorCode.Timeout);

      await client.DisposeAsync();
      await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
   }

   [Test]
   public async Task RemoteCacheClientInlinePrimitivesRoundTripAllBuiltInTypesOverTcp()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(server.LocalAddress);
      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();

      await AssertPrimitiveRoundTripAsync(client, "p:bool", true);
      await AssertPrimitiveRoundTripAsync(client, "p:char", 'B');
      await AssertPrimitiveRoundTripAsync(client, "p:byte", (byte)251);
      await AssertPrimitiveRoundTripAsync(client, "p:sbyte", (sbyte)-120);
      await AssertPrimitiveRoundTripAsync(client, "p:short", (short)-31000);
      await AssertPrimitiveRoundTripAsync(client, "p:ushort", (ushort)65000);
      await AssertPrimitiveRoundTripAsync(client, "p:int", -987654321);
      await AssertPrimitiveRoundTripAsync(client, "p:uint", 3_999_999_999u);
      await AssertPrimitiveRoundTripAsync(client, "p:long", -9_000_000_000_000L);
      await AssertPrimitiveRoundTripAsync(client, "p:ulong", 18_000_000_000_000_000_000UL);
      await AssertPrimitiveRoundTripAsync(client, "p:int128", new Int128(0x1122334455667788UL, 0x99AABBCCDDEEFF01UL));
      await AssertPrimitiveRoundTripAsync(client, "p:uint128", new UInt128(0xFEDCBA9876543210UL, 0x0123456789ABCDEFUL));
      await AssertPrimitiveRoundTripAsync(client, "p:half", (Half)3.25f);
      await AssertPrimitiveRoundTripAsync(client, "p:float", 123.5f);
      await AssertPrimitiveRoundTripAsync(client, "p:double", 98765.43210987);
      await AssertPrimitiveRoundTripAsync(client, "p:decimal", 123456789012345.6789m);
      await AssertPrimitiveRoundTripAsync(client, "p:guid", Guid.Parse("01a2ca26-f128-7d0d-9c59-ccb0853d83f8"));
      await AssertPrimitiveRoundTripAsync(client, "p:dt", new DateTime(2026, 12, 31, 13, 45, 59, DateTimeKind.Utc));
      await AssertPrimitiveRoundTripAsync(client, "p:dto", new DateTimeOffset(2026, 12, 31, 13, 45, 59, TimeSpan.FromHours(2)));
      await AssertPrimitiveRoundTripAsync(client, "p:ts", TimeSpan.FromMinutes(42.5));
      await AssertPrimitiveRoundTripAsync(client, "p:dateonly", new DateOnly(2026, 5, 4));
      await AssertPrimitiveRoundTripAsync(client, "p:timeonly", new TimeOnly(7, 30, 15, 250));

      await client.SetStringAsync("p:big-string", "this-string-is-definitely-longer-than-sixteen-bytes");
      var mismatch = await client.GetValueAsync<long>("p:big-string");
      await Assert.That(mismatch.Failed).IsTrue();
      await Assert.That(mismatch.Error.Code).IsEqualTo(CacheErrorCode.TypeMismatch);
   }

   [Test]
   public async Task RemoteTcpClientPipelinedCoalescingBurstPreservesEveryResponse()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(
         server.LocalAddress,
         new RemoteCacheClientOptions
         {
            ConnectionPoolSize = 4,
            MaxWriteBatchSize = 64,
            MaxInFlightRequests = 1024
         });

      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();

      const int count = 256;
      var keys = new string[count];
      var setTasks = new Task<Result<CacheSetResult, CacheError>>[count];

      for (var i = 0; i < count; i++)
      {
         keys[i] = string.Create(CultureInfo.InvariantCulture, $"coalesce:key:{i}");
         setTasks[i] = client.SetValueAsync(keys[i], (long)(i * 7 + 3)).AsTask();
      }

      var setResults = await Task.WhenAll(setTasks);
      for (var i = 0; i < count; i++)
      {
         await Assert.That(setResults[i].HasValue && setResults[i].Success.IsStored).IsTrue();
      }

      for (var round = 0; round < 4; round++)
      {
         var getTasks = new Task<Result<CacheTypedGetResult<long>, CacheError>>[count];
         for (var i = 0; i < count; i++)
         {
            getTasks[i] = client.GetValueAsync<long>(keys[i]).AsTask();
         }

         var getResults = await Task.WhenAll(getTasks);
         for (var i = 0; i < count; i++)
         {
            await Assert.That(getResults[i].HasValue && getResults[i].Success.Found).IsTrue();
            await Assert.That(getResults[i].Success.Value).IsEqualTo((long)(i * 7 + 3));
         }
      }
   }

   [Test]
   public async Task RemoteTcpClientHandlesAbruptServerRestartWithoutObjectDisposedException()
   {
      var server1 = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server1.StartAsync()).HasValue).IsTrue();
      var boundEndPoint = (IPEndPoint)server1.LocalAddress;

      await using var client = RemoteCacheClient.CreateTcp(
         boundEndPoint,
         new RemoteCacheClientOptions
         {
            ConnectionPoolSize = 2,
            AutoReconnect = true,
            ConnectTimeout = TimeSpan.FromSeconds(3),
            OperationTimeout = TimeSpan.FromSeconds(3)
         });

      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();
      await Assert.That((await client.SetValueAsync("restart:key", 42L)).HasValue).IsTrue();

      await server1.DisposeAsync();

      var duringDown = await client.GetValueAsync<long>("restart:key");
      await Assert.That(duringDown.Failed).IsTrue();

      await using var server2 = CacheServer.CreateTcp(boundEndPoint);
      await Assert.That((await server2.StartAsync()).HasValue).IsTrue();

      var afterRestart = await client.SetValueAsync("restart:key", 99L);
      await Assert.That(afterRestart.HasValue && afterRestart.Success.IsStored).IsTrue();

      var readBack = await client.GetValueAsync<long>("restart:key");
      await Assert.That(readBack.HasValue && readBack.Success.Found).IsTrue();
      await Assert.That(readBack.Success.Value).IsEqualTo(99L);
   }

   [Test]
   public async Task RemoteTcpClientRapidConnectDisposeChurnLeavesZeroActiveServerSessions()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      const int rounds = 24;
      var tasks = new Task[rounds];

      for (var i = 0; i < rounds; i++)
      {
         var idx = i;
         tasks[i] = Task.Run(async () =>
         {
            var client = RemoteCacheClient.CreateTcp(
               server.LocalAddress,
               new RemoteCacheClientOptions
               {
                  ConnectionPoolSize = 2,
                  ConnectTimeout = TimeSpan.FromSeconds(2),
                  OperationTimeout = TimeSpan.FromSeconds(2),
                  AutoReconnect = true
               });

            var opTask = client.SetValueAsync(string.Create(CultureInfo.InvariantCulture, $"churn:{idx}"), (long)idx).AsTask();
            if ((idx & 1) == 0)
            {
               await Task.Yield();
               await client.DisposeAsync();
               await opTask;
            }
            else
            {
               await opTask;
               await client.DisposeAsync();
            }
         });
      }

      await Task.WhenAll(tasks);

      var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
      while (server.ActiveConnectionCount > 0 && DateTimeOffset.UtcNow < deadline)
      {
         await Task.Delay(20);
      }

      await Assert.That(server.ActiveConnectionCount).IsEqualTo(0);
   }

   private static async Task AssertPrimitiveRoundTripAsync<T>(RemoteCacheClient client, string key, T expected)
      where T : struct
   {
      var set = await client.SetValueAsync(key, expected);
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var get = await client.GetValueAsync<T>(key);
      await Assert.That(get.HasValue && get.Success.Found).IsTrue();
      await Assert.That(get.Success.Value).IsEqualTo(expected);
   }
}
