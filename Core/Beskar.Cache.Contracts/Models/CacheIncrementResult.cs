namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents the outcome of an atomic 64-bit counter increment or decrement operation.
/// </summary>
public readonly record struct CacheIncrementResult(long Value, long Version);
