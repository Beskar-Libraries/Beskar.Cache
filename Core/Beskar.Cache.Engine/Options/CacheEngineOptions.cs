using System.Numerics;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Engine.Engine;
using Beskar.Validation.Contracts.Attributes;
using Beskar.Validation.Engine;

namespace Beskar.Cache.Engine.Options;

/// <summary>
/// Configures sharding, memory bounds, eviction, and expiration scanning for <see cref="Engine.ShardedCacheEngine"/>.
/// </summary>
[Validate]
public sealed partial class CacheEngineOptions
{
   /// <summary>Gets or sets the number of independent lock-striped shards (1 to 1024; rounded up to a power of two).</summary>
   [Range(1, 1024)]
   public int ShardCount { get; set; } = ComputeDefaultShardCount();

   /// <summary>Gets or sets the maximum estimated memory budget in bytes (0 disables the memory cap).</summary>
   [NonNegative]
   public long MaxMemoryBytes { get; set; } = 256L * 1024 * 1024;

   /// <summary>Gets or sets the maximum number of live entries allowed (0 disables the entry count cap).</summary>
   [NonNegative]
   public long MaxEntries { get; set; }

   /// <summary>Gets or sets the maximum UTF-8 key length in bytes (up to 65535).</summary>
   [Range(1, ushort.MaxValue)]
   public int MaxKeyLengthBytes { get; set; } = 1024;

   /// <summary>Gets or sets the maximum binary value length in bytes.</summary>
   [Positive]
   public int MaxValueLengthBytes { get; set; } = 16 * 1024 * 1024;

   /// <summary>Gets or sets the eviction strategy applied when memory or entry limits are reached.</summary>
   [DefinedEnum]
   public CacheEvictionPolicy EvictionPolicy { get; set; } = CacheEvictionPolicy.Sieve;

   /// <summary>
   /// Gets or sets the low-watermark fill ratio (greater than 0.5 up to 1.0) that SIEVE eviction trims down to once a limit is exceeded,
   /// amortizing eviction bursts under steady write pressure.
   /// </summary>
   [Range(0.5, 1.0, ExclusiveMin = true)]
   public double EvictionTargetRatio { get; set; } = 0.95;

   /// <summary>Gets or sets the interval for background expiration sweeps (<see cref="TimeSpan.Zero"/> disables background scanning).</summary>
   [Min("00:00:00")]
   public TimeSpan ExpirationScanInterval { get; set; } = TimeSpan.FromSeconds(10);

   /// <summary>Gets or sets the maximum number of tail entries inspected per shard during each background expiration tick.</summary>
   [Positive]
   public int ExpirationSweepBudgetPerShard { get; set; } = 64;

   /// <summary>Gets or sets the clock provider used for deterministic expiration calculations.</summary>
   [NotNull]
   public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

   internal int GetNormalizedShardCount()
   {
      var clamped = Math.Clamp(ShardCount, 1, 1024);
      return (int)BitOperations.RoundUpToPowerOf2((uint)clamped);
   }

   /// <summary>Validates all configured engine bounds using <c>Beskar.Validation</c> and throws an <see cref="ArgumentException"/> if any option is invalid.</summary>
   public void ValidateAndThrow()
   {
      if (!this.TryValidate(out var failure))
      {
         throw new ArgumentException(failure.FormatSummary());
      }
   }

   private static int ComputeDefaultShardCount()
   {
      var target = (uint)Math.Clamp(Environment.ProcessorCount * 4, 16, 256);
      return (int)BitOperations.RoundUpToPowerOf2(target);
   }
}
