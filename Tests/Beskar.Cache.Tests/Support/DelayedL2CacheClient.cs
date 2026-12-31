using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Tests.Support;

internal sealed class DelayedL2CacheClient : ICacheClient
{
   private readonly ICacheClient _inner;
   private readonly TaskCompletionSource<bool> _getEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
   private readonly TaskCompletionSource<bool> _releaseGet = new(TaskCreationOptions.RunContinuationsAsynchronously);
   private int _interceptRemaining;

   public DelayedL2CacheClient(ICacheClient inner, int interceptGetCount = 1)
   {
      _inner = inner;
      _interceptRemaining = interceptGetCount;
   }

   public Task GetEnteredTask => _getEntered.Task;

   public void ReleaseInterceptedGet() => _releaseGet.TrySetResult(true);

   public async ValueTask<Result<CacheGetResult, CacheError>> GetAsync(string key, CancellationToken ct = default)
   {
      var snapshot = await _inner.GetAsync(key, ct);
      if (Interlocked.Decrement(ref _interceptRemaining) >= 0)
      {
         _getEntered.TrySetResult(true);
         await _releaseGet.Task.WaitAsync(ct);
      }

      return snapshot;
   }

   public ValueTask<Result<CacheGetResult, CacheError>> GetAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
      => _inner.GetAsync(key, ct);

   public ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      string key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
      => _inner.SetAsync(key, value, options, ct);

   public ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      ReadOnlyMemory<byte> key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
      => _inner.SetAsync(key, value, options, ct);

   public ValueTask<Result<bool, CacheError>> DeleteAsync(string key, CancellationToken ct = default)
      => _inner.DeleteAsync(key, ct);

   public ValueTask<Result<bool, CacheError>> DeleteAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
      => _inner.DeleteAsync(key, ct);

   public ValueTask<Result<CacheDeleteResult, CacheError>> DeleteIfVersionAsync(
      string key,
      long expectedVersion,
      CancellationToken ct = default)
      => _inner.DeleteIfVersionAsync(key, expectedVersion, ct);

   public ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(string key, CancellationToken ct = default)
      => _inner.ExistsAsync(key, ct);

   public ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
      => _inner.ExistsAsync(key, ct);

   public ValueTask<Result<CacheTouchResult, CacheError>> TouchAsync(
      string key,
      TimeSpan? timeToLive,
      TimeSpan? slidingExpiration = null,
      CancellationToken ct = default)
      => _inner.TouchAsync(key, timeToLive, slidingExpiration, ct);

   public ValueTask<Result<CacheIncrementResult, CacheError>> IncrementAsync(
      string key,
      long delta = 1,
      TimeSpan? timeToLive = null,
      CancellationToken ct = default)
      => _inner.IncrementAsync(key, delta, timeToLive, ct);

   public ValueTask<Result<CacheNumberResult, CacheError>> AddNumberAsync(
      string key,
      CachePrimitiveValue delta,
      TimeSpan? timeToLive = null,
      CancellationToken ct = default)
      => _inner.AddNumberAsync(key, delta, timeToLive, ct);

   public ValueTask<Result<CacheGetManyResult, CacheError>> GetManyAsync(
      IReadOnlyList<string> keys,
      CancellationToken ct = default)
      => _inner.GetManyAsync(keys, ct);

   public ValueTask<Result<int, CacheError>> DeleteManyAsync(
      IReadOnlyList<string> keys,
      CancellationToken ct = default)
      => _inner.DeleteManyAsync(keys, ct);

   public ValueTask<Result<CacheStats, CacheError>> GetStatsAsync(CancellationToken ct = default)
      => _inner.GetStatsAsync(ct);

   public ValueTask<VoidResult<CacheError>> ClearAsync(CancellationToken ct = default)
      => _inner.ClearAsync(ct);

   public ValueTask<Result<TimeSpan, CacheError>> PingAsync(CancellationToken ct = default)
      => _inner.PingAsync(ct);

   public ValueTask DisposeAsync() => _inner.DisposeAsync();
}
