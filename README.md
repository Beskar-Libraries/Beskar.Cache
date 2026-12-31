<p align="center">
   <img src="https://raw.githubusercontent.com/Beskar-Libraries/Beskar.Cache/master/Resources/banner.png" alt="Beskar.Cache" width="100%" />
</p>
<p align="center">
   Binary-only, NativeAOT caching engine, multiplexed TCP/TLS client, source generator, and standalone server for <code>.NET 11</code>.<br/>
   22 inline .NET primitives, atomic <code>INumber&lt;T&gt;</code> math, SIEVE eviction, and zero third-party runtime dependencies beyond <b>.NET</b> and <b>Beskar</b>.
</p>

---

![.NET 11](https://img.shields.io/badge/.NET-11.0-blueviolet)
![Code Poetry](https://img.shields.io/badge/code-is_poetry-orange)
[![License: MITNC-1.1](https://img.shields.io/badge/License-MITNC--1.1-red.svg)](https://github.com/Beskar-Libraries/Beskar.Cache/blob/master/LICENSE.md)

## Why No Redis / RESP?

`Beskar.Cache` intentionally drops Redis RESP2/RESP3 text compatibility. Client and server share `.NET 11` and a fixed binary wire protocol:

| Area | Redis / RESP | `Beskar.Cache` |
| :--- | :--- | :--- |
| **Framing** | ASCII (`*3\r\n$3\r\nSET\r\n...`), `\r\n` scanning, text command parsing | Fixed 16 B little-endian header; direct opcode dispatch |
| **Multiplexing** | FIFO per socket; cancelling a slow request risks closing the socket | `uint32 CorrelationId`; cancel or time out individual RPCs safely |
| **Push / Invalidation** | Separate pub/sub connection required in RESP2 | `CorrelationId == 0` reserved for server push on the same socket |
| **.NET Primitives** | Opaque byte strings | 1 B `CacheValueKind` tag + 16 B inline engine storage for all 22 primitives (`0 B` value array alloc) |
| **Atomic Math** | `int64` ASCII (`INCR`) or text-parsed `double` (`INCRBYFLOAT`) | Checked binary `INumber<T>` math across all 14 numeric types (exact `decimal`, `Int128`, `UInt128`, `Half`, ...) |
| **Type Safety** | Untyped strings | Fail-closed `TypeMismatch` checks + versioned `[CacheCodec]` binary DTOs |
| **Concurrency** | Lua scripts or `WATCH`/`MULTI`/`EXEC` | Single-RTT 64-bit versions, CAS (`ExpectedVersion`), and CAD (`DeleteIfVersion`) |
| **Small Replies** | Variable ASCII (`+OK\r\n`, `:42\r\n`) | `<= 32 B` fixed replies decoded inline on the client (`0 B` `byte[]` alloc) |
| **Source Gen & AOT** | External serializers only | Bundled `[CacheKey]` + `[CacheCodec]` generator; `0` trim/AOT warnings |

## Packages

| Package | NuGet | Purpose |
| :--- | :--- | :--- |
| [`Beskar.Cache.Contracts`](https://www.nuget.org/packages/Beskar.Cache.Contracts) | [![NuGet](https://img.shields.io/nuget/v/Beskar.Cache.Contracts.svg)](https://www.nuget.org/packages/Beskar.Cache.Contracts) | Interfaces, models, `CachePrimitiveCodec`, `CacheSlotCalculator`, `ICacheClient` extensions, and bundled `Beskar.Cache.Generator` |
| [`Beskar.Cache.Protocol`](https://www.nuget.org/packages/Beskar.Cache.Protocol) | [![NuGet](https://img.shields.io/nuget/v/Beskar.Cache.Protocol.svg)](https://www.nuget.org/packages/Beskar.Cache.Protocol) | Binary wire protocol v1 framing and codecs |
| [`Beskar.Cache.Engine`](https://www.nuget.org/packages/Beskar.Cache.Engine) | [![NuGet](https://img.shields.io/nuget/v/Beskar.Cache.Engine.svg)](https://www.nuget.org/packages/Beskar.Cache.Engine) | `ShardedCacheEngine` (SIEVE + P2C), `InMemoryCacheClient`, `TieredCacheClient`, `CacheSingleFlight` |
| [`Beskar.Cache.Client`](https://www.nuget.org/packages/Beskar.Cache.Client) | [![NuGet](https://img.shields.io/nuget/v/Beskar.Cache.Client.svg)](https://www.nuget.org/packages/Beskar.Cache.Client) | Multiplexed `RemoteCacheClient` (slot-affinitized lanes, adaptive pipelining) and client/tiered DI |
| [`Beskar.Cache.Server`](https://www.nuget.org/packages/Beskar.Cache.Server) | [![NuGet](https://img.shields.io/nuget/v/Beskar.Cache.Server.svg)](https://www.nuget.org/packages/Beskar.Cache.Server) | `CacheServer` (TCP/TLS/Memory), auth, scratch throttling, and host DI |
| [`Beskar.Cache.Mqtt`](https://www.nuget.org/packages/Beskar.Cache.Mqtt) | [![NuGet](https://img.shields.io/nuget/v/Beskar.Cache.Mqtt.svg)](https://www.nuget.org/packages/Beskar.Cache.Mqtt) | Optional MQTT v5.0 centralized L1 invalidation publisher and subscriber adapter (`Beskar.Mqtt.Client`) |
| `Beskar.Cache.Host` | *(repo executable)* | Standalone `beskar-cache` TCP server binary |

```powershell
dotnet add package Beskar.Cache.Engine   # In-memory + generator
dotnet add package Beskar.Cache.Client   # Remote TCP/TLS + Tiered L1+L2 + generator
dotnet add package Beskar.Cache.Server   # Embeddable TCP/TLS server
dotnet add package Beskar.Cache.Mqtt     # Optional MQTT v5.0 L1 invalidation backplane
```

## Quick Start

### Compile-Time `[CacheKey]` & `[CacheCodec]`

```csharp
using Beskar.Cache.Contracts.Attributes;

[CacheCodec]
public readonly partial record struct GeoLocation(double Latitude, double Longitude, string Region);

[CacheCodec(Version = 1)]
public sealed partial record UserSessionRecord(
   Guid SessionId,
   long TenantId,
   string Email,
   bool IsMfaVerified,
   int? SeatNumber,
   decimal QuotaRemaining,
   DateTimeOffset ExpiresAt,
   GeoLocation Location,
   string[] Scopes);

[CacheKey("citadel:tenant:{TenantId}:session:{SessionId}", typeof(UserSessionRecord), HashTag = nameof(TenantId), SlidingSeconds = 900)]
public readonly partial record struct UserSessionKey(long TenantId, Guid SessionId);

[CacheKey("citadel:tenant:{TenantId}:credits", typeof(decimal), HashTag = nameof(TenantId), TtlSeconds = 300)]
public readonly partial record struct TenantCreditsKey(long TenantId);

// Both keys share the same CRC-16 slot, shard, and TCP lane via {TenantId}
var sessionKey = new UserSessionKey(42_007, sessionId);
var creditsKey = new TenantCreditsKey(42_007);

await client.SetAsync(sessionKey, session);
var hit = await client.GetAsync(sessionKey);

var balance = await client.AddAsync(creditsKey, 49.95m);
var afterCharge = await client.SubtractAsync(creditsKey, 12.50m);
```

### Server & Tiered L1+L2 Client (DI)

> [!WARNING]
> Always host `CacheServer` and `beskar-cache` on loopback or a firewalled private/internal network. Never expose the cache port directly to the public Internet; enable TLS and `AuthToken` when running across internal hosts.

```csharp
using System.Net;
using Beskar.Cache.Client.DependencyInjection;
using Beskar.Cache.Server.DependencyInjection;

builder.Services.AddBeskarCacheTcpServer(
   new IPEndPoint(IPAddress.Loopback, 6380),
   configureEngine: e => e.MaxMemoryBytes = 512L * 1024 * 1024,
   configureServer: s =>
   {
      s.AuthToken = "shared-secret";
      s.AllowClear = false;
   });

builder.Services.AddBeskarTieredTcpCacheClient(
   host: "127.0.0.1",
   port: 6380,
   configureLocalEngine: l1 => l1.MaxMemoryBytes = 32L * 1024 * 1024,
   configureRemoteClient: l2 =>
   {
      l2.AuthToken = "shared-secret";
      l2.ConnectionPoolSize = 4;
   });
```

## Benchmarks

`Beskar.Cache.Benchmarks` (`BenchmarkDotNet v0.15.8`, `.NET 11.0.0`, Windows 11, AMD Ryzen 9 9950X3D2):

| Scenario | Mean | Allocated (Client + Server) |
| :--- | ---: | ---: |
| `ConcurrentDictionaryBaselineGet` | `4.56 ns` | `0 B` |
| `EngineSpanGetHit` | `72.12 ns` | `0 B` |
| `EngineInlinePrimitiveGetDecimal` | `58.34 ns` | `0 B` |
| `EngineSpanIncrement` | `81.26 ns` | `0 B` |
| `EngineAtomicDecimalAdd` | `67.86 ns` | `0 B` |
| `InMemoryClientGetHit` | `113.08 ns` | `72 B` |
| `InMemoryClientJsonGetHit` | `567.79 ns` | `1,000 B` |
| `TieredClientL1Hit` | `127.90 ns` | `72 B` |
| `RemoteMemoryTransportGetHit` | `2.27 us` | `1,182 B` |
| `RemoteTcpGetHit` | `29.07 us` | `1,184 B` |
| `RemoteTcpIncrementHit` | `29.21 us` | `984 B` |
| `RemoteTcpInlinePrimitiveGetDecimal` | `28.99 us` | `1,064 B` |
| `RemoteTcpGetMany16` | `33.33 us` | `6,540 B` |
| `RemoteTcpPooled4Pipelined64Get` *(per op)* | `2.21 us` | `717 B` |

**Experiments (`Experiments/`):**
- `Beskar.Cache.ThroughputExperiment`: `784k` sustained RPCs/s (`928k` peak, `1.02M` logical key-ops/s, `p50 = 25 us`, `0` errors) across mixed primitives, strings, bytes, and JSON on loopback.
- `Beskar.Cache.ChaosSimulator`: Fault injection (abrupt disconnects, 1 B trickles, bit-flips, auth abuse, cancellations, eviction pressure) verified with `0` mismatches, `0` leaked sessions, and `0` leaked pool blocks.

## Documentation

- [Overview](Documentation/README.md)
- [Binary Protocol v1 & Why No RESP](Documentation/Protocol.md)
- [Engine, SIEVE Eviction, Primitives & Math](Documentation/Engine.md)
- [Clients, Pipelining, Tiered L1+L2 & Single-Flight](Documentation/Client.md)
- [Server, Standalone Host, Security & Metrics](Documentation/ServerAndHost.md)
- [MQTT v5.0 Multi-Node L1 Invalidation (`Beskar.Cache.Mqtt`)](Documentation/MqttInvalidation.md)
- [Source Generator (`[CacheKey]`, `[CacheCodec]`, `BCG0001`-`BCG0014`)](Documentation/SourceGenerator.md)

## Running Locally

```powershell
dotnet build Beskar.Cache.slnx -c Release
dotnet run --project Examples/Beskar.Cache.Example.QuickStart -c Release --no-build
dotnet run --project Examples/Beskar.Cache.Example.Generator -c Release --no-build
dotnet run --project Host/Beskar.Cache.Host -c Release -- --host 127.0.0.1 --port 6380
```

## License

Beskar.Cache is free, source-available software licensed under the [MIT + No Capture License (MITNC-1.1)](https://github.com/Beskar-Libraries/Beskar.Cache/blob/master/LICENSE.md).

Disclaimer: Beskar.Cache is an independent, free, source-available software project and is not affiliated with, endorsed by, or sponsored by The Walt Disney Company or Lucasfilm Ltd.
