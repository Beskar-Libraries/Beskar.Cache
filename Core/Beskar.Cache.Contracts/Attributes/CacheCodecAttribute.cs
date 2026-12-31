namespace Beskar.Cache.Contracts.Attributes;

/// <summary>
/// Marks a <see langword="partial"/> class, struct, record, or record struct for compile-time generation of a
/// zero-reflection, little-endian binary <see cref="Interfaces.ICacheCodec{T}"/> exposed via <c>CacheCodec</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
public sealed class CacheCodecAttribute : Attribute
{
   /// <summary>Gets or sets the schema version byte written at the start of every encoded binary frame (1 to 255; defaults to 1).</summary>
   public byte Version { get; init; } = 1;
}
