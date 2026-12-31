namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents the ordered results of a batch cache read operation.
/// </summary>
public readonly record struct CacheGetManyResult(ReadOnlyMemory<CacheGetResult> Items)
{
   /// <summary>Gets an empty batch result.</summary>
   public static CacheGetManyResult Empty => new(ReadOnlyMemory<CacheGetResult>.Empty);

   /// <summary>Gets the number of items returned.</summary>
   public int Count => Items.Length;

   /// <summary>Gets the result at the specified zero-based index.</summary>
   public CacheGetResult this[int index] => Items.Span[index];
}
