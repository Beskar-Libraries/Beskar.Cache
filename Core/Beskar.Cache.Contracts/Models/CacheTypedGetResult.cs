using System.Diagnostics.CodeAnalysis;

namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents the outcome of a typed cache read operation decoded through an <see cref="Interfaces.ICacheCodec{T}"/>.
/// </summary>
/// <typeparam name="T">The decoded value type.</typeparam>
public readonly struct CacheTypedGetResult<T>
{
   /// <summary>Gets a cached miss result.</summary>
   public static CacheTypedGetResult<T> Miss => default;

   /// <summary>Gets a value indicating whether the key was found and decoded.</summary>
   [MemberNotNullWhen(true, nameof(Value))]
   public bool Found { get; }

   /// <summary>Gets the decoded value when <see cref="Found"/> is <see langword="true"/>.</summary>
   public T? Value { get; }

   /// <summary>Gets the monotonic version of the cached entry.</summary>
   public long Version { get; }

   /// <summary>Gets the expiration timestamp in UTC ticks, or 0 if the entry does not expire.</summary>
   public long ExpiresAtUtcTicks { get; }

   /// <summary>Gets a value indicating whether the entry has an expiration timestamp.</summary>
   public bool HasExpiration => ExpiresAtUtcTicks > 0;

   /// <summary>Gets the expiration timestamp in UTC, or <see langword="null"/> if the entry does not expire.</summary>
   public DateTimeOffset? ExpiresAtUtc => ExpiresAtUtcTicks > 0
      ? new DateTimeOffset(ExpiresAtUtcTicks, TimeSpan.Zero)
      : null;

   /// <summary>Initializes a new <see cref="CacheTypedGetResult{T}"/> instance.</summary>
   public CacheTypedGetResult(bool found, T? value, long version, long expiresAtUtcTicks)
   {
      Found = found;
      Value = value;
      Version = version;
      ExpiresAtUtcTicks = expiresAtUtcTicks;
   }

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
