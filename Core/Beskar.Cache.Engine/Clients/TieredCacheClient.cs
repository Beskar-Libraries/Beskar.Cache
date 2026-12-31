using System.Runtime.CompilerServices;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Contracts.Routing;
using Beskar.Cache.Engine.Options;
using Beskar.Memory.Results;

namespace Beskar.Cache.Engine.Clients;

/// <summary>
/// Two-tier L1 (local in-memory) + L2 (remote cache host) <see cref="ICacheClient"/> with
/// double-fenced per-stripe epoch guards preventing stale L2 backfills or out-of-order writes from corrupting L1,
/// synchronous L1 hit fast paths, and zero-allocation inline primitive support via <see cref="IInlinePrimitiveCacheClient"/>.
/// </summary>
public sealed class TieredCacheClient : ICacheClient, IInlinePrimitiveCacheClient
{
   private const int EpochStripeCount = 256;
   private const int EpochStripeMask = EpochStripeCount - 1;

   private static readonly CacheError DisposedError = CacheError.Create(CacheErrorCode.Disposed, "Tiered cache client has been disposed.");

   private readonly ICacheClient _local;
   private readonly IInlinePrimitiveCacheClient? _localInline;
   private readonly ICacheClient _remote;
   private readonly IInlinePrimitiveCacheClient? _remoteInline;
   private readonly TieredCacheOptions _options;
   private readonly long[] _stripeEpochs = new long[EpochStripeCount];
   private int _disposed;

   /// <summary>Initializes a new <see cref="TieredCacheClient"/> wrapping a local L1 client and remote L2 client.</summary>
   public TieredCacheClient(
      ICacheClient local,
      ICacheClient remote,
      TieredCacheOptions? options = null)
   {
      ArgumentNullException.ThrowIfNull(local);
      ArgumentNullException.ThrowIfNull(remote);

      _options = options ?? new TieredCacheOptions();
      _options.ValidateAndThrow();

      _local = local;
      _localInline = local as IInlinePrimitiveCacheClient;
      _remote = remote;
      _remoteInline = remote as IInlinePrimitiveCacheClient;
   }

   /// <summary>Gets the local L1 cache client.</summary>
   public ICacheClient Local => _local;

   /// <summary>Gets the remote L2 cache client.</summary>
   public ICacheClient Remote => _remote;

   /// <inheritdoc />
   public ValueTask<Result<CacheGetResult, CacheError>> GetAsync(string key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheGetResult, CacheError>>(DisposedError);
      }

      var l1Task = _local.GetAsync(key, ct);
      if (l1Task.IsCompletedSuccessfully)
      {
         var l1 = l1Task.Result;
         if (l1 is { HasValue: true, Success.Found: true })
         {
            return ValueTask.FromResult(l1);
         }

         return GetRemoteAndBackfillStringAsync(key, ct);
      }

