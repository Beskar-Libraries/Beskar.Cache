using System.Net;
using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Client.Routing;

/// <summary>
/// Default standalone <see cref="ICacheEndpointRouter"/> routing all 16,384 logical slots to a single cache host endpoint
/// while preserving deterministic per-key lane affinity across connection pools.
/// </summary>
public sealed class SingleNodeEndpointRouter : ICacheEndpointRouter
{
   private readonly EndPoint _endPoint;

   /// <summary>Initializes a new <see cref="SingleNodeEndpointRouter"/> targeting <paramref name="endPoint"/>.</summary>
   public SingleNodeEndpointRouter(EndPoint endPoint)
   {
      ArgumentNullException.ThrowIfNull(endPoint);
      _endPoint = endPoint;
   }

   /// <inheritdoc />
   public CacheTopologyMode TopologyMode => CacheTopologyMode.Standalone;

   /// <inheritdoc />
   public EndPoint ResolveEndPoint(ushort slot) => _endPoint;

   /// <inheritdoc />
   public EndPoint ResolveControlEndPoint() => _endPoint;

   /// <inheritdoc />
   public int ResolvePoolLane(ushort slot, int poolSize)
   {
      return poolSize <= 1 ? 0 : slot % poolSize;
   }
}
