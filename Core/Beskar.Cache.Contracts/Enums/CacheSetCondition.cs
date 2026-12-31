using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Cache.Contracts.Enums;

/// <summary>
/// Controls whether a write operation requires the key to be absent or already present.
/// </summary>
[FastEnum]
public enum CacheSetCondition : byte
{
   /// <summary>Always store the entry, creating or overwriting it unconditionally.</summary>
   Always = 0,

   /// <summary>Store the entry only if the key does not currently exist (or has expired).</summary>
   IfNotExists = 1,

   /// <summary>Store the entry only if the key already exists and has not expired.</summary>
   IfExists = 2
}
