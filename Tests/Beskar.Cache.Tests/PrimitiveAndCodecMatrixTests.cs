using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Tests.Support.Generator;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class PrimitiveAndCodecMatrixTests
{
   [Test]
   [Arguments(CacheValueKind.Boolean)]
   [Arguments(CacheValueKind.Char)]
   [Arguments(CacheValueKind.Byte)]
   [Arguments(CacheValueKind.SByte)]
   [Arguments(CacheValueKind.Int16)]
   [Arguments(CacheValueKind.UInt16)]
   [Arguments(CacheValueKind.Int32)]
   [Arguments(CacheValueKind.UInt32)]
   [Arguments(CacheValueKind.Int64)]
   [Arguments(CacheValueKind.UInt64)]
   [Arguments(CacheValueKind.Int128)]
   [Arguments(CacheValueKind.UInt128)]
   [Arguments(CacheValueKind.Half)]
   [Arguments(CacheValueKind.Single)]
   [Arguments(CacheValueKind.Double)]
   [Arguments(CacheValueKind.Decimal)]
   [Arguments(CacheValueKind.Guid)]
   [Arguments(CacheValueKind.DateTime)]
   [Arguments(CacheValueKind.DateTimeOffset)]
   [Arguments(CacheValueKind.TimeSpan)]
   [Arguments(CacheValueKind.DateOnly)]
   [Arguments(CacheValueKind.TimeOnly)]
   public async Task EngineStoresAndRetrievesEveryInlinePrimitiveViaSnapshotAndPrimitiveApi(CacheValueKind kind)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      var key = System.Text.Encoding.UTF8.GetBytes($"inline:{kind}");
      var sample = CreateSamplePrimitive(kind);

      var set = engine.SetPrimitive(key, sample);
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var prim = engine.GetPrimitive(key);
      await Assert.That(prim.HasValue && prim.Success.Found).IsTrue();
      await Assert.That(prim.Success.ValueKind).IsEqualTo(kind);
      await Assert.That(prim.Success.Value).IsEqualTo(sample);

      var snap = engine.GetSnapshot(key);
      await Assert.That(snap.HasValue && snap.Success.Found).IsTrue();
      await Assert.That(snap.Success.IsInlinePrimitive).IsTrue();
      await Assert.That(snap.Success.ValueKind).IsEqualTo(kind);
      await Assert.That(snap.Success.InlineValue).IsEqualTo(sample);

      var raw = engine.Get(key);
      await Assert.That(raw.HasValue && raw.Success.Found).IsTrue();
      await Assert.That(raw.Success.ValueKind).IsEqualTo(kind);
      await Assert.That(raw.Success.Value.Length).IsEqualTo(CachePrimitiveCodec.GetFixedByteLength(kind));
   }

   [Test]
   [Arguments(CacheValueKind.Boolean)]
   [Arguments(CacheValueKind.Char)]
   [Arguments(CacheValueKind.Byte)]
   [Arguments(CacheValueKind.SByte)]
   [Arguments(CacheValueKind.Int16)]
   [Arguments(CacheValueKind.UInt16)]
   [Arguments(CacheValueKind.Int32)]
   [Arguments(CacheValueKind.UInt32)]
   [Arguments(CacheValueKind.Int64)]
   [Arguments(CacheValueKind.UInt64)]
   [Arguments(CacheValueKind.Int128)]
   [Arguments(CacheValueKind.UInt128)]
   [Arguments(CacheValueKind.Half)]
   [Arguments(CacheValueKind.Single)]
   [Arguments(CacheValueKind.Double)]
   [Arguments(CacheValueKind.Decimal)]
   [Arguments(CacheValueKind.Guid)]
   [Arguments(CacheValueKind.DateTime)]
   [Arguments(CacheValueKind.DateTimeOffset)]
   [Arguments(CacheValueKind.TimeSpan)]
   [Arguments(CacheValueKind.DateOnly)]
   [Arguments(CacheValueKind.TimeOnly)]
   public async Task PrimitiveValueWriteAndReadSpanRoundTripsExactByteWidth(CacheValueKind kind)
   {
      var sample = CreateSamplePrimitive(kind);
      var expectedLen = CachePrimitiveCodec.GetFixedByteLength(kind);
      await Assert.That((int)sample.ByteLength).IsEqualTo(expectedLen);

      var buf = new byte[expectedLen];
      var written = sample.WriteBytes(buf);
      await Assert.That(written).IsEqualTo(expectedLen);

      var restored = CachePrimitiveValue.FromSpan(kind, buf);
      await Assert.That(restored).IsEqualTo(sample);
   }

   [Test]
   [Arguments(CacheValueKind.Byte)]
   [Arguments(CacheValueKind.SByte)]
   [Arguments(CacheValueKind.Int16)]
   [Arguments(CacheValueKind.UInt16)]
   [Arguments(CacheValueKind.Int32)]
   [Arguments(CacheValueKind.UInt32)]
   [Arguments(CacheValueKind.Int64)]
   [Arguments(CacheValueKind.UInt64)]
   [Arguments(CacheValueKind.Int128)]
   [Arguments(CacheValueKind.UInt128)]
   [Arguments(CacheValueKind.Half)]
   [Arguments(CacheValueKind.Single)]
   [Arguments(CacheValueKind.Double)]
   [Arguments(CacheValueKind.Decimal)]
   public async Task EngineAddNumberCreatesAndAccumulatesAllFourteenNumericKinds(CacheValueKind kind)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      var key = System.Text.Encoding.UTF8.GetBytes($"add:{kind}");
      var one = CreateUnitNumeric(kind);
      var two = CreateDoubleUnitNumeric(kind);

      var first = engine.AddNumber(key, one);
      await Assert.That(first.HasValue).IsTrue();
      await Assert.That(first.Success.Kind).IsEqualTo(kind);
      await Assert.That(first.Success.Value).IsEqualTo(one);

      var second = engine.AddNumber(key, one);
      await Assert.That(second.HasValue).IsTrue();
      await Assert.That(second.Success.Value).IsEqualTo(two);
      await Assert.That(second.Success.Version).IsGreaterThan(first.Success.Version);
   }

   [Test]
   [Arguments(CacheValueKind.Byte)]
   [Arguments(CacheValueKind.SByte)]
   [Arguments(CacheValueKind.Int16)]
   [Arguments(CacheValueKind.UInt16)]
   [Arguments(CacheValueKind.Int32)]
   [Arguments(CacheValueKind.UInt32)]
   [Arguments(CacheValueKind.Int64)]
   [Arguments(CacheValueKind.UInt64)]
   [Arguments(CacheValueKind.Int128)]
   [Arguments(CacheValueKind.UInt128)]
   [Arguments(CacheValueKind.Half)]
   [Arguments(CacheValueKind.Single)]
   [Arguments(CacheValueKind.Double)]
   [Arguments(CacheValueKind.Decimal)]
   public async Task EngineAddNumberRejectsOverflowWithoutMutatingStoredValueOrVersion(CacheValueKind kind)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      var key = System.Text.Encoding.UTF8.GetBytes($"ov:{kind}");
      var maxVal = CreateMaxNumeric(kind);
      var delta = CreateOverflowDelta(kind);

      var seed = engine.SetPrimitive(key, maxVal);
      await Assert.That(seed.HasValue && seed.Success.IsStored).IsTrue();

      var overflow = engine.AddNumber(key, delta);
      await Assert.That(overflow.Failed).IsTrue();
      await Assert.That(overflow.Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);

      var readBack = engine.GetPrimitive(key);
      await Assert.That(readBack.HasValue && readBack.Success.Found).IsTrue();
      await Assert.That(readBack.Success.Value).IsEqualTo(maxVal);
      await Assert.That(readBack.Success.Version).IsEqualTo(seed.Success.Version);
   }

   [Test]
   [Arguments(CacheValueKind.Byte, CacheValueKind.Int32)]
   [Arguments(CacheValueKind.SByte, CacheValueKind.Int32)]
   [Arguments(CacheValueKind.Int16, CacheValueKind.Int32)]
   [Arguments(CacheValueKind.UInt16, CacheValueKind.Int32)]
   [Arguments(CacheValueKind.Int32, CacheValueKind.Int64)]
   [Arguments(CacheValueKind.UInt32, CacheValueKind.Int64)]
   [Arguments(CacheValueKind.Int64, CacheValueKind.Decimal)]
   [Arguments(CacheValueKind.UInt64, CacheValueKind.Decimal)]
   [Arguments(CacheValueKind.Int128, CacheValueKind.Decimal)]
   [Arguments(CacheValueKind.UInt128, CacheValueKind.Decimal)]
   [Arguments(CacheValueKind.Half, CacheValueKind.Double)]
   [Arguments(CacheValueKind.Single, CacheValueKind.Double)]
   [Arguments(CacheValueKind.Double, CacheValueKind.Decimal)]
   [Arguments(CacheValueKind.Decimal, CacheValueKind.Int64)]
   [Arguments(CacheValueKind.Boolean, CacheValueKind.Int32)]
   [Arguments(CacheValueKind.Char, CacheValueKind.Int32)]
   [Arguments(CacheValueKind.Guid, CacheValueKind.Int64)]
   [Arguments(CacheValueKind.DateTime, CacheValueKind.Int64)]
   [Arguments(CacheValueKind.DateTimeOffset, CacheValueKind.Int64)]
   [Arguments(CacheValueKind.TimeSpan, CacheValueKind.Int64)]
   [Arguments(CacheValueKind.DateOnly, CacheValueKind.Int32)]
   [Arguments(CacheValueKind.TimeOnly, CacheValueKind.Int64)]
   public async Task EngineAddNumberRejectsTypeMismatchAcrossAllStoredKinds(CacheValueKind storedKind, CacheValueKind deltaKind)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      var key = System.Text.Encoding.UTF8.GetBytes($"mm:{storedKind}:{deltaKind}");
      var stored = CreateSamplePrimitive(storedKind);
      var delta = CreateUnitNumeric(deltaKind);

      await Assert.That(engine.SetPrimitive(key, stored).HasValue).IsTrue();

      var res = engine.AddNumber(key, delta);
      await Assert.That(res.Failed).IsTrue();
      await Assert.That(res.Error.Code).IsEqualTo(CacheErrorCode.TypeMismatch);
   }

   [Test]
   [Arguments((sbyte)10, (sbyte)3, (sbyte)7)]
   [Arguments((sbyte)0, (sbyte)5, (sbyte)-5)]
   [Arguments((sbyte)-10, (sbyte)-4, (sbyte)-6)]
   public async Task SubtractNumberSByteComputesExactSignedDifference(sbyte start, sbyte delta, sbyte expected)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      await client.SetNumberAsync("sub:sb", start);
      var res = await client.SubtractNumberAsync("sub:sb", delta);
      await Assert.That(res.HasValue && res.Success.Value == expected).IsTrue();
   }

   [Test]
   [Arguments((short)100, (short)45, (short)55)]
   [Arguments((short)-100, (short)50, (short)-150)]
   [Arguments((short)0, (short)-25, (short)25)]
   public async Task SubtractNumberInt16ComputesExactSignedDifference(short start, short delta, short expected)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      await client.SetNumberAsync("sub:i16", start);
      var res = await client.SubtractNumberAsync("sub:i16", delta);
      await Assert.That(res.HasValue && res.Success.Value == expected).IsTrue();
   }

   [Test]
   [Arguments(1000, 250, 750)]
   [Arguments(-50, -25, -25)]
   [Arguments(0, 999, -999)]
   public async Task SubtractNumberInt32ComputesExactSignedDifference(int start, int delta, int expected)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      await client.SetNumberAsync("sub:i32", start);
      var res = await client.SubtractNumberAsync("sub:i32", delta);
      await Assert.That(res.HasValue && res.Success.Value == expected).IsTrue();
   }

   [Test]
   [Arguments(100_000L, 40_000L, 60_000L)]
   [Arguments(-10L, 20L, -30L)]
   [Arguments(0L, -5L, 5L)]
   public async Task SubtractNumberInt64ComputesExactSignedDifference(long start, long delta, long expected)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      await client.SetNumberAsync("sub:i64", start);
      var res = await client.SubtractNumberAsync("sub:i64", delta);
      await Assert.That(res.HasValue && res.Success.Value == expected).IsTrue();
   }

   [Test]
   public async Task SubtractNumberSignedMinValueNegationFailsClosedForAllSignedIntegers()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);

      await Assert.That((await client.SubtractNumberAsync("k:sb", sbyte.MinValue)).Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);
      await Assert.That((await client.SubtractNumberAsync("k:i16", short.MinValue)).Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);
      await Assert.That((await client.SubtractNumberAsync("k:i32", int.MinValue)).Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);
      await Assert.That((await client.SubtractNumberAsync("k:i64", long.MinValue)).Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);
      await Assert.That((await client.SubtractNumberAsync("k:i128", Int128.MinValue)).Error.Code).IsEqualTo(CacheErrorCode.InvalidOperation);
   }

   [Test]
   [Arguments("corrupt:bool:2", 1, (byte)2)]
   [Arguments("corrupt:bool:255", 1, (byte)255)]
   [Arguments("corrupt:version:0", 0, (byte)0)]
   [Arguments("corrupt:version:2", 0, (byte)2)]
   public async Task GeneratedCodecRejectsCorruptSingleByteMarkers(string label, int offset, byte badValue)
   {
      var valid = EncodePrimitivesSample();
      valid[offset] = badValue;
      await Assert.That(TestCodecPrimitivesModel.CacheCodec.TryDecode(valid, out _)).IsFalse();
      await Assert.That(label.Length).IsGreaterThan(0);
   }

   [Test]
   [Arguments(0x00000001)]
   [Arguments(0x7F000000)]
   [Arguments(29 << 16)]
   [Arguments(255 << 16)]
   public async Task GeneratedCodecRejectsCorruptDecimalFlagsInBinaryModel(int invalidFlags)
   {
      var valid = EncodePrimitivesSample();
      BinaryPrimitives.WriteInt32LittleEndian(valid.AsSpan(1 + 1 + 12, 4), invalidFlags);
      await Assert.That(TestCodecPrimitivesModel.CacheCodec.TryDecode(valid, out _)).IsFalse();
   }

   [Test]
   [Arguments(long.MaxValue)]
   [Arguments(0x3FFFFFFFFFFFFFFFL)]
   public async Task GeneratedCodecRejectsCorruptDateTimeBitsInBinaryModel(long badDateTime)
   {
      var valid = EncodePrimitivesSample();
      BinaryPrimitives.WriteInt64LittleEndian(valid.AsSpan(1 + 1 + 16, 8), badDateTime);
      await Assert.That(TestCodecPrimitivesModel.CacheCodec.TryDecode(valid, out _)).IsFalse();
   }

   [Test]
   [Arguments(0L, (short)-841)]
   [Arguments(0L, (short)841)]
   [Arguments(-1L, (short)0)]
   [Arguments(long.MaxValue, (short)0)]
   [Arguments(0L, (short)-60)]
   [Arguments(3155378975999999999L, (short)60)]
   public async Task GeneratedCodecRejectsCorruptDateTimeOffsetInBinaryModel(long utcTicks, short offsetMinutes)
   {
      var valid = EncodePrimitivesSample();
      var baseOffset = 1 + 1 + 16 + 8;
      BinaryPrimitives.WriteInt64LittleEndian(valid.AsSpan(baseOffset, 8), utcTicks);
      BinaryPrimitives.WriteInt16LittleEndian(valid.AsSpan(baseOffset + 8, 2), offsetMinutes);
      await Assert.That(TestCodecPrimitivesModel.CacheCodec.TryDecode(valid, out _)).IsFalse();
   }

   [Test]
   [Arguments(-1)]
   [Arguments(3652059)]
   [Arguments(int.MaxValue)]
   public async Task GeneratedCodecRejectsCorruptDateOnlyInBinaryModel(int invalidDay)
   {
      var valid = EncodePrimitivesSample();
      var baseOffset = 1 + 1 + 16 + 8 + 10;
      BinaryPrimitives.WriteInt32LittleEndian(valid.AsSpan(baseOffset, 4), invalidDay);
      await Assert.That(TestCodecPrimitivesModel.CacheCodec.TryDecode(valid, out _)).IsFalse();
   }

   [Test]
   [Arguments(-1L)]
   [Arguments(TimeSpan.TicksPerDay)]
   [Arguments(long.MaxValue)]
   public async Task GeneratedCodecRejectsCorruptTimeOnlyInBinaryModel(long invalidTicks)
   {
      var valid = EncodePrimitivesSample();
      var baseOffset = 1 + 1 + 16 + 8 + 10 + 4;
      BinaryPrimitives.WriteInt64LittleEndian(valid.AsSpan(baseOffset, 8), invalidTicks);
      await Assert.That(TestCodecPrimitivesModel.CacheCodec.TryDecode(valid, out _)).IsFalse();
   }

   [Test]
   [Arguments(-1)]
   [Arguments(-2)]
   [Arguments(int.MaxValue)]
   public async Task GeneratedCodecRejectsNullOrMalformedNonNullableStringAndArrayLengths(int badLen)
   {
      var valid = EncodePrimitivesSample();
      var strLenOffset = 1 + 1 + 16 + 8 + 10 + 4 + 8;
      var badStr = valid.ToArray();
      BinaryPrimitives.WriteInt32LittleEndian(badStr.AsSpan(strLenOffset, 4), badLen);
      await Assert.That(TestCodecPrimitivesModel.CacheCodec.TryDecode(badStr, out _)).IsFalse();

      var arrLenOffset = strLenOffset + 4 + 4;
      var badArr = valid.ToArray();
      BinaryPrimitives.WriteInt32LittleEndian(badArr.AsSpan(arrLenOffset, 4), badLen);
      await Assert.That(TestCodecPrimitivesModel.CacheCodec.TryDecode(badArr, out _)).IsFalse();
   }

   [Test]
   [Arguments((byte)0)]
   [Arguments((byte)2)]
   [Arguments((byte)255)]
   public async Task GeneratedCodecRejectsNullOrInvalidPresenceTagForNonNullableNestedClass(byte badTag)
   {
      var valid = EncodePrimitivesSample();
      var strLenOffset = 1 + 1 + 16 + 8 + 10 + 4 + 8;
      var arrLenOffset = strLenOffset + 4 + 4;
      var nestedTagOffset = arrLenOffset + 4 + (2 * 4);

      valid[nestedTagOffset] = badTag;
      await Assert.That(TestCodecPrimitivesModel.CacheCodec.TryDecode(valid, out _)).IsFalse();
   }

   private static byte[] EncodePrimitivesSample()
   {
      var sample = new TestCodecPrimitivesModel(
         Flag: true,
         Amount: 12.34m,
         Stamp: new DateTime(2026, 5, 4, 12, 0, 0, DateTimeKind.Utc),
         OffsetStamp: new DateTimeOffset(2026, 5, 4, 14, 0, 0, TimeSpan.FromHours(2)),
         Day: new DateOnly(2026, 5, 4),
         Clock: new TimeOnly(9, 30, 0),
         Name: "test",
         Numbers: [10, 20],
         Nested: new TestNestedClass { Label = "ok", Code = 1 });

      var writer = new ArrayBufferWriter<byte>(128);
      TestCodecPrimitivesModel.CacheCodec.Encode(in sample, writer);
      return writer.WrittenSpan.ToArray();
   }

   private static CachePrimitiveValue CreateSamplePrimitive(CacheValueKind kind)
   {
      switch (kind)
      {
         case CacheValueKind.Boolean:
            CachePrimitiveCodec.TryEncode(true, out var b);
            return b;
         case CacheValueKind.Char:
            CachePrimitiveCodec.TryEncode('Z', out var c);
            return c;
         case CacheValueKind.Byte:
            CachePrimitiveCodec.TryEncode((byte)77, out var u8);
            return u8;
         case CacheValueKind.SByte:
            CachePrimitiveCodec.TryEncode((sbyte)-17, out var i8);
            return i8;
         case CacheValueKind.Int16:
            CachePrimitiveCodec.TryEncode((short)-1234, out var i16);
            return i16;
         case CacheValueKind.UInt16:
            CachePrimitiveCodec.TryEncode((ushort)4321, out var u16);
            return u16;
         case CacheValueKind.Int32:
            CachePrimitiveCodec.TryEncode(-98765, out var i32);
            return i32;
         case CacheValueKind.UInt32:
            CachePrimitiveCodec.TryEncode(98765u, out var u32);
            return u32;
         case CacheValueKind.Int64:
            CachePrimitiveCodec.TryEncode(-999_999_999L, out var i64);
            return i64;
         case CacheValueKind.UInt64:
            CachePrimitiveCodec.TryEncode(999_999_999UL, out var u64);
            return u64;
         case CacheValueKind.Int128:
            CachePrimitiveCodec.TryEncode((Int128)123456789012345L, out var i128);
            return i128;
         case CacheValueKind.UInt128:
            CachePrimitiveCodec.TryEncode((UInt128)123456789012345UL, out var u128);
            return u128;
         case CacheValueKind.Half:
            CachePrimitiveCodec.TryEncode((Half)2.5, out var h);
            return h;
         case CacheValueKind.Single:
            CachePrimitiveCodec.TryEncode(3.5f, out var f);
            return f;
         case CacheValueKind.Double:
            CachePrimitiveCodec.TryEncode(6.25d, out var d);
            return d;
         case CacheValueKind.Decimal:
            CachePrimitiveCodec.TryEncode(123.45m, out var dec);
            return dec;
         case CacheValueKind.Guid:
            CachePrimitiveCodec.TryEncode(Guid.Parse("7e1e7a2b-3c4d-4e5f-8a9b-0c1d2e3f4a5b"), out var g);
            return g;
         case CacheValueKind.DateTime:
            CachePrimitiveCodec.TryEncode(new DateTime(2026, 5, 4, 12, 0, 0, DateTimeKind.Utc), out var dt);
            return dt;
         case CacheValueKind.DateTimeOffset:
            CachePrimitiveCodec.TryEncode(new DateTimeOffset(2026, 5, 4, 14, 0, 0, TimeSpan.FromHours(2)), out var dto);
            return dto;
         case CacheValueKind.TimeSpan:
            CachePrimitiveCodec.TryEncode(TimeSpan.FromMinutes(15), out var ts);
            return ts;
         case CacheValueKind.DateOnly:
            CachePrimitiveCodec.TryEncode(new DateOnly(2026, 5, 4), out var dOnly);
            return dOnly;
         case CacheValueKind.TimeOnly:
            CachePrimitiveCodec.TryEncode(new TimeOnly(14, 30, 0), out var tOnly);
            return tOnly;
         default:
            throw new ArgumentOutOfRangeException(nameof(kind), string.Create(CultureInfo.InvariantCulture, $"Unexpected kind {kind}"));
      }
   }

   private static CachePrimitiveValue CreateUnitNumeric(CacheValueKind kind)
   {
      return CreateScaledNumeric(kind, 1);
   }

   private static CachePrimitiveValue CreateDoubleUnitNumeric(CacheValueKind kind)
   {
      return CreateScaledNumeric(kind, 2);
   }

   private static CachePrimitiveValue CreateScaledNumeric(CacheValueKind kind, int value)
   {
      switch (kind)
      {
         case CacheValueKind.Byte:
            CachePrimitiveCodec.TryEncode((byte)value, out var b);
            return b;
         case CacheValueKind.SByte:
            CachePrimitiveCodec.TryEncode((sbyte)value, out var sb);
            return sb;
         case CacheValueKind.Int16:
            CachePrimitiveCodec.TryEncode((short)value, out var i16);
            return i16;
         case CacheValueKind.UInt16:
            CachePrimitiveCodec.TryEncode((ushort)value, out var u16);
            return u16;
         case CacheValueKind.Int32:
            CachePrimitiveCodec.TryEncode(value, out var i32);
            return i32;
         case CacheValueKind.UInt32:
            CachePrimitiveCodec.TryEncode((uint)value, out var u32);
            return u32;
         case CacheValueKind.Int64:
            CachePrimitiveCodec.TryEncode((long)value, out var i64);
            return i64;
         case CacheValueKind.UInt64:
            CachePrimitiveCodec.TryEncode((ulong)value, out var u64);
            return u64;
         case CacheValueKind.Int128:
            CachePrimitiveCodec.TryEncode((Int128)value, out var i128);
            return i128;
         case CacheValueKind.UInt128:
            CachePrimitiveCodec.TryEncode((UInt128)value, out var u128);
            return u128;
         case CacheValueKind.Half:
            CachePrimitiveCodec.TryEncode((Half)value, out var h);
            return h;
         case CacheValueKind.Single:
            CachePrimitiveCodec.TryEncode((float)value, out var f);
            return f;
         case CacheValueKind.Double:
            CachePrimitiveCodec.TryEncode((double)value, out var d);
            return d;
         case CacheValueKind.Decimal:
            CachePrimitiveCodec.TryEncode((decimal)value, out var dec);
            return dec;
         default:
            throw new ArgumentOutOfRangeException(nameof(kind));
      }
   }

   private static CachePrimitiveValue CreateMaxNumeric(CacheValueKind kind)
   {
      switch (kind)
      {
         case CacheValueKind.Byte:
            CachePrimitiveCodec.TryEncode(byte.MaxValue, out var b);
            return b;
         case CacheValueKind.SByte:
            CachePrimitiveCodec.TryEncode(sbyte.MaxValue, out var sb);
            return sb;
         case CacheValueKind.Int16:
            CachePrimitiveCodec.TryEncode(short.MaxValue, out var i16);
            return i16;
         case CacheValueKind.UInt16:
            CachePrimitiveCodec.TryEncode(ushort.MaxValue, out var u16);
            return u16;
         case CacheValueKind.Int32:
            CachePrimitiveCodec.TryEncode(int.MaxValue, out var i32);
            return i32;
         case CacheValueKind.UInt32:
            CachePrimitiveCodec.TryEncode(uint.MaxValue, out var u32);
            return u32;
         case CacheValueKind.Int64:
            CachePrimitiveCodec.TryEncode(long.MaxValue, out var i64);
            return i64;
         case CacheValueKind.UInt64:
            CachePrimitiveCodec.TryEncode(ulong.MaxValue, out var u64);
            return u64;
         case CacheValueKind.Int128:
            CachePrimitiveCodec.TryEncode(Int128.MaxValue, out var i128);
            return i128;
         case CacheValueKind.UInt128:
            CachePrimitiveCodec.TryEncode(UInt128.MaxValue, out var u128);
            return u128;
         case CacheValueKind.Half:
            CachePrimitiveCodec.TryEncode(Half.MaxValue, out var h);
            return h;
         case CacheValueKind.Single:
            CachePrimitiveCodec.TryEncode(float.MaxValue, out var f);
            return f;
         case CacheValueKind.Double:
            CachePrimitiveCodec.TryEncode(double.MaxValue, out var d);
            return d;
         case CacheValueKind.Decimal:
            CachePrimitiveCodec.TryEncode(decimal.MaxValue, out var dec);
            return dec;
         default:
            throw new ArgumentOutOfRangeException(nameof(kind));
      }
   }

   private static CachePrimitiveValue CreateOverflowDelta(CacheValueKind kind)
   {
      return kind is CacheValueKind.Half or CacheValueKind.Single or CacheValueKind.Double
         ? CreateMaxNumeric(kind)
         : CreateUnitNumeric(kind);
   }
}
