using System.Buffers;
using System.Globalization;
using System.Text;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Contracts.Routing;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class ProtocolWireExhaustiveMatrixTests
{
   [Test]
   [Arguments(CacheOpCode.Ping)]
   [Arguments(CacheOpCode.Hello)]
   [Arguments(CacheOpCode.Get)]
   [Arguments(CacheOpCode.Set)]
   [Arguments(CacheOpCode.Delete)]
   [Arguments(CacheOpCode.Exists)]
   [Arguments(CacheOpCode.Touch)]
   [Arguments(CacheOpCode.Increment)]
   [Arguments(CacheOpCode.AddNumber)]
   [Arguments(CacheOpCode.DeleteIfVersion)]
   [Arguments(CacheOpCode.GetMany)]
   [Arguments(CacheOpCode.DeleteMany)]
   [Arguments(CacheOpCode.Stats)]
   [Arguments(CacheOpCode.Clear)]
   public async Task HeaderRoundTripsEveryOpCodeWithAllFlagBitsAndCorrelationIds(CacheOpCode opCode)
   {
      var buf = new byte[CacheProtocolConstants.HeaderSize];
      const uint corrId = 0xCAFE_1234u;
      const uint flags = (uint)(CacheProtocolFlags.RoutingHint | CacheProtocolFlags.AllowReplicaRead | CacheProtocolFlags.FencedMutation);

      CacheFrameCodec.WriteHeader(buf, (byte)opCode, corrId, flags, bodyLength: 0);
      var seq = new ReadOnlySequence<byte>(buf);

      await Assert.That(CacheFrameCodec.TryReadFrame(ref seq, 4096, out var header, out var body, out var error)).IsTrue();
      await Assert.That(error.Code).IsEqualTo(CacheErrorCode.None);
      await Assert.That(header.OpCode).IsEqualTo(opCode);
      await Assert.That(header.CorrelationId).IsEqualTo(corrId);
      await Assert.That(header.Flags).IsEqualTo(flags);
      await Assert.That(header.BodyLength).IsEqualTo(0);
      await Assert.That(body.Length).IsEqualTo(0L);
   }

   [Test]
   [Arguments(CacheResponseStatus.Ok)]
   [Arguments(CacheResponseStatus.NotFound)]
   [Arguments(CacheResponseStatus.ConditionNotMet)]
   [Arguments(CacheResponseStatus.BadRequest)]
   [Arguments(CacheResponseStatus.Unauthorized)]
   [Arguments(CacheResponseStatus.ValueTooLarge)]
   [Arguments(CacheResponseStatus.MemoryLimitExceeded)]
   [Arguments(CacheResponseStatus.InvalidOperation)]
   [Arguments(CacheResponseStatus.ServerBusy)]
   [Arguments(CacheResponseStatus.TypeMismatch)]
   [Arguments(CacheResponseStatus.Moved)]
   [Arguments(CacheResponseStatus.Ask)]
   [Arguments(CacheResponseStatus.ClusterDown)]
   [Arguments(CacheResponseStatus.InternalError)]
   public async Task HeaderRoundTripsEveryResponseStatus(CacheResponseStatus status)
   {
      var buf = new byte[CacheProtocolConstants.HeaderSize];
      CacheFrameCodec.WriteHeader(buf, (byte)status, 99u, 0, 0);
      var seq = new ReadOnlySequence<byte>(buf);

      await Assert.That(CacheFrameCodec.TryReadFrame(ref seq, 4096, out var header, out _, out var error)).IsTrue();
      await Assert.That(error.Code).IsEqualTo(CacheErrorCode.None);
      await Assert.That(header.Status).IsEqualTo(status);
   }

   [Test]
   [Arguments((byte)0, true)]
   [Arguments((byte)1, true)]
   [Arguments((byte)2, true)]
   [Arguments((byte)10, true)]
   [Arguments((byte)24, true)]
   [Arguments((byte)25, false)]
   [Arguments((byte)128, false)]
   [Arguments((byte)255, false)]
   public async Task IsValidValueKindEnforcesExactWireEnumBounds(byte raw, bool expected)
   {
      await Assert.That(CacheFrameCodec.IsValidValueKind(raw)).IsEqualTo(expected);
   }

   [Test]
   [Arguments((byte)0, true)]
   [Arguments((byte)1, true)]
   [Arguments((byte)2, false)]
   [Arguments((byte)99, false)]
   [Arguments((byte)255, false)]
   public async Task IsValidTopologyModeEnforcesExactWireEnumBounds(byte raw, bool expected)
   {
      await Assert.That(CacheFrameCodec.IsValidTopologyMode(raw)).IsEqualTo(expected);
   }

   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(2)]
   [Arguments(3)]
   [Arguments(4)]
   [Arguments(5)]
   [Arguments(6)]
   [Arguments(7)]
   [Arguments(8)]
   [Arguments(9)]
   [Arguments(10)]
   [Arguments(11)]
   [Arguments(12)]
   [Arguments(13)]
   [Arguments(14)]
   [Arguments(15)]
   [Arguments(16)]
   [Arguments(17)]
   [Arguments(18)]
   [Arguments(19)]
   [Arguments(20)]
   [Arguments(21)]
   [Arguments(22)]
   [Arguments(23)]
   [Arguments(24)]
   [Arguments(25)]
   [Arguments(26)]
   [Arguments(27)]
   [Arguments(28)]
   [Arguments(29)]
   [Arguments(30)]
   [Arguments(31)]
   public async Task StatsResponseDecoderRejectsPartialTruncatedPayloads(int cutLength)
   {
      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteStatsResponse(writer, 1, new CacheStats(1, 2, 3, 4, 5, 6, 7, 8, 9, 10));
      var body = writer.WrittenSpan[CacheProtocolConstants.HeaderSize..];

      await Assert.That(CacheFrameCodec.TryDecodeStatsResponse(body[..cutLength], out _)).IsFalse();
   }

   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(2)]
   [Arguments(3)]
   [Arguments(4)]
   [Arguments(5)]
   [Arguments(6)]
   [Arguments(7)]
   [Arguments(8)]
   [Arguments(9)]
   [Arguments(10)]
   [Arguments(11)]
   [Arguments(12)]
   [Arguments(13)]
   [Arguments(14)]
   [Arguments(15)]
   [Arguments(16)]
   [Arguments(17)]
   [Arguments(18)]
   [Arguments(19)]
   [Arguments(20)]
   [Arguments(21)]
   [Arguments(22)]
   [Arguments(23)]
   [Arguments(24)]
   [Arguments(25)]
   public async Task AddNumberResponseDecoderRejectsEveryPartialTruncation(int cutLength)
   {
      CachePrimitiveCodec.TryEncode(123.45m, out var val);
      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteAddNumberResponse(writer, 1, new CacheNumberResult(val, 99L));
      var body = writer.WrittenSpan[CacheProtocolConstants.HeaderSize..];

      if (cutLength < body.Length)
      {
         await Assert.That(CacheFrameCodec.TryDecodeAddNumberResponse(body[..cutLength], out _)).IsFalse();
      }
   }

   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(2)]
   [Arguments(3)]
   [Arguments(4)]
   [Arguments(5)]
   [Arguments(6)]
   [Arguments(7)]
   [Arguments(8)]
   [Arguments(9)]
   [Arguments(10)]
   [Arguments(11)]
   [Arguments(12)]
   [Arguments(13)]
   [Arguments(14)]
   [Arguments(15)]
   [Arguments(16)]
   [Arguments(17)]
   [Arguments(18)]
   [Arguments(19)]
   [Arguments(20)]
   [Arguments(21)]
   [Arguments(22)]
   [Arguments(23)]
   [Arguments(24)]
   public async Task GetResponseDecoderRejectsEveryPartialTruncation(int cutLength)
   {
      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteGetResponse(writer, 1, new CacheGetResult(true, "hello"u8.ToArray(), 99L, 1234L, CacheValueKind.Utf8String));
      var body = writer.WrittenSpan[CacheProtocolConstants.HeaderSize..];

      if (cutLength < body.Length)
      {
         await Assert.That(CacheFrameCodec.TryDecodeGetResponse(body[..cutLength], out _)).IsFalse();
      }
   }

   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(2)]
   [Arguments(3)]
   [Arguments(4)]
   [Arguments(5)]
   [Arguments(6)]
   [Arguments(7)]
   [Arguments(8)]
   [Arguments(9)]
   [Arguments(10)]
   [Arguments(11)]
   [Arguments(12)]
   [Arguments(13)]
   [Arguments(14)]
   [Arguments(15)]
   [Arguments(16)]
   public async Task HelloResponseDecoderRejectsEveryPartialTruncation(int cutLength)
   {
      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteHelloResponse(writer, 1, 4096, 1u, CacheTopologyMode.Standalone, 7L);
      var body = writer.WrittenSpan[CacheProtocolConstants.HeaderSize..];

      if (cutLength < body.Length)
      {
         await Assert.That(CacheFrameCodec.TryDecodeHelloResponse(body[..cutLength], out _)).IsFalse();
      }
   }

   [Test]
   [Arguments(1)]
   [Arguments(2)]
   [Arguments(4)]
   [Arguments(8)]
   [Arguments(16)]
   [Arguments(32)]
   [Arguments(64)]
   [Arguments(128)]
   [Arguments(256)]
   [Arguments(512)]
   [Arguments(1024)]
   public async Task EngineRoutesHashTaggedKeysToSameShardForEveryPowerOfTwoShardCount(int shardCount)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = shardCount,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var slotA = CacheSlotCalculator.ComputeSlot("app:{tenant:99}:a");
      var slotB = CacheSlotCalculator.ComputeSlot("app:{tenant:99}:b");
      await Assert.That(slotA).IsEqualTo(slotB);
      await Assert.That(slotA & (engine.ShardCount - 1)).IsEqualTo(slotB & (engine.ShardCount - 1));

      var sA = engine.Set("app:{tenant:99}:a"u8, "1"u8);
      var sB = engine.Set("app:{tenant:99}:b"u8, "2"u8);
      await Assert.That(sA.HasValue && sB.HasValue).IsTrue();
      await Assert.That(sA.Success.Version & 0x3FF).IsEqualTo(sB.Success.Version & 0x3FF);
   }

   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(2)]
   [Arguments(4)]
   [Arguments(7)]
   [Arguments(8)]
   [Arguments(15)]
   [Arguments(16)]
   [Arguments(17)]
   [Arguments(31)]
   [Arguments(32)]
   [Arguments(63)]
   [Arguments(64)]
   [Arguments(127)]
   [Arguments(128)]
   [Arguments(255)]
   [Arguments(256)]
   [Arguments(512)]
   [Arguments(1024)]
   [Arguments(4095)]
   [Arguments(4096)]
   [Arguments(4097)]
   [Arguments(8192)]
   [Arguments(16384)]
   public async Task EngineRoundTripsExactPayloadByteLengthBoundaries(int payloadLength)
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 4,
         MaxMemoryBytes = 1024 * 1024,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var payload = new byte[payloadLength];
      new Random(payloadLength + 17).NextBytes(payload);
      var key = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"len:{payloadLength}"));

      var set = engine.Set(key, payload);
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var get = engine.Get(key);
      await Assert.That(get.HasValue && get.Success.Found).IsTrue();
      await Assert.That(get.Success.Value.Length).IsEqualTo(payloadLength);
      await Assert.That(get.Success.Value.Span.SequenceEqual(payload)).IsTrue();
   }

   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(10)]
   [Arguments(100)]
   [Arguments(500)]
   [Arguments(1000)]
   [Arguments(4096)]
   public async Task BatchKeysCodecMeasuresAndWritesValidBatchSizes(int batchSize)
   {
      var keys = new string[batchSize];
      for (var i = 0; i < batchSize; i++)
      {
         keys[i] = string.Create(CultureInfo.InvariantCulture, $"k:{i}");
      }

      var measured = CacheFrameCodec.TryMeasureKeyBatchBody(keys, 1024, 1024 * 1024, out var bodyLen, out _);
      await Assert.That(measured).IsTrue();

      var writer = new ArrayBufferWriter<byte>();
      var written = CacheFrameCodec.TryWriteKeyBatchRequest(writer, CacheOpCode.GetMany, 1, keys, 1024, out _, 1024 * 1024);
      await Assert.That(written).IsTrue();

      var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
      await Assert.That(CacheFrameCodec.TryReadFrame(ref seq, 1024 * 1024, out var header, out var body, out _)).IsTrue();
      await Assert.That(header.OpCode).IsEqualTo(CacheOpCode.GetMany);
      await Assert.That((int)body.Length).IsEqualTo(bodyLen);
   }

   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(10)]
   [Arguments(50)]
   [Arguments(100)]
   [Arguments(127)]
   [Arguments(128)]
   [Arguments(200)]
   [Arguments(254)]
   [Arguments(255)]
   public async Task SlotCalculatorMatchesReferenceCrc16ForSingleByteKeys(int byteVal)
   {
      var single = new byte[] { (byte)byteVal };
      var slot = CacheSlotCalculator.ComputeSlot(single);
      var expected = ComputeReferenceCrc16(single) & (CacheSlotCalculator.SlotCount - 1);
      await Assert.That((int)slot).IsEqualTo(expected);
   }

   private static ushort ComputeReferenceCrc16(ReadOnlySpan<byte> data)
   {
      ushort crc = 0;
      for (var i = 0; i < data.Length; i++)
      {
         crc ^= (ushort)(data[i] << 8);
         for (var bit = 0; bit < 8; bit++)
         {
            crc = (crc & 0x8000) != 0
               ? (ushort)((crc << 1) ^ 0x1021)
               : (ushort)(crc << 1);
         }
      }

      return crc;
   }
}
