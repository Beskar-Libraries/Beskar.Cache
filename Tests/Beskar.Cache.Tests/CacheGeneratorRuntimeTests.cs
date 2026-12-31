using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Routing;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Server.Server;
using Beskar.Cache.Tests.Support;
using Beskar.Cache.Tests.Support.Generator;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class CacheGeneratorRuntimeTests
{
   [Test]
   public async Task GeneratedCacheCodecRoundTripsAllSupportedMemberKinds()
   {
      var model = CreateSampleComplexModel(includeNullables: true);
      var writer = new ArrayBufferWriter<byte>(512);
      TestComplexModel.CacheCodec.Encode(in model, writer);

      var ok = TestComplexModel.CacheCodec.TryDecode(writer.WrittenSpan, out var decoded);
      await Assert.That(ok).IsTrue();
      await Assert.That(decoded).IsNotNull();

      if (decoded is not null)
      {
         await Assert.That(decoded.Flag).IsEqualTo(model.Flag);
         await Assert.That(decoded.Letter).IsEqualTo(model.Letter);
         await Assert.That(decoded.ByteVal).IsEqualTo(model.ByteVal);
         await Assert.That(decoded.SByteVal).IsEqualTo(model.SByteVal);
         await Assert.That(decoded.ShortVal).IsEqualTo(model.ShortVal);
         await Assert.That(decoded.UShortVal).IsEqualTo(model.UShortVal);
         await Assert.That(decoded.IntVal).IsEqualTo(model.IntVal);
         await Assert.That(decoded.UIntVal).IsEqualTo(model.UIntVal);
         await Assert.That(decoded.LongVal).IsEqualTo(model.LongVal);
         await Assert.That(decoded.ULongVal).IsEqualTo(model.ULongVal);
         await Assert.That(decoded.Int128Val).IsEqualTo(model.Int128Val);
         await Assert.That(decoded.UInt128Val).IsEqualTo(model.UInt128Val);
         await Assert.That(decoded.HalfVal).IsEqualTo(model.HalfVal);
         await Assert.That(decoded.FloatVal).IsEqualTo(model.FloatVal);
         await Assert.That(decoded.DoubleVal).IsEqualTo(model.DoubleVal);
         await Assert.That(decoded.DecimalVal).IsEqualTo(model.DecimalVal);
         await Assert.That(decoded.GuidVal).IsEqualTo(model.GuidVal);
         await Assert.That(decoded.DateTimeVal).IsEqualTo(model.DateTimeVal);
         await Assert.That(decoded.DateTimeOffsetVal).IsEqualTo(model.DateTimeOffsetVal);
         await Assert.That(decoded.DateOnlyVal).IsEqualTo(model.DateOnlyVal);
         await Assert.That(decoded.TimeOnlyVal).IsEqualTo(model.TimeOnlyVal);
         await Assert.That(decoded.TimeSpanVal).IsEqualTo(model.TimeSpanVal);
         await Assert.That(decoded.TextVal).IsEqualTo(model.TextVal);
         await Assert.That(decoded.NullableTextVal).IsEqualTo(model.NullableTextVal);
         await Assert.That(decoded.BytesVal.AsSpan().SequenceEqual(model.BytesVal)).IsTrue();
         await Assert.That(decoded.NullableBytesVal is not null && decoded.NullableBytesVal.AsSpan().SequenceEqual(model.NullableBytesVal)).IsTrue();
         await Assert.That(decoded.RoleVal).IsEqualTo(model.RoleVal);
         await Assert.That(decoded.NullableRoleVal).IsEqualTo(model.NullableRoleVal);
         await Assert.That(decoded.NullableIntVal).IsEqualTo(model.NullableIntVal);
         await Assert.That(decoded.PointVal).IsEqualTo(model.PointVal);
         await Assert.That(decoded.NullablePointVal).IsEqualTo(model.NullablePointVal);
         await Assert.That(decoded.NestedClassVal is not null && decoded.NestedClassVal.Label == "inner" && decoded.NestedClassVal.Code == 77).IsTrue();
         await Assert.That(decoded.IntArrayVal.AsSpan().SequenceEqual(model.IntArrayVal)).IsTrue();
         await Assert.That(decoded.StringListVal.SequenceEqual(model.StringListVal)).IsTrue();
         await Assert.That(decoded.PointListVal.SequenceEqual(model.PointListVal)).IsTrue();
         await Assert.That(decoded.IsAdmin).IsTrue();
      }

      var nullModel = CreateSampleComplexModel(includeNullables: false);
      var nullWriter = new ArrayBufferWriter<byte>(512);
      TestComplexModel.CacheCodec.Encode(in nullModel, nullWriter);

      var nullOk = TestComplexModel.CacheCodec.TryDecode(nullWriter.WrittenSpan, out var nullDecoded);
      await Assert.That(nullOk).IsTrue();
      await Assert.That(nullDecoded).IsNotNull();

      if (nullDecoded is not null)
      {
         await Assert.That(nullDecoded.NullableTextVal).IsNull();
         await Assert.That(nullDecoded.NullableBytesVal).IsNull();
         await Assert.That(nullDecoded.NullableRoleVal).IsNull();
         await Assert.That(nullDecoded.NullableIntVal).IsNull();
         await Assert.That(nullDecoded.NullablePointVal).IsNull();
         await Assert.That(nullDecoded.NestedClassVal).IsNull();
      }
   }

   [Test]
   public async Task GeneratedCacheCodecFailsClosedOnTruncatedCorruptAndTrailingPayloads()
   {
      var model = CreateSampleComplexModel(includeNullables: true);
      var writer = new ArrayBufferWriter<byte>(512);
      TestComplexModel.CacheCodec.Encode(in model, writer);
      var validBytes = writer.WrittenSpan.ToArray();

      await Assert.That(TestComplexModel.CacheCodec.TryDecode([], out _)).IsFalse();

      for (var len = 0; len < validBytes.Length; len++)
      {
         await Assert.That(TestComplexModel.CacheCodec.TryDecode(validBytes.AsSpan(0, len), out _)).IsFalse();
      }

      var withTrailing = new byte[validBytes.Length + 1];
      validBytes.CopyTo(withTrailing, 0);
      await Assert.That(TestComplexModel.CacheCodec.TryDecode(withTrailing, out _)).IsFalse();

      var wrongVersion = validBytes.ToArray();
      wrongVersion[0] = 99;
      await Assert.That(TestComplexModel.CacheCodec.TryDecode(wrongVersion, out _)).IsFalse();

      var badBool = validBytes.ToArray();
      badBool[1] = 2;
      await Assert.That(TestComplexModel.CacheCodec.TryDecode(badBool, out _)).IsFalse();

      var point = new TestGeoPoint(1.0, 2.0, "eu");
      var pointWriter = new ArrayBufferWriter<byte>(64);
      TestGeoPoint.CacheCodec.Encode(in point, pointWriter);
      var hugeLenCorrupt = pointWriter.WrittenSpan.ToArray();
      BinaryPrimitives.WriteInt32LittleEndian(hugeLenCorrupt.AsSpan(1 + 16, 4), int.MaxValue);
      await Assert.That(TestGeoPoint.CacheCodec.TryDecode(hugeLenCorrupt, out _)).IsFalse();

      var rng = new Random(unchecked((int)0xBEEF_1234));
      for (var i = 0; i < 400; i++)
      {
         var fuzz = new byte[rng.Next(1, 128)];
         rng.NextBytes(fuzz);
         fuzz[0] = (byte)(i % 3);
         _ = TestComplexModel.CacheCodec.TryDecode(fuzz, out _);
         _ = TestGeoPoint.CacheCodec.TryDecode(fuzz, out _);
      }
   }

   [Test]
   public async Task GeneratedCacheKeysFormatHashTagsAndExecuteOverTcpAndInMemory()
   {
      var modelKey = new TestComplexModelKey(42_007, TestFastRole.Admin);
      var counterKey = new TestUnsignedCounterKey(42_007);
      var balanceKey = new TestSignedBalanceKey(42_007);
      var jsonKey = new TestJsonKey(42_007);
      var staticKey = new TestStaticKey();

      await Assert.That(modelKey.FormatKey()).IsEqualTo("gen:tenant:{42007}:role:Admin:model");
      await Assert.That(counterKey.FormatKey()).IsEqualTo("gen:tenant:{42007}:ucnt");
      await Assert.That(balanceKey.FormatKey()).IsEqualTo("gen:tenant:{42007}:bal");
      await Assert.That(jsonKey.FormatKey()).IsEqualTo("gen:tenant:{42007}:json");
      await Assert.That(staticKey.FormatKey()).IsEqualTo("gen:static:banner");

      await Assert.That(modelKey.ComputeSlot()).IsEqualTo(counterKey.ComputeSlot());
      await Assert.That(counterKey.ComputeSlot()).IsEqualTo(balanceKey.ComputeSlot());
      await Assert.That(balanceKey.ComputeSlot()).IsEqualTo(jsonKey.ComputeSlot());
      await Assert.That(modelKey.ComputeSlot()).IsEqualTo(CacheSlotCalculator.ComputeSlot(modelKey.FormatKey()));

      await Assert.That(TestComplexModelKey.DefaultOptions.TimeToLive).IsEqualTo(TimeSpan.FromSeconds(120));
      await Assert.That(TestUnsignedCounterKey.DefaultOptions.TimeToLive).IsEqualTo(TimeSpan.FromMilliseconds(45_000));
      await Assert.That(TestSignedBalanceKey.DefaultOptions.SlidingExpiration).IsEqualTo(TimeSpan.FromMilliseconds(60_000));

      var utf8Len = FormatUtf8AndVerifyTooSmall(modelKey);
      await Assert.That(utf8Len).IsEqualTo("gen:tenant:{42007}:role:Admin:model"u8.Length);

      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var inMem = new InMemoryCacheClient(engine, ownsEngine: false);
      await AssertGeneratedKeyOperationsAsync(inMem);

      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      await using var remote = RemoteCacheClient.CreateTcp(server.LocalAddress);
      await AssertGeneratedKeyOperationsAsync(remote);
   }

   private static int FormatUtf8AndVerifyTooSmall(TestComplexModelKey key)
   {
      Span<byte> tiny = stackalloc byte[4];
      if (key.TryFormatKeyUtf8(tiny, out _))
      {
         throw new InvalidOperationException("Expected TryFormatKeyUtf8 to fail for undersized buffer.");
      }

      Span<byte> buf = stackalloc byte[128];
      if (!key.TryFormatKeyUtf8(buf, out var written))
      {
         throw new InvalidOperationException("Expected TryFormatKeyUtf8 to succeed for 128-byte buffer.");
      }

      return written;
   }

   private static async Task AssertGeneratedKeyOperationsAsync(ICacheClient client)
   {
      var modelKey = new TestComplexModelKey(42_007, TestFastRole.Admin);
      var model = CreateSampleComplexModel(includeNullables: true);

      var setModel = await client.SetAsync(modelKey, model);
      await Assert.That(setModel.HasValue && setModel.Success.IsStored).IsTrue();

      var getModel = await client.GetAsync(modelKey);
      await Assert.That(getModel.HasValue && getModel.Success.Found).IsTrue();
      await Assert.That(getModel.Success.Value is not null && getModel.Success.Value.TextVal == model.TextVal).IsTrue();

      var counterKey = new TestUnsignedCounterKey(42_007);
      var add1 = await client.AddAsync(counterKey, 10UL);
      var add2 = await client.AddAsync(counterKey, 25UL);
      await Assert.That(add1.HasValue && add1.Success.Value == 10UL).IsTrue();
      await Assert.That(add2.HasValue && add2.Success.Value == 35UL).IsTrue();

      var balanceKey = new TestSignedBalanceKey(42_007);
      await Assert.That((await client.SetAsync(balanceKey, 100.00m)).HasValue).IsTrue();
      var added = await client.AddAsync(balanceKey, 25.50m);
      var subbed = await client.SubtractAsync(balanceKey, 10.25m);
      await Assert.That(added.HasValue && added.Success.Value == 125.50m).IsTrue();
      await Assert.That(subbed.HasValue && subbed.Success.Value == 115.25m).IsTrue();

      var jsonKey = new TestJsonKey(42_007);
      var payload = new TestPayload("p1", 7, ["a", "b"]);
      await Assert.That((await client.SetAsync(jsonKey, payload)).HasValue).IsTrue();
      var jsonHit = await client.GetAsync(jsonKey);
      await Assert.That(jsonHit.HasValue && jsonHit.Success.Found && jsonHit.Success.Value?.Id == "p1").IsTrue();

      var singletonKey = new TestSingletonCodecKey("s1");
      await Assert.That((await client.SetAsync(singletonKey, payload)).HasValue).IsTrue();
      var singletonHit = await client.GetAsync(singletonKey);
      await Assert.That(singletonHit.HasValue && singletonHit.Success.Found && singletonHit.Success.Value?.Count == 7).IsTrue();

      var newCodecKey = new TestNewCodecKey("n1");
      await Assert.That((await client.SetAsync(newCodecKey, payload)).HasValue).IsTrue();
      var newCodecHit = await client.GetAsync(newCodecKey);
      await Assert.That(newCodecHit.HasValue && newCodecHit.Success.Found && newCodecHit.Success.Value?.Count == 7).IsTrue();

      var rawKey = new TestRawBytesKey(Guid.Parse("7e1e7a2b-3c4d-4e5f-8a9b-0c1d2e3f4a5b"));
      byte[] rawBytes = [1, 2, 3, 4, 5];
      await Assert.That((await client.SetAsync(rawKey, rawBytes)).HasValue).IsTrue();
      var rawHit = await client.GetAsync(rawKey);
      await Assert.That(rawHit.HasValue && rawHit.Success.Found && rawHit.Success.Value.Span.SequenceEqual(rawBytes)).IsTrue();

      var staticKey = new TestStaticKey();
      var setBanner = await client.SetAsync(staticKey, "online");
      await Assert.That(setBanner.HasValue && setBanner.Success.IsStored).IsTrue();
      var exists = await client.ExistsAsync(staticKey);
      await Assert.That(exists.HasValue && exists.Success.Exists).IsTrue();
      var touched = await client.TouchAsync(staticKey, TimeSpan.FromMinutes(2));
      await Assert.That(touched.HasValue && touched.Success.Found).IsTrue();
      var casDel = await client.DeleteIfVersionAsync(staticKey, setBanner.Success.Version);
      await Assert.That(casDel.HasValue && casDel.Success.Deleted).IsTrue();
      var delMiss = await client.DeleteAsync(staticKey);
      await Assert.That(delMiss.HasValue && !delMiss.Success).IsTrue();
   }

   private static TestComplexModel CreateSampleComplexModel(bool includeNullables)
   {
      return new TestComplexModel(
         Flag: true,
         Letter: 'K',
         ByteVal: 201,
         SByteVal: -42,
         ShortVal: -12345,
         UShortVal: 54321,
         IntVal: -987_654,
         UIntVal: 3_000_000_000u,
         LongVal: -9_000_000_000_123L,
         ULongVal: 18_000_000_000_123UL,
         Int128Val: new Int128(0x0102030405060708UL, 0x1112131415161718UL),
         UInt128Val: new UInt128(0xF1F2F3F4F5F6F7F8UL, 0x0102030405060708UL),
         HalfVal: (Half)3.25,
         FloatVal: 12.5f,
         DoubleVal: 98765.4321d,
         DecimalVal: -123456.789m,
         GuidVal: Guid.Parse("7d444840-9dc0-11d1-b245-5ffdce74fad2"),
         DateTimeVal: new DateTime(2026, 12, 31, 23, 59, 58, DateTimeKind.Utc),
         DateTimeOffsetVal: new DateTimeOffset(2026, 12, 31, 14, 45, 30, TimeSpan.FromMinutes(120)),
         DateOnlyVal: new DateOnly(2026, 12, 31),
         TimeOnlyVal: new TimeOnly(17, 42, 19, 876),
         TimeSpanVal: TimeSpan.FromSeconds(3661),
         TextVal: "beskar-codec",
         NullableTextVal: includeNullables ? "present" : null,
         BytesVal: [10, 20, 30],
         NullableBytesVal: includeNullables ? [40, 50] : null,
         RoleVal: TestFastRole.Admin,
         NullableRoleVal: includeNullables ? TestFastRole.Member : null,
         NullableIntVal: includeNullables ? 99 : null,
         PointVal: new TestGeoPoint(52.52, 13.405, "eu-central-1"),
         NullablePointVal: includeNullables ? new TestGeoPoint(37.77, -122.41, "us-west-1") : null,
         NestedClassVal: includeNullables ? new TestNestedClass { Label = "inner", Code = 77 } : null,
         IntArrayVal: [1, 2, 3, 4],
         StringListVal: ["one", "two"],
         PointListVal: [new TestGeoPoint(1.0, 2.0, "a"), new TestGeoPoint(3.0, 4.0, "b")]);
   }
}
