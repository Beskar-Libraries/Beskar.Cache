namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents the outcome of a cache expiration touch operation.
/// </summary>
public readonly record struct CacheTouchResult(bool Found, long ExpiresAtUtcTicks)
{
   /// <summary>Gets a result indicating that the key was not found.</summary>
   public static CacheTouchResult NotFound => default;

   /// <summary>Gets the updated expiration timestamp in UTC, or <see langword="null"/> if the entry does not expire.</summary>
   public DateTimeOffset? ExpiresAtUtc => ExpiresAtUtcTicks > 0
      ? new DateTimeOffset(ExpiresAtUtcTicks, TimeSpan.Zero)
      : null;
}
