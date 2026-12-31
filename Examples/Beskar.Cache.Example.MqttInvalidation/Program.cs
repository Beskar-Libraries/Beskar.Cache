using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Example.MqttInvalidation;
using Beskar.Cache.Mqtt.Options;
using Beskar.Cache.Mqtt.Publisher;
using Beskar.Cache.Mqtt.Subscriber;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Mqtt.Server;
using Beskar.Mqtt.Server.Options;
using Beskar.Networking.Transports.Tcp;

Console.WriteLine("=== Beskar.Cache.Mqtt Multi-Node L1 Invalidation Example ===");
Console.WriteLine();

const string authSecret = "beskar-mqtt-example-secret";
const string topic = "beskar/example/cache/inv";
var mqttPort = GetFreeLoopbackPort();

var broker = MqttServerFactory.CreateBuilder(new MqttServerOptionsBuilder().WithMaxConnections(64).Build())
   .UseTcp(new IPEndPoint(IPAddress.Loopback, mqttPort), new TcpTransportOptions { NoDelay = true })
   .WithDefaultClientIdGenerator()
   .Build();

await broker.StartAsync();

await using (broker)
{
   Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[1] Embedded MQTT v5.0 broker listening on 127.0.0.1:{mqttPort}"));

   await using var publisher = new MqttCacheInvalidationPublisher(new MqttCacheInvalidationOptions
   {
      Host = "127.0.0.1",
      Port = mqttPort,
      Topic = topic,
      MaxBatchDelay = TimeSpan.Zero
   });

   await using var server = CacheServer.CreateTcp(
      new IPEndPoint(IPAddress.Loopback, 0),
      serverOptions: new CacheServerOptions
      {
         AuthToken = authSecret,
         AllowClear = false
      },
      invalidationPublisher: publisher,
      ownsInvalidationPublisher: false);

   var started = await server.StartAsync();
   if (started.Failed)
   {
      throw new InvalidOperationException($"CacheServer start failed: {started.Error}");
   }

   Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[2] CacheServer listening on {server.LocalAddress} (MQTT topic='{topic}')"));

   var nodeAId = Guid.CreateVersion7();
   var nodeBId = Guid.CreateVersion7();

   await using var subA = new MqttCacheInvalidationSubscriber(new MqttCacheInvalidationOptions { Host = "127.0.0.1", Port = mqttPort, Topic = topic });
   await using var subB = new MqttCacheInvalidationSubscriber(new MqttCacheInvalidationOptions { Host = "127.0.0.1", Port = mqttPort, Topic = topic });

   await using var l1A = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);
   await using var l1B = new InMemoryCacheClient(new ShardedCacheEngine(new CacheEngineOptions { ExpirationScanInterval = TimeSpan.Zero }), ownsEngine: true);

   await using var remoteA = RemoteCacheClient.CreateTcp(server.LocalAddress, new RemoteCacheClientOptions { AuthToken = authSecret, ClientNodeId = nodeAId });
   await using var remoteB = RemoteCacheClient.CreateTcp(server.LocalAddress, new RemoteCacheClientOptions { AuthToken = authSecret, ClientNodeId = nodeBId });
   await using var externalClient = RemoteCacheClient.CreateTcp(server.LocalAddress, new RemoteCacheClientOptions { AuthToken = authSecret });

   if ((await remoteA.ConnectAsync()).Failed || (await remoteB.ConnectAsync()).Failed || (await externalClient.ConnectAsync()).Failed)
   {
      throw new InvalidOperationException("Failed to connect cache clients.");
   }

   await using var nodeA = new TieredCacheClient(
      l1A,
      remoteA,
      new TieredCacheOptions
      {
         LocalNodeId = nodeAId,
         MaxLocalTimeToLive = TimeSpan.FromSeconds(60),
         DisconnectBehavior = CacheDisconnectBehavior.BypassAndFlush,
         DisposeLocalOnDispose = false,
         DisposeRemoteOnDispose = false,
         DisposeInvalidationSubscriberOnDispose = false
      },
      subA);

   await using var nodeB = new TieredCacheClient(
      l1B,
      remoteB,
      new TieredCacheOptions
      {
         LocalNodeId = nodeBId,
         MaxLocalTimeToLive = TimeSpan.FromSeconds(60),
         DisconnectBehavior = CacheDisconnectBehavior.BypassAndFlush,
         DisposeLocalOnDispose = false,
         DisposeRemoteOnDispose = false,
         DisposeInvalidationSubscriberOnDispose = false
      },
      subB);

   await nodeA.StartInvalidationAsync();
   await nodeB.StartInvalidationAsync();
   Console.WriteLine("[3] Node A and Node B connected (Tiered L1 + L2 with MQTT invalidation)");

   var key = new ProductKey(42);
   var keyBytes = Encoding.UTF8.GetBytes(key.FormatKey());

   var setV1 = await nodeA.SetAsync(key, new ProductRecord(42, "Beskar Ingot", 99.00m));
   if (setV1.Failed)
   {
      throw new InvalidOperationException($"Node A set v1 failed: {setV1.Error}");
   }

   var bRead1 = await nodeB.GetAsync(key);
   if (bRead1.Failed || !bRead1.Success.Found || bRead1.Success.Value is null)
   {
      throw new InvalidOperationException("Node B initial read failed.");
   }

   Console.WriteLine(string.Create(
      CultureInfo.InvariantCulture,
      $"[4] Node B warmed L1 -> {bRead1.Success.Value.Name} @ {bRead1.Success.Value.Price:F2} (L1 cached={l1B.Engine.Exists(keyBytes).Success.Exists})"));

   var beforeB = subB.ReceivedMessageCount;
   var setV2 = await nodeA.SetAsync(key, new ProductRecord(42, "Beskar Ingot", 129.00m));
   if (setV2.Failed)
   {
      throw new InvalidOperationException($"Node A set v2 failed: {setV2.Error}");
   }

   await WaitUntilAsync(() => subB.ReceivedMessageCount > beforeB && !l1B.Engine.Exists(keyBytes).Success.Exists);

   Console.WriteLine(string.Create(
      CultureInfo.InvariantCulture,
      $"[5] Node A updated price to 129.00 -> Node A L1 kept warm={l1A.Engine.Exists(keyBytes).Success.Exists}, Node B L1 evicted={!l1B.Engine.Exists(keyBytes).Success.Exists}"));

   var bRead2 = await nodeB.GetAsync(key);
   if (bRead2.Failed || !bRead2.Success.Found || bRead2.Success.Value is null || bRead2.Success.Value.Price != 129.00m)
   {
      throw new InvalidOperationException("Node B did not observe updated value after invalidation.");
   }

   Console.WriteLine(string.Create(
      CultureInfo.InvariantCulture,
      $"[6] Node B re-read from L2 -> {bRead2.Success.Value.Name} @ {bRead2.Success.Value.Price:F2}"));

   var beforeDelA = subA.ReceivedMessageCount;
   var beforeDelB = subB.ReceivedMessageCount;
   var del = await externalClient.DeleteAsync(key);
   if (del.Failed || !del.Success)
   {
      throw new InvalidOperationException("External client delete failed.");
   }

   await WaitUntilAsync(() =>
      subA.ReceivedMessageCount > beforeDelA
      && subB.ReceivedMessageCount > beforeDelB
      && !l1A.Engine.Exists(keyBytes).Success.Exists
      && !l1B.Engine.Exists(keyBytes).Success.Exists);

   Console.WriteLine("[7] External non-tiered client deleted key -> both Node A and Node B L1 evicted immediately.");
   Console.WriteLine();
   Console.WriteLine("Example completed cleanly.");
}

static int GetFreeLoopbackPort()
{
   using var listener = new TcpListener(IPAddress.Loopback, 0);
   listener.Start();
   return ((IPEndPoint)listener.LocalEndpoint).Port;
}

static async Task WaitUntilAsync(Func<bool> predicate, int timeoutSeconds = 5)
{
   var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
   while (!predicate() && DateTime.UtcNow < deadline)
   {
      await Task.Delay(10);
   }

   if (!predicate())
   {
      throw new TimeoutException("Timed out waiting for MQTT invalidation convergence.");
   }
}
