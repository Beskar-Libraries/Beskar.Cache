# Clients, Tiered L1+L2, and Single-Flight

All clients implement `ICacheClient` (plus `IInlinePrimitiveCacheClient` for inline primitive fast paths).

| Client | Package | Namespace | Role |
| :--- | :--- | :--- | :--- |
| `InMemoryCacheClient` | `Beskar.Cache.Engine` | `Beskar.Cache.Engine.Clients` | In-process adapter over `ICacheEngine` |
| `RemoteCacheClient` | `Beskar.Cache.Client` | `Beskar.Cache.Client.Client` | Multiplexed TCP/TLS/Memory binary client |
| `TieredCacheClient` | `Beskar.Cache.Engine` | `Beskar.Cache.Engine.Clients` | Double-fenced L1 (`InMemory`) + L2 (`Remote`) |

## `RemoteCacheClient`

- **Connection lanes (`ConnectionPoolSize`, `1..64`)**: Keys route by `CacheSlotCalculator.ComputeSlot(key) % ConnectionPoolSize`, keeping per-key FIFO ordering while parallelizing sockets.
- **Client TCP tuning**: Forces `SocketOptions.IoQueueCount = 1` and `StreamOptions.IoQueueCount = 1`.
- **Endpoint router**: Routes via `ICacheEndpointRouter` (`SingleNodeEndpointRouter` by default).
- **Adaptive hybrid write pipeline**:
  - `InFlight == 1`: writes directly to `PipeWriter` on the caller thread (no thread-pool hop).
  - `InFlight > 1`: enqueues pooled `RentedFrameWriter` frames onto a zero-alloc `IThreadPoolWorkItem` drainer, coalescing up to `MaxWriteBatchSize` frames per flush.
- **Waiter pooling & teardown**: `IValueTaskSource` waiters rent from `CoreShardedObjectPool<T>` with ABA token guards; `<= 32 B` fixed replies decode inline with `0 B` `byte[]` alloc; shared coarse deadline sweeper avoids per-call timers; `CooperativeDisposeGuard` coordinates shutdown.

## `TieredCacheClient` (Double-Fenced L1 + L2)

- **Read miss**: Captures the key's per-stripe fence generation before reading L2. Backfills L1 only if the generation did not change while L2 was in flight, capping TTL to `Min(remainingL2Ttl, MaxLocalTimeToLive)`.
- **Write / Delete / Math**: Bumps fence generation and invalidates L1 before mutating L2, then bumps fence generation again after L2 succeeds (and updates L1 if `PopulateLocalOnWrite` is `true`).

## `CacheSingleFlight`

Deduplicates concurrent miss loads per composite `(Key, Type)`. Reference-counted cooperative cancellation cancels the underlying factory only if every waiter cancels.

```csharp
var value = await singleFlight.ExecuteAsync("tenant:{42}:profile", ct => LoadAsync(42, ct), ct);
```

## DI Registration

```csharp
services.AddBeskarInMemoryCache(e => e.MaxMemoryBytes = 128 * 1024 * 1024);

services.AddBeskarTcpCacheClient("127.0.0.1", 6380, c =>
{
   c.AuthToken = "shared-secret";
   c.ConnectionPoolSize = 4;
   c.MaxWriteBatchSize = 64;
});

services.AddBeskarTieredTcpCacheClient(
   "127.0.0.1",
   6380,
   configureLocalEngine: l1 => l1.MaxMemoryBytes = 32 * 1024 * 1024,
   configureRemoteClient: l2 => l2.ConnectionPoolSize = 4,
   configureTiered: t => t.MaxLocalTimeToLive = TimeSpan.FromSeconds(30));
```

## Options (`[Validate]`)

### `RemoteCacheClientOptions`

| Property | Default | Constraint | Notes |
| :--- | :--- | :--- | :--- |
| `ConnectTimeout` | `5s` | `> 0` | Connect + `Hello` deadline |
| `OperationTimeout` | `5s` | `> 0` | Per-RPC deadline |
| `AutoReconnect` | `true` | - | Reconnect lanes on demand |
| `ConnectionPoolSize` | `1` | `1..64` | Slot-affinitized parallel lanes |
| `MaxWriteBatchSize` | `64` | `> 0` | Max coalesced frames per flush |
| `MaxInFlightRequests` | `4096` | `> 0` | Client-wide in-flight cap |
| `MaxFrameBodyBytes` | `32 MiB` | `>= 1024` | Max frame payload bytes |
| `MaxKeyLengthBytes` | `1024` | `1..65535` | Max UTF-8 key bytes |
| `AuthToken` | `null` | `[Sensitive]`, `<= 65535` UTF-8 B | Optional `Hello` auth secret |
| `TimeProvider` | `TimeProvider.System` | Not null | Clock for timeout sweeping |

### `TieredCacheOptions`

| Property | Default | Constraint | Notes |
| :--- | :--- | :--- | :--- |
| `MaxLocalTimeToLive` | `30s` | `> 0` | Max L1 entry TTL |
| `PopulateLocalOnWrite` | `true` | - | Write-through to L1 on L2 writes |
| `DisposeLocalOnDispose` | `true` | - | Dispose L1 client with tiered client |
| `DisposeRemoteOnDispose` | `true` | - | Dispose L2 client with tiered client |
| `TimeProvider` | `TimeProvider.System` | Not null | Clock for remaining-TTL capping |
