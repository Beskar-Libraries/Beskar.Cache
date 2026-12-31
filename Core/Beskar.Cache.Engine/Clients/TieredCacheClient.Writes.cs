using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Engine.Clients;

public sealed partial class TieredCacheClient
{
   /// <inheritdoc />
   public async ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      string key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      EnsureInvalidationStarted();
      var stripe = GetStripeIndex(key);
      var epochBeforeL2 = Interlocked.Increment(ref _stripeEpochs[stripe]);

      var l2 = await _remote.SetAsync(key, value, options, ct).ConfigureAwait(false);
      if (l2.Failed)
      {
         return l2;
      }

      var epochAfterL2 = Interlocked.Increment(ref _stripeEpochs[stripe]);

      if (l2.Success.IsStored && _options.PopulateLocalOnWrite && IsLocalCacheEnabled && epochAfterL2 == epochBeforeL2 + 1)
      {
         await PopulateLocalFencedStringAsync(key, value, options, stripe, epochAfterL2, ct).ConfigureAwait(false);
      }
      else
      {
         _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
      }

      return l2;
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      ReadOnlyMemory<byte> key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      EnsureInvalidationStarted();
      var stripe = GetStripeIndex(key.Span);
      var epochBeforeL2 = Interlocked.Increment(ref _stripeEpochs[stripe]);

      var l2 = await _remote.SetAsync(key, value, options, ct).ConfigureAwait(false);
      if (l2.Failed)
      {
         return l2;
      }

      var epochAfterL2 = Interlocked.Increment(ref _stripeEpochs[stripe]);

      if (l2.Success.IsStored && _options.PopulateLocalOnWrite && IsLocalCacheEnabled && epochAfterL2 == epochBeforeL2 + 1)
      {
         await PopulateLocalFencedBytesAsync(key, value, options, stripe, epochAfterL2, ct).ConfigureAwait(false);
      }
      else
      {
         _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
      }

      return l2;
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheSetResult, CacheError>> SetPrimitiveAsync(
      string key,
      CachePrimitiveValue value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      EnsureInvalidationStarted();
      var stripe = GetStripeIndex(key);
      var epochBeforeL2 = Interlocked.Increment(ref _stripeEpochs[stripe]);

      Result<CacheSetResult, CacheError> l2;
      if (_remoteInline is not null)
      {
         l2 = await _remoteInline.SetPrimitiveAsync(key, value, options, ct).ConfigureAwait(false);
      }
      else
      {
         var stamped = options with { ValueKind = value.Kind };
         l2 = await _remote.SetAsync(key, value.ToByteArray(), stamped, ct).ConfigureAwait(false);
      }

      if (l2.Failed)
      {
         return l2;
      }

      var epochAfterL2 = Interlocked.Increment(ref _stripeEpochs[stripe]);

      if (l2.Success.IsStored && _options.PopulateLocalOnWrite && IsLocalCacheEnabled && epochAfterL2 == epochBeforeL2 + 1)
      {
         if (IsLocalCacheEnabled && Volatile.Read(ref _stripeEpochs[stripe]) == epochAfterL2)
         {
            var l1Ttl = ComputeLocalWriteTtl(options);
            var l1Options = CacheEntryOptions.WithTtl(l1Ttl) with { ValueKind = value.Kind };

            if (_localInline is not null)
            {
               _ = await _localInline.SetPrimitiveAsync(key, value, l1Options, ct).ConfigureAwait(false);
            }
            else
            {
               _ = await _local.SetAsync(key, value.ToByteArray(), l1Options, ct).ConfigureAwait(false);
            }

            if (!IsLocalCacheEnabled || Volatile.Read(ref _stripeEpochs[stripe]) != epochAfterL2)
            {
               _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
            }
         }
         else
         {
            _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
         }
      }
      else
      {
         _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
      }

      return l2;
   }

   /// <inheritdoc />
   public async ValueTask<Result<bool, CacheError>> DeleteAsync(string key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      var stripe = GetStripeIndex(key);
      Interlocked.Increment(ref _stripeEpochs[stripe]);
      _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);