      return GetStringSlowAsync(l1Task, key, ct);
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheGetResult, CacheError>> GetAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheGetResult, CacheError>>(DisposedError);
      }

      var l1Task = _local.GetAsync(key, ct);
      if (l1Task.IsCompletedSuccessfully)
      {
         var l1 = l1Task.Result;
         if (l1 is { HasValue: true, Success.Found: true })
         {
            return ValueTask.FromResult(l1);
         }

         return GetRemoteAndBackfillBytesAsync(key, ct);
      }

      return GetBytesSlowAsync(l1Task, key, ct);
   }

   /// <inheritdoc />
   public ValueTask<Result<CachePrimitiveGetResult, CacheError>> GetPrimitiveAsync(string key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CachePrimitiveGetResult, CacheError>>(DisposedError);
      }

      if (_localInline is not null)
      {
         var l1Task = _localInline.GetPrimitiveAsync(key, ct);
         if (l1Task.IsCompletedSuccessfully)
         {
            var l1 = l1Task.Result;
            if (l1.HasValue && l1.Success.Found)
            {
               return ValueTask.FromResult(l1);
            }

            return GetPrimitiveRemoteAndBackfillAsync(key, ct);
         }

         return GetPrimitiveSlowAsync(l1Task, key, ct);
      }

      return GetPrimitiveViaBytesAsync(key, ct);
   }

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

      var stripe = GetStripeIndex(key);
      Interlocked.Increment(ref _stripeEpochs[stripe]);

      var l2 = await _remote.SetAsync(key, value, options, ct).ConfigureAwait(false);
      if (l2.Failed)
      {
         return l2;
      }

      var epochAfterL2 = Interlocked.Increment(ref _stripeEpochs[stripe]);

      if (l2.Success.IsStored && _options.PopulateLocalOnWrite)
      {
         await PopulateLocalFencedStringAsync(key, value, options, stripe, epochAfterL2, ct).ConfigureAwait(false);
      }
      else
      {
         _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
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

      var stripe = GetStripeIndex(key.Span);
      Interlocked.Increment(ref _stripeEpochs[stripe]);

      var l2 = await _remote.SetAsync(key, value, options, ct).ConfigureAwait(false);
      if (l2.Failed)
      {
         return l2;
      }

      var epochAfterL2 = Interlocked.Increment(ref _stripeEpochs[stripe]);

      if (l2.Success.IsStored && _options.PopulateLocalOnWrite)
      {
         await PopulateLocalFencedBytesAsync(key, value, options, stripe, epochAfterL2, ct).ConfigureAwait(false);
      }
      else
      {
         _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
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

      var stripe = GetStripeIndex(key);
      Interlocked.Increment(ref _stripeEpochs[stripe]);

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

      if (l2.Success.IsStored && _options.PopulateLocalOnWrite)
      {
         if (Volatile.Read(ref _stripeEpochs[stripe]) == epochAfterL2)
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

            if (Volatile.Read(ref _stripeEpochs[stripe]) != epochAfterL2)
            {
               _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
            }
         }
         else
         {
            _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
         }
      }
      else
      {
         _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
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
      _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);

      var remoteResult = await _remote.DeleteAsync(key, ct).ConfigureAwait(false);
      Interlocked.Increment(ref _stripeEpochs[stripe]);
      _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);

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
      _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);

      var remoteResult = await _remote.DeleteAsync(key, ct).ConfigureAwait(false);
      Interlocked.Increment(ref _stripeEpochs[stripe]);
      _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);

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
      if (remoteResult.HasValue && (remoteResult.Success.Deleted || !remoteResult.Success.ConditionNotMet))
      {
         Interlocked.Increment(ref _stripeEpochs[stripe]);
         _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
      }

      return remoteResult;
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(string key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheExistsResult, CacheError>>(DisposedError);
      }

      var l1Task = _local.ExistsAsync(key, ct);
      if (l1Task.IsCompletedSuccessfully)
      {
         var l1 = l1Task.Result;
         if (l1.HasValue && l1.Success.Exists)
         {
            return ValueTask.FromResult(l1);
         }

         return _remote.ExistsAsync(key, ct);
      }

      return ExistsStringSlowAsync(l1Task, key, ct);
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheExistsResult, CacheError>>(DisposedError);
      }

      var l1Task = _local.ExistsAsync(key, ct);
      if (l1Task.IsCompletedSuccessfully)
      {
         var l1 = l1Task.Result;
         if (l1.HasValue && l1.Success.Exists)
         {
            return ValueTask.FromResult(l1);
         }

         return _remote.ExistsAsync(key, ct);
      }

      return ExistsBytesSlowAsync(l1Task, key, ct);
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
      Interlocked.Increment(ref _stripeEpochs[stripe]);

      var remoteResult = await _remote.TouchAsync(key, timeToLive, slidingExpiration, ct).ConfigureAwait(false);
      var epochAfterL2 = Interlocked.Increment(ref _stripeEpochs[stripe]);

      if (remoteResult.HasValue && remoteResult.Success.Found)
      {
         var l1Ttl = ComputeLocalBackfillTtl(remoteResult.Success.ExpiresAtUtcTicks);
         if (l1Ttl > TimeSpan.Zero && Volatile.Read(ref _stripeEpochs[stripe]) == epochAfterL2)
         {
            _ = await _local.TouchAsync(key, l1Ttl, null, ct).ConfigureAwait(false);
            if (Volatile.Read(ref _stripeEpochs[stripe]) != epochAfterL2)
            {
               _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
            }
         }
         else
         {
            _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
         }
      }
      else if (remoteResult.HasValue)
      {
         _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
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
      _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);

      var remoteResult = await _remote.IncrementAsync(key, delta, timeToLive, ct).ConfigureAwait(false);
      Interlocked.Increment(ref _stripeEpochs[stripe]);
      _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);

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
      _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);

      var remoteResult = await _remote.AddNumberAsync(key, delta, timeToLive, ct).ConfigureAwait(false);
      Interlocked.Increment(ref _stripeEpochs[stripe]);
      _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);

      return remoteResult;
   }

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
         if (remoteItem.Found && Volatile.Read(ref _stripeEpochs[stripe]) == missingEpochs[i])
         {
            var backfillTtl = ComputeLocalBackfillTtl(remoteItem.ExpiresAtUtcTicks);
            if (backfillTtl > TimeSpan.Zero)
            {
               var backfillOptions = CacheEntryOptions.IfNotExists(backfillTtl) with { ValueKind = remoteItem.ValueKind };
               _ = await _local.SetAsync(missingKey, remoteItem.Value, backfillOptions, ct).ConfigureAwait(false);

               if (Volatile.Read(ref _stripeEpochs[stripe]) != missingEpochs[i])
               {
                  _ = await _local.DeleteAsync(missingKey, ct).ConfigureAwait(false);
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

      _ = await _local.DeleteManyAsync(keys, ct).ConfigureAwait(false);
      var remoteResult = await _remote.DeleteManyAsync(keys, ct).ConfigureAwait(false);

      for (var i = 0; i < keys.Count; i++)
      {
         Interlocked.Increment(ref _stripeEpochs[GetStripeIndex(keys[i])]);
      }

      _ = await _local.DeleteManyAsync(keys, ct).ConfigureAwait(false);
      return remoteResult;
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheStats, CacheError>> GetStatsAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheStats, CacheError>>(DisposedError);
      }

      return _remote.GetStatsAsync(ct);
   }

   /// <inheritdoc />
   public async ValueTask<VoidResult<CacheError>> ClearAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      BumpAllStripes();
      _ = await _local.ClearAsync(ct).ConfigureAwait(false);

      var remoteResult = await _remote.ClearAsync(ct).ConfigureAwait(false);
      BumpAllStripes();
      _ = await _local.ClearAsync(ct).ConfigureAwait(false);

      return remoteResult;
   }

   /// <inheritdoc />
   public ValueTask<Result<TimeSpan, CacheError>> PingAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<TimeSpan, CacheError>>(DisposedError);
      }

      return _remote.PingAsync(ct);
   }

   /// <inheritdoc />
   public async ValueTask DisposeAsync()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      if (_options.DisposeLocalOnDispose)
      {
         await _local.DisposeAsync().ConfigureAwait(false);
      }

      if (_options.DisposeRemoteOnDispose)
      {
         await _remote.DisposeAsync().ConfigureAwait(false);
      }
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private async ValueTask<Result<CacheGetResult, CacheError>> GetStringSlowAsync(
      ValueTask<Result<CacheGetResult, CacheError>> l1Task,
      string key,
      CancellationToken ct)
   {
      var l1 = await l1Task.ConfigureAwait(false);
      if (l1.HasValue && l1.Success.Found)
      {
         return l1;
      }

      return await GetRemoteAndBackfillStringAsync(key, ct).ConfigureAwait(false);
   }

   private async ValueTask<Result<CacheGetResult, CacheError>> GetRemoteAndBackfillStringAsync(string key, CancellationToken ct)
   {
      var stripe = GetStripeIndex(key);
      var epochBefore = Volatile.Read(ref _stripeEpochs[stripe]);

      var l2 = await _remote.GetAsync(key, ct).ConfigureAwait(false);
      if (l2.Failed || !l2.Success.Found)
      {
         return l2;
      }

      if (Volatile.Read(ref _stripeEpochs[stripe]) == epochBefore)
      {
         var backfillTtl = ComputeLocalBackfillTtl(l2.Success.ExpiresAtUtcTicks);
         if (backfillTtl > TimeSpan.Zero)
         {
            var backfillOptions = CacheEntryOptions.IfNotExists(backfillTtl) with { ValueKind = l2.Success.ValueKind };
            _ = await _local.SetAsync(key, l2.Success.Value, backfillOptions, ct).ConfigureAwait(false);

            if (Volatile.Read(ref _stripeEpochs[stripe]) != epochBefore)
            {
               _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
            }
         }
      }

      return l2;
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private async ValueTask<Result<CacheGetResult, CacheError>> GetBytesSlowAsync(
      ValueTask<Result<CacheGetResult, CacheError>> l1Task,
      ReadOnlyMemory<byte> key,
      CancellationToken ct)
   {
      var l1 = await l1Task.ConfigureAwait(false);
      if (l1.HasValue && l1.Success.Found)
      {
         return l1;
      }

      return await GetRemoteAndBackfillBytesAsync(key, ct).ConfigureAwait(false);
   }

   private async ValueTask<Result<CacheGetResult, CacheError>> GetRemoteAndBackfillBytesAsync(ReadOnlyMemory<byte> key, CancellationToken ct)
   {
      var stripe = GetStripeIndex(key.Span);
      var epochBefore = Volatile.Read(ref _stripeEpochs[stripe]);

      var l2 = await _remote.GetAsync(key, ct).ConfigureAwait(false);
      if (l2.Failed || !l2.Success.Found)
      {
         return l2;
      }

      if (Volatile.Read(ref _stripeEpochs[stripe]) == epochBefore)
      {
         var backfillTtl = ComputeLocalBackfillTtl(l2.Success.ExpiresAtUtcTicks);
         if (backfillTtl > TimeSpan.Zero)
         {
            var backfillOptions = CacheEntryOptions.IfNotExists(backfillTtl) with { ValueKind = l2.Success.ValueKind };
            _ = await _local.SetAsync(key, l2.Success.Value, backfillOptions, ct).ConfigureAwait(false);

            if (Volatile.Read(ref _stripeEpochs[stripe]) != epochBefore)
            {
               _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
            }
         }
      }

      return l2;
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private async ValueTask<Result<CachePrimitiveGetResult, CacheError>> GetPrimitiveSlowAsync(
      ValueTask<Result<CachePrimitiveGetResult, CacheError>> l1Task,
      string key,
      CancellationToken ct)
   {
      var l1 = await l1Task.ConfigureAwait(false);
      if (l1.HasValue && l1.Success.Found)
      {
         return l1;
      }

      return await GetPrimitiveRemoteAndBackfillAsync(key, ct).ConfigureAwait(false);
   }

   private async ValueTask<Result<CachePrimitiveGetResult, CacheError>> GetPrimitiveRemoteAndBackfillAsync(string key, CancellationToken ct)
   {
      var stripe = GetStripeIndex(key);
      var epochBefore = Volatile.Read(ref _stripeEpochs[stripe]);

      Result<CachePrimitiveGetResult, CacheError> l2;
      if (_remoteInline is not null)
      {
         l2 = await _remoteInline.GetPrimitiveAsync(key, ct).ConfigureAwait(false);
      }
      else
      {
         var raw = await _remote.GetAsync(key, ct).ConfigureAwait(false);
         if (raw.Failed)
         {
            return raw.Error;
         }

         if (!raw.Success.Found)
         {
            return CachePrimitiveGetResult.Miss;
         }

         if (raw.Success.Value.Length > CachePrimitiveValue.MaxInlineBytes)
         {
            return CacheError.Create(CacheErrorCode.TypeMismatch, $"Entry '{key}' payload exceeds primitive bounds.");
         }

         var prim = CachePrimitiveValue.FromSpan(raw.Success.ValueKind, raw.Success.Value.Span);
         l2 = new CachePrimitiveGetResult(true, prim, raw.Success.Version, raw.Success.ExpiresAtUtcTicks);
      }

      if (l2.Failed || !l2.Success.Found)
      {
         return l2;
      }

      if (Volatile.Read(ref _stripeEpochs[stripe]) == epochBefore)
      {
         var backfillTtl = ComputeLocalBackfillTtl(l2.Success.ExpiresAtUtcTicks);
         if (backfillTtl > TimeSpan.Zero)
         {
            var backfillOptions = CacheEntryOptions.IfNotExists(backfillTtl) with { ValueKind = l2.Success.Value.Kind };
            if (_localInline is not null)
            {
               _ = await _localInline.SetPrimitiveAsync(key, l2.Success.Value, backfillOptions, ct).ConfigureAwait(false);
            }
            else
            {
               _ = await _local.SetAsync(key, l2.Success.Value.ToByteArray(), backfillOptions, ct).ConfigureAwait(false);
            }

            if (Volatile.Read(ref _stripeEpochs[stripe]) != epochBefore)
            {
               _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
            }
         }
      }

      return l2;
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private async ValueTask<Result<CachePrimitiveGetResult, CacheError>> GetPrimitiveViaBytesAsync(string key, CancellationToken ct)
   {
      var raw = await GetAsync(key, ct).ConfigureAwait(false);
      if (raw.Failed)
      {
         return raw.Error;
      }

      if (!raw.Success.Found)
      {
         return CachePrimitiveGetResult.Miss;
      }

      if (raw.Success.Value.Length > CachePrimitiveValue.MaxInlineBytes)
      {
         return CacheError.Create(CacheErrorCode.TypeMismatch, $"Entry '{key}' payload exceeds primitive bounds.");
      }

      var prim = CachePrimitiveValue.FromSpan(raw.Success.ValueKind, raw.Success.Value.Span);
      return new CachePrimitiveGetResult(true, prim, raw.Success.Version, raw.Success.ExpiresAtUtcTicks);
   }

   private async ValueTask PopulateLocalFencedStringAsync(
      string key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options,
      int stripe,
      long expectedEpoch,
      CancellationToken ct)
   {
      if (Volatile.Read(ref _stripeEpochs[stripe]) != expectedEpoch)
      {
         _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
         return;
      }

      var l1Ttl = ComputeLocalWriteTtl(options);
      var l1Options = CacheEntryOptions.WithTtl(l1Ttl) with { ValueKind = options.ValueKind };
      _ = await _local.SetAsync(key, value, l1Options, ct).ConfigureAwait(false);

      if (Volatile.Read(ref _stripeEpochs[stripe]) != expectedEpoch)
      {
         _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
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
      if (Volatile.Read(ref _stripeEpochs[stripe]) != expectedEpoch)
      {
         _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
         return;
      }

      var l1Ttl = ComputeLocalWriteTtl(options);
      var l1Options = CacheEntryOptions.WithTtl(l1Ttl) with { ValueKind = options.ValueKind };
      _ = await _local.SetAsync(key, value, l1Options, ct).ConfigureAwait(false);

      if (Volatile.Read(ref _stripeEpochs[stripe]) != expectedEpoch)
      {
         _ = await _local.DeleteAsync(key, ct).ConfigureAwait(false);
      }
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private async ValueTask<Result<CacheExistsResult, CacheError>> ExistsStringSlowAsync(
      ValueTask<Result<CacheExistsResult, CacheError>> l1Task,
      string key,
      CancellationToken ct)
   {
      var l1 = await l1Task.ConfigureAwait(false);
      if (l1.HasValue && l1.Success.Exists)
      {
         return l1;
      }

      return await _remote.ExistsAsync(key, ct).ConfigureAwait(false);
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private async ValueTask<Result<CacheExistsResult, CacheError>> ExistsBytesSlowAsync(
      ValueTask<Result<CacheExistsResult, CacheError>> l1Task,
      ReadOnlyMemory<byte> key,
      CancellationToken ct)
   {
      var l1 = await l1Task.ConfigureAwait(false);
      if (l1.HasValue && l1.Success.Exists)
      {
         return l1;
      }

      return await _remote.ExistsAsync(key, ct).ConfigureAwait(false);
   }

   private void BumpAllStripes()
   {
      for (var i = 0; i < _stripeEpochs.Length; i++)
      {
         Interlocked.Increment(ref _stripeEpochs[i]);
      }
   }

   private static int GetStripeIndex(string key) => CacheSlotCalculator.ComputeSlot(key) & EpochStripeMask;

   private static int GetStripeIndex(ReadOnlySpan<byte> key) => CacheSlotCalculator.ComputeSlot(key) & EpochStripeMask;

   private TimeSpan ComputeLocalBackfillTtl(long remoteExpiresAtUtcTicks)
   {
      if (remoteExpiresAtUtcTicks <= 0)
      {
         return _options.MaxLocalTimeToLive;
      }

      var remainingTicks = remoteExpiresAtUtcTicks - _options.TimeProvider.GetUtcNow().UtcTicks;
      if (remainingTicks <= 0)
      {
         return TimeSpan.Zero;
      }

      var cappedTicks = Math.Min(remainingTicks, _options.MaxLocalTimeToLive.Ticks);
      return TimeSpan.FromTicks(cappedTicks);
   }

   private TimeSpan ComputeLocalWriteTtl(CacheEntryOptions options)
   {
      var candidate = _options.MaxLocalTimeToLive;

      if (options.TimeToLive.HasValue && options.TimeToLive.Value < candidate)
      {
         candidate = options.TimeToLive.Value;
      }

      if (options.SlidingExpiration.HasValue && options.SlidingExpiration.Value < candidate)
      {
         candidate = options.SlidingExpiration.Value;
      }

      return candidate > TimeSpan.Zero ? candidate : TimeSpan.FromTicks(1);
   }
}
