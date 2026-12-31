using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Contracts.Interfaces;

/// <summary>
/// Unified asynchronous cache client contract implemented by in-memory, remote TCP/Memory, and tiered L1+L2 clients.
/// </summary>
public interface ICacheClient : IAsyncDisposable
{
   /// <summary>Reads an entry by string key (encoded as UTF-8).</summary>
   public ValueTask<Result<CacheGetResult, CacheError>> GetAsync(string key, CancellationToken ct = default);

   /// <summary>Reads an entry by raw UTF-8 key bytes.</summary>
   public ValueTask<Result<CacheGetResult, CacheError>> GetAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default);

   /// <summary>Stores or updates an entry by string key.</summary>
   public ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      string key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default);

   /// <summary>Stores or updates an entry by raw UTF-8 key bytes.</summary>
   public ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      ReadOnlyMemory<byte> key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default);

   /// <summary>Deletes an entry by string key and returns whether a live entry existed.</summary>
   public ValueTask<Result<bool, CacheError>> DeleteAsync(string key, CancellationToken ct = default);

   /// <summary>Deletes an entry by raw UTF-8 key bytes and returns whether a live entry existed.</summary>
   public ValueTask<Result<bool, CacheError>> DeleteAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default);

   /// <summary>Conditionally deletes a key only if its current version matches <paramref name="expectedVersion"/> (Compare-And-Delete).</summary>
   public ValueTask<Result<CacheDeleteResult, CacheError>> DeleteIfVersionAsync(
      string key,
      long expectedVersion,
      CancellationToken ct = default);

   /// <summary>Checks whether a non-expired entry exists for the specified string key.</summary>
   public ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(string key, CancellationToken ct = default);

   /// <summary>Checks whether a non-expired entry exists for the specified UTF-8 key bytes.</summary>
   public ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default);

   /// <summary>Updates or refreshes expiration metadata on an existing entry without reading its payload.</summary>
   public ValueTask<Result<CacheTouchResult, CacheError>> TouchAsync(
      string key,
      TimeSpan? timeToLive,
      TimeSpan? slidingExpiration = null,
      CancellationToken ct = default);

   /// <summary>Atomically increments or decrements a 64-bit integer counter at <paramref name="key"/>.</summary>
   public ValueTask<Result<CacheIncrementResult, CacheError>> IncrementAsync(
      string key,
      long delta = 1,
      TimeSpan? timeToLive = null,
      CancellationToken ct = default);

   /// <summary>Atomically adds a tagged binary numeric <paramref name="delta"/> to <paramref name="key"/> on the cache engine or server.</summary>
   public ValueTask<Result<CacheNumberResult, CacheError>> AddNumberAsync(
      string key,
      CachePrimitiveValue delta,
      TimeSpan? timeToLive = null,
      CancellationToken ct = default);

   /// <summary>Reads multiple keys in a single logical batch operation, preserving caller key order.</summary>
   public ValueTask<Result<CacheGetManyResult, CacheError>> GetManyAsync(
      IReadOnlyList<string> keys,
      CancellationToken ct = default);

   /// <summary>Deletes multiple keys in a single logical batch operation and returns how many live entries were removed.</summary>
   public ValueTask<Result<int, CacheError>> DeleteManyAsync(
      IReadOnlyList<string> keys,
      CancellationToken ct = default);

   /// <summary>Returns a point-in-time snapshot of cache statistics.</summary>
   public ValueTask<Result<CacheStats, CacheError>> GetStatsAsync(CancellationToken ct = default);

   /// <summary>Clears all entries from the cache.</summary>
   public ValueTask<VoidResult<CacheError>> ClearAsync(CancellationToken ct = default);

   /// <summary>Measures round-trip connectivity latency to the cache backend.</summary>
   public ValueTask<Result<TimeSpan, CacheError>> PingAsync(CancellationToken ct = default);
}
