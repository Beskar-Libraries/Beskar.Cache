using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents the outcome of a cache read operation.
/// </summary>
public readonly record struct CacheGetResult(
   bool Found,
   ReadOnlyMemory<byte> Value,
   long Version,
   long ExpiresAtUtcTicks,
   CacheValueKind ValueKind = CacheValueKind.RawBytes)
{
   /// <summary>Gets a cached miss result.</summary>
   public static CacheGetResult Miss => default;

   /// <summary>Gets a value indicating whether the entry has an expiration timestamp.</summary>
   public bool HasExpiration => ExpiresAtUtcTicks > 0;

   /// <summary>Gets the expiration timestamp in UTC, or <see langword="null"/> if the entry does not expire.</summary>
   public DateTimeOffset? ExpiresAtUtc => ExpiresAtUtcTicks > 0
      ? new DateTimeOffset(ExpiresAtUtcTicks, TimeSpan.Zero)
      : null;

   /// <summary>Computes the remaining time-to-live relative to <paramref name="utcNow"/>, or <see langword="null"/> when no expiration is set.</summary>
   public TimeSpan? GetRemainingTtl(DateTimeOffset utcNow)
   {
      if (ExpiresAtUtcTicks <= 0)
      {
         return null;
      }

      var remainingTicks = ExpiresAtUtcTicks - utcNow.UtcTicks;
      return remainingTicks > 0 ? TimeSpan.FromTicks(remainingTicks) : TimeSpan.Zero;
   }
}
