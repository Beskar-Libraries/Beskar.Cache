using System.Globalization;
using System.Text;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class ShardedCacheEngineTests
{
   [Test]
   public async Task SetAndGetRoundTripBinaryPayload()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 8,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var key = "user:100"u8.ToArray();
      var payload = "hello-beskar-cache"u8.ToArray();

      var setResult = engine.Set(key, payload);
      await Assert.That(setResult.HasValue).IsTrue();
      await Assert.That(setResult.Success.IsStored).IsTrue();
      await Assert.That(setResult.Success.Version).IsGreaterThan(0L);

      var getResult = engine.Get(key);
      await Assert.That(getResult.HasValue).IsTrue();
      await Assert.That(getResult.Success.Found).IsTrue();
      await Assert.That(getResult.Success.Version).IsEqualTo(setResult.Success.Version);
      await Assert.That(getResult.Success.Value.Span.SequenceEqual(payload)).IsTrue();
   }

   [Test]
   public async Task AbsoluteExpirationExpiresDeterministically()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var key = "ttl:item"u8.ToArray();
      engine.Set(key, "alive"u8, CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(10)));

      clock.Advance(TimeSpan.FromSeconds(9));
      var beforeExpiry = engine.Get(key);
      await Assert.That(beforeExpiry.HasValue && beforeExpiry.Success.Found).IsTrue();

      clock.Advance(TimeSpan.FromSeconds(1));
      var afterExpiry = engine.Get(key);
      await Assert.That(afterExpiry.HasValue).IsTrue();
      await Assert.That(afterExpiry.Success.Found).IsFalse();

      var stats = engine.GetStats();
      await Assert.That(stats.EntryCount).IsEqualTo(0L);
      await Assert.That(stats.MemoryBytes).IsEqualTo(0L);
      await Assert.That(stats.Expirations).IsEqualTo(1L);
   }

   [Test]
   public async Task SlidingExpirationExtendsUntilAbsoluteCap()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var key = "sliding:item"u8.ToArray();
      engine.Set(
         key,
         "value"u8,
         CacheEntryOptions.WithSliding(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(12)));

      clock.Advance(TimeSpan.FromSeconds(4));
      var hit1 = engine.Get(key);
      await Assert.That(hit1.HasValue && hit1.Success.Found).IsTrue();

      clock.Advance(TimeSpan.FromSeconds(4));
      var hit2 = engine.Get(key);
      await Assert.That(hit2.HasValue && hit2.Success.Found).IsTrue();

      clock.Advance(TimeSpan.FromSeconds(4));
      var missAtCap = engine.Get(key);
      await Assert.That(missAtCap.HasValue && !missAtCap.Success.Found).IsTrue();
   }

   [Test]
   public async Task TouchRefreshesAndClearsExpiration()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var key = "touch:key"u8.ToArray();
      engine.Set(key, "payload"u8, CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(5)));

      clock.Advance(TimeSpan.FromSeconds(4));
      var touched = engine.Touch(key, TimeSpan.FromSeconds(30));
      await Assert.That(touched.HasValue && touched.Success.Found).IsTrue();

      clock.Advance(TimeSpan.FromSeconds(10));
      var stillAlive = engine.Get(key);
      await Assert.That(stillAlive.HasValue && stillAlive.Success.Found).IsTrue();

      var persisted = engine.Touch(key, null, null);
      await Assert.That(persisted.HasValue && persisted.Success.Found).IsTrue();
      await Assert.That(persisted.Success.ExpiresAtUtcTicks).IsEqualTo(0L);

      clock.Advance(TimeSpan.FromDays(365));
      var foreverAlive = engine.Get(key);
      await Assert.That(foreverAlive.HasValue && foreverAlive.Success.Found).IsTrue();
   }

   [Test]
   public async Task ConditionalSetIfNotExistsAndIfExists()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var key = "cond:key"u8.ToArray();

      var updateMissing = engine.Set(key, "v1"u8, CacheEntryOptions.IfExists());
      await Assert.That(updateMissing.HasValue).IsTrue();
      await Assert.That(updateMissing.Success.Status).IsEqualTo(CacheWriteStatus.ConditionNotMet);

      var createFirst = engine.Set(key, "v1"u8, CacheEntryOptions.IfNotExists());
      await Assert.That(createFirst.HasValue && createFirst.Success.IsStored).IsTrue();

      var createDuplicate = engine.Set(key, "v2"u8, CacheEntryOptions.IfNotExists());
      await Assert.That(createDuplicate.HasValue).IsTrue();
      await Assert.That(createDuplicate.Success.Status).IsEqualTo(CacheWriteStatus.ConditionNotMet);

      var updateExisting = engine.Set(key, "v2"u8, CacheEntryOptions.IfExists());
      await Assert.That(updateExisting.HasValue && updateExisting.Success.IsStored).IsTrue();

      var read = engine.Get(key);
      await Assert.That(read.HasValue && read.Success.Found).IsTrue();
      await Assert.That(Encoding.UTF8.GetString(read.Success.Value.Span)).IsEqualTo("v2");
   }

   [Test]
   public async Task CompareAndSwapEnforcesMonotonicVersion()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var key = "cas:key"u8.ToArray();
      var initial = engine.Set(key, "v1"u8);
      await Assert.That(initial.HasValue).IsTrue();

      var wrongVersion = engine.Set(key, "stale"u8, CacheEntryOptions.CompareAndSwap(initial.Success.Version + 10));
      await Assert.That(wrongVersion.HasValue).IsTrue();
      await Assert.That(wrongVersion.Success.Status).IsEqualTo(CacheWriteStatus.ConditionNotMet);

      var rightVersion = engine.Set(key, "v2"u8, CacheEntryOptions.CompareAndSwap(initial.Success.Version));
      await Assert.That(rightVersion.HasValue && rightVersion.Success.IsStored).IsTrue();
      await Assert.That(rightVersion.Success.Version).IsGreaterThan(initial.Success.Version);
   }

   [Test]
   public async Task AtomicIncrementAndDecrementPreserveCounters()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var key = "counter:hits"u8.ToArray();

      var inc1 = engine.Increment(key, 5);
      var inc2 = engine.Increment(key, 10);
      var dec1 = engine.Increment(key, -3);

      await Assert.That(inc1.HasValue && inc1.Success.Value == 5).IsTrue();
      await Assert.That(inc2.HasValue && inc2.Success.Value == 15).IsTrue();
      await Assert.That(dec1.HasValue && dec1.Success.Value == 12).IsTrue();

      var raw = engine.Get(key);
      await Assert.That(raw.HasValue && raw.Success.Found).IsTrue();
      await Assert.That(raw.Success.Value.Length).IsEqualTo(sizeof(long));
   }

   [Test]
   public async Task IncrementRejectsNonEightByteBinaryValue()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var key = "not:a:counter"u8.ToArray();
      engine.Set(key, "text"u8);

      var inc = engine.Increment(key, 1);
      await Assert.That(inc.Failed).IsTrue();
      await Assert.That(inc.Error.Code).IsEqualTo(CacheErrorCode.TypeMismatch);
   }

   [Test]
   public async Task SieveEvictsUnvisitedColdEntriesFirst()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 1,
         MaxMemoryBytes = 0,
         MaxEntries = 3,
         EvictionPolicy = CacheEvictionPolicy.Sieve,
         ExpirationScanInterval = TimeSpan.Zero
      });

      engine.Set("k1"u8, "1"u8);
      engine.Set("k2"u8, "2"u8);
      engine.Set("k3"u8, "3"u8);

      _ = engine.Get("k1"u8);

      engine.Set("k4"u8, "4"u8);

      await Assert.That(engine.Get("k2"u8).Success.Found).IsFalse();
      await Assert.That(engine.Get("k1"u8).Success.Found).IsTrue();
      await Assert.That(engine.Get("k3"u8).Success.Found).IsTrue();
      await Assert.That(engine.Get("k4"u8).Success.Found).IsTrue();
      await Assert.That(engine.GetStats().Evictions).IsEqualTo(1L);
   }

   [Test]
   public async Task RejectWritesPolicyFailsClosedUnderMemoryLimit()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         MaxMemoryBytes = 0,
         MaxEntries = 2,
         EvictionPolicy = CacheEvictionPolicy.RejectWrites,
         ExpirationScanInterval = TimeSpan.Zero
      });

      await Assert.That(engine.Set("a"u8, "1"u8).HasValue).IsTrue();
      await Assert.That(engine.Set("b"u8, "2"u8).HasValue).IsTrue();

      var rejected = engine.Set("c"u8, "3"u8);
      await Assert.That(rejected.Failed).IsTrue();
      await Assert.That(rejected.Error.Code).IsEqualTo(CacheErrorCode.MemoryLimitExceeded);
      await Assert.That(engine.GetStats().Rejections).IsEqualTo(1L);
   }

   [Test]
   public async Task RejectWritesPolicyReclaimsExpiredEntryBeforeRejecting()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 1,
         MaxMemoryBytes = 0,
         MaxEntries = 1,
         EvictionPolicy = CacheEvictionPolicy.RejectWrites,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var first = engine.Set("slot"u8, "v1"u8, CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(5)));
      await Assert.That(first.HasValue).IsTrue();

      clock.Advance(TimeSpan.FromSeconds(6));

      var replacement = engine.Set("slot"u8, "v2"u8);
      await Assert.That(replacement.HasValue && replacement.Success.IsStored).IsTrue();
      await Assert.That(engine.GetStats().EntryCount).IsEqualTo(1L);
   }

   [Test]
   public async Task HighConcurrencyMultiShardStressMaintainsExactCounters()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 32,
         MaxMemoryBytes = 64 * 1024 * 1024,
         ExpirationScanInterval = TimeSpan.Zero
      });

      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);

      const int workerCount = 16;
      const int iterations = 250;

      var tasks = new Task[workerCount];
      for (var w = 0; w < workerCount; w++)
      {
         var workerId = w;
         tasks[w] = Task.Run(async () =>
         {
            for (var i = 0; i < iterations; i++)
            {
               var inc = await client.IncrementAsync("global:counter", 1);
               if (inc.Failed)
               {
                  throw new InvalidOperationException(inc.Error.ToString());
               }

               var itemKey = string.Create(CultureInfo.InvariantCulture, $"w:{workerId}:k:{i}");
               var set = await client.SetStringAsync(itemKey, "ok");
               if (set.Failed)
               {
                  throw new InvalidOperationException(set.Error.ToString());
               }
            }
         });
      }

      await Task.WhenAll(tasks);

      var finalCounter = await client.IncrementAsync("global:counter", 0);
      await Assert.That(finalCounter.HasValue).IsTrue();
      await Assert.That(finalCounter.Success.Value).IsEqualTo((long)(workerCount * iterations));

      var stats = engine.GetStats();
      await Assert.That(stats.EntryCount).IsEqualTo((long)(workerCount * iterations) + 1);
   }

   [Test]
   public async Task SweepExpiredReclaimsExpiredEntries()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 8,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      for (var i = 0; i < 20; i++)
      {
         var key = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"exp:{i}"));
         engine.Set(key, "x"u8, CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(10)));
      }

      clock.Advance(TimeSpan.FromSeconds(11));

      var removed = engine.SweepExpired();
      await Assert.That(removed).IsEqualTo(20);
      await Assert.That(engine.GetStats().EntryCount).IsEqualTo(0L);
      await Assert.That(engine.GetStats().MemoryBytes).IsEqualTo(0L);
   }

   [Test]
   public async Task NativeAotJsonCodecRoundTripsRecord()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ExpirationScanInterval = TimeSpan.Zero
      });

      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      var expected = new TestPayload("rec-1", 42, ["alpha", "beta"]);

      var set = await client.SetJsonAsync("json:1", expected, TestJsonContext.Default.TestPayload);
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var get = await client.GetJsonAsync("json:1", TestJsonContext.Default.TestPayload);
      await Assert.That(get.HasValue && get.Success.Found).IsTrue();

      var actual = get.Success.Value;
      await Assert.That(actual).IsNotNull();
      if (actual is not null)
      {
         await Assert.That(actual.Id).IsEqualTo("rec-1");
         await Assert.That(actual.Count).IsEqualTo(42);
         await Assert.That(actual.Tags.Length).IsEqualTo(2);
      }
   }
}
