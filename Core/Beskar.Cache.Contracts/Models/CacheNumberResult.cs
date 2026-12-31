using Beskar.Cache.Contracts.Enums;

namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents the outcome of an atomic numeric add/subtract operation across any supported .NET numeric primitive.
/// </summary>
public readonly record struct CacheNumberResult(CachePrimitiveValue Value, long Version)
{
   /// <summary>Gets the numeric value kind stored by the server.</summary>
   public CacheValueKind Kind => Value.Kind;
}
