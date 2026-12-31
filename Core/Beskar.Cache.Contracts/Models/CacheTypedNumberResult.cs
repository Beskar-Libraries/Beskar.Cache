namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents the strongly-typed outcome of an atomic numeric add/subtract operation.
/// </summary>
/// <typeparam name="T">The numeric primitive type.</typeparam>
public readonly record struct CacheTypedNumberResult<T>(T Value, long Version)
   where T : struct;
