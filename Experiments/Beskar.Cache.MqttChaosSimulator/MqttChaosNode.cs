using System.Net;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Mqtt.Options;
using Beskar.Cache.Mqtt.Subscriber;

namespace Beskar.Cache.MqttChaosSimulator;

internal sealed class MqttChaosNode : IAsyncDisposable
{
   public MqttChaosNode(
      int index,
      Guid nodeId,
      EndPoint cacheEndPoint,
      string authSecret,
      int mqttPort,
      string topic)
   {
      Index = index;
      NodeId = nodeId;

      LocalEngine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 16,
         MaxMemoryBytes = 16 * 1024 * 1024,
         ExpirationScanInterval = TimeSpan.FromMilliseconds(250)
      });

      LocalClient = new InMemoryCacheClient(LocalEngine, ownsEngine: true);

      RemoteClient = RemoteCacheClient.CreateTcp(
         cacheEndPoint,
         new RemoteCacheClientOptions
         {
            AuthToken = authSecret,
            ClientNodeId = nodeId,
            ConnectionPoolSize = 2,
            AutoReconnect = true
         });

      Subscriber = new MqttCacheInvalidationSubscriber(new MqttCacheInvalidationOptions
      {
         Host = "127.0.0.1",
         Port = mqttPort,
         Topic = topic,
         ReconnectBaseDelay = TimeSpan.FromMilliseconds(50),
         ReconnectMaxDelay = TimeSpan.FromMilliseconds(250)
      });

      TieredClient = new TieredCacheClient(
         LocalClient,
         RemoteClient,
         new TieredCacheOptions
         {
            LocalNodeId = nodeId,
            MaxLocalTimeToLive = TimeSpan.FromMinutes(5),
            PopulateLocalOnWrite = true,
            DisconnectBehavior = CacheDisconnectBehavior.BypassAndFlush,
            DisposeLocalOnDispose = false,
            DisposeRemoteOnDispose = false,
            DisposeInvalidationSubscriberOnDispose = false
         },
         Subscriber);
   }

   public int Index { get; }

   public Guid NodeId { get; }

   public ShardedCacheEngine LocalEngine { get; }

   public InMemoryCacheClient LocalClient { get; }

   public RemoteCacheClient RemoteClient { get; }

   public MqttCacheInvalidationSubscriber Subscriber { get; }

   public TieredCacheClient TieredClient { get; }

   public async ValueTask StartAsync(CancellationToken ct)
   {
      var connected = await RemoteClient.ConnectAsync(ct).ConfigureAwait(false);
      if (connected.Failed)
      {
         throw new InvalidOperationException($"Node {Index} failed to connect to CacheServer: {connected.Error}");
      }

      await TieredClient.StartInvalidationAsync(ct).ConfigureAwait(false);
   }

   public async ValueTask DisposeAsync()
   {
      await TieredClient.DisposeAsync().ConfigureAwait(false);
      await Subscriber.DisposeAsync().ConfigureAwait(false);
      await RemoteClient.DisposeAsync().ConfigureAwait(false);
      await LocalClient.DisposeAsync().ConfigureAwait(false);
   }
}
