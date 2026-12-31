using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Protocol.Models;

/// <summary>
/// Represents server capabilities and topology metadata negotiated during the binary <c>Hello</c> handshake.
/// </summary>
public readonly record struct CacheHelloResponse(
   int MaxFrameBodyBytes,
   uint ServerFeatures,
   CacheTopologyMode TopologyMode,
   long TopologyEpoch);
