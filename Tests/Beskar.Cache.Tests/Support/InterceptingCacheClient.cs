using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Tests.Support;

internal sealed class InterceptingCacheClient : ICacheClient
{
   private readonly ICacheClient _inner;
   private readonly Func<string, ReadOnlyMemory<byte>, CacheEntryOptions, Task>? _onAfterSet;
   private readonly Func<string, Task>? _onAfterDelete;
   private readonly Func<string, CancellationToken, ValueTask<Result<CacheGetResult, CacheError>>>? _onGetString;
   private readonly bool _throwOnDispose;

   public InterceptingCacheClient(
      ICacheClient inner,
      Func<string, ReadOnlyMemory<byte>, CacheEntryOptions, Task>? onAfterSet = null,
      Func<string, Task>? onAfterDelete = null,
      bool throwOnDispose = false,
      Func<string, CancellationToken, ValueTask<Result<CacheGetResult, CacheError>>>? onGetString = null)
   {
      _inner = inner;
      _onAfterSet = onAfterSet;
      _onAfterDelete = onAfterDelete;
      _throwOnDispose = throwOnDispose;
      _onGetString = onGetString;
   }

   public ValueTask<Result<CacheGetResult, CacheError>> GetAsync(string key, CancellationToken ct = default)
   {
      return _onGetString is not null
         ? _onGetString(key, ct)
         : _inner.GetAsync(key, ct);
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
      var result = await _inner.SetAsync(key, value, options, ct).ConfigureAwait(false);
      if (_onAfterSet is not null)
      {
         await _onAfterSet(key, value, options).ConfigureAwait(false);
      }

      return result;
   }

   public ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      ReadOnlyMemory<byte> key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      return _inner.SetAsync(key, value, options, ct);
   }

   public async ValueTask<Result<bool, CacheError>> DeleteAsync(string key, CancellationToken ct = default)
   {
      var result = await _inner.DeleteAsync(key, ct).ConfigureAwait(false);
      if (_onAfterDelete is not null)
      {
         await _onAfterDelete(key).ConfigureAwait(false);
      }

      return result;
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

   public async ValueTask DisposeAsync()
   {
      await _inner.DisposeAsync().ConfigureAwait(false);
      if (_throwOnDispose)
      {
         throw new InvalidOperationException("Simulated local dispose failure.");
      }
   }
}
