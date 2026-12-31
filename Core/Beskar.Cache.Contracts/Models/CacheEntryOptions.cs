using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Configures expiration, value kind metadata, and conditional write semantics for a cache entry mutation.
/// </summary>
public readonly record struct CacheEntryOptions
{
   /// <summary>Gets an option instance representing an unconditional write with no explicit expiration.</summary>
   public static CacheEntryOptions None => default;

   /// <summary>Gets or initializes the absolute time-to-live for the entry.</summary>
   public TimeSpan? TimeToLive { get; init; }

   /// <summary>Gets or initializes the sliding expiration window refreshed on each read.</summary>
   public TimeSpan? SlidingExpiration { get; init; }

   /// <summary>Gets or initializes the conditional write mode.</summary>
   public CacheSetCondition Condition { get; init; }

   /// <summary>Gets or initializes the expected version for optimistic compare-and-swap (0 disables version checking).</summary>
   public long ExpectedVersion { get; init; }

   /// <summary>Gets or initializes the binary payload kind tag stored alongside the entry.</summary>
   public CacheValueKind ValueKind { get; init; }

   /// <summary>Creates options with the specified absolute time-to-live.</summary>
   public static CacheEntryOptions WithTtl(TimeSpan timeToLive) => new()
   {
      TimeToLive = timeToLive
   };

   /// <summary>Creates options with the specified sliding expiration window and optional absolute cap.</summary>
   public static CacheEntryOptions WithSliding(TimeSpan slidingExpiration, TimeSpan? absoluteTimeToLive = null) => new()
   {
      SlidingExpiration = slidingExpiration,
      TimeToLive = absoluteTimeToLive
   };

   /// <summary>Creates options that store the entry only when the key does not currently exist.</summary>
   public static CacheEntryOptions IfNotExists(TimeSpan? timeToLive = null) => new()
   {
      TimeToLive = timeToLive,
      Condition = CacheSetCondition.IfNotExists
   };

   /// <summary>Creates options that store the entry only when the key already exists.</summary>
   public static CacheEntryOptions IfExists(TimeSpan? timeToLive = null) => new()
   {
      TimeToLive = timeToLive,
      Condition = CacheSetCondition.IfExists
   };

   /// <summary>Creates options that store the entry only when its current version matches <paramref name="expectedVersion"/>.</summary>
   public static CacheEntryOptions CompareAndSwap(long expectedVersion, TimeSpan? timeToLive = null) => new()
   {
      TimeToLive = timeToLive,
      Condition = CacheSetCondition.IfExists,
      ExpectedVersion = expectedVersion
   };
}
