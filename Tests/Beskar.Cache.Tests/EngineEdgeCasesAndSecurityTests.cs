using System.Globalization;
using System.Text;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class EngineEdgeCasesAndSecurityTests
{
   [Test]
   [Arguments(1, 1)]
   [Arguments(2, 2)]
   [Arguments(3, 4)]
   [Arguments(5, 8)]
   [Arguments(16, 16)]
   [Arguments(17, 32)]
   [Arguments(33, 64)]
   [Arguments(513, 1024)]
   [Arguments(1024, 1024)]
   public async Task EngineNormalizesShardCountToPowerOfTwo(int requested, int expected)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = requested,
         ExpirationScanInterval = TimeSpan.Zero
      });

      await Assert.That(engine.ShardCount).IsEqualTo(expected);
   }

   [Test]
   public async Task EngineRejectsEmptyAndOversizedKeysAndOversizedValues()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         MaxKeyLengthBytes = 16,
         MaxValueLengthBytes = 32,
         ExpirationScanInterval = TimeSpan.Zero
      });

      await Assert.That(engine.Get([]).Error.Code).IsEqualTo(CacheErrorCode.InvalidKey);
      await Assert.That(engine.Set([], "a"u8).Error.Code).IsEqualTo(CacheErrorCode.InvalidKey);
      await Assert.That(engine.Delete([]).Error.Code).IsEqualTo(CacheErrorCode.InvalidKey);
      await Assert.That(engine.DeleteIfVersion([], 1).Error.Code).IsEqualTo(CacheErrorCode.InvalidKey);
      await Assert.That(engine.Exists([]).Error.Code).IsEqualTo(CacheErrorCode.InvalidKey);
      await Assert.That(engine.Touch([], TimeSpan.FromSeconds(5)).Error.Code).IsEqualTo(CacheErrorCode.InvalidKey);
      await Assert.That(engine.Increment([], 1).Error.Code).IsEqualTo(CacheErrorCode.InvalidKey);

      CachePrimitiveCodec.TryEncode(1L, out var delta);
      await Assert.That(engine.AddNumber([], delta).Error.Code).IsEqualTo(CacheErrorCode.InvalidKey);
      await Assert.That(engine.GetPrimitive([]).Error.Code).IsEqualTo(CacheErrorCode.InvalidKey);
      await Assert.That(engine.SetPrimitive([], delta).Error.Code).IsEqualTo(CacheErrorCode.InvalidKey);

      var exactKey = new byte[16];
      Array.Fill(exactKey, (byte)'k');
      var overKey = new byte[17];
      Array.Fill(overKey, (byte)'k');

      var exactVal = new byte[32];
      var overVal = new byte[33];

      await Assert.That(engine.Set(exactKey, exactVal).HasValue).IsTrue();
      await Assert.That(engine.Set(exactKey, []).HasValue).IsTrue();
      await Assert.That(engine.Get(exactKey).Success.Value.Length).IsEqualTo(0);

      await Assert.That(engine.Set(overKey, "a"u8).Error.Code).IsEqualTo(CacheErrorCode.KeyTooLong);
      await Assert.That(engine.Get(overKey).Error.Code).IsEqualTo(CacheErrorCode.KeyTooLong);
      await Assert.That(engine.Exists(overKey).Error.Code).IsEqualTo(CacheErrorCode.KeyTooLong);
      await Assert.That(engine.Delete(overKey).Error.Code).IsEqualTo(CacheErrorCode.KeyTooLong);
      await Assert.That(engine.Set(exactKey, overVal).Error.Code).IsEqualTo(CacheErrorCode.ValueTooLarge);
   }

   [Test]
   [Arguments(0)]
   [Arguments(-1)]
   [Arguments(-1000)]
   public async Task EngineRejectsNonPositiveTtlAndSlidingDurations(long ticks)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      var badSpan = TimeSpan.FromTicks(ticks);

      var badTtl = engine.Set("k"u8, "v"u8, new CacheEntryOptions { TimeToLive = badSpan });
      await Assert.That(badTtl.Failed && badTtl.Error.Code == CacheErrorCode.InvalidTtl).IsTrue();

      var badSlide = engine.Set("k"u8, "v"u8, new CacheEntryOptions { SlidingExpiration = badSpan });
      await Assert.That(badSlide.Failed && badSlide.Error.Code == CacheErrorCode.InvalidTtl).IsTrue();

      await Assert.That(engine.Set("k"u8, "v"u8).HasValue).IsTrue();

      var badTouchTtl = engine.Touch("k"u8, badSpan);
      await Assert.That(badTouchTtl.Failed && badTouchTtl.Error.Code == CacheErrorCode.InvalidTtl).IsTrue();

      var badTouchSlide = engine.Touch("k"u8, null, badSpan);
      await Assert.That(badTouchSlide.Failed && badTouchSlide.Error.Code == CacheErrorCode.InvalidTtl).IsTrue();

      var badIncTtl = engine.Increment("cnt"u8, 1, badSpan);
      await Assert.That(badIncTtl.Failed && badIncTtl.Error.Code == CacheErrorCode.InvalidTtl).IsTrue();

      CachePrimitiveCodec.TryEncode(1L, out var delta);
      var badAddTtl = engine.AddNumber("num"u8, delta, badSpan);
      await Assert.That(badAddTtl.Failed && badAddTtl.Error.Code == CacheErrorCode.InvalidTtl).IsTrue();
   }

   [Test]
   public async Task EngineHandlesMaxValueTtlWithoutDateTimeTickOverflow()
   {
      var clock = new ManualTimeProvider(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var res = engine.Set("huge:ttl"u8, "alive"u8, CacheEntryOptions.WithTtl(TimeSpan.MaxValue));
      await Assert.That(res.HasValue && res.Success.IsStored).IsTrue();

      var get = engine.Get("huge:ttl"u8);
      await Assert.That(get.HasValue && get.Success.Found).IsTrue();
      await Assert.That(get.Success.ExpiresAtUtcTicks).IsEqualTo(DateTimeOffset.MaxValue.UtcTicks);
   }

   [Test]
   public async Task EngineExactExpirationTickBoundaryAndExpiredKeySemantics()
   {
      var clock = new ManualTimeProvider(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var key = "exp:boundary"u8.ToArray();
      var set = engine.Set(key, "v1"u8, CacheEntryOptions.WithTtl(TimeSpan.FromTicks(100)));
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();
      var oldVersion = set.Success.Version;

      clock.Advance(TimeSpan.FromTicks(99));
      await Assert.That(engine.Exists(key).Success.Exists).IsTrue();
      await Assert.That(engine.Get(key).Success.Found).IsTrue();

      clock.Advance(TimeSpan.FromTicks(1));
      await Assert.That(engine.Exists(key).Success.Exists).IsFalse();
      await Assert.That(engine.Touch(key, TimeSpan.FromSeconds(10)).Success.Found).IsFalse();
      await Assert.That(engine.Delete(key).Success).IsFalse();

      var set2 = engine.Set(key, "v2"u8, CacheEntryOptions.WithTtl(TimeSpan.FromTicks(50)));
      clock.Advance(TimeSpan.FromTicks(50));
      var cad = engine.DeleteIfVersion(key, set2.Success.Version);
      await Assert.That(cad.HasValue && !cad.Success.Deleted && !cad.Success.ConditionNotMet).IsTrue();

      var set3 = engine.Set(key, "v3"u8, CacheEntryOptions.WithTtl(TimeSpan.FromTicks(50)));
      clock.Advance(TimeSpan.FromTicks(50));
      var ifExists = engine.Set(key, "v4"u8, CacheEntryOptions.IfExists());
      await Assert.That(ifExists.HasValue && ifExists.Success.Status == CacheWriteStatus.ConditionNotMet).IsTrue();

      var cas = engine.Set(key, "v4"u8, CacheEntryOptions.CompareAndSwap(set3.Success.Version));
      await Assert.That(cas.HasValue && cas.Success.Status == CacheWriteStatus.ConditionNotMet).IsTrue();

      var set4 = engine.Set(key, "v4"u8, CacheEntryOptions.WithTtl(TimeSpan.FromTicks(50)));
      clock.Advance(TimeSpan.FromTicks(50));
      var ifNotExists = engine.Set(key, "recreated"u8, CacheEntryOptions.IfNotExists());
      await Assert.That(ifNotExists.HasValue && ifNotExists.Success.IsStored).IsTrue();
      await Assert.That(ifNotExists.Success.Version).IsGreaterThan(oldVersion);

      var set5 = engine.Set("exp:cnt"u8, "not-a-counter"u8, CacheEntryOptions.WithTtl(TimeSpan.FromTicks(10)));
      await Assert.That(set5.HasValue).IsTrue();
      clock.Advance(TimeSpan.FromTicks(10));
      var freshInc = engine.Increment("exp:cnt"u8, 7);
      await Assert.That(freshInc.HasValue && freshInc.Success.Value == 7L).IsTrue();
   }

   [Test]
   public async Task EngineOverwritesAcrossInlineAndHeapKindsMaintainExactMemoryAccounting()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 2,
         MaxMemoryBytes = 1024 * 1024,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var key = "acct:key"u8.ToArray();
      CachePrimitiveCodec.TryEncode(123.45m, out var decPrim);
      await Assert.That(engine.SetPrimitive(key, decPrim).HasValue).IsTrue();
      var inlineMem = engine.GetStats().MemoryBytes;
      await Assert.That(inlineMem).IsGreaterThan(0L);

      var big = new byte[4096];
      await Assert.That(engine.Set(key, big).HasValue).IsTrue();
      var bigMem = engine.GetStats().MemoryBytes;
      await Assert.That(bigMem).IsGreaterThan(inlineMem);

      var small = new byte[8];
      await Assert.That(engine.Set(key, small).HasValue).IsTrue();
      var smallMem = engine.GetStats().MemoryBytes;
      await Assert.That(smallMem).IsLessThan(bigMem);

      await Assert.That(engine.SetPrimitive(key, decPrim).HasValue).IsTrue();
      await Assert.That(engine.GetStats().MemoryBytes).IsEqualTo(inlineMem);

      await Assert.That(engine.Delete(key).Success).IsTrue();
      await Assert.That(engine.GetStats().EntryCount).IsEqualTo(0L);
      await Assert.That(engine.GetStats().MemoryBytes).IsEqualTo(0L);
   }

   [Test]
   public async Task EngineRejectsSingleEntryExceedingMaxMemoryBytesWithoutCorruptingExistingEntries()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 2,
         MaxMemoryBytes = 512,
         EvictionPolicy = CacheEvictionPolicy.Sieve,
         ExpirationScanInterval = TimeSpan.Zero
      });

      await Assert.That(engine.Set("keep"u8, "alive"u8).HasValue).IsTrue();
      var beforeStats = engine.GetStats();

      var giant = new byte[1024];
      var rejected = engine.Set("giant"u8, giant);
      await Assert.That(rejected.Failed).IsTrue();
      await Assert.That(rejected.Error.Code).IsEqualTo(CacheErrorCode.MemoryLimitExceeded);

      var afterStats = engine.GetStats();
      await Assert.That(afterStats.EntryCount).IsEqualTo(beforeStats.EntryCount);
      await Assert.That(afterStats.MemoryBytes).IsEqualTo(beforeStats.MemoryBytes);
      await Assert.That(engine.Get("keep"u8).Success.Found).IsTrue();
   }

   [Test]
   public async Task EngineRejectWritesAllowsShrinkingAndRejectsGrowingOverwriteAtCap()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 1,
         MaxMemoryBytes = 256,
         MaxEntries = 0,
         EvictionPolicy = CacheEvictionPolicy.RejectWrites,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var basePayload = new byte[128];
      await Assert.That(engine.Set("k1"u8, basePayload).HasValue).IsTrue();

      var smaller = new byte[32];
      await Assert.That(engine.Set("k1"u8, smaller).HasValue).IsTrue();

      var tooBig = new byte[240];
      var failedGrow = engine.Set("k1"u8, tooBig);
      await Assert.That(failedGrow.Failed && failedGrow.Error.Code == CacheErrorCode.MemoryLimitExceeded).IsTrue();

      var preserved = engine.Get("k1"u8);
      await Assert.That(preserved.HasValue && preserved.Success.Found && preserved.Success.Value.Length == 32).IsTrue();
   }

   [Test]
   [Arguments(0.55)]
   [Arguments(0.75)]
   [Arguments(0.95)]
   [Arguments(1.0)]
   public async Task EngineSieveHysteresisRespectsEvictionTargetRatioAcrossShards(double targetRatio)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         MaxMemoryBytes = 0,
         MaxEntries = 40,
         EvictionPolicy = CacheEvictionPolicy.Sieve,
         EvictionTargetRatio = targetRatio,
         ExpirationScanInterval = TimeSpan.Zero
      });

      for (var i = 0; i < 60; i++)
      {
         var k = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"ratio:{i}"));
         var res = engine.Set(k, "x"u8);
         await Assert.That(res.HasValue && res.Success.IsStored).IsTrue();
      }

      var stats = engine.GetStats();
      await Assert.That(stats.EntryCount).IsLessThanOrEqualTo(40L);
      await Assert.That(stats.Evictions).IsGreaterThan(0L);
   }

   [Test]
   public async Task EngineDisposedFailsClosedAcrossEverySingleMethodAndDoubleDisposeIsSafe()
   {
      var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      engine.Dispose();
      engine.Dispose();

      CachePrimitiveCodec.TryEncode(1L, out var delta);

      await Assert.That(engine.Get("k"u8).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That(engine.GetSnapshot("k"u8).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That(engine.GetPrimitive("k"u8).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That(engine.Set("k"u8, "v"u8).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That(engine.SetPrimitive("k"u8, delta).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That(engine.Delete("k"u8).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That(engine.DeleteIfVersion("k"u8, 1).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That(engine.Exists("k"u8).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That(engine.Touch("k"u8, TimeSpan.FromSeconds(1)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That(engine.Increment("k"u8, 1).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That(engine.AddNumber("k"u8, delta).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      engine.Clear();
      await Assert.That(engine.SweepExpired()).IsEqualTo(0);
   }

   [Test]
   public async Task EngineBatchOperationsHandleEmptyDuplicatesAndMixedStates()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);

      var emptyGet = await client.GetManyAsync([]);
      await Assert.That(emptyGet.HasValue && emptyGet.Success.Count == 0).IsTrue();

      var emptyDel = await client.DeleteManyAsync([]);
      await Assert.That(emptyDel.HasValue && emptyDel.Success == 0).IsTrue();

      engine.Set("live"u8, "v1"u8);
      engine.Set("exp"u8, "v2"u8, CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(5)));
      clock.Advance(TimeSpan.FromSeconds(6));

      var batch = await client.GetManyAsync(["live", "live", "exp", "missing"]);
      await Assert.That(batch.HasValue && batch.Success.Count == 4).IsTrue();
      await Assert.That(batch.Success[0].Found).IsTrue();
      await Assert.That(batch.Success[1].Found).IsTrue();
      await Assert.That(batch.Success[2].Found).IsFalse();
      await Assert.That(batch.Success[3].Found).IsFalse();

      var deleted = await client.DeleteManyAsync(["live", "live", "exp", "missing"]);
      await Assert.That(deleted.HasValue && deleted.Success == 1).IsTrue();
   }

   [Test]
   public async Task EngineIncrementOverflowAndUnderflowPreserveExistingValueAndVersion()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });

      var maxInit = engine.Increment("max:cnt"u8, long.MaxValue);
      await Assert.That(maxInit.HasValue && maxInit.Success.Value == long.MaxValue).IsTrue();

      var overflow = engine.Increment("max:cnt"u8, 1);
      await Assert.That(overflow.Failed && overflow.Error.Code == CacheErrorCode.InvalidOperation).IsTrue();

      var stillMax = engine.Increment("max:cnt"u8, 0);
      await Assert.That(stillMax.HasValue && stillMax.Success.Value == long.MaxValue).IsTrue();
      await Assert.That(stillMax.Success.Version).IsGreaterThanOrEqualTo(maxInit.Success.Version);

      var minInit = engine.Increment("min:cnt"u8, long.MinValue);
      await Assert.That(minInit.HasValue && minInit.Success.Value == long.MinValue).IsTrue();

      var underflow = engine.Increment("min:cnt"u8, -1);
      await Assert.That(underflow.Failed && underflow.Error.Code == CacheErrorCode.InvalidOperation).IsTrue();

      var stillMin = engine.Increment("min:cnt"u8, 0);
      await Assert.That(stillMin.HasValue && stillMin.Success.Value == long.MinValue).IsTrue();
   }

   [Test]
   public async Task EngineSlidingWithoutAbsoluteTtlExtendsIndefinitelyAcrossReadsAndTouch()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var key = "slide:forever"u8.ToArray();
      engine.Set(key, "ok"u8, CacheEntryOptions.WithSliding(TimeSpan.FromSeconds(10)));

      for (var i = 0; i < 10; i++)
      {
         clock.Advance(TimeSpan.FromSeconds(9));
         var hit = engine.Get(key);
         await Assert.That(hit.HasValue && hit.Success.Found).IsTrue();
      }

      clock.Advance(TimeSpan.FromSeconds(10));
      var miss = engine.Get(key);
      await Assert.That(miss.HasValue && !miss.Success.Found).IsTrue();
   }
}
