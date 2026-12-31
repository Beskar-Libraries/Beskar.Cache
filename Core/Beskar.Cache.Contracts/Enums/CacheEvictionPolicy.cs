using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Cache.Contracts.Enums;

/// <summary>
/// Determines how the cache engine behaves when a write would exceed memory or entry limits.
/// </summary>
[FastEnum]
public enum CacheEvictionPolicy : byte
{
   /// <summary>Evicts cold entries via two-pass SIEVE with power-of-two-choices shard selection until the write fits within configured bounds.</summary>
   Sieve = 0,

   /// <summary>Fails closed and rejects the write with <see cref="CacheErrorCode.MemoryLimitExceeded"/>.</summary>
   RejectWrites = 1
}
