using System.Runtime.CompilerServices;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Internal;

namespace Beskar.Cache.Engine.Engine;

public sealed partial class ShardedCacheEngine
{
   /// <inheritdoc />
   public int SweepExpired(int maxEntriesPerShard = 0)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return 0;
      }

      var nowTicks = _clock.UtcTicks;
      var totalRemoved = 0;
      long totalReclaimedBytes = 0;

      for (var i = 0; i < _shards.Length; i++)
      {
         var removed = _shards[i].SweepExpired(nowTicks, maxEntriesPerShard, out var reclaimedBytes);
         if (removed > 0)
         {
            totalRemoved += removed;
            totalReclaimedBytes += reclaimedBytes;
         }
      }

      if (totalRemoved > 0)
      {
         Interlocked.Add(ref _entryCount, -totalRemoved);
         Interlocked.Add(ref _memoryBytes, -totalReclaimedBytes);
         CacheEngineMetrics.RecordExpirations(totalRemoved);
      }

      return totalRemoved;
   }

   /// <inheritdoc />
   public void Clear()
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      ClearCore();
   }

   private void ClearCore()
   {
      long totalRemovedEntries = 0;
      long totalRemovedBytes = 0;

      for (var i = 0; i < _shards.Length; i++)
      {
         _shards[i].Clear(out var removedEntries, out var removedBytes);
         totalRemovedEntries += removedEntries;
         totalRemovedBytes += removedBytes;
      }

      if (totalRemovedEntries > 0)
      {
         Interlocked.Add(ref _entryCount, -totalRemovedEntries);
      }

      if (totalRemovedBytes > 0)
      {
         Interlocked.Add(ref _memoryBytes, -totalRemovedBytes);
      }
   }

   /// <inheritdoc />
   public CacheStats GetStats()
   {
      long hits = 0;
      long misses = 0;
      long sets = 0;
      long deletes = 0;
      long expirations = 0;
      long evictions = 0;

      for (var i = 0; i < _readCounters.Length; i++)
      {
         hits += Interlocked.Read(ref _readCounters[i].Hits);
         misses += Interlocked.Read(ref _readCounters[i].Misses);
      }

      for (var i = 0; i < _shards.Length; i++)
      {
         _shards[i].AccumulateStats(
            ref sets,
            ref deletes,
            ref expirations,
            ref evictions);
      }

      return new CacheStats(
         Math.Max(0, Interlocked.Read(ref _entryCount)),
         Math.Max(0, Interlocked.Read(ref _memoryBytes)),
         _maxMemoryBytes,
         hits,
         misses,
         sets,
         deletes,
         expirations,
         evictions,
         Interlocked.Read(ref _rejections));
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private void ApplyEvictionBudgetUpdate(
      long nowTicks,
      int shardIndex,
      long protectedVersion,
      int deltaEntries,
      int deltaBytes)
   {
      if (deltaEntries != 0)
      {
         Interlocked.Add(ref _entryCount, deltaEntries);
      }

      if (deltaBytes != 0)
      {
         Interlocked.Add(ref _memoryBytes, deltaBytes);
      }

      if ((deltaEntries > 0 || deltaBytes > 0) && IsOverBudget(_maxMemoryBytes, _maxEntries))
      {
         EnforceEvictionBudgetCore(nowTicks, shardIndex, protectedVersion);
      }
   }

   private void OnBackgroundSweepTick()
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      var nowTicks = _clock.UtcTicks;
      var shardsToInspect = Math.Min(_shards.Length, 8);
      var totalRemoved = 0;
      long totalReclaimedBytes = 0;

      for (var i = 0; i < shardsToInspect; i++)
      {
         var index = (int)((uint)Interlocked.Increment(ref _sweepCursor) & (uint)_shardMask);
         var removed = _shards[index].SweepExpired(nowTicks, _expirationSweepBudgetPerShard, out var reclaimedBytes);

         if (removed > 0)
         {
            totalRemoved += removed;
            totalReclaimedBytes += reclaimedBytes;
         }
      }

      if (totalRemoved > 0)
      {
         Interlocked.Add(ref _entryCount, -totalRemoved);
         Interlocked.Add(ref _memoryBytes, -totalReclaimedBytes);
         CacheEngineMetrics.RecordExpirations(totalRemoved);
      }
   }

   private bool TryReserveStrictBudget(int deltaBytes, int deltaEntries)
   {
      if (deltaEntries > 0 && _maxEntries > 0)
      {
         while (true)
         {
            var currentEntries = Interlocked.Read(ref _entryCount);
            var nextEntries = currentEntries + deltaEntries;
            if (nextEntries > _maxEntries)
            {
               return false;
            }

            if (Interlocked.CompareExchange(ref _entryCount, nextEntries, currentEntries) == currentEntries)
            {
               break;
            }
         }
      }
      else if (deltaEntries != 0)
      {
         Interlocked.Add(ref _entryCount, deltaEntries);
      }

      if (deltaBytes > 0 && _maxMemoryBytes > 0)
      {
         while (true)
         {
            var currentBytes = Interlocked.Read(ref _memoryBytes);
            var nextBytes = currentBytes + deltaBytes;
            if (nextBytes > _maxMemoryBytes)
            {
               if (deltaEntries != 0)
               {
                  Interlocked.Add(ref _entryCount, -deltaEntries);
               }

               return false;
            }

            if (Interlocked.CompareExchange(ref _memoryBytes, nextBytes, currentBytes) == currentBytes)
            {
               break;
            }
         }
      }
      else if (deltaBytes != 0)
      {
         Interlocked.Add(ref _memoryBytes, deltaBytes);
      }

      return true;
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private void EnforceEvictionBudgetCore(long nowUtcTicks, int preferredShardIndex, long protectedVersion)
   {
      var targetBytes = _maxMemoryBytes >= 4096
         ? Math.Max(1L, (long)(_maxMemoryBytes * _evictionTargetRatio))
         : _maxMemoryBytes;
      var targetEntries = _maxEntries >= 20
         ? Math.Max(1L, (long)(_maxEntries * _evictionTargetRatio))
         : _maxEntries;

      var emptyRounds = 0;
      var allowVisitedEviction = _shardMask == 0;
      var currentShardIndex = _shardMask == 0 ? 0 : PickHeavierEvictionShard(preferredShardIndex);

      while (IsOverBudget(targetBytes, targetEntries))
      {
         var shard = _shards[currentShardIndex];
         if (shard.TryEvictSieve(nowUtcTicks, protectedVersion, allowVisitedEviction, out var reclaimedBytes, out var wasExpired))
         {
            emptyRounds = 0;
            Interlocked.Decrement(ref _entryCount);
            Interlocked.Add(ref _memoryBytes, -reclaimedBytes);

            if (wasExpired)
            {
               CacheEngineMetrics.RecordExpirations(1);
            }
            else
            {
               CacheEngineMetrics.RecordEviction();
            }

            if (_shardMask != 0)
            {
               currentShardIndex = PickHeavierEvictionShard();
            }
         }
         else
         {
            emptyRounds++;
            if (emptyRounds >= _shards.Length)
            {
               if (!allowVisitedEviction)
               {
                  allowVisitedEviction = true;
                  emptyRounds = 0;
               }
               else
               {
                  break;
               }
            }

            currentShardIndex = _shardMask == 0 ? 0 : PickHeavierEvictionShard();
         }
      }
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private int PickHeavierEvictionShard()
   {
      var cursor = (uint)Interlocked.Add(ref _evictionCursor, 2);
      var first = (int)(cursor & (uint)_shardMask);
      var second = (int)((cursor - 1) & (uint)_shardMask);
      return _shards[first].ApproximateCount >= _shards[second].ApproximateCount ? first : second;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private int PickHeavierEvictionShard(int preferredShardIndex)
   {
      var other = (int)((uint)Interlocked.Increment(ref _evictionCursor) & (uint)_shardMask);
      return _shards[preferredShardIndex].ApproximateCount >= _shards[other].ApproximateCount
         ? preferredShardIndex
         : other;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private bool IsOverBudget(long maxBytes, long maxEntries)
   {
      if (maxBytes > 0 && Interlocked.Read(ref _memoryBytes) > maxBytes)
      {
         return true;
      }

      if (maxEntries > 0 && Interlocked.Read(ref _entryCount) > maxEntries)
      {
         return true;
      }

      return false;
   }
}
