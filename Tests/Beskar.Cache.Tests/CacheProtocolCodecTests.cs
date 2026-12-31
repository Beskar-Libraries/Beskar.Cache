using System.Buffers;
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

public sealed class CacheProtocolCodecTests
{
   [Test]
   public async Task TryReadFrameRejectsInvalidMagic()
   {
      var bytes = new byte[CacheProtocolConstants.HeaderSize];
      bytes[0] = 0xDE;
      bytes[1] = 0xAD;

      var sequence = new ReadOnlySequence<byte>(bytes);
      var parsed = CacheFrameCodec.TryReadFrame(
         ref sequence,
         CacheProtocolConstants.DefaultMaxFrameBodyBytes,
         out _,
         out _,
         out var error);

      await Assert.That(parsed).IsFalse();
      await Assert.That(error.Code).IsEqualTo(CacheErrorCode.ProtocolError);
   }

   [Test]
   public async Task TryReadFrameRejectsUnsupportedVersion()
   {
      var bytes = new byte[CacheProtocolConstants.HeaderSize];
      CacheFrameCodec.WriteHeader(bytes, (byte)CacheOpCode.Ping, 1, 0, 0);
      bytes[2] = 99;

      var sequence = new ReadOnlySequence<byte>(bytes);
      var parsed = CacheFrameCodec.TryReadFrame(
         ref sequence,
         CacheProtocolConstants.DefaultMaxFrameBodyBytes,
         out _,
         out _,
         out var error);

      await Assert.That(parsed).IsFalse();
      await Assert.That(error.Code).IsEqualTo(CacheErrorCode.ProtocolError);
   }

   [Test]
   public async Task TryReadFrameRejectsOversizedBody()
   {
      var bytes = new byte[CacheProtocolConstants.HeaderSize];
      CacheFrameCodec.WriteHeader(bytes, (byte)CacheOpCode.Set, 1, 0, 2048);

      var sequence = new ReadOnlySequence<byte>(bytes);
      var parsed = CacheFrameCodec.TryReadFrame(
         ref sequence,
         maxBodyLength: 1024,
         out _,
         out _,
         out var error);

      await Assert.That(parsed).IsFalse();
      await Assert.That(error.Code).IsEqualTo(CacheErrorCode.ProtocolError);
   }

   [Test]
   public async Task TryReadFrameHandlesFragmentedMultiSegmentSequence()
   {
      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteKeyRequest(writer, CacheOpCode.Get, 77, "fragmented:key"u8);

      var raw = writer.WrittenSpan.ToArray();
      var split = 7;

      var first = new TestMemorySegment(raw.AsMemory(0, split));
      var last = first.Append(raw.AsMemory(split));
      var sequence = new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);

      var parsed = CacheFrameCodec.TryReadFrame(
         ref sequence,
         CacheProtocolConstants.DefaultMaxFrameBodyBytes,
         out var header,
         out var body,
         out var error);

      await Assert.That(parsed).IsTrue();
      await Assert.That(error.Code).IsEqualTo(CacheErrorCode.None);
      await Assert.That(header.OpCode).IsEqualTo(CacheOpCode.Get);
      await Assert.That(header.CorrelationId).IsEqualTo(77u);
      await Assert.That((int)body.Length).IsEqualTo(sizeof(ushort) + "fragmented:key"u8.Length);
      await Assert.That(sequence.Length).IsEqualTo(0L);
   }

   [Test]
   public async Task RoundTripLargePayloadFrameExceeding4Kb()
   {
      var payload = new byte[12_000];
      new Random(42).NextBytes(payload);

      var writer = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteGetResponse(
         writer,
         91,
         new CacheGetResult(true, payload, 1234, 5678));

      var sequence = new ReadOnlySequence<byte>(writer.WrittenMemory);
      var parsed = CacheFrameCodec.TryReadFrame(
         ref sequence,
         CacheProtocolConstants.DefaultMaxFrameBodyBytes,
         out var header,
         out var body,
         out var error);

      await Assert.That(parsed).IsTrue();
      await Assert.That(error.Code).IsEqualTo(CacheErrorCode.None);
      await Assert.That(header.Status).IsEqualTo(CacheResponseStatus.Ok);
      await Assert.That(header.CorrelationId).IsEqualTo(91u);

      var decoded = CacheFrameCodec.TryDecodeGetResponse(body.ToArray(), out var result);
      await Assert.That(decoded).IsTrue();
      await Assert.That(result.Found).IsTrue();
      await Assert.That(result.Version).IsEqualTo(1234L);
      await Assert.That(result.ExpiresAtUtcTicks).IsEqualTo(5678L);
      await Assert.That(result.Value.Span.SequenceEqual(payload)).IsTrue();
   }
}
