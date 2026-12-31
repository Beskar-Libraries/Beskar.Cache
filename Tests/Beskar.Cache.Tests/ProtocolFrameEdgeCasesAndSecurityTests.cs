using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;
using Beskar.Cache.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class ProtocolFrameEdgeCasesAndSecurityTests
{
   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(5)]
   [Arguments(15)]
   public async Task TryReadFrameAwaitsMoreBytesOnIncompleteHeaderWithoutConsuming(int partialBytes)
   {
      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteEmptyRequest(writer, CacheOpCode.Ping, 42);
      var slice = writer.WrittenMemory[..partialBytes];
      var seq = new ReadOnlySequence<byte>(slice);

      var read = CacheFrameCodec.TryReadFrame(ref seq, 4096, out _, out _, out var error);
      await Assert.That(read).IsFalse();
      await Assert.That(error.Code).IsEqualTo(CacheErrorCode.None);
      await Assert.That(seq.Length).IsEqualTo((long)partialBytes);
   }

   [Test]
   [Arguments(0)]
   [Arguments(1)]
   [Arguments(4)]
   [Arguments(9)]
   public async Task TryReadFrameAwaitsMoreBytesOnIncompleteBodyWithoutConsuming(int availableBodyBytes)
   {
      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteKeyRequest(writer, CacheOpCode.Get, 7, "0123456789"u8);
      var partial = writer.WrittenMemory[..(CacheProtocolConstants.HeaderSize + availableBodyBytes)];
      var seq = new ReadOnlySequence<byte>(partial);

      var read = CacheFrameCodec.TryReadFrame(ref seq, 4096, out _, out _, out var error);
      await Assert.That(read).IsFalse();
      await Assert.That(error.Code).IsEqualTo(CacheErrorCode.None);
      await Assert.That(seq.Length).IsEqualTo((long)partial.Length);
   }

   [Test]
   [Arguments(-1)]
   [Arguments(int.MinValue)]
   [Arguments(4097)]
   [Arguments(int.MaxValue)]
   public async Task TryReadFrameRejectsInvalidBodyLength(int bodyLength)
   {
      var bytes = new byte[CacheProtocolConstants.HeaderSize];
      CacheFrameCodec.WriteHeader(bytes, (byte)CacheOpCode.Get, 1, 0, bodyLength);
      var seq = new ReadOnlySequence<byte>(bytes);

      var read = CacheFrameCodec.TryReadFrame(ref seq, maxBodyLength: 4096, out _, out _, out var error);
      await Assert.That(read).IsFalse();
      await Assert.That(error.Code).IsEqualTo(CacheErrorCode.ProtocolError);
   }

   [Test]
   [Arguments((byte)0)]
   [Arguments((byte)2)]
   [Arguments((byte)128)]
   [Arguments((byte)255)]
   public async Task TryReadFrameRejectsUnsupportedProtocolVersions(byte badVersion)
   {
      var bytes = new byte[CacheProtocolConstants.HeaderSize];
      CacheFrameCodec.WriteHeader(bytes, (byte)CacheOpCode.Ping, 1, 0, 0);
      bytes[2] = badVersion;
      var seq = new ReadOnlySequence<byte>(bytes);

      var read = CacheFrameCodec.TryReadFrame(ref seq, 4096, out _, out _, out var error);
      await Assert.That(read).IsFalse();
      await Assert.That(error.Code).IsEqualTo(CacheErrorCode.ProtocolError);
   }

   [Test]
   public async Task TryReadFrameHandlesOneBytePerSegmentPipelinedFrames()
   {
      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteEmptyRequest(writer, CacheOpCode.Ping, 10);
      CacheFrameCodec.WriteKeyRequest(writer, CacheOpCode.Get, 11, "alpha"u8);
      CacheFrameCodec.WriteKeyRequest(writer, CacheOpCode.Delete, 12, "beta"u8);

      var raw = writer.WrittenSpan.ToArray();
      var seq = BuildOneByteSegments(raw);

      await Assert.That(CacheFrameCodec.TryReadFrame(ref seq, 4096, out var h1, out var b1, out _)).IsTrue();
      await Assert.That(h1.OpCode).IsEqualTo(CacheOpCode.Ping);
      await Assert.That(h1.CorrelationId).IsEqualTo(10u);
      await Assert.That(b1.Length).IsEqualTo(0L);

      await Assert.That(CacheFrameCodec.TryReadFrame(ref seq, 4096, out var h2, out var b2, out _)).IsTrue();
      await Assert.That(h2.OpCode).IsEqualTo(CacheOpCode.Get);
      await Assert.That(h2.CorrelationId).IsEqualTo(11u);
      await Assert.That(b2.Length).IsEqualTo((long)(sizeof(ushort) + 5));

      await Assert.That(CacheFrameCodec.TryReadFrame(ref seq, 4096, out var h3, out var b3, out _)).IsTrue();
      await Assert.That(h3.OpCode).IsEqualTo(CacheOpCode.Delete);
      await Assert.That(h3.CorrelationId).IsEqualTo(12u);
      await Assert.That(b3.Length).IsEqualTo((long)(sizeof(ushort) + 4));
      await Assert.That(seq.Length).IsEqualTo(0L);
   }

   [Test]
   public async Task HelloResponseRoundTripsAndRejectsTruncationTrailingAndTinyMaxFrame()
   {
      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteHelloResponse(
         writer,
         correlationId: 5,
         maxFrameBodyBytes: 8_388_608,
         serverFeatures: (uint)(CacheServerFeatures.TypedPrimitives | CacheServerFeatures.AtomicGenericNumbers),
         topologyMode: CacheTopologyMode.Standalone,
         topologyEpoch: 99L);

      var body = ExtractBody(writer.WrittenSpan);
      await Assert.That(CacheFrameCodec.TryDecodeHelloResponse(body, out var meta)).IsTrue();
      await Assert.That(meta.MaxFrameBodyBytes).IsEqualTo(8_388_608);
      await Assert.That(meta.TopologyMode).IsEqualTo(CacheTopologyMode.Standalone);
      await Assert.That(meta.TopologyEpoch).IsEqualTo(99L);

      await AssertTruncationAndTrailingRejectedAsync(body, static span => CacheFrameCodec.TryDecodeHelloResponse(span, out _));

      var tinyMaxFrame = body.ToArray();
      BinaryPrimitives.WriteInt32LittleEndian(tinyMaxFrame.AsSpan(0, 4), 512);
      await Assert.That(CacheFrameCodec.TryDecodeHelloResponse(tinyMaxFrame, out _)).IsFalse();
   }

   [Test]
   [Arguments(CacheValueKind.RawBytes, 0)]
   [Arguments(CacheValueKind.Utf8String, 12)]
   [Arguments(CacheValueKind.JsonUtf8, 64)]
   [Arguments(CacheValueKind.Int64, 8)]
   [Arguments(CacheValueKind.Decimal, 16)]
   public async Task GetResponseRoundTripsSingleAndMultiSegmentAndRejectsCorruption(CacheValueKind kind, int payloadLen)
   {
      var payload = new byte[payloadLen];
      new Random(payloadLen + (int)kind).NextBytes(payload);
      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteGetResponse(writer, 1, new CacheGetResult(true, payload, 777L, 888L, kind));

      var body = ExtractBody(writer.WrittenSpan);
      await Assert.That(CacheFrameCodec.TryDecodeGetResponse(body, out var result)).IsTrue();
      await Assert.That(result.Found).IsTrue();
      await Assert.That(result.ValueKind).IsEqualTo(kind);
      await Assert.That(result.Version).IsEqualTo(777L);
      await Assert.That(result.ExpiresAtUtcTicks).IsEqualTo(888L);
      await Assert.That(result.Value.Span.SequenceEqual(payload)).IsTrue();

      var multiSeg = BuildOneByteSegments(body);
      await Assert.That(CacheFrameCodec.TryDecodeGetResponse(multiSeg, out var multiResult)).IsTrue();
      await Assert.That(multiResult.Value.Span.SequenceEqual(payload)).IsTrue();
      await Assert.That(multiResult.ValueKind).IsEqualTo(kind);

      await AssertTruncationAndTrailingRejectedAsync(body, static span => CacheFrameCodec.TryDecodeGetResponse(span, out _));
   }

   [Test]
   public async Task GetSnapshotResponseRoundTripsInlineAndHeapAndMiss()
   {
      CachePrimitiveCodec.TryEncode(12345.6789m, out var decPrim);
      var inlineSnap = new CacheEntrySnapshot(true, true, decPrim, ReadOnlyMemory<byte>.Empty, 42L, 999L, CacheValueKind.Decimal);
      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteGetResponse(writer, 1, in inlineSnap);

      var body = ExtractBody(writer.WrittenSpan);
      await Assert.That(CacheFrameCodec.TryDecodeGetPrimitiveResponse(new ReadOnlySequence<byte>(body), out var primRes, out var tooLarge)).IsTrue();
      await Assert.That(tooLarge).IsFalse();
      await Assert.That(primRes.Found).IsTrue();
      await Assert.That(primRes.Version).IsEqualTo(42L);
      await Assert.That(primRes.ExpiresAtUtcTicks).IsEqualTo(999L);
      await Assert.That(CachePrimitiveCodec.TryDecode<decimal>(primRes.Value, out var dec) && dec == 12345.6789m).IsTrue();

      var bigPayload = new byte[32];
      var bigWriter = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteGetResponse(bigWriter, 2, new CacheGetResult(true, bigPayload, 1, 0, CacheValueKind.RawBytes));
      var bigBody = ExtractBody(bigWriter.WrittenSpan);
      await Assert.That(CacheFrameCodec.TryDecodeGetPrimitiveResponse(new ReadOnlySequence<byte>(bigBody), out _, out var wasTooLarge)).IsFalse();
      await Assert.That(wasTooLarge).IsTrue();

      var missWriter = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteGetResponse(missWriter, 3, CacheEntrySnapshot.Miss);
      var missSeq = new ReadOnlySequence<byte>(missWriter.WrittenMemory);
      await Assert.That(CacheFrameCodec.TryReadFrame(ref missSeq, 4096, out var missHeader, out var missBody, out _)).IsTrue();
      await Assert.That(missHeader.Status).IsEqualTo(CacheResponseStatus.NotFound);
      await Assert.That(missBody.Length).IsEqualTo(0L);

      await AssertTruncationAndTrailingRejectedAsync(
         body,
         static span => CacheFrameCodec.TryDecodeGetPrimitiveResponse(new ReadOnlySequence<byte>(span.ToArray()), out _, out _));
   }

   [Test]
   public async Task AddNumberAndStatsResponsesRoundTripAndRejectTruncationAndTrailingBytes()
   {
      CachePrimitiveCodec.TryEncode(99.50m, out var decPrim);
      var aw = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteAddNumberResponse(aw, 9, new CacheNumberResult(decPrim, 88L));
      var aBody = ExtractBody(aw.WrittenSpan);
      await Assert.That(CacheFrameCodec.TryDecodeAddNumberResponse(aBody, out var addNum)).IsTrue();
      await Assert.That(addNum.Version).IsEqualTo(88L);
      await Assert.That(CachePrimitiveCodec.TryDecode<decimal>(addNum.Value, out var decOut) && decOut == 99.50m).IsTrue();
      await AssertTruncationAndTrailingRejectedAsync(aBody, static span => CacheFrameCodec.TryDecodeAddNumberResponse(span, out _));

      var badLen = aBody.ToArray();
      badLen[1] = 17;
      await Assert.That(CacheFrameCodec.TryDecodeAddNumberResponse(badLen, out _)).IsFalse();

      var sw = new ArrayBufferWriter<byte>();
      var stats = new CacheStats(1, 2, 3, 4, 5, 6, 7, 8, 9, 10);
      CacheFrameCodec.WriteStatsResponse(sw, 10, stats);
      var sBody = ExtractBody(sw.WrittenSpan);
      await Assert.That(CacheFrameCodec.TryDecodeStatsResponse(sBody, out var decodedStats)).IsTrue();
      await Assert.That(decodedStats).IsEqualTo(stats);
      await AssertTruncationAndTrailingRejectedAsync(sBody, static span => CacheFrameCodec.TryDecodeStatsResponse(span, out _));
   }

   [Test]
   public async Task GetManyResponseRoundTripsBothResultAndSnapshotOverloadsAndRejectsCorruption()
   {
      CacheGetResult[] items =
      [
         new CacheGetResult(true, "one"u8.ToArray(), 1L, 0L, CacheValueKind.Utf8String),
         CacheGetResult.Miss,
         new CacheGetResult(true, ReadOnlyMemory<byte>.Empty, 2L, 999L, CacheValueKind.RawBytes)
      ];

      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteGetManyResponse(writer, 20, items);
      var body = ExtractBody(writer.WrittenSpan);

      await Assert.That(CacheFrameCodec.TryDecodeGetManyResponse(body, out var decoded)).IsTrue();
      await Assert.That(decoded.Count).IsEqualTo(3);
      await Assert.That(decoded[0].Found && Encoding.UTF8.GetString(decoded[0].Value.Span) == "one").IsTrue();
      await Assert.That(decoded[1].Found).IsFalse();
      await Assert.That(decoded[2].Found && decoded[2].Value.Length == 0).IsTrue();
      await AssertTruncationAndTrailingRejectedAsync(body, static span => CacheFrameCodec.TryDecodeGetManyResponse(span, out _));

      CachePrimitiveCodec.TryEncode(42L, out var i64Prim);
      CacheEntrySnapshot[] snaps =
      [
         new CacheEntrySnapshot(true, true, i64Prim, ReadOnlyMemory<byte>.Empty, 7L, 0L, CacheValueKind.Int64),
         CacheEntrySnapshot.Miss,
         new CacheEntrySnapshot(true, false, default, "heap"u8.ToArray(), 8L, 0L, CacheValueKind.Utf8String)
      ];

      var snapWriter = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteGetManyResponse(snapWriter, 21, snaps);
      var snapBody = ExtractBody(snapWriter.WrittenSpan);
      await Assert.That(CacheFrameCodec.TryDecodeGetManyResponse(snapBody, out var snapDecoded)).IsTrue();
      await Assert.That(snapDecoded.Count).IsEqualTo(3);
      await Assert.That(snapDecoded[0].Found && snapDecoded[0].ValueKind == CacheValueKind.Int64 && snapDecoded[0].Value.Length == 8).IsTrue();
      await Assert.That(snapDecoded[1].Found).IsFalse();
      await Assert.That(snapDecoded[2].Found && Encoding.UTF8.GetString(snapDecoded[2].Value.Span) == "heap").IsTrue();

      var hugeCount = new byte[2];
      BinaryPrimitives.WriteUInt16LittleEndian(hugeCount, (ushort)(CacheProtocolConstants.MaxBatchKeyCount + 1));
      await Assert.That(CacheFrameCodec.TryDecodeGetManyResponse(hugeCount, out _)).IsFalse();

      var badFoundFlag = body.ToArray();
      badFoundFlag[2] = 2;
      await Assert.That(CacheFrameCodec.TryDecodeGetManyResponse(badFoundFlag, out _)).IsFalse();
   }

   [Test]
   public async Task RequestEncodersEnforceWireLengthLimitsAndHandleLargeChunkedPayloads()
   {
      var hugeKey = new byte[ushort.MaxValue + 1];
      var writer = new ArrayBufferWriter<byte>();

      await Assert.That(() => CacheFrameCodec.WriteKeyRequest(writer, CacheOpCode.Get, 1, hugeKey)).Throws<ArgumentOutOfRangeException>();
      await Assert.That(() => CacheFrameCodec.WriteDeleteIfVersionRequest(writer, 1, hugeKey, 1)).Throws<ArgumentOutOfRangeException>();
      await Assert.That(() => CacheFrameCodec.WriteSetRequest(writer, 1, hugeKey, "v"u8, default)).Throws<ArgumentOutOfRangeException>();
      await Assert.That(() => CacheFrameCodec.WriteTouchRequest(writer, 1, hugeKey, null, null)).Throws<ArgumentOutOfRangeException>();
      await Assert.That(() => CacheFrameCodec.WriteIncrementRequest(writer, 1, hugeKey, 1, null)).Throws<ArgumentOutOfRangeException>();
      await Assert.That(() => CacheFrameCodec.WriteHelloRequest(writer, 1, 0, hugeKey)).Throws<ArgumentOutOfRangeException>();

      var chunkedToken = new byte[6000];
      Array.Fill(chunkedToken, (byte)'T');
      CacheFrameCodec.WriteHelloRequest(writer, 9, 0, chunkedToken);
      var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
      await Assert.That(CacheFrameCodec.TryReadFrame(ref seq, 100_000, out var header, out var body, out _)).IsTrue();
      await Assert.That(header.OpCode).IsEqualTo(CacheOpCode.Hello);
      await Assert.That(body.Length).IsEqualTo(sizeof(uint) + sizeof(ushort) + chunkedToken.Length);

      var errWriter = new ArrayBufferWriter<byte>();
      var longMsg = new string('E', 1000);
      CacheFrameCodec.WriteErrorResponse(errWriter, CacheResponseStatus.BadRequest, 5, longMsg);
      var errSeq = new ReadOnlySequence<byte>(errWriter.WrittenMemory);
      await Assert.That(CacheFrameCodec.TryReadFrame(ref errSeq, 4096, out var errHeader, out var errBody, out _)).IsTrue();
      await Assert.That(errHeader.Status).IsEqualTo(CacheResponseStatus.BadRequest);
      await Assert.That(errBody.Length).IsLessThanOrEqualTo(512L);
   }

   [Test]
   public async Task BatchRequestHelpersValidateEmptyKeysOversizedKeysTooManyKeysAndFrameCap()
   {
      var writer = new ArrayBufferWriter<byte>();

      await Assert.That(CacheFrameCodec.TryMeasureKeyBatchBody([""], 1024, 4096, out _, out var emptyErr)).IsFalse();
      await Assert.That(emptyErr.Code).IsEqualTo(CacheErrorCode.InvalidKey);

      await Assert.That(CacheFrameCodec.TryMeasureKeyBatchBody([new string('k', 20)], 16, 4096, out _, out var longErr)).IsFalse();
      await Assert.That(longErr.Code).IsEqualTo(CacheErrorCode.KeyTooLong);

      await Assert.That(CacheFrameCodec.TryMeasureKeyBatchBody(["abcdefghij", "klmnopqrst"], 1024, 10, out _, out var frameErr)).IsFalse();
      await Assert.That(frameErr.Code).IsEqualTo(CacheErrorCode.ValueTooLarge);

      var tooMany = new string[CacheProtocolConstants.MaxBatchKeyCount + 1];
      Array.Fill(tooMany, "a");
      await Assert.That(CacheFrameCodec.TryMeasureKeyBatchBody(tooMany, 1024, 1024 * 1024, out _, out var countErr)).IsFalse();
      await Assert.That(countErr.Code).IsEqualTo(CacheErrorCode.InvalidOperation);

      await Assert.That(CacheFrameCodec.TryWriteKeyBatchRequest(writer, CacheOpCode.GetMany, 1, [""], 1024, out var writeEmptyErr)).IsFalse();
      await Assert.That(writeEmptyErr.Code).IsEqualTo(CacheErrorCode.InvalidKey);

      var bigKeys = new string[] { new string('x', 5000), new string('y', 300) };
      await Assert.That(CacheFrameCodec.TryWriteKeyBatchRequest(writer, CacheOpCode.GetMany, 2, bigKeys, 8192, out _)).IsTrue();
      var seq = new ReadOnlySequence<byte>(writer.WrittenMemory);
      await Assert.That(CacheFrameCodec.TryReadFrame(ref seq, 65536, out var header, out var body, out _)).IsTrue();
      await Assert.That(header.OpCode).IsEqualTo(CacheOpCode.GetMany);
      await Assert.That(body.Length).IsEqualTo(sizeof(ushort) + sizeof(ushort) + 5000 + sizeof(ushort) + 300);
   }

   [Test]
   [Arguments(CacheErrorCode.InvalidKey, CacheResponseStatus.BadRequest)]
   [Arguments(CacheErrorCode.KeyTooLong, CacheResponseStatus.BadRequest)]
   [Arguments(CacheErrorCode.InvalidTtl, CacheResponseStatus.BadRequest)]
   [Arguments(CacheErrorCode.ValueTooLarge, CacheResponseStatus.ValueTooLarge)]
   [Arguments(CacheErrorCode.MemoryLimitExceeded, CacheResponseStatus.MemoryLimitExceeded)]
   [Arguments(CacheErrorCode.InvalidOperation, CacheResponseStatus.InvalidOperation)]
   [Arguments(CacheErrorCode.TypeMismatch, CacheResponseStatus.TypeMismatch)]
   [Arguments(CacheErrorCode.Unauthorized, CacheResponseStatus.Unauthorized)]
   [Arguments(CacheErrorCode.ServerBusy, CacheResponseStatus.ServerBusy)]
   [Arguments(CacheErrorCode.SlotRedirect, CacheResponseStatus.Moved)]
   [Arguments(CacheErrorCode.InternalError, CacheResponseStatus.InternalError)]
   public async Task MapErrorCodeToStatusProducesExpectedWireStatus(CacheErrorCode code, CacheResponseStatus expected)
   {
      await Assert.That(CacheFrameCodec.MapErrorCodeToStatus(code)).IsEqualTo(expected);
   }

   [Test]
   [Arguments(CacheResponseStatus.BadRequest, CacheErrorCode.InvalidOperation)]
   [Arguments(CacheResponseStatus.Unauthorized, CacheErrorCode.Unauthorized)]
   [Arguments(CacheResponseStatus.ValueTooLarge, CacheErrorCode.ValueTooLarge)]
   [Arguments(CacheResponseStatus.MemoryLimitExceeded, CacheErrorCode.MemoryLimitExceeded)]
   [Arguments(CacheResponseStatus.InvalidOperation, CacheErrorCode.InvalidOperation)]
   [Arguments(CacheResponseStatus.TypeMismatch, CacheErrorCode.TypeMismatch)]
   [Arguments(CacheResponseStatus.ServerBusy, CacheErrorCode.ServerBusy)]
   [Arguments(CacheResponseStatus.Moved, CacheErrorCode.SlotRedirect)]
   [Arguments(CacheResponseStatus.Ask, CacheErrorCode.SlotRedirect)]
   [Arguments(CacheResponseStatus.ClusterDown, CacheErrorCode.NotConnected)]
   [Arguments(CacheResponseStatus.InternalError, CacheErrorCode.InternalError)]
   public async Task MapStatusToErrorCodeProducesExpectedClientErrorCode(CacheResponseStatus status, CacheErrorCode expected)
   {
      await Assert.That(CacheFrameCodec.MapStatusToErrorCode(status)).IsEqualTo(expected);
   }

   private static byte[] ExtractBody(ReadOnlySpan<byte> frame)
   {
      return frame[CacheProtocolConstants.HeaderSize..].ToArray();
   }

   private static ReadOnlySequence<byte> BuildOneByteSegments(byte[] raw)
   {
      var head = new TestMemorySegment(raw.AsMemory(0, 1));
      var tail = head;
      for (var i = 1; i < raw.Length; i++)
      {
         tail = tail.Append(raw.AsMemory(i, 1));
      }

      return new ReadOnlySequence<byte>(head, 0, tail, 1);
   }

   private static async Task AssertTruncationAndTrailingRejectedAsync(
      byte[] validBody,
      Func<ReadOnlySpan<byte>, bool> tryDecode)
   {
      for (var len = 0; len < validBody.Length; len++)
      {
         await Assert.That(tryDecode(validBody.AsSpan(0, len))).IsFalse();
      }

      var withTrailing = new byte[validBody.Length + 1];
      validBody.CopyTo(withTrailing, 0);
      await Assert.That(tryDecode(withTrailing)).IsFalse();
   }
}
