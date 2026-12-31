namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents the outcome of an existence check for a cache key.
/// </summary>
public readonly record struct CacheExistsResult(bool Exists, long Version, long ExpiresAtUtcTicks)
{
   /// <summary>Gets a result indicating that the key does not exist.</summary>
   public static CacheExistsResult NotFound => default;

   /// <summary>Gets the expiration timestamp in UTC, or <see langword="null"/> if the entry does not expire.</summary>
   public DateTimeOffset? ExpiresAtUtc => ExpiresAtUtcTicks > 0
      ? new DateTimeOffset(ExpiresAtUtcTicks, TimeSpan.Zero)
      : null;
}
