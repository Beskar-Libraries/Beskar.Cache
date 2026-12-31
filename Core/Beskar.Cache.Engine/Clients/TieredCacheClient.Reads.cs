using System.Runtime.CompilerServices;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Engine.Clients;

public sealed partial class TieredCacheClient
{
   /// <inheritdoc />
   public ValueTask<Result<CacheGetResult, CacheError>> GetAsync(string key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheGetResult, CacheError>>(DisposedError);
      }

      EnsureInvalidationStarted();
      if (!IsLocalCacheEnabled)
      {
         return _remote.GetAsync(key, ct);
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

      EnsureInvalidationStarted();
      if (!IsLocalCacheEnabled)
      {
         return _remote.GetAsync(key, ct);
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

      EnsureInvalidationStarted();
      if (!IsLocalCacheEnabled)
      {
         return GetPrimitiveRemoteOnlyAsync(key, ct);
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
   public ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(string key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheExistsResult, CacheError>>(DisposedError);
      }

      EnsureInvalidationStarted();
      if (!IsLocalCacheEnabled)
      {
         return _remote.ExistsAsync(key, ct);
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

      EnsureInvalidationStarted();
      if (!IsLocalCacheEnabled)
      {
         return _remote.ExistsAsync(key, ct);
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

      if (IsLocalCacheEnabled && Volatile.Read(ref _stripeEpochs[stripe]) == epochBefore)
      {
         var backfillTtl = ComputeLocalBackfillTtl(l2.Success.ExpiresAtUtcTicks);
         if (backfillTtl > TimeSpan.Zero)
         {
            var backfillOptions = CacheEntryOptions.IfNotExists(backfillTtl) with { ValueKind = l2.Success.ValueKind };
            _ = await _local.SetAsync(key, l2.Success.Value, backfillOptions, ct).ConfigureAwait(false);

            if (!IsLocalCacheEnabled || Volatile.Read(ref _stripeEpochs[stripe]) != epochBefore)
            {
               _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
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

      if (IsLocalCacheEnabled && Volatile.Read(ref _stripeEpochs[stripe]) == epochBefore)
      {
         var backfillTtl = ComputeLocalBackfillTtl(l2.Success.ExpiresAtUtcTicks);
         if (backfillTtl > TimeSpan.Zero)
         {
            var backfillOptions = CacheEntryOptions.IfNotExists(backfillTtl) with { ValueKind = l2.Success.ValueKind };
            _ = await _local.SetAsync(key, l2.Success.Value, backfillOptions, ct).ConfigureAwait(false);

            if (!IsLocalCacheEnabled || Volatile.Read(ref _stripeEpochs[stripe]) != epochBefore)
            {
               _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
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

      if (IsLocalCacheEnabled && Volatile.Read(ref _stripeEpochs[stripe]) == epochBefore)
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

            if (!IsLocalCacheEnabled || Volatile.Read(ref _stripeEpochs[stripe]) != epochBefore)
            {
               _ = await _local.DeleteAsync(key, CancellationToken.None).ConfigureAwait(false);
            }
         }
      }

      return l2;
   }

   private async ValueTask<Result<CachePrimitiveGetResult, CacheError>> GetPrimitiveRemoteOnlyAsync(string key, CancellationToken ct)
   {
      if (_remoteInline is not null)
      {
         return await _remoteInline.GetPrimitiveAsync(key, ct).ConfigureAwait(false);
      }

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
      return new CachePrimitiveGetResult(true, prim, raw.Success.Version, raw.Success.ExpiresAtUtcTicks);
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
}
