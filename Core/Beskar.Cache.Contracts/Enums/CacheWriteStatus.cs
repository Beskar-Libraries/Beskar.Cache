using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Cache.Contracts.Enums;

/// <summary>
/// Describes the outcome of a cache write request.
/// </summary>
[FastEnum]
public enum CacheWriteStatus : byte
{
   /// <summary>The entry was stored successfully.</summary>
   Stored = 0,

   /// <summary>The write precondition (existence condition or expected version) was not satisfied.</summary>
   ConditionNotMet = 1
}
