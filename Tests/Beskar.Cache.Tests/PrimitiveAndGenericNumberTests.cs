using System.Net;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Contracts.Routing;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Server.Server;
using Beskar.Cache.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class PrimitiveAndGenericNumberTests
{
   [Test]
   public async Task AllDotNetPrimitivesRoundTripInMemory()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ExpirationScanInterval = TimeSpan.Zero
      });

      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      await AssertAllPrimitivesRoundTripAsync(client);
   }

   [Test]
   public async Task AllDotNetPrimitivesRoundTripOverRemoteTcp()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(server.LocalAddress);
      await AssertAllPrimitivesRoundTripAsync(client);
   }

   [Test]
   public async Task PrimitiveTypeTagMismatchFailsClosed()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(server.LocalAddress);
      var set = await client.SetValueAsync("typed:dt", DateTime.UtcNow);
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var wrongRead = await client.GetValueAsync<long>("typed:dt");
      await Assert.That(wrongRead.Failed).IsTrue();
      await Assert.That(wrongRead.Error.Code).IsEqualTo(CacheErrorCode.TypeMismatch);

      var wrongMath = await client.AddNumberAsync("typed:dt", 1L);
      await Assert.That(wrongMath.Failed).IsTrue();
      await Assert.That(wrongMath.Error.Code).IsEqualTo(CacheErrorCode.TypeMismatch);
   }

   [Test]
   public async Task AtomicGenericNumbersWorkOverEngineAndRemoteTcp()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(server.LocalAddress);

      var b1 = await client.AddNumberAsync("num:byte", (byte)10);
      var b2 = await client.AddNumberAsync("num:byte", (byte)25);
      await Assert.That(b1.HasValue && b1.Success.Value == 10).IsTrue();
      await Assert.That(b2.HasValue && b2.Success.Value == 35).IsTrue();

      var i1 = await client.AddNumberAsync("num:int", 100);
      var i2 = await client.SubtractNumberAsync("num:int", 42);
      await Assert.That(i1.HasValue && i1.Success.Value == 100).IsTrue();
      await Assert.That(i2.HasValue && i2.Success.Value == 58).IsTrue();

      var big1 = await client.AddNumberAsync("num:int128", (Int128)long.MaxValue);
      var big2 = await client.AddNumberAsync("num:int128", (Int128)1000);
      await Assert.That(big1.HasValue).IsTrue();
      await Assert.That(big2.HasValue && big2.Success.Value == (Int128)long.MaxValue + 1000).IsTrue();

      var u128 = await client.AddNumberAsync("num:uint128", (UInt128)ulong.MaxValue);
      var u128Next = await client.AddNumberAsync("num:uint128", (UInt128)5);
      await Assert.That(u128.HasValue).IsTrue();
      await Assert.That(u128Next.HasValue && u128Next.Success.Value == (UInt128)ulong.MaxValue + 5).IsTrue();

      var dec1 = await client.AddNumberAsync("num:decimal", 100.00m);
      var dec2 = await client.SubtractNumberAsync("num:decimal", 12.35m);
      await Assert.That(dec1.HasValue && dec1.Success.Value == 100.00m).IsTrue();
      await Assert.That(dec2.HasValue && dec2.Success.Value == 87.65m).IsTrue();

      var dbl1 = await client.AddNumberAsync("num:double", 1.5d);
      var dbl2 = await client.AddNumberAsync("num:double", 2.25d);
      await Assert.That(dbl1.HasValue).IsTrue();
      await Assert.That(dbl2.HasValue && Math.Abs(dbl2.Success.Value - 3.75d) < 1e-12).IsTrue();

      var half1 = await client.AddNumberAsync("num:half", (Half)2.5);
      var half2 = await client.AddNumberAsync("num:half", (Half)1.5);
      await Assert.That(half1.HasValue).IsTrue();
      await Assert.That(half2.HasValue && half2.Success.Value == (Half)4.0).IsTrue();

      var readDec = await client.GetNumberAsync<decimal>("num:decimal");
      await Assert.That(readDec.HasValue && readDec.Success.Found && readDec.Success.Value == 87.65m).IsTrue();
   }

   [Test]
   public async Task AtomicNumericOverflowAndMinValueNegationFailClosed()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(server.LocalAddress);

      await client.SetNumberAsync("ov:byte", (byte)250);
      var byteOverflow = await client.AddNumberAsync("ov:byte", (byte)10);
      await Assert.That(byteOverflow.Failed).IsTrue();
      await Assert.That(byteOverflow.Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);

      var preserved = await client.GetNumberAsync<byte>("ov:byte");
      await Assert.That(preserved.HasValue && preserved.Success.Found && preserved.Success.Value == 250).IsTrue();

      var nanResult = await client.AddNumberAsync("ov:nan", double.NaN);
      await Assert.That(nanResult.Failed).IsTrue();
      await Assert.That(nanResult.Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);

      var infResult = await client.AddNumberAsync("ov:inf", double.PositiveInfinity);
      await Assert.That(infResult.Failed).IsTrue();
      await Assert.That(infResult.Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);

      var decMinOverflow = await client.DecrementAsync("ov:decmin", long.MinValue);
      await Assert.That(decMinOverflow.Failed).IsTrue();
      await Assert.That(decMinOverflow.Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);

      var subMinOverflow = await client.SubtractNumberAsync("ov:submin", int.MinValue);
      await Assert.That(subMinOverflow.Failed).IsTrue();
      await Assert.That(subMinOverflow.Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);
   }

   [Test]
   public async Task SlotCalculatorSupportsCharSpanAndHonorsHashTags()
   {
      var s1 = CacheSlotCalculator.ComputeSlot("{tenant:42}:profile");
      var s2 = CacheSlotCalculator.ComputeSlot("{tenant:42}:credits");
      var s3 = CacheSlotCalculator.ComputeSlot("{tenant:42}:credits"u8);
      var s4 = CacheSlotCalculator.ComputeSlot("{tenant:42}:credits".AsSpan());

      await Assert.That(s1).IsEqualTo(s2);
      await Assert.That(s2).IsEqualTo(s3);
      await Assert.That(s3).IsEqualTo(s4);
      await Assert.That(s1).IsLessThan((ushort)CacheSlotCalculator.SlotCount);

      var emptyTagA = CacheSlotCalculator.ComputeSlot("{}:alpha");
      var emptyTagB = CacheSlotCalculator.ComputeSlot("{}:beta");
      await Assert.That(emptyTagA).IsNotEqualTo(emptyTagB);
   }

   [Test]
   public async Task TypedGetResultComputesRemainingTimeToLive()
   {
      var clock = new ManualTimeProvider(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      await client.SetValueAsync("ttl:typed", 77L, CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(30)));

      clock.Advance(TimeSpan.FromSeconds(10));
      var hit = await client.GetValueAsync<long>("ttl:typed");
      await Assert.That(hit.HasValue && hit.Success.Found).IsTrue();
      await Assert.That(hit.Success.HasExpiration).IsTrue();
      await Assert.That(hit.Success.ExpiresAtUtc).IsEqualTo(new DateTimeOffset(2026, 6, 1, 12, 0, 30, TimeSpan.Zero));
      await Assert.That(hit.Success.GetRemainingTtl(clock.GetUtcNow())).IsEqualTo(TimeSpan.FromSeconds(20));

      await client.SetValueAsync("ttl:forever", 99L);
      var eternal = await client.GetValueAsync<long>("ttl:forever");
      await Assert.That(eternal.HasValue && eternal.Success.Found).IsTrue();
      await Assert.That(eternal.Success.HasExpiration).IsFalse();
      await Assert.That(eternal.Success.ExpiresAtUtc).IsNull();
      await Assert.That(eternal.Success.GetRemainingTtl(clock.GetUtcNow())).IsNull();
   }

   private static async Task AssertAllPrimitivesRoundTripAsync(ICacheClient client)
   {
      await AssertRoundTripAsync(client, "p:bool:t", true);
      await AssertRoundTripAsync(client, "p:bool:f", false);
      await AssertRoundTripAsync(client, "p:char", 'B');
      await AssertRoundTripAsync(client, "p:byte", (byte)201);
      await AssertRoundTripAsync(client, "p:sbyte", (sbyte)-42);
      await AssertRoundTripAsync(client, "p:short", (short)-12345);
      await AssertRoundTripAsync(client, "p:ushort", (ushort)54321);
      await AssertRoundTripAsync(client, "p:int", -987_654_321);
      await AssertRoundTripAsync(client, "p:uint", 3_123_456_789u);
      await AssertRoundTripAsync(client, "p:long", -9_000_000_000_123_456L);
      await AssertRoundTripAsync(client, "p:ulong", 18_000_000_000_123_456_789UL);
      await AssertRoundTripAsync(client, "p:int128", new Int128(0x0102030405060708UL, 0x1112131415161718UL));
      await AssertRoundTripAsync(client, "p:uint128", new UInt128(0xF1F2F3F4F5F6F7F8UL, 0x0102030405060708UL));
      await AssertRoundTripAsync(client, "p:half", (Half)3.25);
      await AssertRoundTripAsync(client, "p:float", 3.1415927f);
      await AssertRoundTripAsync(client, "p:double", 2.718281828459045d);
      await AssertRoundTripAsync(client, "p:decimal", -12345678901234567890.12345678m);
      await AssertRoundTripAsync(client, "p:guid", Guid.Parse("7d444840-9dc0-11d1-b245-5ffdce74fad2"));

      var dtUtc = new DateTime(2026, 12, 31, 23, 59, 58, DateTimeKind.Utc);
      var dtUnspec = new DateTime(2026, 6, 15, 10, 30, 0, DateTimeKind.Unspecified);
      var dto = new DateTimeOffset(2026, 12, 31, 14, 45, 30, TimeSpan.FromMinutes(150));
      var ts = TimeSpan.FromTicks(123_456_789_012L);
      var dateOnly = new DateOnly(2026, 12, 31);
      var timeOnly = new TimeOnly(17, 42, 19, 876);

      await AssertRoundTripAsync(client, "p:dt:utc", dtUtc);
      await AssertRoundTripAsync(client, "p:dt:unspec", dtUnspec);
      await AssertRoundTripAsync(client, "p:dto", dto);
      await AssertRoundTripAsync(client, "p:ts", ts);
      await AssertRoundTripAsync(client, "p:dateonly", dateOnly);
      await AssertRoundTripAsync(client, "p:timeonly", timeOnly);

      var dtRead = await client.GetValueAsync<DateTime>("p:dt:utc");
      await Assert.That(dtRead.HasValue && dtRead.Success.Found && dtRead.Success.Value.Kind == DateTimeKind.Utc).IsTrue();

      var dtoRead = await client.GetValueAsync<DateTimeOffset>("p:dto");
      await Assert.That(dtoRead.HasValue && dtoRead.Success.Found && dtoRead.Success.Value.Offset == TimeSpan.FromMinutes(150)).IsTrue();
   }

   private static async Task AssertRoundTripAsync<T>(ICacheClient client, string key, T expected)
      where T : struct, IEquatable<T>
   {
      var set = await client.SetValueAsync(key, expected);
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var get = await client.GetValueAsync<T>(key);
      await Assert.That(get.HasValue && get.Success.Found).IsTrue();
      await Assert.That(get.Success.Value.Equals(expected)).IsTrue();
   }
}
