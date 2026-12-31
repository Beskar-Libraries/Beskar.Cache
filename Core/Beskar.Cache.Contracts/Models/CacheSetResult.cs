using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents the outcome of a cache write operation.
/// </summary>
public readonly record struct CacheSetResult(CacheWriteStatus Status, long Version)
{
   /// <summary>Gets a value indicating whether the value was stored.</summary>
   public bool IsStored => Status == CacheWriteStatus.Stored;
}
