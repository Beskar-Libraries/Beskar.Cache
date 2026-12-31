using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Engine.Concurrency;

internal sealed class SingleFlightLeader<T>
{
   private readonly ICacheClient _client;
   private readonly string _key;
   private readonly ICacheCodec<T> _codec;
   private readonly Func<CancellationToken, ValueTask<T>> _factory;
   private readonly CacheEntryOptions _options;
   private readonly Action _onCompleted;
   private readonly Lock _gate = new();
   private readonly TaskCompletionSource<Result<T, CacheError>> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

   private CancellationTokenSource? _leaderCts;
   private int _activeWaiters;
   private bool _started;
   private bool _completed;

   public SingleFlightLeader(
      ICacheClient client,
      string key,
      ICacheCodec<T> codec,
      Func<CancellationToken, ValueTask<T>> factory,
      CacheEntryOptions options,
      Action onCompleted)
   {
      _client = client;
      _key = key;
      _codec = codec;
      _factory = factory;
      _options = options;
      _onCompleted = onCompleted;
   }

   public bool TryJoin(out Task<Result<T, CacheError>> task)
   {
      var shouldStart = false;
      CancellationTokenSource? ctsToRun = null;

      using (_gate.EnterScope())
      {
         if (_completed)
         {
            task = Task.FromResult<Result<T, CacheError>>(
               CacheError.Create(CacheErrorCode.InvalidOperation, "Single-flight leader already completed."));
            return false;
         }

         _activeWaiters++;

         if (!_started)
         {
            _started = true;
            _leaderCts = new CancellationTokenSource();
            ctsToRun = _leaderCts;
            shouldStart = true;
         }

         task = _completion.Task;
      }

      if (shouldStart && ctsToRun is not null)
      {
         _ = Task.Run(() => ExecuteAsync(ctsToRun), CancellationToken.None);
      }

      return true;
   }

   public void LeaveWaiter(bool cancelled)
   {
      var shouldCancelLeader = false;
      CancellationTokenSource? ctsToCancel = null;

      using (_gate.EnterScope())
      {
         if (_activeWaiters > 0)
         {
            _activeWaiters--;
         }

         if (cancelled && _activeWaiters == 0 && !_completed)
         {
            _completed = true;
            shouldCancelLeader = true;
            ctsToCancel = _leaderCts;
         }
      }

      if (shouldCancelLeader)
      {
         _onCompleted();

         if (ctsToCancel is not null)
         {
            try
            {
               ctsToCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
               // ignored
            }
         }
      }
   }

   private async Task ExecuteAsync(CancellationTokenSource leaderCts)
   {
      try
      {
         var ct = leaderCts.Token;

         var recheck = await _client.GetAsync(_key, _codec, ct).ConfigureAwait(false);
         if (recheck.HasValue && recheck.Success.Found)
         {
            _completion.TrySetResult(recheck.Success.Value);
            return;
         }

         var produced = await _factory(ct).ConfigureAwait(false);
         var stored = await _client.SetAsync(_key, produced, _codec, _options, ct).ConfigureAwait(false);
         if (stored.Failed)
         {
            _completion.TrySetResult(stored.Error);
            return;
         }

         _completion.TrySetResult(produced);
      }
      catch (OperationCanceledException) when (leaderCts.IsCancellationRequested)
      {
         _completion.TrySetResult(CacheError.Create(CacheErrorCode.Cancelled, "All single-flight callers cancelled."));
      }
      catch (Exception ex)
      {
         _completion.TrySetException(ex);
      }
      finally
      {
         using (_gate.EnterScope())
         {
            _completed = true;
         }

         _onCompleted();

         try
         {
            leaderCts.Dispose();
         }
         catch
         {
            // ignored
         }
      }
   }
}
