using System.Net;
using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Client.Routing;

/// <summary>
/// Resolves target cache host endpoints and connection lanes from deterministic CRC-16 key slots.
/// Currently implemented by <see cref="SingleNodeEndpointRouter"/> and designed as the clean plug-in point for future cluster mode.
/// </summary>
public interface ICacheEndpointRouter
{
   /// <summary>Gets the deployment topology mode handled by this router.</summary>
   public CacheTopologyMode TopologyMode { get; }

   /// <summary>Resolves the target endpoint owning logical slot <paramref name="slot"/> (0..16383).</summary>
   public EndPoint ResolveEndPoint(ushort slot);

   /// <summary>Resolves the primary control endpoint used for cluster-wide or non-keyed commands (Ping, Stats, Clear).</summary>
   public EndPoint ResolveControlEndPoint();

   /// <summary>Maps logical slot <paramref name="slot"/> deterministically to a connection pool lane for per-key FIFO ordering.</summary>
   public int ResolvePoolLane(ushort slot, int poolSize);
}
