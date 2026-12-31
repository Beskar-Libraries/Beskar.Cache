# MQTT v5.0 Multi-Node L1 Invalidation (`Beskar.Cache.Mqtt`)

`Beskar.Cache.Mqtt` is an optional adapter built on `Beskar.Mqtt.Client` that provides centralized `CacheServer` -> MQTT -> `TieredCacheClient` L1 invalidations across multiple app nodes without adding MQTT dependencies to core packages.

## Architecture

1. **Centralized Server Publishing**: `CacheServer` invokes `ICacheInvalidationPublisher` after state-changing commands (`Set` stored, `Delete` deleted, `DeleteIfVersion` deleted, `Touch` found, `Increment`, `AddNumber`, `DeleteMany` deleted keys, `Clear`).
2. **Client Node Identity**: Each `TieredCacheClient` advertises a 16-byte `ClientNodeId` during the binary `Hello` handshake (`CacheClientFeatures.NodeIdentity`). `CacheServer` embeds that `OriginNodeId` into published MQTT invalidations so the originating writer keeps its warm L1 while all other tiered nodes evict immediately.
3. **Bounded Micro-Batching & Fail-Safe Overflow**: `MqttCacheInvalidationPublisher` coalesces bursts into compact binary `KeyBatch` payloads on a single topic (`Retain = false`, MQTT v5.0 `MessageExpiryInterval`, default QoS 1). If the bounded queue overflows or the broker connection drops, it collapses pending keys into a universal fail-safe `Clear` (`OriginNodeId = Guid.Empty`).
4. **Disconnect Safety & Stripe Fencing**: `TieredCacheClient` defaults to `CacheDisconnectBehavior.BypassAndFlush` (flushes L1 on disconnect/reconnect and bypasses L1 while disconnected) and increments per-stripe epochs before L1 deletion so concurrent in-flight L2 reads cannot backfill stale data. A changed `ServerInstanceId` (server restart) also flushes L1 immediately.

## DI Setup

```csharp
using System.Net;
using Beskar.Cache.Client.DependencyInjection;
using Beskar.Cache.Mqtt.DependencyInjection;
using Beskar.Cache.Server.DependencyInjection;

// Server host: centralized publisher
builder.Services.AddBeskarMqttCacheInvalidationPublisher(mqtt =>
{
   mqtt.Host = "mqtt.internal";
   mqtt.Port = 8883;
   mqtt.UseTls = true;
   mqtt.Topic = "prod/cache/inv";
   mqtt.Username = "cache-server";
   mqtt.Password = mqttPassword;
});

builder.Services.AddBeskarCacheTcpServer(
   new IPEndPoint(IPAddress.Loopback, 6380),
   configureServer: s =>
   {
      s.AuthToken = cacheSecret;
      s.AllowClear = false;
   });

// App nodes: tiered L1 + L2 client with automatic NodeId & hosted subscriber
builder.Services.AddBeskarMqttCacheInvalidationSubscriber(mqtt =>
{
   mqtt.Host = "mqtt.internal";
   mqtt.Port = 8883;
   mqtt.UseTls = true;
   mqtt.Topic = "prod/cache/inv";
   mqtt.Username = "cache-client";
   mqtt.Password = mqttPassword;
});

builder.Services.AddBeskarTieredTcpCacheClient(
   host: "cache.internal",
   port: 6380,
   configureRemoteClient: l2 => l2.AuthToken = cacheSecret);
```
