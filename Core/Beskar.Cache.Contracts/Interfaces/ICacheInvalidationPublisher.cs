namespace Beskar.Cache.Contracts.Interfaces;

/// <summary>
/// Non-blocking server-side publisher that broadcasts state-changing cache mutations over an invalidation backplane.
/// </summary>
public interface ICacheInvalidationPublisher : IAsyncDisposable
{
   /// <summary>Gets a value indicating whether the publisher is currently connected to its backplane broker.</summary>
   public bool IsConnected { get; }

   /// <summary>Starts the invalidation publisher and initiates broker connectivity.</summary>
   public ValueTask StartAsync(CancellationToken ct = default);

   /// <summary>Flushes pending invalidations (best effort) and stops the publisher cleanly.</summary>
   public ValueTask StopAsync(CancellationToken ct = default);

   /// <summary>Enqueues a single-key invalidation without blocking the cache server hot path.</summary>
   public void PublishKey(ReadOnlySpan<byte> key, Guid originNodeId);

   /// <summary>Enqueues a full cache clear invalidation without blocking the cache server hot path.</summary>
   public void PublishClear(Guid originNodeId);
}
