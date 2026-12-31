namespace Beskar.Cache.Contracts.Interfaces;

/// <summary>
/// Receives zero-allocation cache invalidation notifications and subscription connectivity state changes.
/// </summary>
public interface ICacheInvalidationHandler
{
   /// <summary>Handles a single-key invalidation emitted by a cache host.</summary>
   public void OnKeyInvalidated(Guid serverInstanceId, Guid originNodeId, ReadOnlySpan<byte> key);

   /// <summary>Handles a full cache clear invalidation (explicit Clear command or publisher overflow fail-safe).</summary>
   public void OnClearInvalidated(Guid serverInstanceId, Guid originNodeId);

   /// <summary>Handles connectivity transitions for the underlying invalidation backplane subscription.</summary>
   public void OnConnectionStateChanged(bool isConnected);
}
