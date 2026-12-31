using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents a typed error returned by a cache engine, protocol codec, or remote cache client.
/// </summary>
public readonly record struct CacheError(CacheErrorCode Code, string Message)
{
   /// <summary>Creates a cache error with the specified code and message.</summary>
   public static CacheError Create(CacheErrorCode code, string message) => new(code, message);

   /// <summary>Returns a formatted string representation of this cache error.</summary>
   public override string ToString() => $"{Code}: {Message}";
}
