using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Host;
using Beskar.Cache.Mqtt.Internal;
using Beskar.Cache.Mqtt.Options;
using Beskar.Cache.Mqtt.Protocol;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Cache.Tests.Support;
using Beskar.Cache.Tests.Support.Mqtt;
using Beskar.Mqtt.Protocol.Enums;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class MqttInvalidationWireAndPolicyTests
{
   [Test]
   public async Task WireCodecSingleKeyKeyBatchAndClearRoundTrip()
   {
      var serverId = Guid.CreateVersion7();
      var originA = Guid.CreateVersion7();
      var originB = Guid.CreateVersion7();
      var handler = new RecordingInvalidationHandler();
      var writer = new ArrayBufferWriter<byte>(256);

      MqttInvalidationWireCodec.WriteSingleKey(writer, serverId, originA, "k:single"u8);
      await Assert.That(MqttInvalidationWireCodec.TryDispatch(writer.WrittenSpan, handler)).IsTrue();
      await Assert.That(handler.Keys.TryDequeue(out var single)).IsTrue();
      await Assert.That(single.ServerInstanceId).IsEqualTo(serverId);
      await Assert.That(single.OriginNodeId).IsEqualTo(originA);
      await Assert.That(single.Key).IsEqualTo("k:single");

      writer.ResetWrittenCount();
      MqttInvalidationPendingKey[] batch =
      [
         new MqttInvalidationPendingKey(originA, Encoding.UTF8.GetBytes("k:1")),
         new MqttInvalidationPendingKey(originB, Encoding.UTF8.GetBytes("k:2")),
         new MqttInvalidationPendingKey(originA, Encoding.UTF8.GetBytes("k:3"))
      ];

      MqttInvalidationWireCodec.WriteKeyBatch(writer, serverId, batch);
      await Assert.That(MqttInvalidationWireCodec.TryDispatch(writer.WrittenSpan, handler)).IsTrue();
      await Assert.That(handler.Keys.Count).IsEqualTo(3);

      var dispatched = handler.Keys.ToArray();
      await Assert.That(dispatched[0]).IsEqualTo((serverId, originA, "k:1"));
      await Assert.That(dispatched[1]).IsEqualTo((serverId, originB, "k:2"));
      await Assert.That(dispatched[2]).IsEqualTo((serverId, originA, "k:3"));

      writer.ResetWrittenCount();
      MqttInvalidationWireCodec.WriteClear(writer, serverId, originB);
      await Assert.That(MqttInvalidationWireCodec.TryDispatch(writer.WrittenSpan, handler)).IsTrue();
      await Assert.That(handler.Clears.TryDequeue(out var clear)).IsTrue();
      await Assert.That(clear).IsEqualTo((serverId, originB));
   }

   [Test]
   public async Task WireCodecRejectsMalformedFramesWithoutPartialDispatch()
   {
      var serverId = Guid.CreateVersion7();
      var origin = Guid.CreateVersion7();
      var handler = new RecordingInvalidationHandler();

      await Assert.That(MqttInvalidationWireCodec.TryDispatch([], handler)).IsFalse();
      await Assert.That(MqttInvalidationWireCodec.TryDispatch(new byte[17], handler)).IsFalse();

      var writer = new ArrayBufferWriter<byte>(128);
      MqttInvalidationWireCodec.WriteSingleKey(writer, serverId, origin, "abc"u8);
      var validSingle = writer.WrittenSpan.ToArray();

      var badVersion = validSingle.ToArray();
      badVersion[0] = 99;
      await Assert.That(MqttInvalidationWireCodec.TryDispatch(badVersion, handler)).IsFalse();

      var badKind = validSingle.ToArray();
      badKind[1] = 77;
      await Assert.That(MqttInvalidationWireCodec.TryDispatch(badKind, handler)).IsFalse();

      var trailingSingle = new byte[validSingle.Length + 1];
      validSingle.CopyTo(trailingSingle, 0);
      await Assert.That(MqttInvalidationWireCodec.TryDispatch(trailingSingle, handler)).IsFalse();

      var emptyKeySingle = validSingle.ToArray();
      BinaryPrimitives.WriteUInt16LittleEndian(emptyKeySingle.AsSpan(MqttInvalidationWireCodec.HeaderSize + 16, 2), 0);
      await Assert.That(MqttInvalidationWireCodec.TryDispatch(emptyKeySingle.AsSpan(0, MqttInvalidationWireCodec.HeaderSize + 18), handler)).IsFalse();

      writer.ResetWrittenCount();
      MqttInvalidationWireCodec.WriteClear(writer, serverId, origin);
      var trailingClear = new byte[writer.WrittenCount + 1];
      writer.WrittenSpan.CopyTo(trailingClear);
      await Assert.That(MqttInvalidationWireCodec.TryDispatch(trailingClear, handler)).IsFalse();

      writer.ResetWrittenCount();
      MqttInvalidationPendingKey[] batch =
      [
         new MqttInvalidationPendingKey(origin, Encoding.UTF8.GetBytes("good")),
         new MqttInvalidationPendingKey(origin, Encoding.UTF8.GetBytes("second"))
      ];
      MqttInvalidationWireCodec.WriteKeyBatch(writer, serverId, batch);
      var badBatchOrigin = writer.WrittenSpan.ToArray();
      var secondEntryOriginIdxOffset = MqttInvalidationWireCodec.HeaderSize + 1 + 16 + 2 + 1 + 2 + 4;
      badBatchOrigin[secondEntryOriginIdxOffset] = 1;
      await Assert.That(MqttInvalidationWireCodec.TryDispatch(badBatchOrigin, handler)).IsFalse();

      var truncatedBatch = writer.WrittenSpan[..^2].ToArray();
      await Assert.That(MqttInvalidationWireCodec.TryDispatch(truncatedBatch, handler)).IsFalse();

      await Assert.That(handler.Keys.Count).IsEqualTo(0);
      await Assert.That(handler.Clears.Count).IsEqualTo(0);
   }

   [Test]
   public async Task OptionsValidationRejectsWildcardsInvalidQosAndInvertedBackoff()
   {
      await Assert.That(() => new MqttCacheInvalidationOptions { Topic = "beskar/cache/#" }.ValidateAndThrow())
         .Throws<ArgumentException>();

      await Assert.That(() => new MqttCacheInvalidationOptions { Topic = "beskar/+/inv" }.ValidateAndThrow())
         .Throws<ArgumentException>();

      await Assert.That(() => new MqttCacheInvalidationOptions { QualityOfService = QualityOfServiceType.ExactlyOnce }.ValidateAndThrow())
         .Throws<ArgumentException>();

      await Assert.That(() => new MqttCacheInvalidationOptions
      {
         ReconnectBaseDelay = TimeSpan.FromSeconds(5),
         ReconnectMaxDelay = TimeSpan.FromSeconds(1)
      }.ValidateAndThrow()).Throws<ArgumentException>();
   }

   [Test]
   public async Task ProtocolHelloNodeIdentityIsBackwardCompatibleAndRejectsMalformedNodePayload()
   {
      var legacyWriter = new ArrayBufferWriter<byte>(64);
      CacheFrameCodec.WriteHelloRequest(legacyWriter, 1, 0, "tok"u8);
      await Assert.That(legacyWriter.WrittenCount).IsEqualTo(CacheProtocolConstants.HeaderSize + sizeof(uint) + sizeof(ushort) + 3);
      var legacyFlags = BinaryPrimitives.ReadUInt32LittleEndian(legacyWriter.WrittenSpan.Slice(CacheProtocolConstants.HeaderSize, 4));
      await Assert.That(legacyFlags).IsEqualTo(0u);

      var nodeId = Guid.CreateVersion7();
      var nodeWriter = new ArrayBufferWriter<byte>(64);
      CacheFrameCodec.WriteHelloRequest(nodeWriter, 2, 0, "tok"u8, nodeId);
      await Assert.That(nodeWriter.WrittenCount).IsEqualTo(CacheProtocolConstants.HeaderSize + sizeof(uint) + sizeof(ushort) + 3 + 16);
      var nodeFlags = BinaryPrimitives.ReadUInt32LittleEndian(nodeWriter.WrittenSpan.Slice(CacheProtocolConstants.HeaderSize, 4));
      await Assert.That((nodeFlags & (uint)CacheClientFeatures.NodeIdentity) != 0).IsTrue();

      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var ep = (IPEndPoint)server.LocalAddress;

      using var tcp = new TcpClient();
      await tcp.ConnectAsync(ep.Address, ep.Port);
      await using var stream = tcp.GetStream();

      var badBodyLen = sizeof(uint) + sizeof(ushort) + 8;
      var badFrame = new byte[CacheProtocolConstants.HeaderSize + badBodyLen];
      CacheFrameCodec.WriteHeader(badFrame, (byte)CacheOpCode.Hello, 1, 0, badBodyLen);
      BinaryPrimitives.WriteUInt32LittleEndian(badFrame.AsSpan(CacheProtocolConstants.HeaderSize, 4), (uint)CacheClientFeatures.NodeIdentity);
      BinaryPrimitives.WriteUInt16LittleEndian(badFrame.AsSpan(CacheProtocolConstants.HeaderSize + 4, 2), 0);

      await stream.WriteAsync(badFrame);
      await stream.FlushAsync();

      var respHeader = new byte[CacheProtocolConstants.HeaderSize];
      await stream.ReadExactlyAsync(respHeader);
      await Assert.That((CacheResponseStatus)respHeader[3]).IsEqualTo(CacheResponseStatus.BadRequest);
   }

   [Test]
   public async Task ServerPublishesOnlyStateChangingCommandsWithSessionNodeIdAndShieldsPublisherExceptions()
   {
      var publisher = new RecordingInvalidationPublisher();
      var nodeA = Guid.CreateVersion7();

      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions { AllowClear = true },
         invalidationPublisher: publisher,
         ownsInvalidationPublisher: false);

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      await Assert.That(publisher.StartCount).IsEqualTo(1);

      await using var clientA = RemoteCacheClient.CreateTcp(
         server.LocalAddress,
         new RemoteCacheClientOptions { ClientNodeId = nodeA });
      await Assert.That((await clientA.ConnectAsync()).HasValue).IsTrue();

      var set1 = await clientA.SetStringAsync("k:1", "v1", CacheEntryOptions.IfNotExists());
      await Assert.That(set1.HasValue && set1.Success.IsStored).IsTrue();

      var setFail = await clientA.SetStringAsync("k:1", "v2", CacheEntryOptions.IfNotExists());
      await Assert.That(setFail.HasValue && !setFail.Success.IsStored).IsTrue();

      _ = await clientA.GetAsync("k:1");
      _ = await clientA.ExistsAsync("k:1");

      var delMiss = await clientA.DeleteAsync("k:missing");
      await Assert.That(delMiss.HasValue && !delMiss.Success).IsTrue();

      var cadMiss = await clientA.DeleteIfVersionAsync("k:1", set1.Success.Version + 99);
      await Assert.That(cadMiss.HasValue && !cadMiss.Success.Deleted).IsTrue();

      var touchMiss = await clientA.TouchAsync("k:missing", TimeSpan.FromMinutes(1));
      await Assert.That(touchMiss.HasValue && !touchMiss.Success.Found).IsTrue();

      var touchHit = await clientA.TouchAsync("k:1", TimeSpan.FromMinutes(2));
      await Assert.That(touchHit.HasValue && touchHit.Success.Found).IsTrue();

      var inc = await clientA.IncrementAsync("k:cnt", 5);
      await Assert.That(inc.HasValue && inc.Success.Value == 5).IsTrue();

      var add = await clientA.AddNumberAsync("k:dec", 12.5m);
      await Assert.That(add.HasValue && add.Success.Value == 12.5m).IsTrue();

      var cadHit = await clientA.DeleteIfVersionAsync("k:1", set1.Success.Version);
      await Assert.That(cadHit.HasValue && cadHit.Success.Deleted).IsTrue();

      var delMany = await clientA.DeleteManyAsync(["k:cnt", "k:doesnotexist", "k:dec"]);
      await Assert.That(delMany.HasValue && delMany.Success == 2).IsTrue();

      var clear = await clientA.ClearAsync();
      await Assert.That(clear.HasValue).IsTrue();

      var emittedKeys = publisher.Keys.ToArray();
      await Assert.That(emittedKeys.Length).IsEqualTo(7);
      await Assert.That(emittedKeys[0]).IsEqualTo(("k:1", nodeA));
      await Assert.That(emittedKeys[1]).IsEqualTo(("k:1", nodeA));
      await Assert.That(emittedKeys[2]).IsEqualTo(("k:cnt", nodeA));
      await Assert.That(emittedKeys[3]).IsEqualTo(("k:dec", nodeA));
      await Assert.That(emittedKeys[4]).IsEqualTo(("k:1", nodeA));
      await Assert.That(emittedKeys[5]).IsEqualTo(("k:cnt", nodeA));
      await Assert.That(emittedKeys[6]).IsEqualTo(("k:dec", nodeA));

      await Assert.That(publisher.Clears.TryDequeue(out var clearOrigin)).IsTrue();
      await Assert.That(clearOrigin).IsEqualTo(nodeA);

      publisher.ThrowOnPublish = true;
      var shieldedSet = await clientA.SetStringAsync("k:shield", "ok");
      await Assert.That(shieldedSet.HasValue && shieldedSet.Success.IsStored).IsTrue();
   }

   [Test]
   public async Task TieredClientSuppressesSelfEchoInvalidatesRemoteNodeAndFlushesOnServerRestart()
   {
      var nodeA = Guid.CreateVersion7();
      var nodeB = Guid.CreateVersion7();
      var server1 = Guid.CreateVersion7();
      var server2 = Guid.CreateVersion7();

      await using var l1 = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);
      await using var l2 = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);
      await using var subscriber = new ControllableInvalidationSubscriber();

      await using var tiered = new TieredCacheClient(
         l1,
         l2,
         new TieredCacheOptions
         {
            LocalNodeId = nodeA,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false,
            DisposeInvalidationSubscriberOnDispose = false
         },
         subscriber);

      await tiered.StartInvalidationAsync();

      await Assert.That((await tiered.SetStringAsync("k:a", "valA")).HasValue).IsTrue();
      await Assert.That((await tiered.SetStringAsync("k:b", "valB")).HasValue).IsTrue();

      subscriber.EmitKey(server1, nodeA, "k:a");
      await Assert.That((await l1.ExistsAsync("k:a")).Success.Exists).IsTrue();

      subscriber.EmitKey(server1, nodeB, "k:a");
      await Assert.That((await l1.ExistsAsync("k:a")).Success.Exists).IsFalse();
      await Assert.That((await l1.ExistsAsync("k:b")).Success.Exists).IsTrue();

      subscriber.EmitKey(server2, nodeA, "k:other");
      await Assert.That((await l1.ExistsAsync("k:b")).Success.Exists).IsFalse();

      await Assert.That((await tiered.SetStringAsync("k:c", "valC")).HasValue).IsTrue();
      subscriber.EmitClear(server2, nodeA);
      await Assert.That((await l1.ExistsAsync("k:c")).Success.Exists).IsTrue();

      subscriber.EmitClear(server2, Guid.Empty);
      await Assert.That((await l1.ExistsAsync("k:c")).Success.Exists).IsFalse();
   }

   [Test]
   public async Task TieredClientDisconnectBypassAndFlushVsServeStaleUntilReconnect()
   {
      await using var l1Bypass = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);
      await using var l2Bypass = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);
      await using var subBypass = new ControllableInvalidationSubscriber();

      await using var tieredBypass = new TieredCacheClient(
         l1Bypass,
         l2Bypass,
         new TieredCacheOptions
         {
            DisconnectBehavior = CacheDisconnectBehavior.BypassAndFlush,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false,
            DisposeInvalidationSubscriberOnDispose = false
         },
         subBypass);

      await tieredBypass.StartInvalidationAsync();
      await Assert.That((await tieredBypass.SetStringAsync("k:1", "v1")).HasValue).IsTrue();
      await Assert.That((await l1Bypass.ExistsAsync("k:1")).Success.Exists).IsTrue();

      subBypass.SetConnected(false);
      await Assert.That((await l1Bypass.ExistsAsync("k:1")).Success.Exists).IsFalse();

      await Assert.That((await l2Bypass.SetStringAsync("k:1", "v2")).HasValue).IsTrue();
      var whileDown = await tieredBypass.GetStringAsync("k:1");
      await Assert.That(whileDown.HasValue && whileDown.Success.Found && whileDown.Success.Value == "v2").IsTrue();
      await Assert.That((await l1Bypass.ExistsAsync("k:1")).Success.Exists).IsFalse();

      subBypass.SetConnected(true);
      var afterReconnect = await tieredBypass.GetStringAsync("k:1");
      await Assert.That(afterReconnect.HasValue && afterReconnect.Success.Found && afterReconnect.Success.Value == "v2").IsTrue();
      await Assert.That((await l1Bypass.ExistsAsync("k:1")).Success.Exists).IsTrue();

      await using var l1Stale = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);
      await using var l2Stale = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);
      await using var subStale = new ControllableInvalidationSubscriber();

      await using var tieredStale = new TieredCacheClient(
         l1Stale,
         l2Stale,
         new TieredCacheOptions
         {
            DisconnectBehavior = CacheDisconnectBehavior.ServeStaleUntilReconnect,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false,
            DisposeInvalidationSubscriberOnDispose = false
         },
         subStale);

      await tieredStale.StartInvalidationAsync();
      await Assert.That((await tieredStale.SetStringAsync("k:s", "old")).HasValue).IsTrue();
      subStale.SetConnected(false);
      await Assert.That((await l2Stale.SetStringAsync("k:s", "fresh")).HasValue).IsTrue();

      var servedStale = await tieredStale.GetStringAsync("k:s");
      await Assert.That(servedStale.HasValue && servedStale.Success.Found && servedStale.Success.Value == "old").IsTrue();

      subStale.SetConnected(true);
      await Assert.That((await l1Stale.ExistsAsync("k:s")).Success.Exists).IsFalse();

      var refreshed = await tieredStale.GetStringAsync("k:s");
      await Assert.That(refreshed.HasValue && refreshed.Success.Found && refreshed.Success.Value == "fresh").IsTrue();
   }

   [Test]
   public async Task TieredClientInvalidationFencesConcurrentInFlightL2Backfill()
   {
      var l2Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
      var releaseL2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

      await using var l1 = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);
      await using var l2Inner = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);
      await Assert.That((await l2Inner.SetStringAsync("race:k", "stale-v1")).HasValue).IsTrue();

      await using var l2 = new InterceptingCacheClient(
         l2Inner,
         onGetString: async (key, ct) =>
         {
            l2Entered.TrySetResult();
            await releaseL2.Task.WaitAsync(ct).ConfigureAwait(false);
            return await l2Inner.GetAsync(key, ct).ConfigureAwait(false);
         });

      await using var sub = new ControllableInvalidationSubscriber();
      await using var tiered = new TieredCacheClient(
         l1,
         l2,
         new TieredCacheOptions
         {
            LocalNodeId = Guid.CreateVersion7(),
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false,
            DisposeInvalidationSubscriberOnDispose = false
         },
         sub);

      await tiered.StartInvalidationAsync();

      var readTask = tiered.GetStringAsync("race:k").AsTask();
      await l2Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

      sub.EmitKey(Guid.CreateVersion7(), Guid.CreateVersion7(), "race:k");
      releaseL2.TrySetResult();

      var res = await readTask.WaitAsync(TimeSpan.FromSeconds(3));
      await Assert.That(res.HasValue && res.Success.Found).IsTrue();
      await Assert.That((await l1.ExistsAsync("race:k")).Success.Exists).IsFalse();
   }

   [Test]
   public async Task HostConfigurationParsesAndValidatesMqttFlags()
   {
      var cfg = CacheHostConfiguration.Parse([
         "--mqtt-host", "broker.internal",
         "--mqtt-port", "8883",
         "--mqtt-topic", "prod/cache/inv",
         "--mqtt-username", "cache-svc",
         "--mqtt-password", "secret",
         "--mqtt-tls",
         "--mqtt-qos", "0"
      ]);

      await Assert.That(cfg.MqttHost).IsEqualTo("broker.internal");
      await Assert.That(cfg.MqttPort).IsEqualTo(8883);
      await Assert.That(cfg.MqttTopic).IsEqualTo("prod/cache/inv");
      await Assert.That(cfg.MqttUsername).IsEqualTo("cache-svc");
      await Assert.That(cfg.MqttPassword).IsEqualTo("secret");
      await Assert.That(cfg.MqttUseTls).IsTrue();
      await Assert.That(cfg.MqttQos).IsEqualTo(0);

      await Assert.That(() => CacheHostConfiguration.Parse(["--mqtt-host", "127.0.0.1", "--mqtt-topic", "a/#"]))
         .Throws<ArgumentException>();
      await Assert.That(() => CacheHostConfiguration.Parse(["--mqtt-host", "127.0.0.1", "--mqtt-qos", "2"]))
         .Throws<ArgumentException>();
      await Assert.That(() => CacheHostConfiguration.Parse(["--mqtt-host", "127.0.0.1", "--mqtt-port", "0"]))
         .Throws<ArgumentException>();
      await Assert.That(() => CacheHostConfiguration.Parse(["--mqtt-host"]))
         .Throws<ArgumentException>();
   }
}
