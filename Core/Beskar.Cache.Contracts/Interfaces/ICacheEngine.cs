using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Contracts.Interfaces;

/// <summary>
/// Defines the synchronous, span-first storage engine backing both in-memory cache clients and remote cache servers.
/// </summary>
public interface ICacheEngine : IDisposable
{
   /// <summary>Reads an entry by UTF-8 key bytes.</summary>
   public Result<CacheGetResult, CacheError> Get(ReadOnlySpan<byte> key);

   /// <summary>Reads an inline primitive entry by UTF-8 key bytes without heap array allocation.</summary>
   public Result<CachePrimitiveGetResult, CacheError> GetPrimitive(ReadOnlySpan<byte> key);

   /// <summary>Stores or updates a binary entry by UTF-8 key bytes.</summary>
   public Result<CacheSetResult, CacheError> Set(
      ReadOnlySpan<byte> key,
      ReadOnlySpan<byte> value,
      CacheEntryOptions options = default);

   /// <summary>Stores or updates an inline primitive entry without allocating a payload byte array.</summary>
   public Result<CacheSetResult, CacheError> SetPrimitive(
      ReadOnlySpan<byte> key,
      CachePrimitiveValue value,
      CacheEntryOptions options = default);

   /// <summary>Deletes an entry by UTF-8 key bytes and returns whether a live entry was removed.</summary>
   public Result<bool, CacheError> Delete(ReadOnlySpan<byte> key);

   /// <summary>Conditionally deletes an entry only when its current version matches <paramref name="expectedVersion"/>.</summary>
   public Result<CacheDeleteResult, CacheError> DeleteIfVersion(ReadOnlySpan<byte> key, long expectedVersion);

   /// <summary>Checks whether a non-expired entry exists for the specified UTF-8 key bytes.</summary>
   public Result<CacheExistsResult, CacheError> Exists(ReadOnlySpan<byte> key);

   /// <summary>Updates or clears the expiration policy of an existing entry without transferring its payload.</summary>
   public Result<CacheTouchResult, CacheError> Touch(
      ReadOnlySpan<byte> key,
      TimeSpan? timeToLive,
      TimeSpan? slidingExpiration = null);

   /// <summary>Atomically increments or decrements a 64-bit signed integer counter stored at <paramref name="key"/>.</summary>
   public Result<CacheIncrementResult, CacheError> Increment(
      ReadOnlySpan<byte> key,
      long delta = 1,
      TimeSpan? timeToLive = null);

   /// <summary>Atomically adds <paramref name="delta"/> to a numeric entry of any supported .NET numeric kind.</summary>
   public Result<CacheNumberResult, CacheError> AddNumber(
      ReadOnlySpan<byte> key,
      CachePrimitiveValue delta,
      TimeSpan? timeToLive = null);

   /// <summary>Removes expired entries across shards and returns the number of entries reclaimed.</summary>
   public int SweepExpired(int maxEntriesPerShard = 0);

   /// <summary>Removes all entries from the cache engine.</summary>
   public void Clear();

   /// <summary>Returns a point-in-time operational snapshot of the cache engine.</summary>
   public CacheStats GetStats();
}
