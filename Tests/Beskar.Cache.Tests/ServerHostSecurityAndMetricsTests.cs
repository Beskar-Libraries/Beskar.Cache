using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Host;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;
using Beskar.Cache.Server.Hosting;
using Beskar.Cache.Server.Internal;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Networking.Transports.Tcp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class ServerHostSecurityAndMetricsTests
{
   [Test]
   [Arguments(CacheOpCode.Ping)]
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
   public async Task ServerRejectsEveryUnauthenticatedCommandBeforeHello(CacheOpCode opCode)
   {
      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions
         {
            AuthToken = "required-token-123"
         });

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var ep = (IPEndPoint)server.LocalAddress;

      using var tcp = new TcpClient();
      await tcp.ConnectAsync(ep.Address, ep.Port);
      await using var stream = tcp.GetStream();

      var frame = BuildSampleRequestFrame(opCode, correlationId: 1);
      await stream.WriteAsync(frame);
      await stream.FlushAsync();

      var respHeader = new byte[CacheProtocolConstants.HeaderSize];
      await stream.ReadExactlyAsync(respHeader);

      var status = (CacheResponseStatus)respHeader[3];
      await Assert.That(status).IsEqualTo(CacheResponseStatus.Unauthorized);
   }

   [Test]
   [Arguments("")]
   [Arguments("a")]
   [Arguments("secret-token-00")]
   [Arguments("secret-token-02")]
   [Arguments("Xecret-token-01")]
   [Arguments("secret-token-01-extra")]
   [Arguments("secret-token-0")]
   [Arguments("secret-🔑-utf8")]
   public async Task ServerRejectsWrongAuthTokensFailClosed(string wrongToken)
   {
      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions
         {
            AuthToken = "secret-token-01"
         });

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(
         server.LocalAddress,
         new RemoteCacheClientOptions
         {
            AuthToken = wrongToken,
            AutoReconnect = false
         });

      var connected = await client.ConnectAsync();
      await Assert.That(connected.Failed).IsTrue();
      await Assert.That(connected.Error.Code).IsEqualTo(CacheErrorCode.Unauthorized);
   }

   [Test]
   [Arguments((byte)0x00)]
   [Arguments((byte)0x03)]
   [Arguments((byte)0x0F)]
   [Arguments((byte)0x18)]
   [Arguments((byte)0x22)]
   [Arguments((byte)0x32)]
   [Arguments((byte)0x7F)]
   [Arguments((byte)0xFF)]
   public async Task ServerRejectsUnknownOpCodesAndClosesOrReturnsError(byte unknownOp)
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var ep = (IPEndPoint)server.LocalAddress;

      using var tcp = new TcpClient();
      await tcp.ConnectAsync(ep.Address, ep.Port);
      await using var stream = tcp.GetStream();

      var frame = new byte[CacheProtocolConstants.HeaderSize];
      CacheFrameCodec.WriteHeader(frame, unknownOp, 1, 0, 0);
      await stream.WriteAsync(frame);
      await stream.FlushAsync();

      var buf = new byte[CacheProtocolConstants.HeaderSize];
      using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
      var n = await stream.ReadAsync(buf, cts.Token);
      if (n == CacheProtocolConstants.HeaderSize)
      {
         var status = (CacheResponseStatus)buf[3];
         await Assert.That(status is CacheResponseStatus.BadRequest or CacheResponseStatus.InternalError or CacheResponseStatus.InvalidOperation).IsTrue();
      }
      else
      {
         await Assert.That(n).IsEqualTo(0);
      }

      await using var healthy = RemoteCacheClient.CreateTcp(ep);
      await Assert.That((await healthy.PingAsync()).HasValue).IsTrue();
   }

   [Test]
   public async Task ServerReassemblesOneByteAtATimeFragmentedTcpFramesCleanly()
   {
      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions
         {
            AuthToken = "frag-secret"
         });

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var ep = (IPEndPoint)server.LocalAddress;

      using var tcp = new TcpClient();
      tcp.NoDelay = true;
      await tcp.ConnectAsync(ep.Address, ep.Port);
      await using var stream = tcp.GetStream();

      var hw = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteHelloRequest(hw, 1, 0, "frag-secret"u8);
      await WriteByteByByteAsync(stream, hw.WrittenMemory);
      var helloResp = await ReadSingleFrameAsync(stream);
      await Assert.That(helloResp.Status).IsEqualTo(CacheResponseStatus.Ok);

      var sw = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteSetRequest(sw, 2, "frag:k"u8, "frag-val"u8, new CacheEntryOptions { ValueKind = CacheValueKind.Utf8String });
      await WriteByteByByteAsync(stream, sw.WrittenMemory);
      var setResp = await ReadSingleFrameAsync(stream);
      await Assert.That(setResp.Status).IsEqualTo(CacheResponseStatus.Ok);

      var gw = new ArrayBufferWriter<byte>();
      CacheFrameCodec.WriteKeyRequest(gw, CacheOpCode.Get, 3, "frag:k"u8);
      await WriteByteByByteAsync(stream, gw.WrittenMemory);
      var getResp = await ReadSingleFrameAsync(stream);
      await Assert.That(getResp.Status).IsEqualTo(CacheResponseStatus.Ok);
      await Assert.That(CacheFrameCodec.TryDecodeGetResponse(getResp.Body, out var decoded)).IsTrue();
      await Assert.That(decoded.Found && Encoding.UTF8.GetString(decoded.Value.Span) == "frag-val").IsTrue();
   }

   [Test]
   public async Task InFlightMemoryThrottleEnforcesExactCapAndHandlesConcurrencyCleanly()
   {
      var unbounded = new InFlightMemoryThrottle(0);
      await Assert.That(unbounded.TryReserve(1_000_000)).IsTrue();
      await Assert.That(unbounded.ReservedBytes).IsEqualTo(0L);
      unbounded.Release(1_000_000);

      var bounded = new InFlightMemoryThrottle(100);
      await Assert.That(bounded.TryReserve(0)).IsTrue();
      await Assert.That(bounded.TryReserve(-10)).IsTrue();
      await Assert.That(bounded.TryReserve(60)).IsTrue();
      await Assert.That(bounded.ReservedBytes).IsEqualTo(60L);
      await Assert.That(bounded.TryReserve(41)).IsFalse();
      await Assert.That(bounded.TryReserve(40)).IsTrue();
      await Assert.That(bounded.ReservedBytes).IsEqualTo(100L);
      await Assert.That(bounded.TryReserve(1)).IsFalse();

      bounded.Release(60);
      bounded.Release(40);
      await Assert.That(bounded.ReservedBytes).IsEqualTo(0L);

      var concurrentThrottle = new InFlightMemoryThrottle(512);
      var tasks = new Task[16];
      for (var t = 0; t < tasks.Length; t++)
      {
         tasks[t] = Task.Run(() =>
         {
            for (var i = 0; i < 500; i++)
            {
               if (concurrentThrottle.TryReserve(64))
               {
                  var observed = concurrentThrottle.ReservedBytes;
                  if (observed > 512)
                  {
                     throw new InvalidOperationException($"Throttle exceeded cap: {observed}");
                  }

                  concurrentThrottle.Release(64);
               }
            }
         });
      }

      await Task.WhenAll(tasks);
      await Assert.That(concurrentThrottle.ReservedBytes).IsEqualTo(0L);
   }

   [Test]
   public async Task TlsClientRejectsUntrustedServerCertificateAndPlaintextMismatchFailsSafely()
   {
      using var cert = CreateSelfSignedCert();
      var serverTcp = new TcpTransportOptions
      {
         UseSsl = true,
         NoDelay = true,
         SslServerOptions = new SslServerAuthenticationOptions
         {
            ServerCertificate = cert,
            ClientCertificateRequired = false,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
         }
      };

      await using var tlsServer = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0), tcpOptions: serverTcp);
      await Assert.That((await tlsServer.StartAsync()).HasValue).IsTrue();

      var rejectingClientTcp = new TcpTransportOptions
      {
         UseSsl = true,
         SslClientOptions = new SslClientAuthenticationOptions
         {
            TargetHost = "localhost",
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            RemoteCertificateValidationCallback = (_, _, _, _) => false
         }
      };

      await using var untrustedClient = RemoteCacheClient.CreateTcp(
         tlsServer.LocalAddress,
         new RemoteCacheClientOptions
         {
            ConnectTimeout = TimeSpan.FromSeconds(2),
            AutoReconnect = false
         },
         rejectingClientTcp);

      var untrustedResult = await untrustedClient.ConnectAsync();
      await Assert.That(untrustedResult.Failed).IsTrue();

      await using var plainClient = RemoteCacheClient.CreateTcp(
         tlsServer.LocalAddress,
         new RemoteCacheClientOptions
         {
            ConnectTimeout = TimeSpan.FromMilliseconds(400),
            OperationTimeout = TimeSpan.FromMilliseconds(400),
            AutoReconnect = false
         });

      var plainResult = await plainClient.ConnectAsync();
      await Assert.That(plainResult.Failed).IsTrue();
   }

   [Test]
   public async Task CacheServerHostedServiceStartsAndStopsCleanly()
   {
      await using var server = CacheServer.CreateMemory($"hosted-{Guid.NewGuid():N}");
      var hosted = new CacheServerHostedService(server);

      await hosted.StartAsync(CancellationToken.None);
      await Assert.That(server.IsRunning).IsTrue();

      await hosted.StopAsync(CancellationToken.None);
      await Assert.That(server.IsRunning).IsFalse();
   }

   [Test]
   public async Task OpenTelemetryMetersEmitEngineClientAndServerCounters()
   {
      long engineHits = 0;
      long engineMisses = 0;
      long engineSets = 0;
      long clientRequests = 0;
      long serverRequests = 0;
      long authFailures = 0;

      using var listener = new MeterListener();
      listener.InstrumentPublished = (instrument, l) =>
      {
         if (instrument.Meter.Name is "Beskar.Cache.Engine" or "Beskar.Cache.Client" or "Beskar.Cache.Server")
         {
            l.EnableMeasurementEvents(instrument);
         }
      };

      listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
      {
         switch (instrument.Name)
         {
            case "beskar.cache.hits":
               Interlocked.Add(ref engineHits, value);
               break;
            case "beskar.cache.misses":
               Interlocked.Add(ref engineMisses, value);
               break;
            case "beskar.cache.sets":
               Interlocked.Add(ref engineSets, value);
               break;
            case "beskar.cache.client.requests":
               Interlocked.Add(ref clientRequests, value);
               break;
            case "beskar.cache.server.requests":
               Interlocked.Add(ref serverRequests, value);
               break;
            case "beskar.cache.server.auth_failures":
               Interlocked.Add(ref authFailures, value);
               break;
         }
      });

      listener.Start();

      var addr = $"metrics-{Guid.NewGuid():N}";
      await using var server = CacheServer.CreateMemory(
         addr,
         serverOptions: new CacheServerOptions { AuthToken = "metrics-tok" });
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var badClient = RemoteCacheClient.CreateMemory(addr, new RemoteCacheClientOptions { AuthToken = "wrong", AutoReconnect = false });
      _ = await badClient.ConnectAsync();

      await using var goodClient = RemoteCacheClient.CreateMemory(addr, new RemoteCacheClientOptions { AuthToken = "metrics-tok" });
      await Assert.That((await goodClient.SetStringAsync("m:1", "val")).HasValue).IsTrue();
      await Assert.That((await goodClient.GetStringAsync("m:1")).HasValue).IsTrue();
      await Assert.That((await goodClient.GetStringAsync("m:missing")).HasValue).IsTrue();

      await Assert.That(Volatile.Read(ref engineSets)).IsGreaterThanOrEqualTo(1L);
      await Assert.That(Volatile.Read(ref engineHits)).IsGreaterThanOrEqualTo(1L);
      await Assert.That(Volatile.Read(ref engineMisses)).IsGreaterThanOrEqualTo(1L);
      await Assert.That(Volatile.Read(ref clientRequests)).IsGreaterThanOrEqualTo(3L);
      await Assert.That(Volatile.Read(ref serverRequests)).IsGreaterThanOrEqualTo(3L);
      await Assert.That(Volatile.Read(ref authFailures)).IsGreaterThanOrEqualTo(1L);
   }

   [Test]
   [Arguments("--host", "::1", "::1")]
   [Arguments("--host", "127.0.0.1", "127.0.0.1")]
   [Arguments("--host", "0.0.0.0", "0.0.0.0")]
   public async Task HostConfigurationParsesIpv4AndIpv6Addresses(string flag, string rawIp, string expected)
   {
      var cfg = CacheHostConfiguration.Parse([flag, rawIp]);
      await Assert.That(cfg.BindAddress.ToString()).IsEqualTo(expected);
   }

   [Test]
   [Arguments("-1", 0)]
   [Arguments("0", 0)]
   [Arguments("6380", 6380)]
   [Arguments("65535", 65535)]
   [Arguments("99999", 65535)]
   [Arguments("not-a-number", 6380)]
   public async Task HostConfigurationClampsAndFallbacksPort(string rawPort, int expected)
   {
      var cfg = CacheHostConfiguration.Parse(["--port", rawPort]);
      await Assert.That(cfg.Port).IsEqualTo(expected);
   }

   [Test]
   [Arguments("0", 1)]
   [Arguments("1", 1)]
   [Arguments("64", 64)]
   [Arguments("5000", 1024)]
   public async Task HostConfigurationClampsShardCount(string rawShards, int expected)
   {
      var cfg = CacheHostConfiguration.Parse(["--shards", rawShards]);
      await Assert.That(cfg.ShardCount).IsEqualTo(expected);
   }

   [Test]
   [Arguments("0.1", 0.55)]
   [Arguments("0.55", 0.55)]
   [Arguments("0.85", 0.85)]
   [Arguments("1.0", 1.0)]
   [Arguments("2.5", 1.0)]
   [Arguments("NaN", 0.95)]
   [Arguments("Infinity", 0.95)]
   public async Task HostConfigurationClampsEvictionRatioAndRejectsNonFinite(string rawRatio, double expected)
   {
      var cfg = CacheHostConfiguration.Parse(["--eviction-ratio", rawRatio]);
      await Assert.That(cfg.EvictionTargetRatio).IsEqualTo(expected);
   }

   [Test]
   public async Task HostConfigurationFlagsOverrideEachOtherCleanly()
   {
      var allowedThenDisallowed = CacheHostConfiguration.Parse(["--allow-clear", "--disallow-clear"]);
      await Assert.That(allowedThenDisallowed.AllowClear).IsFalse();

      var disallowedThenAllowed = CacheHostConfiguration.Parse(["--disallow-clear", "--allow-clear"]);
      await Assert.That(disallowedThenAllowed.AllowClear).IsTrue();

      var shortHelp = CacheHostConfiguration.Parse(["-h"]);
      await Assert.That(shortHelp.ShowHelp).IsTrue();

      var clampedZeroes = CacheHostConfiguration.Parse([
         "--max-memory-mb", "-50",
         "--max-scratch-mb", "-20",
         "--handshake-timeout-ms", "-10",
         "--max-connections", "0",
         "--auth-token", ""
      ]);
      await Assert.That(clampedZeroes.MaxMemoryMegabytes).IsEqualTo(0L);
      await Assert.That(clampedZeroes.MaxScratchMegabytes).IsEqualTo(0L);
      await Assert.That(clampedZeroes.HandshakeTimeoutMs).IsEqualTo(0);
      await Assert.That(clampedZeroes.MaxConnections).IsEqualTo(1);
      await Assert.That(clampedZeroes.AuthToken).IsNull();
   }

   private static byte[] BuildSampleRequestFrame(CacheOpCode opCode, uint correlationId)
   {
      var writer = new ArrayBufferWriter<byte>(64);
      switch (opCode)
      {
         case CacheOpCode.Ping:
         case CacheOpCode.Stats:
         case CacheOpCode.Clear:
            CacheFrameCodec.WriteEmptyRequest(writer, opCode, correlationId);
            break;
         case CacheOpCode.Get:
         case CacheOpCode.Delete:
         case CacheOpCode.Exists:
            CacheFrameCodec.WriteKeyRequest(writer, opCode, correlationId, "k"u8);
            break;
         case CacheOpCode.Set:
            CacheFrameCodec.WriteSetRequest(writer, correlationId, "k"u8, "v"u8, default);
            break;
         case CacheOpCode.Touch:
            CacheFrameCodec.WriteTouchRequest(writer, correlationId, "k"u8, TimeSpan.FromSeconds(10), null);
            break;
         case CacheOpCode.Increment:
            CacheFrameCodec.WriteIncrementRequest(writer, correlationId, "k"u8, 1, null);
            break;
         case CacheOpCode.AddNumber:
            CachePrimitiveCodec.TryEncode(1L, out var delta);
            CacheFrameCodec.WriteAddNumberRequest(writer, correlationId, "k"u8, in delta, null);
            break;
         case CacheOpCode.DeleteIfVersion:
            CacheFrameCodec.WriteDeleteIfVersionRequest(writer, correlationId, "k"u8, 1);
            break;
         case CacheOpCode.GetMany:
         case CacheOpCode.DeleteMany:
            CacheFrameCodec.TryWriteKeyBatchRequest(writer, opCode, correlationId, ["k"], 1024, out _);
            break;
         default:
            CacheFrameCodec.WriteEmptyRequest(writer, opCode, correlationId);
            break;
      }

      return writer.WrittenSpan.ToArray();
   }

   private static async Task WriteByteByByteAsync(NetworkStream stream, ReadOnlyMemory<byte> data)
   {
      for (var i = 0; i < data.Length; i++)
      {
         await stream.WriteAsync(data.Slice(i, 1));
         await stream.FlushAsync();
      }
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

   private static X509Certificate2 CreateSelfSignedCert()
   {
      using var rsa = RSA.Create(2048);
      var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
      var san = new SubjectAlternativeNameBuilder();
      san.AddDnsName("localhost");
      san.AddIpAddress(IPAddress.Loopback);
      req.CertificateExtensions.Add(san.Build());
      using var ephemeral = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
      return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
   }
}
