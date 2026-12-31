# Binary Wire Protocol v1 (`Beskar.Cache.Protocol`)

Little-endian binary framing over `Beskar.Networking` (`TCP`, `TLS`, `Memory`). No RESP2/RESP3 text parsing.

## Frame Header (`CacheFrameHeader`, 16 Bytes)

| Offset | Size | Field | Notes |
| ---: | ---: | :--- | :--- |
| `0` | 2 B | `Magic` | `0x4342` (`'B'`, `'C'`) |
| `2` | 1 B | `Version` | `1` |
| `3` | 1 B | `Code` | `CacheOpCode` (request) or `CacheResponseStatus` (response) |
| `4` | 4 B | `CorrelationId` | Client `uint32` request ID; `0` reserved for server push |
| `8` | 4 B | `Flags` | `CacheProtocolFlags` bitmask (`RoutingHint`, `AllowReplicaRead`, `FencedMutation`) |
| `12` | 4 B | `BodyLength` | Body bytes (`<= MaxFrameBodyBytes`, default `32 MiB`) |

## Request Opcodes (`CacheOpCode`)

| Code | Name | Behavior |
| :--- | :--- | :--- |
| `0x01` | `Ping` | Liveness probe |
| `0x02` | `Hello` | Capability/topology handshake (`CacheNodeMetadata`, `CacheServerFeatures`) + optional `AuthToken` |
| `0x10` | `Get` | Single-key read (kind, version, expiration ticks, payload) |
| `0x11` | `Set` | Single-key write (`CacheSetCondition`, `CacheValueKind`, TTL, sliding TTL, `ExpectedVersion`) |
| `0x12` | `Delete` | Unconditional single-key delete |
| `0x13` | `Exists` | Presence + version/expiration metadata (no payload transfer) |
| `0x14` | `Touch` | Updates absolute/sliding expiration |
| `0x15` | `Increment` | Checked `Int64` atomic add |
| `0x16` | `AddNumber` | Checked binary atomic add for any of the 14 `.NET` numeric kinds |
| `0x17` | `DeleteIfVersion` | Compare-And-Delete matching 64-bit `ExpectedVersion` |
| `0x20` | `GetMany` | Multi-key read (up to `4096` keys/frame) |
| `0x21` | `DeleteMany` | Multi-key delete (up to `4096` keys/frame) |
| `0x30` | `Stats` | Engine `CacheStats` snapshot |
| `0x31` | `Clear` | Clears all shards (requires `CacheServerOptions.AllowClear == true`) |

## Value Kinds (`CacheValueKind`)

- **Variable-length**: `RawBytes` (`0`), `Utf8String` (`1`), `JsonUtf8` (`2`).
- **Fixed-width inline `.NET` primitives (1..16 B)**:
  - `1 B`: `Boolean`, `Byte`, `SByte`
  - `2 B`: `Char`, `Int16`, `UInt16`, `Half`
  - `4 B`: `Int32`, `UInt32`, `Single`, `DateOnly`
  - `8 B`: `Int64`, `UInt64`, `Double`, `DateTime`, `TimeSpan`, `TimeOnly`
  - `10 B`: `DateTimeOffset` (`Int64 UtcTicks` + `Int16 OffsetMinutes`)
  - `16 B`: `Int128`, `UInt128`, `Decimal`, `Guid`

## Cluster Seams & Validation

- **Cluster seams**: `Hello` carries `TopologyMode` (`Standalone` today) and `TopologyEpoch`; `CacheResponseStatus` reserves `Moved`, `Ask`, and `ClusterDown`; `CacheSlotCalculator` maps keys to `16,384` CRC-16-CCITT slots.
- **Optional Client Node Identity (`Hello`)**: Clients advertising `CacheClientFeatures.NodeIdentity` (`1 << 0`) append a 16-byte `Guid` node identifier immediately after the auth token bytes in `Hello`. `CacheServer` binds that identity to the authenticated session and tags centralized invalidation broadcasts so the originating node can suppress self-echo L1 evictions. Clients omitting the flag remain 100% wire-compatible with `11.0.0`.
- **Validation**: Decoders reject bad magic/version, `CorrelationId == 0` on client requests, oversized bodies, unknown enum wire values, invalid lengths, `BatchKeyCount > 4096`, and trailing body bytes. Protocol errors close the session and increment `beskar.cache.server.protocol_errors`.