      var remoteResult = await _remote.DeleteAsync(key, ct).ConfigureAwait(false);
      Interlocked.Increment(ref _stripeEpochs[stripe]);
      _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);

      return remoteResult;
   }

   /// <inheritdoc />
   public async ValueTask<Result<bool, CacheError>> DeleteAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      var stripe = GetStripeIndex(key.Span);
      Interlocked.Increment(ref _stripeEpochs[stripe]);
      _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);

      var remoteResult = await _remote.DeleteAsync(key, ct).ConfigureAwait(false);
      Interlocked.Increment(ref _stripeEpochs[stripe]);
      _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);

      return remoteResult;
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheDeleteResult, CacheError>> DeleteIfVersionAsync(
      string key,
      long expectedVersion,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      var stripe = GetStripeIndex(key);
      Interlocked.Increment(ref _stripeEpochs[stripe]);

      var remoteResult = await _remote.DeleteIfVersionAsync(key, expectedVersion, ct).ConfigureAwait(false);
      if (remoteResult.HasValue)
      {
         Interlocked.Increment(ref _stripeEpochs[stripe]);
         _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
      }

      return remoteResult;
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheTouchResult, CacheError>> TouchAsync(
      string key,
      TimeSpan? timeToLive,
      TimeSpan? slidingExpiration = null,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      var stripe = GetStripeIndex(key);
      var epochBeforeL2 = Interlocked.Increment(ref _stripeEpochs[stripe]);

      var remoteResult = await _remote.TouchAsync(key, timeToLive, slidingExpiration, ct).ConfigureAwait(false);
      var epochAfterL2 = Interlocked.Increment(ref _stripeEpochs[stripe]);

      if (remoteResult.HasValue && remoteResult.Success.Found && IsLocalCacheEnabled && epochAfterL2 == epochBeforeL2 + 1)
      {
         var l1Ttl = ComputeLocalBackfillTtl(remoteResult.Success.ExpiresAtUtcTicks);
         if (l1Ttl > TimeSpan.Zero && IsLocalCacheEnabled && Volatile.Read(ref _stripeEpochs[stripe]) == epochAfterL2)
         {
            _ = await _local.TouchAsync(key, l1Ttl, null, ct).ConfigureAwait(false);
            if (!IsLocalCacheEnabled || Volatile.Read(ref _stripeEpochs[stripe]) != epochAfterL2)
            {
               _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
            }
         }
         else
         {
            _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
         }
      }
      else if (remoteResult.HasValue)
      {
         _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
      }

      return remoteResult;
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheIncrementResult, CacheError>> IncrementAsync(
      string key,
      long delta = 1,
      TimeSpan? timeToLive = null,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      var stripe = GetStripeIndex(key);
      Interlocked.Increment(ref _stripeEpochs[stripe]);
      _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);

      var remoteResult = await _remote.IncrementAsync(key, delta, timeToLive, ct).ConfigureAwait(false);
      Interlocked.Increment(ref _stripeEpochs[stripe]);
      _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);

      return remoteResult;
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheNumberResult, CacheError>> AddNumberAsync(
      string key,
      CachePrimitiveValue delta,
      TimeSpan? timeToLive = null,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      var stripe = GetStripeIndex(key);
      Interlocked.Increment(ref _stripeEpochs[stripe]);
      _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);

      var remoteResult = await _remote.AddNumberAsync(key, delta, timeToLive, ct).ConfigureAwait(false);
      Interlocked.Increment(ref _stripeEpochs[stripe]);
      _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);

      return remoteResult;
   }

   private async ValueTask PopulateLocalFencedStringAsync(
      string key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options,
      int stripe,
      long expectedEpoch,
      CancellationToken ct)
   {
      if (!IsLocalCacheEnabled || Volatile.Read(ref _stripeEpochs[stripe]) != expectedEpoch)
      {
         _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
         return;
      }

      var l1Ttl = ComputeLocalWriteTtl(options);
      var l1Options = CacheEntryOptions.WithTtl(l1Ttl) with { ValueKind = options.ValueKind };
      _ = await _local.SetAsync(key, value, l1Options, ct).ConfigureAwait(false);

      if (!IsLocalCacheEnabled || Volatile.Read(ref _stripeEpochs[stripe]) != expectedEpoch)
      {
         _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
      }
   }

   private async ValueTask PopulateLocalFencedBytesAsync(
      ReadOnlyMemory<byte> key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options,
      int stripe,
      long expectedEpoch,
      CancellationToken ct)
   {
      if (!IsLocalCacheEnabled || Volatile.Read(ref _stripeEpochs[stripe]) != expectedEpoch)
      {
         _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
         return;
      }

      var l1Ttl = ComputeLocalWriteTtl(options);
      var l1Options = CacheEntryOptions.WithTtl(l1Ttl) with { ValueKind = options.ValueKind };
      _ = await _local.SetAsync(key, value, l1Options, ct).ConfigureAwait(false);

      if (!IsLocalCacheEnabled || Volatile.Read(ref _stripeEpochs[stripe]) != expectedEpoch)
      {
         _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
      }
   }
}
