using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.DependencyInjection;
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
using Beskar.Cache.Server.DependencyInjection;
using Beskar.Cache.Server.Hosting;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Networking.Transports.Tcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class ProtocolSecurityAndFuzzTests
{
   [Test]
   public async Task CodecAndServerSurviveDeterministicSeededBinaryFuzzing()
   {
      var rng = new Random(0x5EED_CAFE);

      for (var i = 0; i < 500; i++)
      {
         var len = rng.Next(0, 128);
         var raw = new byte[len];
         rng.NextBytes(raw);

         var seq = new ReadOnlySequence<byte>(raw);
         _ = CacheFrameCodec.TryReadFrame(ref seq, 4096, out _, out _, out _);
         _ = CacheFrameCodec.TryDecodeHelloResponse(raw, out _);
         _ = CacheFrameCodec.TryDecodeGetResponse(raw, out _);
         _ = CacheFrameCodec.TryDecodeGetResponse(new ReadOnlySequence<byte>(raw), out _);
         _ = CacheFrameCodec.TryDecodeGetPrimitiveResponse(new ReadOnlySequence<byte>(raw), out _, out _);
         _ = CacheFrameCodec.TryDecodeAddNumberResponse(raw, out _);
         _ = CacheFrameCodec.TryDecodeGetManyResponse(raw, out _);
         _ = CacheFrameCodec.TryDecodeStatsResponse(raw, out _);
      }

      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions
         {
            MaxFrameBodyBytes = 4096
         });

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var endpoint = (IPEndPoint)server.LocalAddress;

      for (var i = 0; i < 40; i++)
      {
         using var tcp = new TcpClient();
         await tcp.ConnectAsync(endpoint.Address, endpoint.Port);
         await using var stream = tcp.GetStream();

         var frameLen = rng.Next(1, 96);
         var payload = new byte[frameLen];
         rng.NextBytes(payload);

         if ((i & 1) == 0 && frameLen >= CacheProtocolConstants.HeaderSize)
         {
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0, 2), CacheProtocolConstants.Magic);
            payload[2] = CacheProtocolConstants.ProtocolVersion;
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(12, 4), frameLen - CacheProtocolConstants.HeaderSize);
         }

         await stream.WriteAsync(payload);
         await stream.FlushAsync();
         tcp.Client.Shutdown(SocketShutdown.Send);

         var sink = new byte[256];
         using var readCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
         try
         {
            while (await stream.ReadAsync(sink, readCts.Token) > 0)
            {
            }
         }
         catch (OperationCanceledException)
         {
         }
      }

      await using var healthyClient = RemoteCacheClient.CreateTcp(endpoint);
      var set = await healthyClient.SetStringAsync("after:fuzz", "ok");
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var get = await healthyClient.GetStringAsync("after:fuzz");
      await Assert.That(get.HasValue && get.Success.Found && get.Success.Value == "ok").IsTrue();
   }

   [Test]
   public async Task TcpClientAndServerHandleLargeKeysExceeding4KbAcrossAllCommands()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         MaxKeyLengthBytes = 16_384,
         ExpirationScanInterval = TimeSpan.Zero
      });

      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0), engine);
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(
         server.LocalAddress,
         new RemoteCacheClientOptions
         {
            MaxKeyLengthBytes = 16_384
         });

      var largeKey = "large:{tag}:" + new string('k', 8192);

      var set = await client.SetStringAsync(largeKey, "large-key-val");
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var get = await client.GetStringAsync(largeKey);
      await Assert.That(get.HasValue && get.Success.Found && get.Success.Value == "large-key-val").IsTrue();

      var exists = await client.ExistsAsync(largeKey);
      await Assert.That(exists.HasValue && exists.Success.Exists).IsTrue();

      var touch = await client.TouchAsync(largeKey, TimeSpan.FromMinutes(5));
      await Assert.That(touch.HasValue && touch.Success.Found).IsTrue();

      var delIfVer = await client.DeleteIfVersionAsync(largeKey, set.Success.Version);
      await Assert.That(delIfVer.HasValue && delIfVer.Success.Deleted).IsTrue();

      var inc = await client.IncrementAsync(largeKey, 7);
      await Assert.That(inc.HasValue && inc.Success.Value == 7).IsTrue();

      var addNum = await client.AddNumberAsync(largeKey, 3L);
      await Assert.That(addNum.HasValue && addNum.Success.Value == 10L).IsTrue();

      var del = await client.DeleteAsync(largeKey);
      await Assert.That(del.HasValue && del.Success).IsTrue();
   }

   [Test]
   public async Task TcpClientRejectsOversizedSetAndBatchBeforeWritingAndKeepsSocketHealthy()
   {
      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions
         {
            MaxFrameBodyBytes = 2048
         });

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(
         server.LocalAddress,
         new RemoteCacheClientOptions
         {
            AutoReconnect = false,
            MaxFrameBodyBytes = 65536
         });

      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();

      var nearLimitPayload = new byte[2030];
      var oversizedSet = await client.SetAsync("boundary:key", nearLimitPayload);
      await Assert.That(oversizedSet.Failed).IsTrue();
      await Assert.That(oversizedSet.Error.Code).IsEqualTo(CacheErrorCode.ValueTooLarge);

      var manyKeys = new string[300];
      for (var i = 0; i < manyKeys.Length; i++)
      {
         manyKeys[i] = "batch-boundary-key-12345-" + i;
      }

      var oversizedBatch = await client.GetManyAsync(manyKeys);
      await Assert.That(oversizedBatch.Failed).IsTrue();
      await Assert.That(oversizedBatch.Error.Code).IsEqualTo(CacheErrorCode.ValueTooLarge);

      await Assert.That(client.IsConnected).IsTrue();

      var healthy = await client.SetStringAsync("still:alive", "yes");
      await Assert.That(healthy.HasValue && healthy.Success.IsStored).IsTrue();
   }

   [Test]
   public async Task ServerRejectsTrailingGarbageBytesInFramedCommands()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var endpoint = (IPEndPoint)server.LocalAddress;

      using var tcp = new TcpClient();
      await tcp.ConnectAsync(endpoint.Address, endpoint.Port);
      await using var stream = tcp.GetStream();

      var statsWithGarbage = new byte[CacheProtocolConstants.HeaderSize + 1];
      CacheFrameCodec.WriteHeader(statsWithGarbage, (byte)CacheOpCode.Stats, 1, 0, 1);
      statsWithGarbage[CacheProtocolConstants.HeaderSize] = 0xAA;

      await stream.WriteAsync(statsWithGarbage);
      await stream.FlushAsync();

      var responseHeader = new byte[CacheProtocolConstants.HeaderSize];
      await stream.ReadExactlyAsync(responseHeader);

      var status = (CacheResponseStatus)responseHeader[3];
      var bodyLen = BinaryPrimitives.ReadInt32LittleEndian(responseHeader.AsSpan(12, 4));
      if (bodyLen > 0)
      {
         var msgBuf = new byte[bodyLen];
         await stream.ReadExactlyAsync(msgBuf);
      }

      await Assert.That(status).IsEqualTo(CacheResponseStatus.BadRequest);
   }

   [Test]
   public async Task InMemoryCacheClientEnforcesDisposedAcrossEveryOperation()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero });
      var client = new InMemoryCacheClient(engine, ownsEngine: false);
      await client.DisposeAsync();

      var keyBytes = "k"u8.ToArray();
      var valBytes = "v"u8.ToArray();
      CachePrimitiveCodec.TryEncode(1L, out var delta);

      await Assert.That((await client.GetAsync("k")).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.GetAsync(keyBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.GetPrimitiveAsync("k")).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.SetAsync("k", valBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.SetAsync(keyBytes, valBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.SetPrimitiveAsync("k", delta)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.DeleteAsync("k")).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.DeleteAsync(keyBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.DeleteIfVersionAsync("k", 1)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.ExistsAsync("k")).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.ExistsAsync(keyBytes)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.TouchAsync("k", TimeSpan.FromSeconds(5))).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.IncrementAsync("k", 1)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.AddNumberAsync("k", delta)).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.GetManyAsync(["k"])).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.DeleteManyAsync(["k"])).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.GetStatsAsync()).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.ClearAsync()).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
      await Assert.That((await client.PingAsync()).Error.Code).IsEqualTo(CacheErrorCode.Disposed);
   }

   [Test]
   public async Task DependencyInjectionMultipleServiceProvidersIsolateAuthTokenLifetime()
   {
      var serverServices = new ServiceCollection();
      serverServices.AddBeskarCacheTcpServer(
         new IPEndPoint(IPAddress.Loopback, 0),
         configureEngine: e => e.ExpirationScanInterval = TimeSpan.Zero,
         configureServer: s => s.AuthToken = "di-shared-secret-token");

      await using var sp1 = serverServices.BuildServiceProvider();
      await using var sp2 = serverServices.BuildServiceProvider();

      var server1 = sp1.GetRequiredService<CacheServer>();
      await Assert.That((await server1.StartAsync()).HasValue).IsTrue();
      await sp1.DisposeAsync();

      var server2 = sp2.GetRequiredService<CacheServer>();
      await Assert.That((await server2.StartAsync()).HasValue).IsTrue();

      var endpoint2 = (IPEndPoint)server2.LocalAddress;

      var clientServices = new ServiceCollection();
      clientServices.AddBeskarTcpCacheClient(
         endpoint2.Address.ToString(),
         endpoint2.Port,
         configureClient: c => c.AuthToken = "di-shared-secret-token");

      await using var cp1 = clientServices.BuildServiceProvider();
      await using var cp2 = clientServices.BuildServiceProvider();

      var client1 = cp1.GetRequiredService<ICacheClient>();
      await Assert.That((await client1.SetStringAsync("di:k1", "v1")).HasValue).IsTrue();
      await cp1.DisposeAsync();

      var client2 = cp2.GetRequiredService<ICacheClient>();
      var read2 = await client2.GetStringAsync("di:k1");
      await Assert.That(read2.HasValue && read2.Success.Found && read2.Success.Value == "v1").IsTrue();
   }

   [Test]
   public async Task DependencyInjectionDuplicateServerRegistrationAddsSingleHostedService()
   {
      var services = new ServiceCollection();
      var ep = new IPEndPoint(IPAddress.Loopback, 0);

      services.AddBeskarCacheTcpServer(ep);
      services.AddBeskarCacheTcpServer(ep);

      await using var sp = services.BuildServiceProvider();
      var hosted = sp.GetServices<IHostedService>().OfType<CacheServerHostedService>().ToArray();

      await Assert.That(hosted.Length).IsEqualTo(1);
   }

   [Test]
   public async Task ServerEnforcesMaxConnectionsAndRecoversAfterDisconnect()
   {
      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions
         {
            MaxConnections = 2
         });

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var c1 = RemoteCacheClient.CreateTcp(server.LocalAddress, new RemoteCacheClientOptions { AutoReconnect = false });
      await using var c2 = RemoteCacheClient.CreateTcp(server.LocalAddress, new RemoteCacheClientOptions { AutoReconnect = false });
      await using var c3 = RemoteCacheClient.CreateTcp(server.LocalAddress, new RemoteCacheClientOptions { AutoReconnect = false, ConnectTimeout = TimeSpan.FromMilliseconds(500) });

      await Assert.That((await c1.ConnectAsync()).HasValue).IsTrue();
      await Assert.That((await c2.ConnectAsync()).HasValue).IsTrue();

      var thirdConnect = await c3.ConnectAsync();
      await Assert.That(thirdConnect.Failed).IsTrue();

      await c1.DisconnectAsync();

      var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(3);
      while (server.ActiveConnectionCount >= 2 && DateTimeOffset.UtcNow < deadline)
      {
         await Task.Delay(10);
      }

      var recovered = await c3.ConnectAsync();
      await Assert.That(recovered.HasValue).IsTrue();
      await Assert.That((await c3.PingAsync()).HasValue).IsTrue();
   }

   [Test]
   public async Task CodecRejectsInvalidWireEnumValues()
   {
      var badHello = new byte[sizeof(int) + sizeof(uint) + sizeof(byte) + sizeof(long)];
      BinaryPrimitives.WriteInt32LittleEndian(badHello.AsSpan(0, 4), 4096);
      badHello[8] = 99;
      await Assert.That(CacheFrameCodec.TryDecodeHelloResponse(badHello, out _)).IsFalse();

      var badGet = new byte[sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(int)];
      badGet[0] = 250;
      await Assert.That(CacheFrameCodec.TryDecodeGetResponse(badGet, out _)).IsFalse();
      await Assert.That(CacheFrameCodec.TryDecodeGetPrimitiveResponse(new ReadOnlySequence<byte>(badGet), out _, out _)).IsFalse();

      var badAdd = new byte[sizeof(byte) + sizeof(byte) + sizeof(ulong) + sizeof(ulong) + sizeof(long)];
      badAdd[0] = 250;
      badAdd[1] = 8;
      await Assert.That(CacheFrameCodec.TryDecodeAddNumberResponse(badAdd, out _)).IsFalse();
   }

   [Test]
   public async Task TcpServerAndClientRoundTripOverSelfSignedTlsWithAuth()
   {
      using var serverCert = CreateSelfSignedLoopbackCertificate();
      var expectedThumbprint = serverCert.Thumbprint;

      var serverTcp = new TcpTransportOptions
      {
         UseSsl = true,
         NoDelay = true,
         SslServerOptions = new SslServerAuthenticationOptions
         {
            ServerCertificate = serverCert,
            ClientCertificateRequired = false,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
         }
      };

      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions
         {
            AuthToken = "tls-auth-secret"
         },
         tcpOptions: serverTcp);

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      var clientTcp = new TcpTransportOptions
      {
         UseSsl = true,
         NoDelay = true,
         SslClientOptions = new SslClientAuthenticationOptions
         {
            TargetHost = "localhost",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            RemoteCertificateValidationCallback = (_, cert, _, _) =>
               cert is X509Certificate2 cert2
               && string.Equals(cert2.Thumbprint, expectedThumbprint, StringComparison.OrdinalIgnoreCase)
         }
      };

      await using var client = RemoteCacheClient.CreateTcp(
         server.LocalAddress,
         new RemoteCacheClientOptions
         {
            AuthToken = "tls-auth-secret",
            ConnectionPoolSize = 2
         },
         clientTcp);

      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();

      var set = await client.SetValueAsync("tls:balance", 500.25m);
      await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();

      var add = await client.AddNumberAsync("tls:balance", 25.50m);
      await Assert.That(add.HasValue && add.Success.Value == 525.75m).IsTrue();

      var read = await client.GetValueAsync<decimal>("tls:balance");
      await Assert.That(read.HasValue && read.Success.Found && read.Success.Value == 525.75m).IsTrue();
   }

   private static X509Certificate2 CreateSelfSignedLoopbackCertificate()
   {
      using var rsa = RSA.Create(2048);
      var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
      var san = new SubjectAlternativeNameBuilder();
      san.AddDnsName("localhost");
      san.AddIpAddress(IPAddress.Loopback);
      req.CertificateExtensions.Add(san.Build());

      using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
      var pfx = ephemeral.Export(X509ContentType.Pfx);
      return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.Exportable);
   }
}
