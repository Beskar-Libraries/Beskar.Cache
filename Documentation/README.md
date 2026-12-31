# Beskar.Cache Documentation

```mermaid
flowchart LR
   App["App"]
   Gen["Beskar.Cache.Generator<br/>[CacheKey] + [CacheCodec]"]
   IClient["ICacheClient"]
   InMem["InMemoryCacheClient"]
   Tiered["TieredCacheClient<br/>L1 + L2"]
   Remote["RemoteCacheClient<br/>Pooled Lanes"]
   Proto["Protocol v1<br/>16 B Header"]
   Server["CacheServer<br/>TCP / TLS / Memory"]
   Engine["ShardedCacheEngine<br/>CRC-16 + SIEVE"]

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

## Guides

| File | Scope |
| :--- | :--- |
| [Protocol.md](Protocol.md) | 16 B header layout, opcodes `0x01`-`0x31`, `CacheValueKind` tags, cluster seams, validation |
| [Engine.md](Engine.md) | `ShardedCacheEngine`, CRC-16 `{hash-tag}` slots, SIEVE + P2C, inline primitives, atomic math, CAS/CAD, `CacheEngineOptions` |
| [Client.md](Client.md) | `InMemoryCacheClient`, `RemoteCacheClient`, `TieredCacheClient`, `CacheSingleFlight`, DI, client options |
| [ServerAndHost.md](ServerAndHost.md) | `CacheServer`, auth/TLS/throttling, `beskar-cache` CLI flags & env vars, `CacheServerOptions`, metrics |
| [SourceGenerator.md](SourceGenerator.md) | `[CacheKey]`, `[CacheCodec]`, `[CacheIgnore]`, resolution order, wire format, diagnostics `BCG0001`-`BCG0014` |
