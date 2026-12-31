using System.Collections.Concurrent;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Engine.Concurrency;

/// <summary>
/// Coalesces concurrent cache-miss factory calls per key and value type to prevent cache stampedes under high load,
/// with reference-counted cooperative cancellation (the underlying factory is cancelled only if all waiters cancel).
/// </summary>
public sealed class CacheSingleFlight
{
   private readonly ConcurrentDictionary<SingleFlightKey, object> _inFlight = new();

   /// <summary>
   /// Reads a typed value from <paramref name="client"/> or executes <paramref name="factory"/> at most once
   /// across concurrent callers requesting the same <paramref name="key"/> and <typeparamref name="T"/>.
   /// </summary>
   public async ValueTask<Result<T, CacheError>> GetOrCreateAsync<T>(
      ICacheClient client,
      string key,
      ICacheCodec<T> codec,
      Func<CancellationToken, ValueTask<T>> factory,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(client);
      ArgumentException.ThrowIfNullOrEmpty(key);
      ArgumentNullException.ThrowIfNull(codec);
      ArgumentNullException.ThrowIfNull(factory);

      if (ct.IsCancellationRequested)
      {
         return CacheError.Create(CacheErrorCode.Cancelled, "Operation was cancelled.");
      }

      var existing = await client.GetAsync(key, codec, ct).ConfigureAwait(false);
      if (existing.Failed)
      {
         return existing.Error;
      }

      if (existing.Success.Found)
      {
         return existing.Success.Value;
      }

      var flightKey = new SingleFlightKey(key, typeof(T));

      while (true)
      {
         SingleFlightLeader<T>? created = null;
         created = new SingleFlightLeader<T>(
            client,
            key,
            codec,
            factory,
            options,
            () =>
            {
               if (created is not null)
               {
                  _inFlight.TryRemove(new KeyValuePair<SingleFlightKey, object>(flightKey, created));
               }
            });

         var activeObj = _inFlight.GetOrAdd(flightKey, created);
         if (activeObj is not SingleFlightLeader<T> leader)
         {
            return await client.GetOrCreateAsync(key, codec, factory, options, ct).ConfigureAwait(false);
         }

         if (!leader.TryJoin(out var leaderTask))
         {
            continue;
         }

         var waiterCancelled = false;
         try
         {
            if (ct.CanBeCanceled)
            {
               return await leaderTask.WaitAsync(ct).ConfigureAwait(false);
            }

            return await leaderTask.ConfigureAwait(false);
         }
         catch (OperationCanceledException) when (ct.IsCancellationRequested)
         {
            waiterCancelled = true;
            ObservePotentialFault(leaderTask);
            return CacheError.Create(CacheErrorCode.Cancelled, "Operation was cancelled.");
         }
         finally
         {
            leader.LeaveWaiter(waiterCancelled);
         }
      }
   }

   private static void ObservePotentialFault<T>(Task<Result<T, CacheError>> task)
   {
      if (task.IsCompleted)
      {
         _ = task.Exception;
         return;
      }

      _ = task.ContinueWith(
         static t => _ = t.Exception,
         CancellationToken.None,
         TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
         TaskScheduler.Default);
   }
}
