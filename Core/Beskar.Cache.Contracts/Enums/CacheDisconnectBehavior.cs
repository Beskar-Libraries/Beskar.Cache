using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Cache.Contracts.Enums;

/// <summary>
/// Controls how a tiered L1+L2 client handles its local L1 cache when its remote invalidation subscription disconnects.
/// </summary>
[FastEnum]
public enum CacheDisconnectBehavior : byte
{
   /// <summary>Fail-safe default: flush L1 on disconnect and reconnect, and bypass L1 (read/write L2 directly) while disconnected.</summary>
   BypassAndFlush = 0,

   /// <summary>Best-effort: continue serving L1 up to its local TTL while disconnected, and flush L1 once reconnected.</summary>
   ServeStaleUntilReconnect = 1
}
