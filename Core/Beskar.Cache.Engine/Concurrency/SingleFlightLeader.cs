using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Engine.Concurrency;

internal sealed class SingleFlightLeader<T>
{
   private readonly CancellationTokenSource _leaderCts = new();
   private readonly Func<Task<Result<T, CacheError>>> _startFunc;
   private readonly Lock _gate = new();

   private Task<Result<T, CacheError>>? _task;
   private int _activeWaiters;
   private bool _completed;

   public SingleFlightLeader(
      ICacheClient client,
      string key,
      ICacheCodec<T> codec,
      Func<CancellationToken, ValueTask<T>> factory,
      CacheEntryOptions options,
      Action onCompleted)
   {
      _startFunc = () => ExecuteAsync(client, key, codec, factory, options, onCompleted);
   }

   public bool TryJoin(out Task<Result<T, CacheError>> task)
   {
      using (_gate.EnterScope())
      {
         if (_completed)
         {
            task = Task.FromResult<Result<T, CacheError>>(
               CacheError.Create(CacheErrorCode.InvalidOperation, "Single-flight leader already completed."));
            return false;
         }

         _activeWaiters++;
         _task ??= _startFunc();
         task = _task;
         return true;
      }
   }

   public void LeaveWaiter(bool cancelled)
   {
      var shouldCancelLeader = false;

      using (_gate.EnterScope())
      {
         if (_activeWaiters > 0)
         {
            _activeWaiters--;
         }

         if (cancelled && _activeWaiters == 0 && !_completed)
         {
            shouldCancelLeader = true;
         }
      }

      if (shouldCancelLeader)
      {
         try
         {
            _leaderCts.Cancel();
         }
         catch (ObjectDisposedException)
         {
            // ignored
         }
      }
   }

   private async Task<Result<T, CacheError>> ExecuteAsync(
      ICacheClient client,
      string key,
      ICacheCodec<T> codec,
      Func<CancellationToken, ValueTask<T>> factory,
      CacheEntryOptions options,
      Action onCompleted)
   {
      try
      {
         var ct = _leaderCts.Token;

         var recheck = await client.GetAsync(key, codec, ct).ConfigureAwait(false);
         if (recheck.HasValue && recheck.Success.Found)
         {
            return recheck.Success.Value;
         }

         var produced = await factory(ct).ConfigureAwait(false);
         var stored = await client.SetAsync(key, produced, codec, options, ct).ConfigureAwait(false);
         if (stored.Failed)
         {
            return stored.Error;
         }

         return produced;
      }
      catch (OperationCanceledException) when (_leaderCts.IsCancellationRequested)
      {
         return CacheError.Create(CacheErrorCode.Cancelled, "All single-flight callers cancelled.");
      }
      finally
      {
         using (_gate.EnterScope())
         {
            _completed = true;
         }

         onCompleted();

         try
         {
            _leaderCts.Dispose();
         }
         catch
         {
            // ignored
         }
      }
   }
}
