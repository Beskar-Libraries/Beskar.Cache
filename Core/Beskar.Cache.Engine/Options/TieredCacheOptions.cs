using Beskar.Cache.Contracts.Enums;
using Beskar.Validation.Contracts.Attributes;
using Beskar.Validation.Engine;

namespace Beskar.Cache.Engine.Options;

/// <summary>
/// Configures local L1 caching behavior for <see cref="Clients.TieredCacheClient"/>.
/// </summary>
[Validate]
public sealed partial class TieredCacheOptions
{
   /// <summary>Gets or sets the maximum time-to-live for entries cached in the local L1 memory step.</summary>
   [GreaterThan("00:00:00")]
   public TimeSpan MaxLocalTimeToLive { get; set; } = TimeSpan.FromSeconds(30);

   /// <summary>Gets or sets whether successful writes to the L2 remote cache also populate L1.</summary>
   public bool PopulateLocalOnWrite { get; set; } = true;

   /// <summary>Gets or sets whether disposing the tiered client also disposes the L1 client.</summary>
   public bool DisposeLocalOnDispose { get; set; } = true;

   /// <summary>Gets or sets whether disposing the tiered client also disposes the L2 client.</summary>
   public bool DisposeRemoteOnDispose { get; set; } = true;

   /// <summary>Gets or sets whether disposing the tiered client also disposes an attached invalidation subscriber.</summary>
   public bool DisposeInvalidationSubscriberOnDispose { get; set; } = true;

   /// <summary>
   /// Gets or sets this node's 16-byte identity used to ignore self-originated remote invalidations
   /// when paired with a matching remote client node identifier.
   /// </summary>
   public Guid LocalNodeId { get; set; }

   /// <summary>
   /// Gets or sets how local L1 caching behaves when an attached invalidation subscriber is disconnected.
   /// Defaults to <see cref="CacheDisconnectBehavior.BypassAndFlush"/>.
   /// </summary>
   [DefinedEnum]
   public CacheDisconnectBehavior DisconnectBehavior { get; set; } = CacheDisconnectBehavior.BypassAndFlush;

   /// <summary>Gets or sets the clock provider used when capping remaining remote TTLs for L1 backfill.</summary>
   [NotNull]
   public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

   /// <summary>Validates all configured tiered cache options using <c>Beskar.Validation</c> and throws an <see cref="ArgumentException"/> if any option is invalid.</summary>
   public void ValidateAndThrow()
   {
      if (!this.TryValidate(out var failure))
      {
         throw new ArgumentException(failure.FormatSummary());
      }
   }
}
