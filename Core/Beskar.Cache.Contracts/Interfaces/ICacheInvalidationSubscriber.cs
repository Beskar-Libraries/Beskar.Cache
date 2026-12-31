namespace Beskar.Cache.Contracts.Interfaces;

/// <summary>
/// Client-side subscriber that delivers remote cache invalidations and connectivity events to a tiered L1 cache.
/// </summary>
public interface ICacheInvalidationSubscriber : IAsyncDisposable
{
   /// <summary>Gets a value indicating whether the invalidation subscription is currently active and connected.</summary>
   public bool IsConnected { get; }

   /// <summary>Connects to the backplane, establishes the invalidation subscription, and dispatches events to <paramref name="handler"/>.</summary>
   public ValueTask StartAsync(ICacheInvalidationHandler handler, CancellationToken ct = default);

   /// <summary>Unsubscribes and stops the invalidation subscriber cleanly.</summary>
   public ValueTask StopAsync(CancellationToken ct = default);
}
