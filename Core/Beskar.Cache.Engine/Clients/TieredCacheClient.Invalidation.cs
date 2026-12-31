using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;

namespace Beskar.Cache.Engine.Clients;

public sealed partial class TieredCacheClient
{
   /// <summary>Starts the attached invalidation subscriber (if configured) and begins applying remote invalidations to L1.</summary>
   public async ValueTask StartInvalidationAsync(CancellationToken ct = default)
   {
      if (_invalidationSubscriber is null
         || _invalidationHandler is null
         || _invalidationGate is null
         || Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      await _invalidationGate.WaitAsync(ct).ConfigureAwait(false);
      try
      {
         if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _invalidationStarted) != 0)
         {
            return;
         }

         await _invalidationSubscriber.StartAsync(_invalidationHandler, ct).ConfigureAwait(false);
         Volatile.Write(ref _invalidationStarted, 1);
      }
      finally
      {
         _invalidationGate.Release();
      }
   }

   /// <summary>Stops the attached invalidation subscriber (if configured) and marks L1 invalidation as disconnected.</summary>
   public async ValueTask StopInvalidationAsync(CancellationToken ct = default)
   {
      if (_invalidationSubscriber is null || _invalidationGate is null)
      {
         return;
      }

      await _invalidationGate.WaitAsync(ct).ConfigureAwait(false);
      try
      {
         Volatile.Write(ref _invalidationStarted, 0);
         Volatile.Write(ref _invalidationAutoStartQueued, 0);
         Volatile.Write(ref _invalidationConnected, 0);

         if (_options.DisconnectBehavior == CacheDisconnectBehavior.BypassAndFlush)
         {
            FlushLocalForInvalidation();
         }

         await _invalidationSubscriber.StopAsync(ct).ConfigureAwait(false);
      }
      finally
      {
         _invalidationGate.Release();
      }
   }

   private void EnsureInvalidationStarted()
   {
      if (_invalidationSubscriber is null
         || Volatile.Read(ref _invalidationStarted) != 0
         || Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      if (Interlocked.CompareExchange(ref _invalidationAutoStartQueued, 1, 0) == 0)
      {
         _ = StartInvalidationBackgroundAsync();
      }
   }

   private async Task StartInvalidationBackgroundAsync()
   {
      try
      {
         await StartInvalidationAsync(CancellationToken.None).ConfigureAwait(false);
      }
      catch
      {
         Volatile.Write(ref _invalidationAutoStartQueued, 0);
      }
   }

   private void HandleKeyInvalidated(Guid serverInstanceId, Guid originNodeId, ReadOnlySpan<byte> key)
   {
      if (Volatile.Read(ref _disposed) != 0 || key.IsEmpty)
      {
         return;
      }

      if (HandleServerInstanceChanged(serverInstanceId))
      {
         return;
      }

      if (originNodeId != Guid.Empty && originNodeId == _localNodeId)
      {
         return;
      }

      var stripe = GetStripeIndex(key);
      Interlocked.Increment(ref _stripeEpochs[stripe]);

      if (_localEngine is not null)
      {
         _ = _localEngine.Delete(key);
         return;
      }

      _ = DeleteLocalFallbackAsync(key.ToArray());
   }

   private void HandleClearInvalidated(Guid serverInstanceId, Guid originNodeId)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      if (HandleServerInstanceChanged(serverInstanceId))
      {
         return;
      }

      if (originNodeId != Guid.Empty && originNodeId == _localNodeId)
      {
         return;
      }

      FlushLocalForInvalidation();
   }

   private void HandleConnectionStateChanged(bool isConnected)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      if (!isConnected)
      {
         Volatile.Write(ref _invalidationConnected, 0);
         if (_options.DisconnectBehavior == CacheDisconnectBehavior.BypassAndFlush)
         {
            FlushLocalForInvalidation();
         }

         return;
      }

      FlushLocalForInvalidation();
      Volatile.Write(ref _invalidationConnected, 1);
   }

   private bool HandleServerInstanceChanged(Guid serverInstanceId)
   {
      if (serverInstanceId == Guid.Empty)
      {
         return false;
      }

      var changed = false;
      lock (_serverInstanceLock)
      {
         if (_lastServerInstanceId == Guid.Empty)
         {
            _lastServerInstanceId = serverInstanceId;
         }
         else if (_lastServerInstanceId != serverInstanceId)
         {
            _lastServerInstanceId = serverInstanceId;
            changed = true;
         }
      }

      if (changed)
      {
         FlushLocalForInvalidation();
      }

      return changed;
   }

   private void FlushLocalForInvalidation()
   {
      BumpAllStripes();

      if (_localEngine is not null)
      {
         _localEngine.Clear();
         return;
      }

      _ = ClearLocalFallbackAsync();
   }

   private async Task DeleteLocalFallbackAsync(byte[] keyCopy)
   {
      try
      {
         _ = await _local.DeleteAsync(keyCopy, CancellationToken.None).ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }
   }

   private async Task ClearLocalFallbackAsync()
   {
      try
      {
         _ = await _local.ClearAsync(CancellationToken.None).ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }
   }

   private sealed class InvalidationHandler(TieredCacheClient owner) : ICacheInvalidationHandler
   {
      public void OnKeyInvalidated(Guid serverInstanceId, Guid originNodeId, ReadOnlySpan<byte> key)
      {
         owner.HandleKeyInvalidated(serverInstanceId, originNodeId, key);
      }

      public void OnClearInvalidated(Guid serverInstanceId, Guid originNodeId)
      {
         owner.HandleClearInvalidated(serverInstanceId, originNodeId);
      }

      public void OnConnectionStateChanged(bool isConnected)
      {
         owner.HandleConnectionStateChanged(isConnected);
      }
   }
}
