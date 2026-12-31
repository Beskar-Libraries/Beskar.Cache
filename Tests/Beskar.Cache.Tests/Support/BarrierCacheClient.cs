using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Tests.Support;

internal sealed class BarrierCacheClient : ICacheClient
{
   private readonly ICacheClient _inner;
   private readonly Func<string, ReadOnlyMemory<byte>, CacheEntryOptions, Task>? _onBeforeSet;

   public BarrierCacheClient(
      ICacheClient inner,
      Func<string, ReadOnlyMemory<byte>, CacheEntryOptions, Task>? onBeforeSet = null)
   {
      _inner = inner;
      _onBeforeSet = onBeforeSet;
   }

   public ValueTask<Result<CacheGetResult, CacheError>> GetAsync(string key, CancellationToken ct = default)
   {
      return _inner.GetAsync(key, ct);
   }

   public ValueTask<Result<CacheGetResult, CacheError>> GetAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
   {
      return _inner.GetAsync(key, ct);
   }

   public async ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      string key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      if (_onBeforeSet is not null)
      {
         await _onBeforeSet(key, value, options).ConfigureAwait(false);
      }

      return await _inner.SetAsync(key, value, options, ct).ConfigureAwait(false);
   }

   public ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      ReadOnlyMemory<byte> key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      return _inner.SetAsync(key, value, options, ct);
   }

   public ValueTask<Result<bool, CacheError>> DeleteAsync(string key, CancellationToken ct = default)
   {
      return _inner.DeleteAsync(key, ct);
   }

   public ValueTask<Result<bool, CacheError>> DeleteAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
   {
      return _inner.DeleteAsync(key, ct);
   }

   public ValueTask<Result<CacheDeleteResult, CacheError>> DeleteIfVersionAsync(string key, long expectedVersion, CancellationToken ct = default)
   {
      return _inner.DeleteIfVersionAsync(key, expectedVersion, ct);
   }

   public ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(string key, CancellationToken ct = default)
   {
      return _inner.ExistsAsync(key, ct);
   }

   public ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
   {
      return _inner.ExistsAsync(key, ct);
   }

   public ValueTask<Result<CacheTouchResult, CacheError>> TouchAsync(
      string key,
      TimeSpan? timeToLive,
      TimeSpan? slidingExpiration = null,
      CancellationToken ct = default)
   {
      return _inner.TouchAsync(key, timeToLive, slidingExpiration, ct);
   }

   public ValueTask<Result<CacheIncrementResult, CacheError>> IncrementAsync(
      string key,
      long delta = 1,
      TimeSpan? timeToLive = null,
      CancellationToken ct = default)
   {
      return _inner.IncrementAsync(key, delta, timeToLive, ct);
   }

   public ValueTask<Result<CacheNumberResult, CacheError>> AddNumberAsync(
      string key,
      CachePrimitiveValue delta,
      TimeSpan? timeToLive = null,
      CancellationToken ct = default)
   {
      return _inner.AddNumberAsync(key, delta, timeToLive, ct);
   }

   public ValueTask<Result<CacheGetManyResult, CacheError>> GetManyAsync(IReadOnlyList<string> keys, CancellationToken ct = default)
   {
      return _inner.GetManyAsync(keys, ct);
   }

   public ValueTask<Result<int, CacheError>> DeleteManyAsync(IReadOnlyList<string> keys, CancellationToken ct = default)
   {
      return _inner.DeleteManyAsync(keys, ct);
   }

   public ValueTask<Result<CacheStats, CacheError>> GetStatsAsync(CancellationToken ct = default)
   {
      return _inner.GetStatsAsync(ct);
   }

   public ValueTask<VoidResult<CacheError>> ClearAsync(CancellationToken ct = default)
   {
      return _inner.ClearAsync(ct);
   }

   public ValueTask<Result<TimeSpan, CacheError>> PingAsync(CancellationToken ct = default)
   {
      return _inner.PingAsync(ct);
   }

   public ValueTask DisposeAsync()
   {
      return _inner.DisposeAsync();
   }
}
