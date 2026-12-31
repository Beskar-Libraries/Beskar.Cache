namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents a point-in-time operational snapshot of a cache engine.
/// </summary>
public readonly record struct CacheStats(
   long EntryCount,
   long MemoryBytes,
   long MaxMemoryBytes,
   long Hits,
   long Misses,
   long Sets,
   long Deletes,
   long Expirations,
   long Evictions,
   long Rejections)
{
   /// <summary>Gets the hit ratio between 0.0 and 1.0, or 0.0 when no reads have occurred.</summary>
   public double HitRatio
   {
      get
      {
         var total = Hits + Misses;
         return total > 0 ? (double)Hits / total : 0.0;
      }
   }
}
