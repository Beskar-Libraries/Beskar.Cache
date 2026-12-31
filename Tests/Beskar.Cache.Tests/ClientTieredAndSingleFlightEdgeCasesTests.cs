using System.Net;
using System.Text;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Client.Routing;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Concurrency;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Server.Server;
using Beskar.Cache.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class ClientTieredAndSingleFlightEdgeCasesTests
{
   [Test]
   public async Task ClientExtensionsHandleCodecExceptionsDecodeFailuresAndKindMismatches()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);

      var encodeThrows = new ThrowingCacheCodec(throwOnEncode: true, failDecode: false);
      var setErr = await client.SetAsync("c:throw", "hello", encodeThrows);
      await Assert.That(setErr.Failed && setErr.Error.Code == CacheErrorCode.SerializationFailed).IsTrue();

      var decodeFails = new ThrowingCacheCodec(throwOnEncode: false, failDecode: true);
      await Assert.That((await client.SetAsync("c:baddec", "hello", decodeFails)).HasValue).IsTrue();
      var getErr = await client.GetAsync("c:baddec", decodeFails);
      await Assert.That(getErr.Failed && getErr.Error.Code == CacheErrorCode.SerializationFailed).IsTrue();

      var jsonCodec = new ThrowingCacheCodec(throwOnEncode: false, failDecode: false, CacheValueKind.JsonUtf8);
      await Assert.That((await client.SetStringAsync("c:str", "plain")).HasValue).IsTrue();
      var mismatch = await client.GetAsync("c:str", jsonCodec);
      await Assert.That(mismatch.Failed && mismatch.Error.Code == CacheErrorCode.TypeMismatch).IsTrue();

      var jsonMismatch = await client.GetJsonAsync("c:str", TestJsonContext.Default.TestPayload);
      await Assert.That(jsonMismatch.Failed && jsonMismatch.Error.Code == CacheErrorCode.TypeMismatch).IsTrue();

      await client.SetAsync("c:emptyjson", ReadOnlyMemory<byte>.Empty, new CacheEntryOptions { ValueKind = CacheValueKind.JsonUtf8 });
      var emptyJson = await client.GetJsonAsync("c:emptyjson", TestJsonContext.Default.TestPayload);
      await Assert.That(emptyJson.Failed && emptyJson.Error.Code == CacheErrorCode.SerializationFailed).IsTrue();

      await client.SetAsync("c:nulljson", "null"u8.ToArray(), new CacheEntryOptions { ValueKind = CacheValueKind.JsonUtf8 });
      var nullJson = await client.GetJsonAsync("c:nulljson", TestJsonContext.Default.TestPayload);
      await Assert.That(nullJson.Failed && nullJson.Error.Code == CacheErrorCode.SerializationFailed).IsTrue();

      await client.SetAsync("c:malformedjson", "{not-valid"u8.ToArray(), new CacheEntryOptions { ValueKind = CacheValueKind.JsonUtf8 });
      var badJson = await client.GetJsonAsync("c:malformedjson", TestJsonContext.Default.TestPayload);
      await Assert.That(badJson.Failed && badJson.Error.Code == CacheErrorCode.SerializationFailed).IsTrue();
   }

   [Test]
   public async Task ClientExtensionsGetOrCreateAndGetOrCreateJsonSkipFactoryOnHitAndCacheOnMiss()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);

      var runs = 0;
      var first = await client.GetOrCreateAsync(
         "goc:1",
         Utf8StringCacheCodec.Instance,
         _ =>
         {
            runs++;
            return ValueTask.FromResult("computed");
         });
      var second = await client.GetOrCreateAsync(
         "goc:1",
         Utf8StringCacheCodec.Instance,
         _ =>
         {
            runs++;
            return ValueTask.FromResult("should-not-run");
         });

      await Assert.That(first.HasValue && first.Success == "computed").IsTrue();
      await Assert.That(second.HasValue && second.Success == "computed").IsTrue();
      await Assert.That(runs).IsEqualTo(1);

      var jsonRuns = 0;
      var j1 = await client.GetOrCreateJsonAsync(
         "goc:json",
         TestJsonContext.Default.TestPayload,
         _ =>
         {
            jsonRuns++;
            return ValueTask.FromResult(new TestPayload("id1", 5, ["x"]));
         });
      var j2 = await client.GetOrCreateJsonAsync(
         "goc:json",
         TestJsonContext.Default.TestPayload,
         _ =>
         {
            jsonRuns++;
            return ValueTask.FromResult(new TestPayload("id2", 9, ["y"]));
         });

      await Assert.That(j1.HasValue && j1.Success.Id == "id1").IsTrue();
      await Assert.That(j2.HasValue && j2.Success.Id == "id1").IsTrue();
      await Assert.That(jsonRuns).IsEqualTo(1);
   }

   [Test]
   public async Task InMemoryClientMemoryKeyOverloadsWorkAcrossGetSetExistsDelete()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);

      ReadOnlyMemory<byte> key = "mem:key:1"u8.ToArray();
      ReadOnlyMemory<byte> val = "mem:val:1"u8.ToArray();

      var set = await client.SetAsync(key, val);
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var exists = await client.ExistsAsync(key);
      await Assert.That(exists.HasValue && exists.Success.Exists).IsTrue();

      var get = await client.GetAsync(key);
      await Assert.That(get.HasValue && get.Success.Found && get.Success.Value.Span.SequenceEqual(val.Span)).IsTrue();

      var del = await client.DeleteAsync(key);
      await Assert.That(del.HasValue && del.Success).IsTrue();
      await Assert.That((await client.ExistsAsync(key)).Success.Exists).IsFalse();
   }

   [Test]
   public async Task TieredClientPopulateLocalOnWriteFalseInvalidatesStaleL1WithoutWriting()
   {
      var clock = new ManualTimeProvider();
      using var l1Engine = new ShardedCacheEngine(new CacheEngineOptions { TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });
      using var l2Engine = new ShardedCacheEngine(new CacheEngineOptions { TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });
      await using var l1 = new InMemoryCacheClient(l1Engine, ownsEngine: false);
      await using var l2 = new InMemoryCacheClient(l2Engine, ownsEngine: false);

      await l1.SetStringAsync("k", "stale-l1");
      await l2.SetStringAsync("k", "stale-l2");

      await using var tiered = new TieredCacheClient(
         l1,
         l2,
         new TieredCacheOptions
         {
            PopulateLocalOnWrite = false,
            TimeProvider = clock,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false
         });

      var updated = await tiered.SetStringAsync("k", "fresh-l2");
      await Assert.That(updated.HasValue && updated.Success.IsStored).IsTrue();
      await Assert.That((await l1.ExistsAsync("k")).Success.Exists).IsFalse();

      var read = await tiered.GetStringAsync("k");
      await Assert.That(read.HasValue && read.Success.Found && read.Success.Value == "fresh-l2").IsTrue();
      await Assert.That((await l1.ExistsAsync("k")).Success.Exists).IsTrue();
   }

   [Test]
   public async Task TieredClientCapsL1TtlToShorterOfRemainingL2AndMaxLocalTtl()
   {
      var clock = new ManualTimeProvider();
      using var l1Engine = new ShardedCacheEngine(new CacheEngineOptions { TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });
      using var l2Engine = new ShardedCacheEngine(new CacheEngineOptions { TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });
      await using var l1 = new InMemoryCacheClient(l1Engine, ownsEngine: false);
      await using var l2 = new InMemoryCacheClient(l2Engine, ownsEngine: false);

      await l2.SetStringAsync("short", "val", CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(5)));
      await l2.SetStringAsync("long", "val", CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(120)));

      await using var tiered = new TieredCacheClient(
         l1,
         l2,
         new TieredCacheOptions
         {
            MaxLocalTimeToLive = TimeSpan.FromSeconds(30),
            TimeProvider = clock,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false
         });

      await tiered.GetStringAsync("short");
      await tiered.GetStringAsync("long");

      clock.Advance(TimeSpan.FromSeconds(6));
      await Assert.That((await l1.GetStringAsync("short")).Success.Found).IsFalse();
      await Assert.That((await l1.GetStringAsync("long")).Success.Found).IsTrue();

      clock.Advance(TimeSpan.FromSeconds(25));
      await Assert.That((await l1.GetStringAsync("long")).Success.Found).IsFalse();
      await Assert.That((await l2.GetStringAsync("long")).Success.Found).IsTrue();
   }

   [Test]
   public async Task TieredClientMutationsGetManyTouchAndClearMaintainL1L2Coherence()
   {
      var clock = new ManualTimeProvider();
      using var l1Engine = new ShardedCacheEngine(new CacheEngineOptions { TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });
      using var l2Engine = new ShardedCacheEngine(new CacheEngineOptions { TimeProvider = clock, ExpirationScanInterval = TimeSpan.Zero });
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

      await tiered.SetStringAsync("a", "1");
      await l2.SetStringAsync("b", "2");

      var batch = await tiered.GetManyAsync(["a", "b", "c"]);
      await Assert.That(batch.HasValue && batch.Success.Count == 3).IsTrue();
      await Assert.That(batch.Success[0].Found && Encoding.UTF8.GetString(batch.Success[0].Value.Span) == "1").IsTrue();
      await Assert.That(batch.Success[1].Found && Encoding.UTF8.GetString(batch.Success[1].Value.Span) == "2").IsTrue();
      await Assert.That(batch.Success[2].Found).IsFalse();
      await Assert.That((await l1.ExistsAsync("b")).Success.Exists).IsTrue();

      var inc = await tiered.IncrementAsync("cnt", 5);
      await Assert.That(inc.HasValue && inc.Success.Value == 5).IsTrue();

      var dec = await tiered.AddNumberAsync("bal", 12.50m);
      await Assert.That(dec.HasValue && dec.Success.Value == 12.50m).IsTrue();

      var touch = await tiered.TouchAsync("a", TimeSpan.FromMinutes(2));
      await Assert.That(touch.HasValue && touch.Success.Found).IsTrue();

      var delMany = await tiered.DeleteManyAsync(["a", "b", "missing"]);
      await Assert.That(delMany.HasValue && delMany.Success == 2).IsTrue();
      await Assert.That((await l1.ExistsAsync("a")).Success.Exists).IsFalse();
      await Assert.That((await l1.ExistsAsync("b")).Success.Exists).IsFalse();

      var ping = await tiered.PingAsync();
      await Assert.That(ping.HasValue).IsTrue();

      var stats = await tiered.GetStatsAsync();
      await Assert.That(stats.HasValue).IsTrue();

      var cleared = await tiered.ClearAsync();
      await Assert.That(cleared.HasValue).IsTrue();
      await Assert.That(l1Engine.GetStats().EntryCount).IsEqualTo(0L);
      await Assert.That(l2Engine.GetStats().EntryCount).IsEqualTo(0L);
   }

   [Test]
   [Arguments(true, true)]
   [Arguments(true, false)]
   [Arguments(false, true)]
   [Arguments(false, false)]
   public async Task TieredClientDisposalRespectsOwnershipFlags(bool disposeLocal, bool disposeRemote)
   {
      using var l1Engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      using var l2Engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var l1 = new InMemoryCacheClient(l1Engine, ownsEngine: false);
      await using var l2 = new InMemoryCacheClient(l2Engine, ownsEngine: false);

      var tiered = new TieredCacheClient(
         l1,
         l2,
         new TieredCacheOptions
         {
            DisposeLocalOnDispose = disposeLocal,
            DisposeRemoteOnDispose = disposeRemote
         });

      await tiered.DisposeAsync();
      await tiered.DisposeAsync();

      var l1Ping = await l1.PingAsync();
      var l2Ping = await l2.PingAsync();

      await Assert.That(l1Ping.Failed && l1Ping.Error.Code == CacheErrorCode.Disposed).IsEqualTo(disposeLocal);
      await Assert.That(l2Ping.Failed && l2Ping.Error.Code == CacheErrorCode.Disposed).IsEqualTo(disposeRemote);
   }

   [Test]
   public async Task TieredClientDisposedFailsClosedAcrossAllOperations()
   {
      using var l1Engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      using var l2Engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var l1 = new InMemoryCacheClient(l1Engine, ownsEngine: false);
      await using var l2 = new InMemoryCacheClient(l2Engine, ownsEngine: false);

      var tiered = new TieredCacheClient(l1, l2, new TieredCacheOptions { DisposeLocalOnDispose = false, DisposeRemoteOnDispose = false });
      await tiered.DisposeAsync();

      var keyBytes = "k"u8.ToArray();
      var valBytes = "v"u8.ToArray();
      CachePrimitiveCodec.TryEncode(1L, out var delta);

      await Assert.That((await tiered.GetAsync("k")).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.GetAsync(keyBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.GetPrimitiveAsync("k")).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.SetAsync("k", valBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.SetAsync(keyBytes, valBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.SetPrimitiveAsync("k", delta)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.DeleteAsync("k")).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.DeleteAsync(keyBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.DeleteIfVersionAsync("k", 1)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.ExistsAsync("k")).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.ExistsAsync(keyBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.TouchAsync("k", TimeSpan.FromSeconds(5))).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.IncrementAsync("k", 1)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.AddNumberAsync("k", delta)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.GetManyAsync(["k"])).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.DeleteManyAsync(["k"])).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.GetStatsAsync()).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.ClearAsync()).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await tiered.PingAsync()).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
   }

   [Test]
   public async Task SingleFlightHandlesPreCancelledTokenAndExistingCacheHitWithoutRunningFactory()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      var sf = new CacheSingleFlight();

      var factoryCalls = 0;
      using var preCancelled = new CancellationTokenSource();
      await preCancelled.CancelAsync();

      var cancelledRes = await sf.GetOrCreateAsync(
         client,
         "sf:precancel",
         Utf8StringCacheCodec.Instance,
         _ =>
         {
            factoryCalls++;
            return ValueTask.FromResult("never");
         },
         ct: preCancelled.Token);

      await Assert.That(cancelledRes.Failed && cancelledRes.Error.Code == CacheErrorCode.Cancelled).IsTrue();
      await Assert.That(factoryCalls).IsEqualTo(0);

      await client.SetStringAsync("sf:warm", "cached-hit");
      var warmRes = await sf.GetOrCreateAsync(
         client,
         "sf:warm",
         Utf8StringCacheCodec.Instance,
         _ =>
         {
            factoryCalls++;
            return ValueTask.FromResult("never");
         });

      await Assert.That(warmRes.HasValue && warmRes.Success == "cached-hit").IsTrue();
      await Assert.That(factoryCalls).IsEqualTo(0);
   }

   [Test]
   public async Task SingleFlightThreeWaitersSurviveTwoCancellingWhileOneRemains()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      var sf = new CacheSingleFlight();

      var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var runs = 0;

      using var cts1 = new CancellationTokenSource();
      using var cts2 = new CancellationTokenSource();

      var t1 = sf.GetOrCreateAsync(
         client,
         "sf:3way",
         Utf8StringCacheCodec.Instance,
         async ct =>
         {
            Interlocked.Increment(ref runs);
            entered.TrySetResult();
            await release.Task.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return "winner";
         },
         ct: cts1.Token).AsTask();

      await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

      var t2 = sf.GetOrCreateAsync(client, "sf:3way", Utf8StringCacheCodec.Instance, _ => ValueTask.FromResult("nope"), ct: cts2.Token).AsTask();
      var t3 = sf.GetOrCreateAsync(client, "sf:3way", Utf8StringCacheCodec.Instance, _ => ValueTask.FromResult("nope")).AsTask();

      await cts1.CancelAsync();
      await cts2.CancelAsync();

      var r1 = await t1.WaitAsync(TimeSpan.FromSeconds(3));
      var r2 = await t2.WaitAsync(TimeSpan.FromSeconds(3));
      await Assert.That(r1.Failed && r1.Error.Code == CacheErrorCode.Cancelled).IsTrue();
      await Assert.That(r2.Failed && r2.Error.Code == CacheErrorCode.Cancelled).IsTrue();

      release.TrySetResult();
      var r3 = await t3.WaitAsync(TimeSpan.FromSeconds(3));
      await Assert.That(r3.HasValue && r3.Success == "winner").IsTrue();
      await Assert.That(runs).IsEqualTo(1);
   }

   [Test]
   public async Task RemoteClientAutoReconnectFalseLifecycleAndLocalValidationGuards()
   {
      var addr = $"remote-edge-{Guid.NewGuid():N}";
      await using var server = CacheServer.CreateMemory(addr);
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateMemory(
         addr,
         new RemoteCacheClientOptions
         {
            AutoReconnect = false,
            MaxKeyLengthBytes = 16
         });

      var beforeConnect = await client.GetAsync("k");
      await Assert.That(beforeConnect.Failed && beforeConnect.Error.Code == CacheErrorCode.NotConnected).IsTrue();

      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();
      await Assert.That(client.IsConnected).IsTrue();

      var emptyKey = await client.GetAsync(string.Empty);
      await Assert.That(emptyKey.Failed && emptyKey.Error.Code == CacheErrorCode.InvalidKey).IsTrue();

      var tooLong = await client.SetStringAsync(new string('x', 17), "val");
      await Assert.That(tooLong.Failed && tooLong.Error.Code == CacheErrorCode.KeyTooLong).IsTrue();

      await client.DisconnectAsync();
      var afterDisconnect = await client.PingAsync();
      await Assert.That(afterDisconnect.Failed && afterDisconnect.Error.Code == CacheErrorCode.NotConnected).IsTrue();
   }

   [Test]
   public async Task RemoteClientDisposedFailsClosedAcrossAllOperations()
   {
      var addr = $"remote-disposed-{Guid.NewGuid():N}";
      await using var server = CacheServer.CreateMemory(addr);
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      var client = RemoteCacheClient.CreateMemory(addr);
      await client.DisposeAsync();
      await client.DisposeAsync();

      var keyBytes = "k"u8.ToArray();
      var valBytes = "v"u8.ToArray();
      CachePrimitiveCodec.TryEncode(1L, out var delta);

      await Assert.That((await client.ConnectAsync()).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.GetAsync("k")).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.GetAsync(keyBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.GetPrimitiveAsync("k")).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.SetAsync("k", valBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.SetAsync(keyBytes, valBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.SetPrimitiveAsync("k", delta)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.DeleteAsync("k")).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.DeleteAsync(keyBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.DeleteIfVersionAsync("k", 1)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.ExistsAsync("k")).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.ExistsAsync(keyBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.TouchAsync("k", TimeSpan.FromSeconds(5))).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.IncrementAsync("k", 1)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.AddNumberAsync("k", delta)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.GetManyAsync(["k"])).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.DeleteManyAsync(["k"])).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.GetStatsAsync()).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.ClearAsync()).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.PingAsync()).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
   }

   [Test]
   [Arguments((ushort)0)]
   [Arguments((ushort)1)]
   [Arguments((ushort)512)]
   [Arguments((ushort)4096)]
   [Arguments((ushort)8192)]
   [Arguments((ushort)16382)]
   [Arguments((ushort)16383)]
   public async Task SingleNodeEndpointRouterResolvesConfiguredEndpointForEverySlot(ushort slot)
   {
      var ep = new IPEndPoint(IPAddress.Loopback, 6380);
      var router = new SingleNodeEndpointRouter(ep);

      await Assert.That(router.ResolveEndPoint(slot)).IsEqualTo(ep);
      await Assert.That(router.ResolveControlEndPoint()).IsEqualTo(ep);
      await Assert.That(router.TopologyMode).IsEqualTo(CacheTopologyMode.Standalone);
      await Assert.That(router.ResolvePoolLane(slot, 1)).IsEqualTo(0);
      await Assert.That(router.ResolvePoolLane(slot, 4)).IsEqualTo(slot % 4);
   }
}
