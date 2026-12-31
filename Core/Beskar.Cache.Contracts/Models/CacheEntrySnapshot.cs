using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents a zero-allocation read snapshot of a cache entry carrying either an inline 16-byte primitive
/// or a reference to a heap binary payload for zero-copy transport serialization.
/// </summary>
public readonly record struct CacheEntrySnapshot(
   bool Found,
   bool IsInlinePrimitive,
   CachePrimitiveValue InlineValue,
   ReadOnlyMemory<byte> Value,
   long Version,
   long ExpiresAtUtcTicks,
   CacheValueKind ValueKind)
{
   /// <summary>Represents a cache miss snapshot.</summary>
   public static CacheEntrySnapshot Miss => default;
}
