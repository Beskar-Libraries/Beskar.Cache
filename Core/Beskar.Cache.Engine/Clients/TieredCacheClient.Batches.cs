using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Engine.Clients;

public sealed partial class TieredCacheClient
{
   /// <inheritdoc />
   public async ValueTask<Result<CacheGetManyResult, CacheError>> GetManyAsync(
      IReadOnlyList<string> keys,
      CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(keys);

      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      if (keys.Count == 0)
      {
         return CacheGetManyResult.Empty;
      }

      EnsureInvalidationStarted();
      if (!IsLocalCacheEnabled)
      {
         return await _remote.GetManyAsync(keys, ct).ConfigureAwait(false);
      }

      var l1Batch = await _local.GetManyAsync(keys, ct).ConfigureAwait(false);
      if (l1Batch.Failed)
      {
         return await _remote.GetManyAsync(keys, ct).ConfigureAwait(false);
      }

      var merged = new CacheGetResult[keys.Count];
      List<string>? missingKeys = null;
      List<int>? missingIndices = null;
      List<long>? missingEpochs = null;

      for (var i = 0; i < keys.Count; i++)
      {
         var localItem = l1Batch.Success[i];
         if (localItem.Found)
         {
            merged[i] = localItem;
         }
         else
         {
            missingKeys ??= new List<string>(keys.Count - i);
            missingIndices ??= new List<int>(keys.Count - i);
            missingEpochs ??= new List<long>(keys.Count - i);
            missingKeys.Add(keys[i]);
            missingIndices.Add(i);
            missingEpochs.Add(Volatile.Read(ref _stripeEpochs[GetStripeIndex(keys[i])]));
         }
      }

      if (missingKeys is null || missingIndices is null || missingEpochs is null)
      {
         return new CacheGetManyResult(merged);
      }

      var l2Batch = await _remote.GetManyAsync(missingKeys, ct).ConfigureAwait(false);
      if (l2Batch.Failed)
      {
         return l2Batch.Error;
      }

      for (var i = 0; i < missingKeys.Count; i++)
      {
         var remoteItem = l2Batch.Success[i];
         var targetIndex = missingIndices[i];
         merged[targetIndex] = remoteItem;

         var missingKey = missingKeys[i];
         var stripe = GetStripeIndex(missingKey);
         if (remoteItem.Found && IsLocalCacheEnabled && Volatile.Read(ref _stripeEpochs[stripe]) == missingEpochs[i])
         {
            var backfillTtl = ComputeLocalBackfillTtl(remoteItem.ExpiresAtUtcTicks);
            if (backfillTtl > TimeSpan.Zero)
            {
               var backfillOptions = CacheEntryOptions.IfNotExists(backfillTtl) with { ValueKind = remoteItem.ValueKind };
               _ = await _local.SetAsync(missingKey, remoteItem.Value, backfillOptions, ct).ConfigureAwait(false);

               if (!IsLocalCacheEnabled || Volatile.Read(ref _stripeEpochs[stripe]) != missingEpochs[i])
               {
                  _ = await _local.DeleteAsync(missingKey, CancellationToken.None).ConfigureAwait(false);
               }
            }
         }
      }

      return new CacheGetManyResult(merged);
   }

   /// <inheritdoc />
   public async ValueTask<Result<int, CacheError>> DeleteManyAsync(
      IReadOnlyList<string> keys,
      CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(keys);

      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      if (keys.Count == 0)
      {
         return 0;
      }

      for (var i = 0; i < keys.Count; i++)
      {
         Interlocked.Increment(ref _stripeEpochs[GetStripeIndex(keys[i])]);
      }

      _ = await _local.DeleteManyAsync(keys, CancellationToken.None).ConfigureAwait(false);
      var remoteResult = await _remote.DeleteManyAsync(keys, ct).ConfigureAwait(false);

      for (var i = 0; i < keys.Count; i++)
      {
         Interlocked.Increment(ref _stripeEpochs[GetStripeIndex(keys[i])]);
      }

      _ = await _local.DeleteManyAsync(keys, CancellationToken.None).ConfigureAwait(false);
      return remoteResult;
   }
}
