namespace Beskar.Cache.Protocol.Enums;

/// <summary>
/// Bitmask carried in the 4-byte <c>Flags</c> field of the binary frame header,
/// reserving clean extension hooks for future cluster routing and read-replica hints.
/// </summary>
[Flags]
public enum CacheProtocolFlags : uint
{
   /// <summary>No flags set.</summary>
   None = 0,

   /// <summary>Indicates the frame carries a routing slot or topology epoch hint.</summary>
   RoutingHint = 1u << 0,

   /// <summary>Allows a future clustered server to serve a read from a read replica.</summary>
   AllowReplicaRead = 1u << 1,

   /// <summary>Indicates the mutation is guarded by a monotonic version or fencing token.</summary>
   FencedMutation = 1u << 2
}
