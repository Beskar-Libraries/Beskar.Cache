using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Describes the connected cache server node and topology metadata negotiated during handshake.
/// </summary>
public readonly record struct CacheNodeMetadata(
   CacheTopologyMode TopologyMode,
   long TopologyEpoch,
   int MaxFrameBodyBytes,
   uint Features);
