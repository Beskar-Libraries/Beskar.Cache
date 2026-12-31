# Cache Engine (`Beskar.Cache.Engine`)

`ShardedCacheEngine` is a lock-striped in-memory engine with CRC-16 slot routing, SIEVE eviction, inline primitive storage, and checked atomic arithmetic.

## Sharding & `{hash-tag}` Affinity

- `CacheSlotCalculator.ComputeSlot` computes CRC-16-CCITT (`0..16383`) using a static RVA `ReadOnlySpan<ushort>` table; shard index is `slot & (ShardCount - 1)`.
- `ShardCount` rounds up to a power of two (`1..1024`).
- **Hash tags**: If a key contains `{tag}` with non-empty content between the first `{` and first subsequent `}`, only `tag` is hashed. `tenant:{42}:session` and `tenant:{42}:credits` hit the same slot, shard, and `RemoteCacheClient` lane.

## Concurrency & Eviction

- **Locking**: Writer-preferring `ShardReadWriteLock` per shard.
- **Read hits**: SIEVE sets an atomic `visited` bit under the shared read lock (no LRU list mutation on hits).
- **Versions**: Per-shard monotonic 64-bit versions (`(localCounter << 10) | shardIndex`).
- **Counters & clock**: Cache-line-padded core-striped hit/miss counters; `CoarseCacheClock` caches system UTC ticks while honoring injected fake `TimeProvider` instances directly.
- **Eviction**:
  - `CacheEvictionPolicy.Sieve` (default): Power-of-Two-Choices (P2C) shard selection, two-pass unvisited-first SIEVE sweep, and low-watermark trim (`EvictionTargetRatio`, default `0.95`).
  - `CacheEvictionPolicy.RejectWrites`: Returns `CacheErrorCode.MemoryLimitExceeded` when full.
- **Expiration**: Supports absolute TTL, sliding TTL, or both (sliding never extends past absolute). Lazy reclamation on access plus optional background sweep (`ExpirationScanInterval`).

## Inline Primitives, Atomic Math & Concurrency Ops

- **Inline primitives**: All 22 fixed-width `.NET` primitives live in `CachePrimitiveValue` (`Lo`/`Hi` + `CacheValueKind` + length) inside the shard entry (`0 B` value array allocation).
- **Atomic math (`AddNumber` / `AddNumberAsync<T>` / `SubtractNumberAsync<T>`)**: Checked binary math across all 14 numeric types. Overflow returns `InvalidOperation`; `NaN`/`Infinity` returns `InvalidOperation`; wrong kind returns `TypeMismatch`.
- **Conditional ops**: `CacheEntryOptions.IfNotExists(...)`, `CacheEntryOptions.IfExists(...)`, `CacheEntryOptions.CompareAndSwap(expectedVersion, ...)`, and `DeleteIfVersion` (CAD).
- **Batch atomicity**: `GetMany` and `DeleteMany` save round-trips in one wire frame but execute per key on owning shards (not cross-key atomic transactions).

## `CacheEngineOptions` (`[Validate]`)

Validated via `Beskar.Validation` (`Validate()`, `IsValid()`, `TryValidate(...)`, `ValidateAndThrow()`).

| Property | Default | Constraint | Notes |
| :--- | :--- | :--- | :--- |
| `ShardCount` | `4 * CPU` (`16..256`) | `1..1024` | Rounded up to power of two |
| `MaxMemoryBytes` | `256 MiB` | `>= 0` | `0` disables memory cap |
| `MaxEntries` | `0` | `>= 0` | `0` disables entry cap |
| `MaxKeyLengthBytes` | `1024` | `1..65535` | UTF-8 key byte limit |
| `MaxValueLengthBytes` | `16 MiB` | `> 0` | Value byte limit |
| `EvictionPolicy` | `Sieve` | Defined enum | `Sieve` or `RejectWrites` |
| `EvictionTargetRatio` | `0.95` | `(0.5, 1.0]` | Low-watermark SIEVE trim ratio |
| `ExpirationScanInterval` | `10s` | `>= 0` | `TimeSpan.Zero` disables background sweeps |
| `ExpirationSweepBudgetPerShard` | `64` | `> 0` | Tail entries inspected per shard tick |
| `TimeProvider` | `TimeProvider.System` | Not null | Clock for expiration |
