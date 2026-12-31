using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents the outcome of a zero-allocation inline primitive read.
/// </summary>
public readonly record struct CachePrimitiveGetResult(
   bool Found,
   CachePrimitiveValue Value,
   long Version,
   long ExpiresAtUtcTicks)
{
   /// <summary>Gets a cached miss result.</summary>
   public static CachePrimitiveGetResult Miss => default;

   /// <summary>Gets the semantic value kind tag.</summary>
   public CacheValueKind ValueKind => Value.Kind;
}
