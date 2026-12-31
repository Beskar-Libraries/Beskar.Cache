# Server, Standalone Host, Security, and Metrics

`CacheServer` serves any `ICacheEngine` over `TcpNetworkListener` (TCP/TLS) or `MemoryNetworkListener`.

## Embedding & Hosting

```csharp
// Direct
await using var server = CacheServer.CreateTcp(
   new IPEndPoint(IPAddress.Loopback, 6380),
   serverOptions: new CacheServerOptions { AuthToken = "shared-secret", AllowClear = false },
   engineOptions: new CacheEngineOptions { MaxMemoryBytes = 512L * 1024 * 1024 });

var started = await server.StartAsync();

// Generic Host DI (registers ICacheEngine, CacheServer, CacheServerHostedService)
builder.Services.AddBeskarCacheTcpServer(
   new IPEndPoint(IPAddress.Loopback, 6380),
   configureEngine: e => e.MaxMemoryBytes = 512L * 1024 * 1024,
   configureServer: s =>
   {
      s.AuthToken = "shared-secret";
      s.AllowClear = false;
   });
```

## Security & Limits

> [!WARNING]
> **Internal network only.** Never expose `CacheServer` or `beskar-cache` directly to the public Internet. Always host behind a private network (loopback, VPC, VPN, or internal cluster network) restricted by firewall/security-group rules.

- **Network isolation**: Bind to `127.0.0.1` / `::1` or a private interface only; do not publish port `6380` on public ingress or load balancers.
- **Auth**: `AuthToken` requires `Hello` authentication before any command; verified with `CryptographicOperations.FixedTimeEquals`.
- **Handshake timeout**: Unauthenticated sockets are dropped after `HandshakeTimeout` (default `10s`).
- **TLS**: Set `TcpTransportOptions.UseSsl = true` with `SslServerOptions` / `SslClientOptions` on server and client whenever traffic crosses a private network (prefer mTLS between internal services).
- **Scratch throttle**: `InFlightMemoryThrottle` caps process-wide transient multi-segment frame reassembly bytes (`MaxInFlightScratchBytes`, default `64 MiB`).
- **Clear guard**: `beskar-cache` disables `Clear` by default (`--allow-clear` opts in).

## `CacheServerOptions` (`[Validate]`)

| Property | Default | Constraint | Notes |
| :--- | :--- | :--- | :--- |
| `MaxConnections` | `4096` | `> 0` | Concurrent session cap |
| `MaxFrameBodyBytes` | `32 MiB` | `>= 1024` | Max frame payload bytes |
| `MaxInFlightScratchBytes` | `64 MiB` | `>= 0` | Multi-segment scratch budget (`0` = unbounded) |
| `HandshakeTimeout` | `10s` | `>= 0` | Auth handshake deadline (`0` disables) |
| `AllowClear` | `true` (`false` in Host) | - | Allow or reject `Clear` |
| `AuthToken` | `null` | `[Sensitive]`, `<= 65535` UTF-8 B | Optional shared secret |
| `ShutdownDrainTimeout` | `5s` | `>= 0` | Graceful session drain timeout |

## Standalone Host (`Beskar.Cache.Host` / `beskar-cache`)

```powershell
dotnet run --project Host/Beskar.Cache.Host -c Release -- --host 127.0.0.1 --port 6380 --max-memory-mb 512 --auth-token my-secret
```

| Flag | Env Var | Default | Notes |
| :--- | :--- | :--- | :--- |
| `--host <ip>` | `BESKAR_CACHE_HOST` | `127.0.0.1` | Bind IP |
| `--port <port>` | `BESKAR_CACHE_PORT` | `6380` | Bind TCP port |
| `--max-memory-mb <mb>` | `BESKAR_CACHE_MAX_MEMORY_MB` | `256` | Engine memory cap (MiB) |
| `--max-scratch-mb <mb>` | `BESKAR_CACHE_MAX_SCRATCH_MB` | `64` | In-flight scratch cap (MiB) |
| `--handshake-timeout-ms <ms>` | `BESKAR_CACHE_HANDSHAKE_TIMEOUT_MS` | `10000` | Auth handshake timeout (ms) |
| `--eviction-ratio <0.55..1.0>` | `BESKAR_CACHE_EVICTION_RATIO` | `0.95` | SIEVE trim ratio |
| `--shards <count>` | `BESKAR_CACHE_SHARDS` | `4x CPU` | Shard count |
| `--max-connections <count>` | `BESKAR_CACHE_MAX_CONNECTIONS` | `4096` | Max TCP sessions |
| `--auth-token <secret>` | `BESKAR_CACHE_AUTH_TOKEN` | *(none)* | Shared auth secret |
| `--allow-clear` | `BESKAR_CACHE_ALLOW_CLEAR` | `false` | Permit `Clear` |
| `--disallow-clear` | - | - | Explicitly disable `Clear` |
| `--reject-on-full` | - | `false` | Use `RejectWrites` instead of `Sieve` |
| `--mqtt-host <host>` | `BESKAR_CACHE_MQTT_HOST` | *(disabled)* | Optional MQTT v5.0 broker host for centralized L1 invalidation |
| `--mqtt-port <port>` | `BESKAR_CACHE_MQTT_PORT` | `1883` | MQTT broker port |
| `--mqtt-topic <topic>` | `BESKAR_CACHE_MQTT_TOPIC` | `beskar/cache/inv` | Concrete MQTT invalidation topic (no wildcards) |
| `--mqtt-username <user>` | `BESKAR_CACHE_MQTT_USERNAME` | *(none)* | Optional MQTT username |
| `--mqtt-password <pass>` | `BESKAR_CACHE_MQTT_PASSWORD` | *(none)* | Optional MQTT password |
| `--mqtt-tls` | `BESKAR_CACHE_MQTT_TLS` | `false` | Enable TLS for MQTT connections |
| `--mqtt-qos <0\|1>` | `BESKAR_CACHE_MQTT_QOS` | `1` | MQTT QoS (`0` = AtMostOnce, `1` = AtLeastOnce) |

## Metrics (`System.Diagnostics.Metrics`)

| Meter | Instrument | Type |
| :--- | :--- | :--- |
| `Beskar.Cache.Engine` | `beskar.cache.hits` | `Counter<long>` |
| `Beskar.Cache.Engine` | `beskar.cache.misses` | `Counter<long>` |
| `Beskar.Cache.Engine` | `beskar.cache.sets` | `Counter<long>` |
| `Beskar.Cache.Engine` | `beskar.cache.deletes` | `Counter<long>` |
| `Beskar.Cache.Engine` | `beskar.cache.evictions` | `Counter<long>` |
| `Beskar.Cache.Engine` | `beskar.cache.expirations` | `Counter<long>` |
| `Beskar.Cache.Client` | `beskar.cache.client.requests` | `Counter<long>` |
| `Beskar.Cache.Client` | `beskar.cache.client.reconnects` | `Counter<long>` |
| `Beskar.Cache.Client` | `beskar.cache.client.timeouts` | `Counter<long>` |
| `Beskar.Cache.Server` | `beskar.cache.server.connections.active` | `UpDownCounter<long>` |
| `Beskar.Cache.Server` | `beskar.cache.server.requests` | `Counter<long>` |
| `Beskar.Cache.Server` | `beskar.cache.server.protocol_errors` | `Counter<long>` |
| `Beskar.Cache.Server` | `beskar.cache.server.auth_failures` | `Counter<long>` |
