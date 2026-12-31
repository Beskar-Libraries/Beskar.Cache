using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Contracts.Routing;
using Beskar.Cache.Engine.Internal;
using Beskar.Cache.Engine.Options;

namespace Beskar.Cache.Engine.Engine;

/// <summary>
/// High-concurrency, lock-striped in-memory cache engine with slot-aligned sharding, read-mostly shard locks,
/// coarse system clock caching, inline zero-allocation primitive storage, SIEVE eviction with watermark hysteresis,
/// and strict memory bounds.
/// </summary>
public sealed partial class ShardedCacheEngine : ICacheEngine
{
   private readonly CacheShard[] _shards;
   private readonly PaddedCounter[] _readCounters;
   private readonly int _readCounterMask;
   private readonly int _shardMask;
   private readonly CoarseCacheClock _clock;
   private readonly long _maxMemoryBytes;
   private readonly long _maxEntries;
   private readonly int _maxKeyLengthBytes;
   private readonly int _maxValueLengthBytes;
   private readonly int _expirationSweepBudgetPerShard;
   private readonly double _evictionTargetRatio;
   private readonly bool _strictReject;
   private readonly ITimer? _sweepTimer;
   private readonly Action<int> _recordExpirationCallback;
   private readonly Func<int, int, bool> _reserveStrictBudgetCallback;

   private long _entryCount;
   private long _memoryBytes;
   private long _rejections;
   private int _evictionCursor;
   private int _sweepCursor;
   private int _disposed;

   /// <summary>Initializes a new <see cref="ShardedCacheEngine"/> with the specified options.</summary>
   public ShardedCacheEngine(CacheEngineOptions? options = null)
   {
      var resolvedOptions = options ?? new CacheEngineOptions();
      resolvedOptions.ValidateAndThrow();

      var shardCount = resolvedOptions.GetNormalizedShardCount();
      _shards = new CacheShard[shardCount];
      _shardMask = shardCount - 1;

      var counterStripes = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(Environment.ProcessorCount, 4, 32));
      _readCounters = new PaddedCounter[counterStripes];
      _readCounterMask = counterStripes - 1;
      _clock = new CoarseCacheClock(resolvedOptions.TimeProvider);
      _maxMemoryBytes = resolvedOptions.MaxMemoryBytes;
      _maxEntries = resolvedOptions.MaxEntries;
      _maxKeyLengthBytes = resolvedOptions.MaxKeyLengthBytes;
      _maxValueLengthBytes = resolvedOptions.MaxValueLengthBytes;
      _expirationSweepBudgetPerShard = resolvedOptions.ExpirationSweepBudgetPerShard;
      _evictionTargetRatio = resolvedOptions.EvictionTargetRatio;
      _strictReject = resolvedOptions.EvictionPolicy == CacheEvictionPolicy.RejectWrites
         && (_maxMemoryBytes > 0 || _maxEntries > 0);
      _recordExpirationCallback = RecordSingleExpirationBudget;
      _reserveStrictBudgetCallback = TryReserveStrictBudget;

      for (var i = 0; i < shardCount; i++)
      {
         _shards[i] = new CacheShard(i);
      }

      if (resolvedOptions.ExpirationScanInterval > TimeSpan.Zero)
      {
         _sweepTimer = resolvedOptions.TimeProvider.CreateTimer(
            static state =>
            {
               if (state is ShardedCacheEngine engine)
               {
                  engine.OnBackgroundSweepTick();
               }
            },
            this,
            resolvedOptions.ExpirationScanInterval,
            resolvedOptions.ExpirationScanInterval);
      }
   }

   /// <summary>Gets the active shard count.</summary>
   public int ShardCount => _shards.Length;

   /// <inheritdoc />
   public void Dispose()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      _sweepTimer?.Dispose();
      ClearCore();
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private void RecordHitCounter()
   {
      Interlocked.Increment(ref _readCounters[Thread.GetCurrentProcessorId() & _readCounterMask].Hits);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private void RecordMissCounter()
   {
      Interlocked.Increment(ref _readCounters[Thread.GetCurrentProcessorId() & _readCounterMask].Misses);
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private void RecordSingleExpirationBudget(int expiredBytes)
   {
      Interlocked.Decrement(ref _entryCount);
      Interlocked.Add(ref _memoryBytes, -expiredBytes);
      CacheEngineMetrics.RecordExpirations(1);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private int GetShardIndex(ReadOnlySpan<byte> key)
   {
      return CacheSlotCalculator.ComputeSlot(key) & _shardMask;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private CacheShard GetShard(ReadOnlySpan<byte> key)
   {
      return _shards[GetShardIndex(key)];
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private bool TryValidateKey(ReadOnlySpan<byte> key, out CacheError error)
   {
      if (key.IsEmpty || key.Length > _maxKeyLengthBytes)
      {
         error = CreateInvalidKeyError(key.Length);
         return false;
      }

      error = default;
      return true;
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private CacheError CreateInvalidKeyError(int keyLength)
   {
      return keyLength == 0
         ? CacheError.Create(CacheErrorCode.InvalidKey, "Cache key cannot be empty.")
         : CacheError.Create(
            CacheErrorCode.KeyTooLong,
            string.Create(CultureInfo.InvariantCulture, $"Cache key length {keyLength} exceeds maximum allowed {_maxKeyLengthBytes} bytes."));
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private CacheError CreateValueTooLargeError(int valueLength)
   {
      return CacheError.Create(
         CacheErrorCode.ValueTooLarge,
         string.Create(CultureInfo.InvariantCulture, $"Value length {valueLength} exceeds maximum allowed {_maxValueLengthBytes} bytes."));
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private CacheError CreateSingleEntryMemoryLimitError(int estimatedEntryBytes)
   {
      return CacheError.Create(
         CacheErrorCode.MemoryLimitExceeded,
         string.Create(CultureInfo.InvariantCulture, $"Single entry size ({estimatedEntryBytes} bytes) exceeds MaxMemoryBytes ({_maxMemoryBytes} bytes)."));
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private static bool TryValidateExpiration(
      TimeSpan? timeToLive,
      TimeSpan? slidingExpiration,
      out CacheError error)
   {
      if ((timeToLive.HasValue && timeToLive.Value <= TimeSpan.Zero)
         || (slidingExpiration.HasValue && slidingExpiration.Value <= TimeSpan.Zero))
      {
         error = CreateInvalidTtlError(timeToLive.HasValue && timeToLive.Value <= TimeSpan.Zero);
         return false;
      }

      error = default;
      return true;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private static bool TryValidateWriteOptions(CacheEntryOptions options, out CacheError error)
   {
      if (options.ExpectedVersion < 0)
      {
         error = CreateInvalidWriteOptionError("ExpectedVersion cannot be negative.");
         return false;
      }

      if ((byte)options.Condition > (byte)CacheSetCondition.IfExists)
      {
         error = CreateInvalidWriteOptionError("Invalid CacheSetCondition value.");
         return false;
      }

      if ((byte)options.ValueKind > (byte)CacheValueKind.JsonUtf8)
      {
         error = CreateInvalidWriteOptionError("Invalid CacheValueKind value.");
         return false;
      }

      error = default;
      return true;
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private static CacheError CreateInvalidWriteOptionError(string message)
   {
      return CacheError.Create(CacheErrorCode.InvalidOperation, message);
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private static CacheError CreateInvalidTtlError(bool isAbsolute)
   {
      return CacheError.Create(
         CacheErrorCode.InvalidTtl,
         isAbsolute ? "TimeToLive must be greater than zero." : "SlidingExpiration must be greater than zero.");
   }
}
