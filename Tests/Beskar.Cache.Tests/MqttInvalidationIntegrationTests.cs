using System.Net;
using System.Net.Sockets;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.DependencyInjection;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Mqtt.DependencyInjection;
using Beskar.Cache.Mqtt.Options;
using Beskar.Cache.Mqtt.Publisher;
using Beskar.Cache.Mqtt.Subscriber;
using Beskar.Cache.Server.DependencyInjection;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Mqtt.Server.Options;
using Beskar.Networking.Transports.Tcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class MqttInvalidationIntegrationTests
{
   [Test]
   public async Task TwoTieredNodesConvergeOverRealMqttBrokerAndPreserveWriterL1()
   {
      var mqttPort = GetFreeLoopbackPort();
      await using var broker = CreateBroker(mqttPort);
      await broker.StartAsync();

      var topic = "beskar/test/inv/" + Guid.NewGuid().ToString("N");
      await using var publisher = new MqttCacheInvalidationPublisher(new MqttCacheInvalidationOptions
      {
         Host = "127.0.0.1",
         Port = mqttPort,
         Topic = topic,
         MaxBatchDelay = TimeSpan.Zero
      });

      await using var cacheServer = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions { AllowClear = true },
         invalidationPublisher: publisher,
         ownsInvalidationPublisher: false);

      await Assert.That((await cacheServer.StartAsync()).HasValue).IsTrue();
      await WaitUntilAsync(() => publisher.IsConnected);

      var nodeA = Guid.CreateVersion7();
      var nodeB = Guid.CreateVersion7();

      await using var subA = new MqttCacheInvalidationSubscriber(new MqttCacheInvalidationOptions
      {
         Host = "127.0.0.1",
         Port = mqttPort,
         Topic = topic
      });
      await using var subB = new MqttCacheInvalidationSubscriber(new MqttCacheInvalidationOptions
      {
         Host = "127.0.0.1",
         Port = mqttPort,
         Topic = topic
      });

      await using var l1A = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);
      await using var l1B = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);

      await using var remoteA = RemoteCacheClient.CreateTcp(cacheServer.LocalAddress, new RemoteCacheClientOptions { ClientNodeId = nodeA });
      await using var remoteB = RemoteCacheClient.CreateTcp(cacheServer.LocalAddress, new RemoteCacheClientOptions { ClientNodeId = nodeB });
      await using var rawClient = RemoteCacheClient.CreateTcp(cacheServer.LocalAddress);

      await Assert.That((await remoteA.ConnectAsync()).HasValue).IsTrue();
      await Assert.That((await remoteB.ConnectAsync()).HasValue).IsTrue();
      await Assert.That((await rawClient.ConnectAsync()).HasValue).IsTrue();

      await using var tieredA = new TieredCacheClient(
         l1A,
         remoteA,
         new TieredCacheOptions
         {
            LocalNodeId = nodeA,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false,
            DisposeInvalidationSubscriberOnDispose = false
         },
         subA);

      await using var tieredB = new TieredCacheClient(
         l1B,
         remoteB,
         new TieredCacheOptions
         {
            LocalNodeId = nodeB,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false,
            DisposeInvalidationSubscriberOnDispose = false
         },
         subB);

      await tieredA.StartInvalidationAsync();
      await tieredB.StartInvalidationAsync();
      await WaitUntilAsync(() => subA.IsConnected && subB.IsConnected);

      await Assert.That((await tieredA.SetStringAsync("item:1", "v1")).HasValue).IsTrue();
      var bFirst = await tieredB.GetStringAsync("item:1");
      await Assert.That(bFirst.HasValue && bFirst.Success.Found && bFirst.Success.Value == "v1").IsTrue();
      await Assert.That((await l1B.ExistsAsync("item:1")).Success.Exists).IsTrue();

      var subBCountBefore = subB.ReceivedMessageCount;
      await Assert.That((await tieredA.SetStringAsync("item:1", "v2")).HasValue).IsTrue();

      await WaitUntilAsync(() => subB.ReceivedMessageCount > subBCountBefore && !l1B.Engine.Exists("item:1"u8).Success.Exists);

      await Assert.That(l1A.Engine.Exists("item:1"u8).Success.Exists).IsTrue();
      var bUpdated = await tieredB.GetStringAsync("item:1");
      await Assert.That(bUpdated.HasValue && bUpdated.Success.Found && bUpdated.Success.Value == "v2").IsTrue();

      var rawWriteBeforeA = subA.ReceivedMessageCount;
      var rawWriteBeforeB = subB.ReceivedMessageCount;
      await Assert.That((await rawClient.SetStringAsync("item:1", "v3-raw")).HasValue).IsTrue();

      await WaitUntilAsync(() =>
         subA.ReceivedMessageCount > rawWriteBeforeA
         && subB.ReceivedMessageCount > rawWriteBeforeB
         && !l1A.Engine.Exists("item:1"u8).Success.Exists
         && !l1B.Engine.Exists("item:1"u8).Success.Exists);

      var aFromRaw = await tieredA.GetStringAsync("item:1");
      var bFromRaw = await tieredB.GetStringAsync("item:1");
      await Assert.That(aFromRaw.HasValue && aFromRaw.Success.Value == "v3-raw").IsTrue();
      await Assert.That(bFromRaw.HasValue && bFromRaw.Success.Value == "v3-raw").IsTrue();

      var clearBeforeB = subB.ReceivedMessageCount;
      await Assert.That((await tieredA.ClearAsync()).HasValue).IsTrue();
      await WaitUntilAsync(() => subB.ReceivedMessageCount > clearBeforeB && !l1B.Engine.Exists("item:1"u8).Success.Exists);
   }

   [Test]
   public async Task PublisherCollapsesQueueOverflowIntoFailSafeClear()
   {
      var mqttPort = GetFreeLoopbackPort();
      await using var broker = CreateBroker(mqttPort);
      await broker.StartAsync();

      var topic = "beskar/test/overflow/" + Guid.NewGuid().ToString("N");
      await using var sub = new MqttCacheInvalidationSubscriber(new MqttCacheInvalidationOptions
      {
         Host = "127.0.0.1",
         Port = mqttPort,
         Topic = topic
      });

      var recorder = new Support.Mqtt.RecordingInvalidationHandler();
      await sub.StartAsync(recorder);
      await WaitUntilAsync(() => sub.IsConnected);

      await using var publisher = new MqttCacheInvalidationPublisher(new MqttCacheInvalidationOptions
      {
         Host = "127.0.0.1",
         Port = mqttPort,
         Topic = topic,
         MaxPendingKeys = 16,
         MaxBatchSize = 8,
         MaxBatchDelay = TimeSpan.Zero
      });

      for (var i = 0; i < 64; i++)
      {
         publisher.PublishKey(System.Text.Encoding.UTF8.GetBytes($"burst:{i}"), Guid.CreateVersion7());
      }

      await Assert.That(publisher.OverflowCount).IsGreaterThan(0L);

      await publisher.StartAsync();
      await WaitUntilAsync(() => !recorder.Clears.IsEmpty);
      await Assert.That(recorder.Clears.TryDequeue(out var clearEvent)).IsTrue();
      await Assert.That(clearEvent.OriginNodeId).IsEqualTo(Guid.Empty);
   }

   [Test]
   public async Task PublisherMicroBatchesBurstIntoKeyBatchFramesOverRealBroker()
   {
      var mqttPort = GetFreeLoopbackPort();
      await using var broker = CreateBroker(mqttPort);
      await broker.StartAsync();

      var topic = "beskar/test/batch/" + Guid.NewGuid().ToString("N");
      await using var sub = new MqttCacheInvalidationSubscriber(new MqttCacheInvalidationOptions
      {
         Host = "127.0.0.1",
         Port = mqttPort,
         Topic = topic
      });

      var recorder = new Support.Mqtt.RecordingInvalidationHandler();
      await sub.StartAsync(recorder);
      await WaitUntilAsync(() => sub.IsConnected);

      await using var publisher = new MqttCacheInvalidationPublisher(new MqttCacheInvalidationOptions
      {
         Host = "127.0.0.1",
         Port = mqttPort,
         Topic = topic,
         MaxBatchSize = 64,
         MaxBatchDelay = TimeSpan.FromMilliseconds(20)
      });

      var originA = Guid.CreateVersion7();
      var originB = Guid.CreateVersion7();
      for (var i = 0; i < 20; i++)
      {
         var origin = (i & 1) == 0 ? originA : originB;
         publisher.PublishKey(System.Text.Encoding.UTF8.GetBytes($"batch:{i}"), origin);
      }

      await publisher.StartAsync();
      await WaitUntilAsync(() => recorder.Keys.Count == 20);
      await Assert.That(publisher.PublishedKeyCount).IsEqualTo(20L);
      await Assert.That(publisher.PublishedFrameCount).IsLessThan(20L);
   }

   [Test]
   public async Task SubscriberRejectsRetainedMessagesAndRecoversAfterBrokerRestart()
   {
      var mqttPort = GetFreeLoopbackPort();
      var topic = "beskar/test/reconnect/" + Guid.NewGuid().ToString("N");
      var nodeId = Guid.CreateVersion7();

      var broker1 = CreateBroker(mqttPort);
      await broker1.StartAsync();

      await using var publisher = new MqttCacheInvalidationPublisher(new MqttCacheInvalidationOptions
      {
         Host = "127.0.0.1",
         Port = mqttPort,
         Topic = topic,
         MaxBatchDelay = TimeSpan.Zero,
         ReconnectBaseDelay = TimeSpan.FromMilliseconds(50),
         ReconnectMaxDelay = TimeSpan.FromMilliseconds(200)
      });

      await using var cacheServer = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         invalidationPublisher: publisher,
         ownsInvalidationPublisher: false);
      await Assert.That((await cacheServer.StartAsync()).HasValue).IsTrue();

      await using var sub = new MqttCacheInvalidationSubscriber(new MqttCacheInvalidationOptions
      {
         Host = "127.0.0.1",
         Port = mqttPort,
         Topic = topic,
         ReconnectBaseDelay = TimeSpan.FromMilliseconds(50),
         ReconnectMaxDelay = TimeSpan.FromMilliseconds(200)
      });

      await using var l1 = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);
      await using var remote = RemoteCacheClient.CreateTcp(cacheServer.LocalAddress, new RemoteCacheClientOptions { ClientNodeId = nodeId });
      await using var external = RemoteCacheClient.CreateTcp(cacheServer.LocalAddress);
      await Assert.That((await remote.ConnectAsync()).HasValue).IsTrue();
      await Assert.That((await external.ConnectAsync()).HasValue).IsTrue();

      await using var tiered = new TieredCacheClient(
         l1,
         remote,
         new TieredCacheOptions
         {
            LocalNodeId = nodeId,
            DisconnectBehavior = CacheDisconnectBehavior.BypassAndFlush,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false,
            DisposeInvalidationSubscriberOnDispose = false
         },
         sub);

      await tiered.StartInvalidationAsync();
      await WaitUntilAsync(() => publisher.IsConnected && sub.IsConnected);

      await Assert.That((await tiered.SetStringAsync("retain:k", "alive")).HasValue).IsTrue();
      await Assert.That(l1.Engine.Exists("retain:k"u8).Success.Exists).IsTrue();

      await using (var rogue = MqttClientFactory.CreateTcp(new TcpTransportOptions { NoDelay = true }))
      {
         var conn = await rogue.ConnectAsync(
            ConnectOptions.Create(new IPEndPoint(IPAddress.Loopback, mqttPort))
               .WithProtocolVersion(MqttProtocolVersion.V50)
               .WithCleanSession(true)
               .WithClientId("rogue-retain-pub")
               .Build(),
            CancellationToken.None);
         await Assert.That(conn.HasValue).IsTrue();

         var retainedBuf = new System.Buffers.ArrayBufferWriter<byte>(64);
         Beskar.Cache.Mqtt.Protocol.MqttInvalidationWireCodec.WriteClear(retainedBuf, Guid.CreateVersion7(), Guid.Empty);
         _ = await rogue.PublishAsync(
            PublishOptions.Create()
               .WithTopic(topic)
               .WithPayload(retainedBuf.WrittenMemory)
               .WithQualityOfService(QualityOfServiceType.AtLeastOnce)
               .WithRetain(true)
               .Build(),
            CancellationToken.None);
      }

      await WaitUntilAsync(() => sub.RejectedMessageCount > 0);
      await Assert.That(l1.Engine.Exists("retain:k"u8).Success.Exists).IsTrue();

      await broker1.DisposeAsync();
      await WaitUntilAsync(() => !sub.IsConnected);
      await Assert.That(l1.Engine.Exists("retain:k"u8).Success.Exists).IsFalse();

      await using var broker2 = CreateBroker(mqttPort);
      await broker2.StartAsync();

      await WaitUntilAsync(() => publisher.IsConnected && sub.IsConnected, timeoutSeconds: 8);

      await Assert.That((await tiered.SetStringAsync("after:reconnect", "v1")).HasValue).IsTrue();
      await Assert.That(l1.Engine.Exists("after:reconnect"u8).Success.Exists).IsTrue();

      var beforeRecv = sub.ReceivedMessageCount;
      await Assert.That((await external.SetStringAsync("after:reconnect", "v2")).HasValue).IsTrue();
      await WaitUntilAsync(() => sub.ReceivedMessageCount > beforeRecv && !l1.Engine.Exists("after:reconnect"u8).Success.Exists);

      var fresh = await tiered.GetStringAsync("after:reconnect");
      await Assert.That(fresh.HasValue && fresh.Success.Found && fresh.Success.Value == "v2").IsTrue();
   }

   [Test]
   public async Task DependencyInjectionWiresServerPublisherAndTieredSubscriberEndToEnd()
   {
      var mqttPort = GetFreeLoopbackPort();
      await using var broker = CreateBroker(mqttPort);
      await broker.StartAsync();

      var topic = "beskar/test/di/" + Guid.NewGuid().ToString("N");

      var serverServices = new ServiceCollection();
      serverServices.AddBeskarMqttCacheInvalidationPublisher(o =>
      {
         o.Host = "127.0.0.1";
         o.Port = mqttPort;
         o.Topic = topic;
         o.MaxBatchDelay = TimeSpan.Zero;
      });
      serverServices.AddBeskarCacheTcpServer(new IPEndPoint(IPAddress.Loopback, 0));

      await using var serverProvider = serverServices.BuildServiceProvider();
      var server = serverProvider.GetRequiredService<CacheServer>();
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var cacheEp = (IPEndPoint)server.LocalAddress;

      var clientServices = new ServiceCollection();
      clientServices.AddBeskarMqttCacheInvalidationSubscriber(o =>
      {
         o.Host = "127.0.0.1";
         o.Port = mqttPort;
         o.Topic = topic;
      });
      clientServices.AddBeskarTieredTcpCacheClient("127.0.0.1", cacheEp.Port);

      await using var clientProvider = clientServices.BuildServiceProvider();
      var hostedServices = clientProvider.GetServices<IHostedService>().ToArray();
      foreach (var svc in hostedServices)
      {
         await svc.StartAsync(CancellationToken.None);
      }

      var tiered = (TieredCacheClient)clientProvider.GetRequiredService<ICacheClient>();
      var remote = (RemoteCacheClient)tiered.Remote;
      await Assert.That(tiered.LocalNodeId).IsNotEqualTo(Guid.Empty);
      await Assert.That(remote.ClientNodeId).IsEqualTo(tiered.LocalNodeId);
      await Assert.That(tiered.IsInvalidationConnected).IsTrue();

      await Assert.That((await tiered.SetStringAsync("di:k", "v1")).HasValue).IsTrue();

      await using var external = RemoteCacheClient.CreateTcp(cacheEp);
      await Assert.That((await external.ConnectAsync()).HasValue).IsTrue();
      await Assert.That((await external.SetStringAsync("di:k", "v2")).HasValue).IsTrue();

      var localEngine = ((InMemoryCacheClient)tiered.Local).Engine;
      await WaitUntilAsync(() => !localEngine.Exists("di:k"u8).Success.Exists);

      var after = await tiered.GetStringAsync("di:k");
      await Assert.That(after.HasValue && after.Success.Found && after.Success.Value == "v2").IsTrue();

      foreach (var svc in hostedServices)
      {
         await svc.StopAsync(CancellationToken.None);
      }

      await server.StopAsync();
   }

   private static MqttServer CreateBroker(int port)
   {
      var options = new MqttServerOptionsBuilder()
         .WithMaxConnections(128)
         .Build();

      return MqttServerFactory.CreateBuilder(options)
         .UseTcp(new IPEndPoint(IPAddress.Loopback, port), new TcpTransportOptions { NoDelay = true })
         .WithDefaultClientIdGenerator()
         .Build();
   }

   private static int GetFreeLoopbackPort()
   {
      using var listener = new TcpListener(IPAddress.Loopback, 0);
      listener.Start();
      return ((IPEndPoint)listener.LocalEndpoint).Port;
   }

   private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutSeconds = 5)
   {
      var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
      while (!predicate() && DateTime.UtcNow < deadline)
      {
         await Task.Delay(10);
      }

      await Assert.That(predicate()).IsTrue();
   }
}
