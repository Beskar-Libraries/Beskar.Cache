namespace Beskar.Cache.Contracts.Models;

/// <summary>
/// Represents the outcome of a conditional compare-and-delete operation.
/// </summary>
public readonly record struct CacheDeleteResult(
   bool Deleted,
   bool ConditionNotMet,
   long CurrentVersion)
{
   /// <summary>Gets a result indicating the target key was not found.</summary>
   public static CacheDeleteResult NotFound => default;
}
