using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Cache.Contracts.Enums;

/// <summary>
/// Describes the deployment topology advertised by a Beskar.Cache server during handshake.
/// </summary>
[FastEnum]
public enum CacheTopologyMode : byte
{
   /// <summary>Single-node cache server owning all 16,384 logical slots.</summary>
   Standalone = 0,

   /// <summary>Reserved for future partitioned multi-node cluster mode.</summary>
   Clustered = 1
}
