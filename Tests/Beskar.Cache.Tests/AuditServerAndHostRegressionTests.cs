using System.Buffers;
using System.Buffers.Binary;
using System.Collections;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Host;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Cache.Tests.Support;
using Beskar.Networking.Transports.Memory;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class AuditServerAndHostRegressionTests
{
   [Test]
   public async Task ServerRejectsClientFramesWithZeroCorrelationIdAsProtocolViolation()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var ep = (IPEndPoint)server.LocalAddress;

      using var tcp = new TcpClient();
      await tcp.ConnectAsync(ep.Address, ep.Port);
      await using var stream = tcp.GetStream();

      var writer = new ArrayBufferWriter<byte>(64);
      CacheFrameCodec.WriteSetRequest(writer, correlationId: 0, "smuggled:k"u8, "smuggled:v"u8, default);
      await stream.WriteAsync(writer.WrittenMemory);
      await stream.FlushAsync();

      var buf = new byte[64];
      using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
      var n = await stream.ReadAsync(buf, cts.Token);
      await Assert.That(n).IsEqualTo(0);

      var engineCheck = server.Engine.Get("smuggled:k"u8);
      await Assert.That(engineCheck.HasValue && !engineCheck.Success.Found).IsTrue();
   }

   [Test]
   public async Task ServerClosesSessionAfterFailedHelloAuthPreventingSingleSocketBruteForce()
   {
      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions
         {
            AuthToken = "correct-secret-token"
         });

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var ep = (IPEndPoint)server.LocalAddress;

      using var tcp = new TcpClient();
      await tcp.ConnectAsync(ep.Address, ep.Port);
      await using var stream = tcp.GetStream();

      var badHello = new ArrayBufferWriter<byte>(64);
      CacheFrameCodec.WriteHelloRequest(badHello, 1, 0, "wrong-guess-1"u8);
      await stream.WriteAsync(badHello.WrittenMemory);
      await stream.FlushAsync();

      var resp1 = await ReadSingleFrameAsync(stream);
      await Assert.That(resp1.Status).IsEqualTo(CacheResponseStatus.Unauthorized);

      var goodHello = new ArrayBufferWriter<byte>(64);
      CacheFrameCodec.WriteHelloRequest(goodHello, 2, 0, "correct-secret-token"u8);
      var closedOrFailed = false;
      try
      {
         await stream.WriteAsync(goodHello.WrittenMemory);
         await stream.FlushAsync();
         var probe = new byte[CacheProtocolConstants.HeaderSize];
         using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
         var n = await stream.ReadAsync(probe, cts.Token);
         closedOrFailed = n == 0;
      }
      catch (IOException)
      {
         closedOrFailed = true;
      }
      catch (SocketException)
      {
         closedOrFailed = true;
      }

      await Assert.That(closedOrFailed).IsTrue();
   }

   [Test]
   public async Task ServerRevokesAndClosesAuthenticatedSessionOnRepeatedFailedHello()
   {
      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions
         {
            AuthToken = "real-secret"
         });

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var ep = (IPEndPoint)server.LocalAddress;

      using var tcp = new TcpClient();
      await tcp.ConnectAsync(ep.Address, ep.Port);
      await using var stream = tcp.GetStream();

      var okHello = new ArrayBufferWriter<byte>(64);
      CacheFrameCodec.WriteHelloRequest(okHello, 1, 0, "real-secret"u8);
      await stream.WriteAsync(okHello.WrittenMemory);
      await stream.FlushAsync();
      var resp1 = await ReadSingleFrameAsync(stream);
      await Assert.That(resp1.Status).IsEqualTo(CacheResponseStatus.Ok);

      var badReHello = new ArrayBufferWriter<byte>(64);
      CacheFrameCodec.WriteHelloRequest(badReHello, 2, 0, "wrong-secret"u8);
      await stream.WriteAsync(badReHello.WrittenMemory);
      await stream.FlushAsync();
      var resp2 = await ReadSingleFrameAsync(stream);
      await Assert.That(resp2.Status).IsEqualTo(CacheResponseStatus.Unauthorized);

      var ping = new ArrayBufferWriter<byte>(32);
      CacheFrameCodec.WritePingRequest(ping, 3, 12345L);
      var closedAfterBadReHello = false;
      try
      {
         await stream.WriteAsync(ping.WrittenMemory);
         await stream.FlushAsync();
         var probe = new byte[CacheProtocolConstants.HeaderSize];
         using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
         var n = await stream.ReadAsync(probe, cts.Token);
         closedAfterBadReHello = n == 0;
      }
      catch (IOException)
      {
         closedAfterBadReHello = true;
      }
      catch (SocketException)
      {
         closedAfterBadReHello = true;
      }

      await Assert.That(closedAfterBadReHello).IsTrue();
   }

   [Test]
   public async Task ServerDeleteManyMalformedFrameDoesNotPartiallyDeleteEarlierKeys()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var ep = (IPEndPoint)server.LocalAddress;

      await Assert.That(server.Engine.Set("keep:1"u8, "alive"u8).HasValue).IsTrue();
      await Assert.That(server.Engine.Set("keep:2"u8, "alive"u8).HasValue).IsTrue();

      using var tcp = new TcpClient();
      await tcp.ConnectAsync(ep.Address, ep.Port);
      await using var stream = tcp.GetStream();

      var key1 = "keep:1"u8;
      var bodyLen = sizeof(ushort) + sizeof(ushort) + key1.Length + sizeof(ushort) + 1;
      var frame = new byte[CacheProtocolConstants.HeaderSize + bodyLen];
      CacheFrameCodec.WriteHeader(frame, (byte)CacheOpCode.DeleteMany, 1, 0, bodyLen);
      var offset = CacheProtocolConstants.HeaderSize;
      BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), 2);
      offset += 2;
      BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), (ushort)key1.Length);
      offset += 2;
      key1.CopyTo(frame.AsSpan(offset));
      offset += key1.Length;
      BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), 10);
      frame[offset + 2] = (byte)'x';

      await stream.WriteAsync(frame);
      await stream.FlushAsync();

      var resp = await ReadSingleFrameAsync(stream);
      await Assert.That(resp.Status).IsEqualTo(CacheResponseStatus.BadRequest);
      await Assert.That(server.Engine.Exists("keep:1"u8).Success.Exists).IsTrue();

      var validBatch = new ArrayBufferWriter<byte>(64);
      CacheFrameCodec.TryWriteKeyBatchRequest(validBatch, CacheOpCode.DeleteMany, 2, ["keep:2"], 1024, out _);
      var withTrailing = new byte[validBatch.WrittenCount + 1];
      validBatch.WrittenSpan.CopyTo(withTrailing);
      var origLen = BinaryPrimitives.ReadInt32LittleEndian(withTrailing.AsSpan(12, 4));
      BinaryPrimitives.WriteInt32LittleEndian(withTrailing.AsSpan(12, 4), origLen + 1);
      withTrailing[^1] = 0x99;

      await stream.WriteAsync(withTrailing);
      await stream.FlushAsync();

      var resp2 = await ReadSingleFrameAsync(stream);
      await Assert.That(resp2.Status).IsEqualTo(CacheResponseStatus.BadRequest);
      await Assert.That(server.Engine.Exists("keep:2"u8).Success.Exists).IsTrue();
   }

   [Test]
   public async Task ServerGetManyMalformedFrameDoesNotMutateHitStatsOrSlidingTtl()
   {
      var clock = new ManualTimeProvider(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0), engine);
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var ep = (IPEndPoint)server.LocalAddress;

      await Assert.That(engine.Set("slide:k"u8, "v"u8, CacheEntryOptions.WithSliding(TimeSpan.FromSeconds(10))).HasValue).IsTrue();
      var initialExpiry = engine.Exists("slide:k"u8).Success.ExpiresAtUtcTicks;
      clock.Advance(TimeSpan.FromSeconds(5));

      using var tcp = new TcpClient();
      await tcp.ConnectAsync(ep.Address, ep.Port);
      await using var stream = tcp.GetStream();

      var key1 = "slide:k"u8;
      var bodyLen = sizeof(ushort) + sizeof(ushort) + key1.Length + sizeof(ushort);
      var frame = new byte[CacheProtocolConstants.HeaderSize + bodyLen];
      CacheFrameCodec.WriteHeader(frame, (byte)CacheOpCode.GetMany, 1, 0, bodyLen);
      var offset = CacheProtocolConstants.HeaderSize;
      BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), 2);
      offset += 2;
      BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), (ushort)key1.Length);
      offset += 2;
      key1.CopyTo(frame.AsSpan(offset));
      offset += key1.Length;
      BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset), 5);

      await stream.WriteAsync(frame);
      await stream.FlushAsync();

      var resp = await ReadSingleFrameAsync(stream);
      await Assert.That(resp.Status).IsEqualTo(CacheResponseStatus.BadRequest);
      await Assert.That(engine.GetStats().Hits).IsEqualTo(0L);
      await Assert.That(engine.Exists("slide:k"u8).Success.ExpiresAtUtcTicks).IsEqualTo(initialExpiry);
   }

   [Test]
   public async Task ServerGetOversizedEngineEntryReturnsValueTooLargeAndKeepsClientConnected()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         MaxValueLengthBytes = 8192,
         ExpirationScanInterval = TimeSpan.Zero
      });

      await Assert.That(engine.Set("oversized:entry"u8, new byte[4096]).HasValue).IsTrue();
      await Assert.That(engine.Set("small:entry"u8, "ok"u8).HasValue).IsTrue();

      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         engine,
         new CacheServerOptions
         {
            MaxFrameBodyBytes = 1024
         });

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(
         server.LocalAddress,
         new RemoteCacheClientOptions
         {
            AutoReconnect = false,
            MaxFrameBodyBytes = 1024
         });

      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();

      var oversizedGet = await client.GetAsync("oversized:entry");
      await Assert.That(oversizedGet.Failed).IsTrue();
      await Assert.That(oversizedGet.Error.Code).IsEqualTo(CacheErrorCode.ValueTooLarge);
      await Assert.That(client.IsConnected).IsTrue();

      var healthyGet = await client.GetStringAsync("small:entry");
      await Assert.That(healthyGet.HasValue && healthyGet.Success.Found && healthyGet.Success.Value == "ok").IsTrue();
   }

   [Test]
   public async Task HostConfigurationRejectsMemoryOverflowMissingArgValueAndOversizedAuthToken()
   {
      await Assert.That(() => CacheHostConfiguration.Parse(["--max-memory-mb", "999999999999999"]))
         .Throws<ArgumentException>();

      await Assert.That(() => CacheHostConfiguration.Parse(["--max-scratch-mb", "999999999999999"]))
         .Throws<ArgumentException>();

      await Assert.That(() => CacheHostConfiguration.Parse(["--auth-token"]))
         .Throws<ArgumentException>();

      await Assert.That(() => CacheHostConfiguration.Parse(["--port"]))
         .Throws<ArgumentException>();

      var hugeToken = new string('s', ushort.MaxValue + 1);
      await Assert.That(() => CacheHostConfiguration.Parse(["--auth-token", hugeToken]))
         .Throws<ArgumentException>();
   }

   [Test]
   public async Task ServerStartAsyncRacingWithDisposeUnbindsAndReturnsFailure()
   {
      var bindEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var releaseBind = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var addr = "audit-race-bind-" + Guid.NewGuid().ToString("N");
      var inner = new MemoryNetworkListener(new MemoryEndPoint(addr), new MemoryTransportOptions());
      var listener = new AuditTestNetworkListener(inner, bindEntered, releaseBind);

      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      var server = new CacheServer(listener, engine, ownsEngine: false, ownsListener: true);

      var startTask = server.StartAsync().AsTask();
      await bindEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

      var disposeTask = server.DisposeAsync().AsTask();
      await disposeTask.WaitAsync(TimeSpan.FromSeconds(3));

      releaseBind.TrySetResult();
      var startResult = await startTask.WaitAsync(TimeSpan.FromSeconds(3));

      await Assert.That(startResult.Failed).IsTrue();
      await Assert.That(server.IsRunning).IsFalse();
      await Assert.That(listener.UnbindCallCount).IsGreaterThanOrEqualTo(2);
   }

   [Test]
   public async Task ServerDisposeAsyncStillDisposesOwnedEngineWhenListenerDisposeThrows()
   {
      var addr = "audit-throw-dispose-" + Guid.NewGuid().ToString("N");
      var inner = new MemoryNetworkListener(new MemoryEndPoint(addr), new MemoryTransportOptions());
      var listener = new AuditTestNetworkListener(inner, throwOnDispose: true);

      var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await Assert.That(engine.Set("k"u8, "v"u8).HasValue).IsTrue();
      var server = new CacheServer(listener, engine, ownsEngine: true, ownsListener: true);

      await Assert.That(async () => await server.DisposeAsync()).Throws<InvalidOperationException>();

      var afterDispose = engine.Get("k"u8);
      await Assert.That(afterDispose.Failed).IsTrue();
      await Assert.That(afterDispose.Error.Code).IsEqualTo(CacheErrorCode.Disposed);
   }

   [Test]
   public async Task ServerKeepsConnectionSlotUntilSessionDisposeCompletes()
   {
      var disposeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var releaseDispose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var addr = "audit-slow-dispose-" + Guid.NewGuid().ToString("N");
      var inner = new MemoryNetworkListener(new MemoryEndPoint(addr), new MemoryTransportOptions());
      var listener = new AuditTestNetworkListener(
         inner,
         wrapSession: s => new SlowDisposeNetworkSession(s, disposeEntered, releaseDispose));

      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      await using var server = new CacheServer(listener, engine, ownsEngine: false, ownsListener: true);
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      var memClient = new MemoryNetworkClient(new MemoryTransportOptions());
      var connectResult = await memClient.ConnectAsync(new MemoryEndPoint(addr));
      await Assert.That(connectResult.HasValue).IsTrue();
      await using var clientSession = connectResult.Success;

      await disposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
      await Assert.That(server.ActiveConnectionCount).IsEqualTo(1);

      releaseDispose.TrySetResult();

      var deadline = DateTime.UtcNow.AddSeconds(3);
      while (server.ActiveConnectionCount != 0 && DateTime.UtcNow < deadline)
      {
         await Task.Delay(5);
      }

      await Assert.That(server.ActiveConnectionCount).IsEqualTo(0);
   }

   private static async Task<(CacheResponseStatus Status, byte[] Body)> ReadSingleFrameAsync(NetworkStream stream)
   {
      var header = new byte[CacheProtocolConstants.HeaderSize];
      await stream.ReadExactlyAsync(header);
      var status = (CacheResponseStatus)header[3];
      var len = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12, 4));
      var body = len > 0 ? new byte[len] : [];
      if (len > 0)
      {
         await stream.ReadExactlyAsync(body);
      }

      return (status, body);
   }
}
