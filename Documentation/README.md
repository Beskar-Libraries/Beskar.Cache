# Beskar.Cache Documentation

`Beskar.Cache` is a `.NET 11` binary-only, NativeAOT-ready caching stack built for low-latency in-process caching, multiplexed TCP/TLS remote caching, and two-tier L1+L2 topologies with zero third-party runtime dependencies beyond `.NET` and `Beskar`.

## Architecture Overview

```mermaid
flowchart LR
   App["Application / Services"]
   Gen["Beskar.Cache.Generator<br/>[CacheKey] + [CacheCodec]"]
   IClient["ICacheClient"]
   InMem["InMemoryCacheClient"]
   Tiered["TieredCacheClient<br/>Double-Fenced L1 + L2"]
   Remote["RemoteCacheClient<br/>Slot-Affinitized Lanes + Hybrid Pipelining"]
   Proto["Beskar.Cache.Protocol<br/>16 B Binary Header v1"]
   Server["CacheServer<br/>TCP / TLS / Memory"]
   Engine["ShardedCacheEngine<br/>CRC-16 Slots + SIEVE + Inline Primitives"]

   Gen -.-> App
   App --> IClient
   IClient --> InMem
   IClient --> Tiered
   IClient --> Remote
   Tiered --> InMem
   Tiered --> Remote
   InMem --> Engine
   Remote --> Proto
   Proto --> Server
   Server --> Engine
```

## Topic Guides

| Guide | Covers |
| :--- | :--- |
| [Protocol.md](Protocol.md) | Binary wire protocol v1 framing, opcodes, type tags, cluster seams, and why RESP is intentionally omitted |
| [Engine.md](Engine.md) | `ShardedCacheEngine`, CRC-16 slots, `{hash-tag}` affinity, SIEVE + P2C eviction, inline primitives, atomic `INumber<T>` math, CAS/CAD, and `CacheEngineOptions` |
| [Client.md](Client.md) | `InMemoryCacheClient`, `RemoteCacheClient` adaptive hybrid pipelining, `TieredCacheClient`, `CacheSingleFlight`, DI registration, and client options |
| [ServerAndHost.md](ServerAndHost.md) | `CacheServer`, TCP/TLS/Memory listeners, authentication, scratch throttling, standalone `beskar-cache` CLI host, and OpenTelemetry metrics |
| [SourceGenerator.md](SourceGenerator.md) | Compile-time `[CacheKey]`, `[CacheCodec]`, `[CacheIgnore]`, zero-alloc UTF-8 key formatting, binary codecs, and diagnostics (`BCG0001`-`BCG0014`) |

## Package Structure

| Package | Role |
| :--- | :--- |
| `Beskar.Cache.Contracts` | Interfaces, value models, `CachePrimitiveCodec`, `CacheSlotCalculator`, C# 14 `ICacheClient` extensions, and bundled `Beskar.Cache.Generator` analyzer |
| `Beskar.Cache.Protocol` | Fixed 16-byte binary header framing, request/response encoders and decoders, and protocol flags/capabilities |
| `Beskar.Cache.Engine` | `ShardedCacheEngine`, `InMemoryCacheClient`, `TieredCacheClient`, `CacheSingleFlight`, and `CacheEngineOptions` |
| `Beskar.Cache.Client` | Multiplexed `RemoteCacheClient`, slot-affinitized connection pool, adaptive hybrid write pipeline, and DI extensions |
| `Beskar.Cache.Server` | `CacheServer`, `CacheServerHostedService`, authentication, in-flight scratch throttling, and DI extensions |
| `Beskar.Cache.Host` | Standalone executable (`beskar-cache`) hosting `CacheServer` over TCP with CLI and environment variable configuration |
