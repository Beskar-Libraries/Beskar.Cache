using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;
using Beskar.Cache.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class AuditContractsAndProtocolRegressionTests
{
   [Test]
   [Arguments((byte)17)]
   [Arguments((byte)64)]
   [Arguments((byte)255)]
   public async Task CachePrimitiveValueConstructorRejectsByteLengthExceedingInlineMax(byte invalidLength)
   {
      await Assert.That(() => new CachePrimitiveValue(CacheValueKind.RawBytes, 0UL, 0UL, invalidLength))
         .Throws<ArgumentOutOfRangeException>();
   }

   [Test]
   [Arguments(new byte[] { 0xFF, 0xFE })]
   [Arguments(new byte[] { 0x80 })]
   [Arguments(new byte[] { 0xC0, 0xAF })]
   [Arguments(new byte[] { 0xED, 0xA0, 0x80 })]
   [Arguments(new byte[] { 0xF4, 0x90, 0x80, 0x80 })]
   public async Task Utf8StringCacheCodecRejectsInvalidUtf8ByteSequences(byte[] invalidUtf8)
   {
      var decoded = Utf8StringCacheCodec.Instance.TryDecode(invalidUtf8, out _);
      await Assert.That(decoded).IsFalse();
   }

   [Test]
   public async Task ClientExtensionsGetAsyncCatchesThrowingCodecTryDecode()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var client = new InMemoryCacheClient(engine, ownsEngine: false);
      var codec = new ThrowingDecodeCacheCodec();

      var set = await client.SetAsync("throw:decode", "hello", codec);
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var get = await client.GetAsync("throw:decode", codec);
      await Assert.That(get.Failed).IsTrue();
      await Assert.That(get.Error.Code).IsEqualTo(CacheErrorCode.SerializationFailed);
   }

   [Test]
   public async Task ClientExtensionsSubtractAndDecrementValidateNullClientBeforeOverflow()
   {
      object? rawNull = null;
      var nullClient = System.Runtime.CompilerServices.Unsafe.As<object?, ICacheClient>(ref rawNull);

      await Assert.That(async () => await nullClient.DecrementAsync("k", long.MinValue)).Throws<ArgumentNullException>();
      await Assert.That(async () => await nullClient.SubtractNumberAsync("k", int.MinValue)).Throws<ArgumentNullException>();
   }

   [Test]
   public async Task ProtocolWriteGetManyResponseRejectsBatchCountExceedingLimit()
   {
      var oversizedResults = new CacheGetResult[CacheProtocolConstants.MaxBatchKeyCount + 1];
      var oversizedSnapshots = new CacheEntrySnapshot[CacheProtocolConstants.MaxBatchKeyCount + 1];
      var writer = new ArrayBufferWriter<byte>();

      await Assert.That(() => CacheFrameCodec.WriteGetManyResponse(writer, 1, oversizedResults))
         .Throws<ArgumentOutOfRangeException>();

      await Assert.That(() => CacheFrameCodec.WriteGetManyResponse(writer, 2, oversizedSnapshots))
         .Throws<ArgumentOutOfRangeException>();
   }

   [Test]
   [Arguments(CacheValueKind.RawBytes, (byte)8)]
   [Arguments(CacheValueKind.Utf8String, (byte)8)]
   [Arguments(CacheValueKind.Boolean, (byte)1)]
   [Arguments(CacheValueKind.Guid, (byte)16)]
   [Arguments(CacheValueKind.Int64, (byte)4)]
   [Arguments(CacheValueKind.Decimal, (byte)8)]
   [Arguments(CacheValueKind.Int32, (byte)0)]
   public async Task ProtocolTryDecodeAddNumberResponseRejectsNonNumericKindAndMismatchedLength(
      CacheValueKind kind,
      byte byteLength)
   {
      var body = new byte[sizeof(byte) + sizeof(byte) + sizeof(ulong) + sizeof(ulong) + sizeof(long)];
      body[0] = (byte)kind;
      body[1] = byteLength;

      var ok = CacheFrameCodec.TryDecodeAddNumberResponse(body, out _);
      await Assert.That(ok).IsFalse();
   }

   [Test]
   public async Task ProtocolTryDecodeGetManyResponseRejectsImpossibleCountWithoutLargeAllocation()
   {
      var truncatedBody = new byte[2];
      BinaryPrimitives.WriteUInt16LittleEndian(truncatedBody, (ushort)CacheProtocolConstants.MaxBatchKeyCount);

      _ = CacheFrameCodec.TryDecodeGetManyResponse(truncatedBody, out _);

      var before = GC.GetAllocatedBytesForCurrentThread();
      var ok = CacheFrameCodec.TryDecodeGetManyResponse(truncatedBody, out _);
      var after = GC.GetAllocatedBytesForCurrentThread();

      await Assert.That(ok).IsFalse();
      await Assert.That(after - before).IsLessThan(4096L);
   }

   [Test]
   public async Task RemoteCacheClientRejectsTrailingGarbageInFixedResponses()
   {
      using var listener = new TcpListener(IPAddress.Loopback, 0);
      listener.Start();
      var endPoint = (IPEndPoint)listener.LocalEndpoint;

      var serverTask = Task.Run(async () =>
      {
         using var tcp = await listener.AcceptTcpClientAsync();
         await using var stream = tcp.GetStream();

         while (true)
         {
            var header = new byte[CacheProtocolConstants.HeaderSize];
            var read = await ReadHeaderOrEofAsync(stream, header);
            if (!read)
            {
               break;
            }

            var opCode = (CacheOpCode)header[3];
            var corrId = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
            var bodyLen = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12, 4));
            if (bodyLen > 0)
            {
               var body = new byte[bodyLen];
               await stream.ReadExactlyAsync(body);
            }

            var writer = new ArrayBufferWriter<byte>(64);
            switch (opCode)
            {
               case CacheOpCode.Hello:
                  CacheFrameCodec.WriteHelloResponse(writer, corrId, 1024 * 1024, 0, CacheTopologyMode.Standalone, 0);
                  break;
               case CacheOpCode.Set:
                  WriteTrailingFrame(writer, CacheResponseStatus.Ok, corrId, sizeof(long) + 1);
                  break;
               case CacheOpCode.Exists:
                  WriteTrailingFrame(writer, CacheResponseStatus.Ok, corrId, (sizeof(long) * 2) + 1);
                  break;
               case CacheOpCode.DeleteIfVersion:
                  WriteTrailingFrame(writer, CacheResponseStatus.Ok, corrId, sizeof(long) + 1);
                  break;
               case CacheOpCode.Touch:
                  WriteTrailingFrame(writer, CacheResponseStatus.Ok, corrId, sizeof(long) + 1);
                  break;
               case CacheOpCode.Increment:
                  WriteTrailingFrame(writer, CacheResponseStatus.Ok, corrId, (sizeof(long) * 2) + 1);
                  break;
               case CacheOpCode.DeleteMany:
                  WriteTrailingFrame(writer, CacheResponseStatus.Ok, corrId, sizeof(int) + 1);
                  break;
               case CacheOpCode.Ping:
                  WriteTrailingFrame(writer, CacheResponseStatus.Ok, corrId, sizeof(long) + 1);
                  break;
               case CacheOpCode.Delete:
               case CacheOpCode.Clear:
                  WriteTrailingFrame(writer, CacheResponseStatus.Ok, corrId, 1);
                  break;
               default:
                  CacheFrameCodec.WriteEmptyResponse(writer, CacheResponseStatus.BadRequest, corrId);
                  break;
            }

            await stream.WriteAsync(writer.WrittenMemory);
            await stream.FlushAsync();
         }
      });

      await using var client = RemoteCacheClient.CreateTcp(
         endPoint,
         new RemoteCacheClientOptions
         {
            AutoReconnect = false,
            OperationTimeout = TimeSpan.FromSeconds(3)
         });

      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();

      var setRes = await client.SetStringAsync("k", "v");
      var existsRes = await client.ExistsAsync("k");
      var cadRes = await client.DeleteIfVersionAsync("k", 1);
      var touchRes = await client.TouchAsync("k", TimeSpan.FromSeconds(5));
      var incRes = await client.IncrementAsync("k", 1);
      var delManyRes = await client.DeleteManyAsync(["k"]);
      var pingRes = await client.PingAsync();
      var delRes = await client.DeleteAsync("k");
      var clearRes = await client.ClearAsync();

      await Assert.That(setRes.Failed && setRes.Error.Code == CacheErrorCode.ProtocolError).IsTrue();
      await Assert.That(existsRes.Failed && existsRes.Error.Code == CacheErrorCode.ProtocolError).IsTrue();
      await Assert.That(cadRes.Failed && cadRes.Error.Code == CacheErrorCode.ProtocolError).IsTrue();
      await Assert.That(touchRes.Failed && touchRes.Error.Code == CacheErrorCode.ProtocolError).IsTrue();
      await Assert.That(incRes.Failed && incRes.Error.Code == CacheErrorCode.ProtocolError).IsTrue();
      await Assert.That(delManyRes.Failed && delManyRes.Error.Code == CacheErrorCode.ProtocolError).IsTrue();
      await Assert.That(pingRes.Failed && pingRes.Error.Code == CacheErrorCode.ProtocolError).IsTrue();
      await Assert.That(delRes.Failed && delRes.Error.Code == CacheErrorCode.ProtocolError).IsTrue();
      await Assert.That(clearRes.Failed && clearRes.Error.Code == CacheErrorCode.ProtocolError).IsTrue();

      await client.DisposeAsync();
      await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
   }

   private static void WriteTrailingFrame(IBufferWriter<byte> writer, CacheResponseStatus status, uint corrId, int bodyLen)
   {
      var total = CacheProtocolConstants.HeaderSize + bodyLen;
      var span = writer.GetSpan(total);
      CacheFrameCodec.WriteHeader(span, (byte)status, corrId, 0, bodyLen);
      span.Slice(CacheProtocolConstants.HeaderSize, bodyLen).Clear();
      span[total - 1] = 0xAA;
      writer.Advance(total);
   }

   private static async Task<bool> ReadHeaderOrEofAsync(NetworkStream stream, byte[] buffer)
   {
      var offset = 0;
      while (offset < buffer.Length)
      {
         var n = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset));
         if (n == 0)
         {
            return false;
         }

         offset += n;
      }

      return true;
   }
}
