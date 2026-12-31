using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Contracts.Routing;
using Beskar.Cache.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class ContractsEdgeCasesAndSecurityTests
{
   [Test]
   [Arguments("")]
   [Arguments("a")]
   [Arguments("{a}")]
   [Arguments("{a}:b")]
   [Arguments("prefix:{a}:suffix")]
   [Arguments("{a}{b}")]
   [Arguments("{{a}}")]
   [Arguments("{}:alpha")]
   [Arguments("{unclosed")]
   [Arguments("unopened}")]
   [Arguments("}before{tag}")]
   [Arguments("a{}b{tag}")]
   [Arguments("unicode:🔑:{tenant:üöß}:値")]
   [Arguments("tenant:{42}:session:00000000-0000-0000-0000-000000000000")]
   public async Task SlotCalculatorMatchesAcrossStringCharSpanAndUtf8Span(string key)
   {
      var utf8 = Encoding.UTF8.GetBytes(key);
      var fromString = CacheSlotCalculator.ComputeSlot(key);
      var fromChars = CacheSlotCalculator.ComputeSlot(key.AsSpan());
      var fromUtf8 = CacheSlotCalculator.ComputeSlot(utf8);

      await Assert.That(fromString).IsEqualTo(fromChars);
      await Assert.That(fromChars).IsEqualTo(fromUtf8);
      await Assert.That(fromString).IsLessThan((ushort)CacheSlotCalculator.SlotCount);
   }

   [Test]
   [Arguments("{tenant:1}:a", "{tenant:1}:b")]
   [Arguments("x:{tenant:1}:a", "y:{tenant:1}:b")]
   [Arguments("{t1}{t2}:a", "{t1}{t3}:b")]
   [Arguments("{{nested}}:a", "{{nested}}:b")]
   [Arguments("}first:{tag}:1", "other:{tag}:2")]
   [Arguments("a:{🔑}:x", "b:{🔑}:y")]
   public async Task SlotCalculatorCoLocatesMatchingHashTags(string keyA, string keyB)
   {
      var slotA = CacheSlotCalculator.ComputeSlot(keyA);
      var slotB = CacheSlotCalculator.ComputeSlot(keyB);
      await Assert.That(slotA).IsEqualTo(slotB);
   }

   [Test]
   [Arguments(64)]
   [Arguments(256)]
   [Arguments(1024)]
   [Arguments(4096)]
   [Arguments(16384)]
   [Arguments(65535)]
   public async Task SlotCalculatorHandlesLargeKeysConsistentAcrossOverloads(int length)
   {
      var key = new string('k', length);
      var utf8 = Encoding.UTF8.GetBytes(key);

      var s1 = CacheSlotCalculator.ComputeSlot(key);
      var s2 = CacheSlotCalculator.ComputeSlot(key.AsSpan());
      var s3 = CacheSlotCalculator.ComputeSlot(utf8);

      await Assert.That(s1).IsEqualTo(s2);
      await Assert.That(s2).IsEqualTo(s3);
      await Assert.That(s1).IsLessThan((ushort)CacheSlotCalculator.SlotCount);
   }

   [Test]
   public async Task SlotCalculatorAllSingleByteValuesRemainWithinSlotRange()
   {
      var buf = new byte[1];
      for (var b = 0; b <= 255; b++)
      {
         buf[0] = (byte)b;
         var slot = CacheSlotCalculator.ComputeSlot(buf);
         await Assert.That(slot).IsLessThan((ushort)CacheSlotCalculator.SlotCount);
      }
   }

   [Test]
   [Arguments(CacheValueKind.RawBytes, false, false, -1)]
   [Arguments(CacheValueKind.Utf8String, false, false, -1)]
   [Arguments(CacheValueKind.JsonUtf8, false, false, -1)]
   [Arguments(CacheValueKind.Boolean, true, false, 1)]
   [Arguments(CacheValueKind.Char, true, false, 2)]
   [Arguments(CacheValueKind.Byte, true, true, 1)]
   [Arguments(CacheValueKind.SByte, true, true, 1)]
   [Arguments(CacheValueKind.Int16, true, true, 2)]
   [Arguments(CacheValueKind.UInt16, true, true, 2)]
   [Arguments(CacheValueKind.Int32, true, true, 4)]
   [Arguments(CacheValueKind.UInt32, true, true, 4)]
   [Arguments(CacheValueKind.Int64, true, true, 8)]
   [Arguments(CacheValueKind.UInt64, true, true, 8)]
   [Arguments(CacheValueKind.Int128, true, true, 16)]
   [Arguments(CacheValueKind.UInt128, true, true, 16)]
   [Arguments(CacheValueKind.Half, true, true, 2)]
   [Arguments(CacheValueKind.Single, true, true, 4)]
   [Arguments(CacheValueKind.Double, true, true, 8)]
   [Arguments(CacheValueKind.Decimal, true, true, 16)]
   [Arguments(CacheValueKind.Guid, true, false, 16)]
   [Arguments(CacheValueKind.DateTime, true, false, 8)]
   [Arguments(CacheValueKind.DateTimeOffset, true, false, 10)]
   [Arguments(CacheValueKind.TimeSpan, true, false, 8)]
   [Arguments(CacheValueKind.DateOnly, true, false, 4)]
   [Arguments(CacheValueKind.TimeOnly, true, false, 8)]
   public async Task PrimitiveCodecMetadataMatchesEveryCacheValueKind(
      CacheValueKind kind,
      bool expectedInline,
      bool expectedNumeric,
      int expectedLength)
   {
      await Assert.That(CachePrimitiveCodec.IsInlinePrimitiveKind(kind)).IsEqualTo(expectedInline);
      await Assert.That(CachePrimitiveCodec.IsNumericKind(kind)).IsEqualTo(expectedNumeric);
      await Assert.That(CachePrimitiveCodec.GetFixedByteLength(kind)).IsEqualTo(expectedLength);
   }

   [Test]
   public async Task PrimitiveCodecRejectsUnsupportedTypesCleanly()
   {
      await Assert.That(CachePrimitiveCodec.IsSupportedPrimitive<KeyValuePair<int, int>>()).IsFalse();
      await Assert.That(CachePrimitiveCodec.GetValueKind<KeyValuePair<int, int>>()).IsEqualTo(CacheValueKind.RawBytes);
      await Assert.That(CachePrimitiveCodec.TryEncode(new KeyValuePair<int, int>(1, 2), out _)).IsFalse();
      await Assert.That(CachePrimitiveCodec.TryDecode<KeyValuePair<int, int>>(default(CachePrimitiveValue), out _)).IsFalse();
      await Assert.That(CachePrimitiveCodec.TryDecode<KeyValuePair<int, int>>([1, 2, 3, 4], CacheValueKind.RawBytes, out _)).IsFalse();
   }

   [Test]
   [Arguments((byte)2)]
   [Arguments((byte)3)]
   [Arguments((byte)127)]
   [Arguments((byte)128)]
   [Arguments((byte)255)]
   public async Task PrimitiveCodecRejectsInvalidBooleanWireBytes(byte invalidBool)
   {
      var prim = new CachePrimitiveValue(CacheValueKind.Boolean, invalidBool, 0, 1);
      await Assert.That(CachePrimitiveCodec.TryDecode<bool>(in prim, out _)).IsFalse();
      await Assert.That(CachePrimitiveCodec.TryDecode<bool>([invalidBool], CacheValueKind.Boolean, out _)).IsFalse();
   }

   [Test]
   [Arguments(0x00000001)]
   [Arguments(0x0000FFFF)]
   [Arguments(0x7F000000)]
   [Arguments(29 << 16)]
   [Arguments(255 << 16)]
   [Arguments(unchecked((int)0x80FF0000))]
   public async Task PrimitiveCodecRejectsInvalidDecimalFlags(int invalidFlags)
   {
      var hi = ((ulong)unchecked((uint)invalidFlags)) << 32;
      var prim = new CachePrimitiveValue(CacheValueKind.Decimal, 1UL, hi, 16);
      await Assert.That(CachePrimitiveCodec.TryDecode<decimal>(in prim, out _)).IsFalse();
      await Assert.That(CachePrimitiveCodec.TryValidateNumericValue(in prim, out var err)).IsFalse();
      await Assert.That(err.Code).IsEqualTo(CacheErrorCode.InvalidOperation);
   }

   [Test]
   [Arguments(long.MaxValue)]
   [Arguments(0x3FFFFFFFFFFFFFFFL)]
   [Arguments(unchecked((long)0x7FFFFFFFFFFFFFFFL))]
   [Arguments(unchecked((long)0xB000000000000000UL))]
   public async Task PrimitiveCodecRejectsInvalidDateTimeBinaryValues(long invalidBinary)
   {
      var prim = new CachePrimitiveValue(CacheValueKind.DateTime, unchecked((ulong)invalidBinary), 0, 8);
      await Assert.That(CachePrimitiveCodec.TryDecode<DateTime>(in prim, out _)).IsFalse();
   }

   [Test]
   [Arguments(0L, (short)-841)]
   [Arguments(0L, (short)841)]
   [Arguments(0L, short.MinValue)]
   [Arguments(0L, short.MaxValue)]
   [Arguments(-1L, (short)0)]
   [Arguments(long.MaxValue, (short)0)]
   [Arguments(0L, (short)-60)]
   [Arguments(3155378975999999999L, (short)60)]
   public async Task PrimitiveCodecRejectsInvalidDateTimeOffsetBinaryValues(long utcTicks, short offsetMinutes)
   {
      var prim = new CachePrimitiveValue(
         CacheValueKind.DateTimeOffset,
         unchecked((ulong)utcTicks),
         unchecked((ushort)offsetMinutes),
         10);

      await Assert.That(CachePrimitiveCodec.TryDecode<DateTimeOffset>(in prim, out _)).IsFalse();
   }

   [Test]
   [Arguments(-1)]
   [Arguments(int.MinValue)]
   [Arguments(3652059)]
   [Arguments(int.MaxValue)]
   public async Task PrimitiveCodecRejectsInvalidDateOnlyDayNumbers(int invalidDay)
   {
      var prim = new CachePrimitiveValue(CacheValueKind.DateOnly, unchecked((uint)invalidDay), 0, 4);
      await Assert.That(CachePrimitiveCodec.TryDecode<DateOnly>(in prim, out _)).IsFalse();
   }

   [Test]
   [Arguments(-1L)]
   [Arguments(long.MinValue)]
   [Arguments(TimeSpan.TicksPerDay)]
   [Arguments(long.MaxValue)]
   public async Task PrimitiveCodecRejectsInvalidTimeOnlyTicks(long invalidTicks)
   {
      var prim = new CachePrimitiveValue(CacheValueKind.TimeOnly, unchecked((ulong)invalidTicks), 0, 8);
      await Assert.That(CachePrimitiveCodec.TryDecode<TimeOnly>(in prim, out _)).IsFalse();
   }

   [Test]
   [Arguments(0)]
   [Arguments(2)]
   [Arguments(3)]
   [Arguments(5)]
   [Arguments(7)]
   [Arguments(9)]
   [Arguments(15)]
   [Arguments(17)]
   public async Task PrimitiveCodecRejectsWrongByteLengthsForFixedTypes(int wrongLen)
   {
      var buf = new byte[wrongLen];
      if (wrongLen != 1)
      {
         await Assert.That(CachePrimitiveCodec.TryDecode<bool>(buf, CacheValueKind.Boolean, out _)).IsFalse();
         await Assert.That(CachePrimitiveCodec.TryDecode<byte>(buf, CacheValueKind.Byte, out _)).IsFalse();
         await Assert.That(CachePrimitiveCodec.TryDecode<sbyte>(buf, CacheValueKind.SByte, out _)).IsFalse();
      }

      if (wrongLen != 2)
      {
         await Assert.That(CachePrimitiveCodec.TryDecode<short>(buf, CacheValueKind.Int16, out _)).IsFalse();
         await Assert.That(CachePrimitiveCodec.TryDecode<Half>(buf, CacheValueKind.Half, out _)).IsFalse();
      }

      if (wrongLen != 4)
      {
         await Assert.That(CachePrimitiveCodec.TryDecode<int>(buf, CacheValueKind.Int32, out _)).IsFalse();
         await Assert.That(CachePrimitiveCodec.TryDecode<DateOnly>(buf, CacheValueKind.DateOnly, out _)).IsFalse();
      }

      if (wrongLen != 8)
      {
         await Assert.That(CachePrimitiveCodec.TryDecode<long>(buf, CacheValueKind.Int64, out _)).IsFalse();
         await Assert.That(CachePrimitiveCodec.TryDecode<DateTime>(buf, CacheValueKind.DateTime, out _)).IsFalse();
      }

      if (wrongLen != 10)
      {
         await Assert.That(CachePrimitiveCodec.TryDecode<DateTimeOffset>(buf, CacheValueKind.DateTimeOffset, out _)).IsFalse();
      }

      if (wrongLen != 16)
      {
         await Assert.That(CachePrimitiveCodec.TryDecode<decimal>(buf, CacheValueKind.Decimal, out _)).IsFalse();
         await Assert.That(CachePrimitiveCodec.TryDecode<Guid>(buf, CacheValueKind.Guid, out _)).IsFalse();
      }
   }

   [Test]
   public async Task PrimitiveCodecRoundTripsBoundaryExtremeValues()
   {
      await AssertPrimitiveExtremeAsync(byte.MinValue);
      await AssertPrimitiveExtremeAsync(byte.MaxValue);
      await AssertPrimitiveExtremeAsync(sbyte.MinValue);
      await AssertPrimitiveExtremeAsync(sbyte.MaxValue);
      await AssertPrimitiveExtremeAsync(short.MinValue);
      await AssertPrimitiveExtremeAsync(short.MaxValue);
      await AssertPrimitiveExtremeAsync(ushort.MinValue);
      await AssertPrimitiveExtremeAsync(ushort.MaxValue);
      await AssertPrimitiveExtremeAsync(int.MinValue);
      await AssertPrimitiveExtremeAsync(int.MaxValue);
      await AssertPrimitiveExtremeAsync(uint.MinValue);
      await AssertPrimitiveExtremeAsync(uint.MaxValue);
      await AssertPrimitiveExtremeAsync(long.MinValue);
      await AssertPrimitiveExtremeAsync(long.MaxValue);
      await AssertPrimitiveExtremeAsync(ulong.MinValue);
      await AssertPrimitiveExtremeAsync(ulong.MaxValue);
      await AssertPrimitiveExtremeAsync(Int128.MinValue);
      await AssertPrimitiveExtremeAsync(Int128.MaxValue);
      await AssertPrimitiveExtremeAsync(UInt128.MinValue);
      await AssertPrimitiveExtremeAsync(UInt128.MaxValue);
      await AssertPrimitiveExtremeAsync(Half.MinValue);
      await AssertPrimitiveExtremeAsync(Half.MaxValue);
      await AssertPrimitiveExtremeAsync(float.MinValue);
      await AssertPrimitiveExtremeAsync(float.MaxValue);
      await AssertPrimitiveExtremeAsync(double.MinValue);
      await AssertPrimitiveExtremeAsync(double.MaxValue);
      await AssertPrimitiveExtremeAsync(decimal.MinValue);
      await AssertPrimitiveExtremeAsync(decimal.MaxValue);
      await AssertPrimitiveExtremeAsync(decimal.Zero);
      await AssertPrimitiveExtremeAsync(0.0000000000000000000000000001m);
      await AssertPrimitiveExtremeAsync(char.MinValue);
      await AssertPrimitiveExtremeAsync(char.MaxValue);
      await AssertPrimitiveExtremeAsync(Guid.Empty);
      await AssertPrimitiveExtremeAsync(DateTime.MinValue);
      await AssertPrimitiveExtremeAsync(DateTime.MaxValue);
      await AssertPrimitiveExtremeAsync(new DateTimeOffset(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc), TimeSpan.Zero));
      await AssertPrimitiveExtremeAsync(new DateTimeOffset(DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc), TimeSpan.Zero));
      await AssertPrimitiveExtremeAsync(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.FromHours(-14)));
      await AssertPrimitiveExtremeAsync(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.FromHours(14)));
      await AssertPrimitiveExtremeAsync(DateOnly.MinValue);
      await AssertPrimitiveExtremeAsync(DateOnly.MaxValue);
      await AssertPrimitiveExtremeAsync(TimeOnly.MinValue);
      await AssertPrimitiveExtremeAsync(TimeOnly.MaxValue);
      await AssertPrimitiveExtremeAsync(TimeSpan.MinValue);
      await AssertPrimitiveExtremeAsync(TimeSpan.MaxValue);
   }

   [Test]
   public async Task PrimitiveCodecTryAddAtomicDetectsOverflowAcrossAllFourteenNumericKinds()
   {
      await AssertAddOverflowAsync(byte.MaxValue, (byte)1);
      await AssertAddOverflowAsync(sbyte.MaxValue, (sbyte)1);
      await AssertAddOverflowAsync(sbyte.MinValue, (sbyte)-1);
      await AssertAddOverflowAsync(short.MaxValue, (short)1);
      await AssertAddOverflowAsync(short.MinValue, (short)-1);
      await AssertAddOverflowAsync(ushort.MaxValue, (ushort)1);
      await AssertAddOverflowAsync(int.MaxValue, 1);
      await AssertAddOverflowAsync(int.MinValue, -1);
      await AssertAddOverflowAsync(uint.MaxValue, 1u);
      await AssertAddOverflowAsync(long.MaxValue, 1L);
      await AssertAddOverflowAsync(long.MinValue, -1L);
      await AssertAddOverflowAsync(ulong.MaxValue, 1UL);
      await AssertAddOverflowAsync(Int128.MaxValue, Int128.One);
      await AssertAddOverflowAsync(Int128.MinValue, -Int128.One);
      await AssertAddOverflowAsync(UInt128.MaxValue, UInt128.One);
      await AssertAddOverflowAsync(Half.MaxValue, Half.MaxValue);
      await AssertAddOverflowAsync(float.MaxValue, float.MaxValue);
      await AssertAddOverflowAsync(double.MaxValue, double.MaxValue);
      await AssertAddOverflowAsync(decimal.MaxValue, 1m);
      await AssertAddOverflowAsync(decimal.MinValue, -1m);
   }

   [Test]
   [Arguments(CacheValueKind.RawBytes)]
   [Arguments(CacheValueKind.Utf8String)]
   [Arguments(CacheValueKind.JsonUtf8)]
   [Arguments(CacheValueKind.Boolean)]
   [Arguments(CacheValueKind.Char)]
   [Arguments(CacheValueKind.Guid)]
   [Arguments(CacheValueKind.DateTime)]
   [Arguments(CacheValueKind.DateTimeOffset)]
   [Arguments(CacheValueKind.TimeSpan)]
   [Arguments(CacheValueKind.DateOnly)]
   [Arguments(CacheValueKind.TimeOnly)]
   public async Task PrimitiveCodecRejectsNonNumericKindsInAtomicMath(CacheValueKind nonNumeric)
   {
      var fakeDelta = new CachePrimitiveValue(nonNumeric, 1, 0, 8);
      await Assert.That(CachePrimitiveCodec.TryValidateNumericValue(in fakeDelta, out var valErr)).IsFalse();
      await Assert.That(valErr.Code).IsEqualTo(CacheErrorCode.InvalidOperation);

      await Assert.That(CachePrimitiveCodec.TryAddAtomic(in fakeDelta, in fakeDelta, out _, out var addErr)).IsFalse();
      await Assert.That(addErr.Code).IsEqualTo(CacheErrorCode.InvalidOperation);
   }

   [Test]
   [Arguments(CacheValueKind.Byte, CacheValueKind.SByte)]
   [Arguments(CacheValueKind.Int16, CacheValueKind.UInt16)]
   [Arguments(CacheValueKind.Int32, CacheValueKind.Int64)]
   [Arguments(CacheValueKind.UInt32, CacheValueKind.Single)]
   [Arguments(CacheValueKind.Int64, CacheValueKind.Double)]
   [Arguments(CacheValueKind.Int128, CacheValueKind.UInt128)]
   [Arguments(CacheValueKind.Decimal, CacheValueKind.Double)]
   [Arguments(CacheValueKind.Half, CacheValueKind.Single)]
   public async Task PrimitiveCodecRejectsCrossKindAtomicMathWithTypeMismatch(CacheValueKind leftKind, CacheValueKind rightKind)
   {
      var left = new CachePrimitiveValue(leftKind, 1, 0, (byte)CachePrimitiveCodec.GetFixedByteLength(leftKind));
      var right = new CachePrimitiveValue(rightKind, 1, 0, (byte)CachePrimitiveCodec.GetFixedByteLength(rightKind));

      await Assert.That(CachePrimitiveCodec.TryAddAtomic(in left, in right, out _, out var err)).IsFalse();
      await Assert.That(err.Code).IsEqualTo(CacheErrorCode.TypeMismatch);
   }

   [Test]
   public async Task PrimitiveCodecValidatesNonFiniteHalfSingleDoubleValues()
   {
      CachePrimitiveCodec.TryEncode(Half.NaN, out var halfNan);
      CachePrimitiveCodec.TryEncode(Half.PositiveInfinity, out var halfInf);
      CachePrimitiveCodec.TryEncode(float.NaN, out var floatNan);
      CachePrimitiveCodec.TryEncode(float.NegativeInfinity, out var floatInf);
      CachePrimitiveCodec.TryEncode(double.NaN, out var doubleNan);
      CachePrimitiveCodec.TryEncode(double.PositiveInfinity, out var doubleInf);

      await Assert.That(CachePrimitiveCodec.TryValidateNumericValue(in halfNan, out _)).IsFalse();
      await Assert.That(CachePrimitiveCodec.TryValidateNumericValue(in halfInf, out _)).IsFalse();
      await Assert.That(CachePrimitiveCodec.TryValidateNumericValue(in floatNan, out _)).IsFalse();
      await Assert.That(CachePrimitiveCodec.TryValidateNumericValue(in floatInf, out _)).IsFalse();
      await Assert.That(CachePrimitiveCodec.TryValidateNumericValue(in doubleNan, out _)).IsFalse();
      await Assert.That(CachePrimitiveCodec.TryValidateNumericValue(in doubleInf, out _)).IsFalse();
   }

   [Test]
   public async Task PrimitiveCodecReinterpretsRawBytesMatchingLengthInAddAtomic()
   {
      Span<byte> buf = stackalloc byte[8];
      BinaryPrimitives.WriteInt64LittleEndian(buf, 100L);
      var raw = CachePrimitiveValue.FromSpan(CacheValueKind.RawBytes, buf);
      CachePrimitiveCodec.TryEncode(25L, out var delta);

      await Assert.That(CachePrimitiveCodec.TryAddAtomic(in raw, in delta, out var updated, out _)).IsTrue();
      await Assert.That(updated.Kind).IsEqualTo(CacheValueKind.Int64);
      await Assert.That(CachePrimitiveCodec.TryDecode<long>(in updated, out var sum) && sum == 125L).IsTrue();

      var shortRaw = new CachePrimitiveValue(CacheValueKind.RawBytes, 1, 0, 4);
      await Assert.That(CachePrimitiveCodec.TryAddAtomic(in shortRaw, in delta, out _, out var mismatch)).IsFalse();
      await Assert.That(mismatch.Code).IsEqualTo(CacheErrorCode.TypeMismatch);
   }

   [Test]
   public async Task ContractsCodecsAndModelsHandleEdgeCasesCleanly()
   {
      var strWriter = new ArrayBufferWriter<byte>();
      var emptyStr = string.Empty;
      Utf8StringCacheCodec.Instance.Encode(in emptyStr, strWriter);
      await Assert.That(Utf8StringCacheCodec.Instance.TryDecode(strWriter.WrittenSpan, out var decodedEmpty)).IsTrue();
      await Assert.That(decodedEmpty).IsEqualTo(string.Empty);

      var utf8Str = "Beskar 🔑 日本語";
      strWriter.Clear();
      Utf8StringCacheCodec.Instance.Encode(in utf8Str, strWriter);
      await Assert.That(Utf8StringCacheCodec.Instance.TryDecode(strWriter.WrittenSpan, out var decodedUtf8)).IsTrue();
      await Assert.That(decodedUtf8).IsEqualTo(utf8Str);

      var i64Writer = new ArrayBufferWriter<byte>();
      var extremeLong = long.MinValue;
      Int64CacheCodec.Instance.Encode(in extremeLong, i64Writer);
      await Assert.That(Int64CacheCodec.Instance.TryDecode(i64Writer.WrittenSpan, out var decodedLong)).IsTrue();
      await Assert.That(decodedLong).IsEqualTo(long.MinValue);
      await Assert.That(Int64CacheCodec.Instance.TryDecode([1, 2, 3], out _)).IsFalse();
      await Assert.That(Int64CacheCodec.Instance.TryDecode([1, 2, 3, 4, 5, 6, 7, 8, 9], out _)).IsFalse();

      var decCodec = PrimitiveCacheCodec<decimal>.Instance;
      var decWriter = new ArrayBufferWriter<byte>();
      var decVal = 999.12345m;
      decCodec.Encode(in decVal, decWriter);
      await Assert.That(decCodec.ValueKind).IsEqualTo(CacheValueKind.Decimal);
      await Assert.That(decCodec.TryDecode(decWriter.WrittenSpan, out var decodedDec)).IsTrue();
      await Assert.That(decodedDec).IsEqualTo(decVal);

      var jsonCodec = new JsonCacheCodec<TestPayload>(TestJsonContext.Default.TestPayload);
      await Assert.That(jsonCodec.ValueKind).IsEqualTo(CacheValueKind.JsonUtf8);
      await Assert.That(jsonCodec.TryDecode([], out _)).IsFalse();
      await Assert.That(jsonCodec.TryDecode("not-json"u8, out _)).IsFalse();
      await Assert.That(jsonCodec.TryDecode("null"u8, out _)).IsFalse();

      var now = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
      var expiredTyped = new CacheTypedGetResult<int>(true, 5, 1, now.AddSeconds(-5).UtcTicks);
      await Assert.That(expiredTyped.GetRemainingTtl(now)).IsEqualTo(TimeSpan.Zero);
      await Assert.That(CacheTypedGetResult<int>.Miss.Found).IsFalse();
      await Assert.That(CacheGetResult.Miss.Found).IsFalse();
      await Assert.That(CacheExistsResult.NotFound.Exists).IsFalse();
      await Assert.That(CacheTouchResult.NotFound.Found).IsFalse();
      await Assert.That(CacheTouchResult.NotFound.ExpiresAtUtc).IsNull();

      var touchWithExpiry = new CacheTouchResult(true, now.UtcTicks);
      await Assert.That(touchWithExpiry.ExpiresAtUtc).IsEqualTo(now);

      var existsWithExpiry = new CacheExistsResult(true, 10, now.UtcTicks);
      await Assert.That(existsWithExpiry.ExpiresAtUtc).IsEqualTo(now);

      var emptyBatch = CacheGetManyResult.Empty;
      await Assert.That(emptyBatch.Count).IsEqualTo(0);

      var err = CacheError.Create(CacheErrorCode.Timeout, "timed out");
      await Assert.That(err.Code).IsEqualTo(CacheErrorCode.Timeout);
      await Assert.That(err.ToString().Contains("Timeout", StringComparison.Ordinal)).IsTrue();
      await Assert.That(default(CacheError).Code).IsEqualTo(CacheErrorCode.None);
   }

   private static async Task AssertPrimitiveExtremeAsync<T>(T value)
      where T : struct, IEquatable<T>
   {
      await Assert.That(CachePrimitiveCodec.TryEncode(in value, out var encoded)).IsTrue();
      await Assert.That(CachePrimitiveCodec.TryDecode<T>(in encoded, out var decoded)).IsTrue();
      await Assert.That(decoded.Equals(value)).IsTrue();

      var raw = new byte[encoded.ByteLength];
      var written = encoded.WriteBytes(raw);
      await Assert.That(written).IsEqualTo(encoded.ByteLength);
      await Assert.That(CachePrimitiveCodec.TryDecode<T>(raw, encoded.Kind, out var fromSpan)).IsTrue();
      await Assert.That(fromSpan.Equals(value)).IsTrue();
   }

   private static async Task AssertAddOverflowAsync<T>(T current, T delta)
      where T : struct
   {
      await Assert.That(CachePrimitiveCodec.TryEncode(in current, out var curPrim)).IsTrue();
      await Assert.That(CachePrimitiveCodec.TryEncode(in delta, out var deltaPrim)).IsTrue();
      await Assert.That(CachePrimitiveCodec.TryAddAtomic(in curPrim, in deltaPrim, out _, out var err)).IsFalse();
      await Assert.That(err.Code).IsEqualTo(CacheErrorCode.InvalidOperation);
   }
}
