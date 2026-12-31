namespace Beskar.Cache.Contracts.Attributes;

/// <summary>
/// Marks a <see langword="partial"/> key type for compile-time generation of invariant key formatting,
/// zero-allocation UTF-8 key formatting, CRC-16 slot routing, default <see cref="Models.CacheEntryOptions"/>,
/// and strongly-typed <see cref="Interfaces.ICacheClient"/> extension methods.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = false, Inherited = false)]
public sealed class CacheKeyAttribute : Attribute
{
   /// <summary>Initializes a new <see cref="CacheKeyAttribute"/> binding <paramref name="template"/> to <paramref name="valueType"/>.</summary>
   public CacheKeyAttribute(string template, Type valueType)
   {
      Template = template;
      ValueType = valueType;
   }

   /// <summary>Gets the key format template containing optional <c>{PropertyName}</c> placeholders.</summary>
   public string Template { get; }

   /// <summary>Gets the strongly-typed value CLR type stored under this cache key.</summary>
   public Type ValueType { get; }

   /// <summary>Gets or sets the placeholder name wrapped in <c>{...}</c> on the wire for deterministic shard and pool-lane co-location.</summary>
   public string? HashTag { get; init; }

   /// <summary>Gets or sets the default absolute time-to-live in whole seconds (0 disables).</summary>
   public int TtlSeconds { get; init; }

   /// <summary>Gets or sets the default absolute time-to-live in milliseconds (0 disables).</summary>
   public long TtlMilliseconds { get; init; }

   /// <summary>Gets or sets the default sliding expiration in whole seconds (0 disables).</summary>
   public int SlidingSeconds { get; init; }

   /// <summary>Gets or sets the default sliding expiration in milliseconds (0 disables).</summary>
   public long SlidingMilliseconds { get; init; }

   /// <summary>Gets or sets the NativeAOT <see cref="System.Text.Json.Serialization.JsonSerializerContext"/> type used for JSON serialization.</summary>
   public Type? JsonContext { get; init; }

   /// <summary>Gets or sets an explicit <see cref="Interfaces.ICacheCodec{T}"/> implementation type for this key's value.</summary>
   public Type? Codec { get; init; }
}
