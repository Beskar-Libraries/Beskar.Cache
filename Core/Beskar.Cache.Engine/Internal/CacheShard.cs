using System.Runtime.CompilerServices;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Engine.Internal;

internal sealed class CacheShard
{
   private readonly ShardReadWriteLock _lock = new();
   private readonly Dictionary<byte[], CacheRecord> _entries = new(Utf8ByteKeyComparer.Instance);
   private readonly uint _shardId;

   private CacheRecord? _head;
   private CacheRecord? _tail;
   private CacheRecord? _evictionHand;

   private long _localVersionSeq;
   private long _sets;
   private long _deletes;
   private long _expirations;
   private long _evictions;
   private int _approximateCount;

   public CacheShard(int shardId)
   {
      _shardId = (uint)shardId;
   }

   public int ApproximateCount
   {
      [MethodImpl(MethodImplOptions.AggressiveInlining)]
      get => Volatile.Read(ref _approximateCount);
   }

   public bool TryGet(
      ReadOnlySpan<byte> key,
      long nowUtcTicks,
      out CacheGetResult result,
      out int expiredBytes)
   {
      expiredBytes = 0;
      var sawExpired = false;

      _lock.EnterRead();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         if (!lookup.TryGetValue(key, out var record))
         {
            result = CacheGetResult.Miss;
            return false;
         }

         if (record.IsExpired(nowUtcTicks))
         {
            sawExpired = true;
            result = CacheGetResult.Miss;
         }
         else
         {
            var expiresAt = record.RefreshSliding(nowUtcTicks);
            record.MarkVisited();

            result = new CacheGetResult(
               true,
               record.SnapshotPayload(),
               record.Version,
               expiresAt,
               record.ValueKind);
            return true;
         }
      }
      finally
      {
         _lock.ExitRead();
      }

      if (sawExpired)
      {
         return TryGetExpiredSlow(key, nowUtcTicks, out result, out expiredBytes);
      }

      return false;
   }

   public bool TryGetSnapshot(
      ReadOnlySpan<byte> key,
      long nowUtcTicks,
      out CacheEntrySnapshot result,
      out int expiredBytes)
   {
      expiredBytes = 0;
      var sawExpired = false;

      _lock.EnterRead();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         if (!lookup.TryGetValue(key, out var record))
         {
            result = CacheEntrySnapshot.Miss;
            return false;
         }

         if (record.IsExpired(nowUtcTicks))
         {
            sawExpired = true;
            result = CacheEntrySnapshot.Miss;
         }
         else
         {
            var expiresAt = record.RefreshSliding(nowUtcTicks);
            record.MarkVisited();

            result = BuildSnapshot(record, expiresAt);
            return true;
         }
      }
      finally
      {
         _lock.ExitRead();
      }

      if (sawExpired)
      {
         return TryGetSnapshotExpiredSlow(key, nowUtcTicks, out result, out expiredBytes);
      }

      return false;
   }

   public Result<CachePrimitiveGetResult, CacheError> GetPrimitive(
      ReadOnlySpan<byte> key,
      long nowUtcTicks,
      out int expiredBytes)
   {
      expiredBytes = 0;
      var sawExpired = false;

      _lock.EnterRead();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         if (!lookup.TryGetValue(key, out var record))
         {
            return CachePrimitiveGetResult.Miss;
         }

         if (record.IsExpired(nowUtcTicks))
         {
            sawExpired = true;
         }
         else
         {
            if (!record.TrySnapshotPrimitive(out var primitive))
            {
               return CreatePrimitiveTypeMismatchError(record.ValueKind);
            }

            var expiresAt = record.RefreshSliding(nowUtcTicks);
            record.MarkVisited();

            return new CachePrimitiveGetResult(true, primitive, record.Version, expiresAt);
         }
      }
      finally
      {
         _lock.ExitRead();
      }

      if (sawExpired)
      {
         return GetPrimitiveExpiredSlow(key, nowUtcTicks, out expiredBytes);
      }

      return CachePrimitiveGetResult.Miss;
   }

   public bool TryExists(
      ReadOnlySpan<byte> key,
      long nowUtcTicks,
      out CacheExistsResult result,
      out int expiredBytes)
   {
      expiredBytes = 0;
      var sawExpired = false;

      _lock.EnterRead();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         if (!lookup.TryGetValue(key, out var record))
         {
            result = CacheExistsResult.NotFound;
            return false;
         }

         if (record.IsExpired(nowUtcTicks))
         {
            sawExpired = true;
            result = CacheExistsResult.NotFound;
         }
         else
         {
            result = new CacheExistsResult(true, record.Version, record.ExpiresAtUtcTicks);
            return true;
         }
      }
      finally
      {
         _lock.ExitRead();
      }

      if (sawExpired)
      {
         return TryExistsExpiredSlow(key, nowUtcTicks, out result, out expiredBytes);
      }

      return false;
   }

   public bool TryTouch(
      ReadOnlySpan<byte> key,
      long nowUtcTicks,
      TimeSpan? timeToLive,
      TimeSpan? slidingExpiration,
      out CacheTouchResult result,
      out int expiredBytes)
   {
      expiredBytes = 0;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         if (!lookup.TryGetValue(key, out var record))
         {
            result = CacheTouchResult.NotFound;
            return false;
         }

         if (record.IsExpired(nowUtcTicks))
         {
            expiredBytes = RemoveRecordUnsafe(record);
            _expirations++;
            result = CacheTouchResult.NotFound;
            return false;
         }

         record.ApplyExpiration(nowUtcTicks, timeToLive, slidingExpiration);
         record.MarkVisited();

         result = new CacheTouchResult(true, record.ExpiresAtUtcTicks);
         return true;
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }
   }

   public bool Delete(
      ReadOnlySpan<byte> key,
      long nowUtcTicks,
      out int removedBytes,
      out bool wasExpired)
   {
      removedBytes = 0;
      wasExpired = false;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         if (!lookup.TryGetValue(key, out var record))
         {
            return false;
         }

         wasExpired = record.IsExpired(nowUtcTicks);
         removedBytes = RemoveRecordUnsafe(record);

         if (wasExpired)
         {
            _expirations++;
            return false;
         }

         _deletes++;
         return true;
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }
   }

   public CacheDeleteResult DeleteIfVersion(
      ReadOnlySpan<byte> key,
      long expectedVersion,
      long nowUtcTicks,
      out int removedBytes,
      out bool wasExpired)
   {
      removedBytes = 0;
      wasExpired = false;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         if (!lookup.TryGetValue(key, out var record))
         {
            return CacheDeleteResult.NotFound;
         }

         if (record.IsExpired(nowUtcTicks))
         {
            wasExpired = true;
            removedBytes = RemoveRecordUnsafe(record);
            _expirations++;
            return CacheDeleteResult.NotFound;
         }

         if (record.Version != expectedVersion)
         {
            return new CacheDeleteResult(Deleted: false, ConditionNotMet: true, CurrentVersion: record.Version);
         }

         removedBytes = RemoveRecordUnsafe(record);
         _deletes++;
         return new CacheDeleteResult(Deleted: true, ConditionNotMet: false, CurrentVersion: expectedVersion);
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }
   }

   public Result<CacheSetResult, CacheError> Set(
      ReadOnlySpan<byte> key,
      ReadOnlySpan<byte> value,
      CacheEntryOptions options,
      long nowUtcTicks,
      Action<int> onExpiredRemoved,
      Func<int, int, bool>? tryReserveStrictBudget,
      out int deltaEntries,
      out int deltaBytes)
   {
      if (CachePrimitiveCodec.IsInlinePrimitiveKind(options.ValueKind)
         && value.Length <= CachePrimitiveValue.MaxInlineBytes)
      {
         var primitive = CachePrimitiveValue.FromSpan(options.ValueKind, value);
         return SetPrimitive(
            key,
            primitive,
            options,
            nowUtcTicks,
            onExpiredRemoved,
            tryReserveStrictBudget,
            out deltaEntries,
            out deltaBytes);
      }

      deltaEntries = 0;
      deltaBytes = 0;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         lookup.TryGetValue(key, out var existing);

         if (existing is not null && existing.IsExpired(nowUtcTicks))
         {
            var expiredBytes = RemoveRecordUnsafe(existing);
            _expirations++;
            onExpiredRemoved(expiredBytes);
            existing = null;
         }

         if (!CheckWritePreconditions(options, existing, out var conditionResult))
         {
            return conditionResult;
         }

         var newEstimatedBytes = CacheRecord.ComputeEstimatedBytes(key.Length, value.Length);
         var requiredDeltaEntries = existing is not null ? 0 : 1;
         var requiredDeltaBytes = existing is not null ? newEstimatedBytes - existing.EstimatedBytes : newEstimatedBytes;

         if (tryReserveStrictBudget is not null && !tryReserveStrictBudget(requiredDeltaBytes, requiredDeltaEntries))
         {
            return CreateMemoryLimitError();
         }

         var version = NextShardVersionUnsafe();
         var copiedValue = value.IsEmpty ? [] : value.ToArray();

         if (existing is not null)
         {
            existing.UpdateBytes(copiedValue, options.ValueKind, version, newEstimatedBytes);
            existing.ApplyExpiration(nowUtcTicks, options.TimeToLive, options.SlidingExpiration);
            existing.MarkVisited();
         }
         else
         {
            var record = new CacheRecord(key.ToArray(), copiedValue, options.ValueKind, version);
            record.ApplyExpiration(nowUtcTicks, options.TimeToLive, options.SlidingExpiration);

            _entries.Add(record.Key, record);
            AddToHeadUnsafe(record);
         }

         _sets++;
         deltaEntries = requiredDeltaEntries;
         deltaBytes = requiredDeltaBytes;

         return new CacheSetResult(CacheWriteStatus.Stored, version);
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }
   }

   public Result<CacheSetResult, CacheError> SetPrimitive(
      ReadOnlySpan<byte> key,
      CachePrimitiveValue primitive,
      CacheEntryOptions options,
      long nowUtcTicks,
      Action<int> onExpiredRemoved,
      Func<int, int, bool>? tryReserveStrictBudget,
      out int deltaEntries,
      out int deltaBytes)
   {
      deltaEntries = 0;
      deltaBytes = 0;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         lookup.TryGetValue(key, out var existing);

         if (existing is not null && existing.IsExpired(nowUtcTicks))
         {
            var expiredBytes = RemoveRecordUnsafe(existing);
            _expirations++;
            onExpiredRemoved(expiredBytes);
            existing = null;
         }

         if (!CheckWritePreconditions(options, existing, out var conditionResult))
         {
            return conditionResult;
         }

         var newEstimatedBytes = CacheRecord.ComputeEstimatedBytes(key.Length, primitive.ByteLength);
         var requiredDeltaEntries = existing is not null ? 0 : 1;
         var requiredDeltaBytes = existing is not null ? newEstimatedBytes - existing.EstimatedBytes : newEstimatedBytes;

         if (tryReserveStrictBudget is not null && !tryReserveStrictBudget(requiredDeltaBytes, requiredDeltaEntries))
         {
            return CreateMemoryLimitError();
         }

         var version = NextShardVersionUnsafe();

         if (existing is not null)
         {
            existing.UpdatePrimitive(primitive, version, newEstimatedBytes);
            existing.ApplyExpiration(nowUtcTicks, options.TimeToLive, options.SlidingExpiration);
            existing.MarkVisited();
         }
         else
         {
            var record = new CacheRecord(key.ToArray(), primitive, version);
            record.ApplyExpiration(nowUtcTicks, options.TimeToLive, options.SlidingExpiration);

            _entries.Add(record.Key, record);
            AddToHeadUnsafe(record);
         }

         _sets++;
         deltaEntries = requiredDeltaEntries;
         deltaBytes = requiredDeltaBytes;

         return new CacheSetResult(CacheWriteStatus.Stored, version);
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }
   }

   public Result<CacheNumberResult, CacheError> AddNumber(
      ReadOnlySpan<byte> key,
      CachePrimitiveValue delta,
      TimeSpan? timeToLive,
      long nowUtcTicks,
      Action<int> onExpiredRemoved,
      Func<int, int, bool>? tryReserveStrictBudget,
      out int deltaEntries,
      out int deltaBytes)
   {
      deltaEntries = 0;
      deltaBytes = 0;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         lookup.TryGetValue(key, out var existing);

         if (existing is not null && existing.IsExpired(nowUtcTicks))
         {
            var expiredBytes = RemoveRecordUnsafe(existing);
            _expirations++;
            onExpiredRemoved(expiredBytes);
            existing = null;
         }

         if (existing is not null)
         {
            if (!existing.TrySnapshotPrimitive(out var currentPrimitive))
            {
               return CreateNumericTypeMismatchError(existing.ValueKind, delta.Kind);
            }

            if (!CachePrimitiveCodec.TryAddAtomic(currentPrimitive, delta, out var updated, out var mathError))
            {
               return mathError;
            }

            var newEstimatedBytes = CacheRecord.ComputeEstimatedBytes(existing.Key.Length, updated.ByteLength);
            var requiredDeltaBytes = newEstimatedBytes - existing.EstimatedBytes;

            if (tryReserveStrictBudget is not null && !tryReserveStrictBudget(requiredDeltaBytes, 0))
            {
               return CreateMemoryLimitError();
            }

            var version = NextShardVersionUnsafe();
            existing.UpdatePrimitive(updated, version, newEstimatedBytes);

            if (timeToLive.HasValue)
            {
               existing.ApplyExpiration(nowUtcTicks, timeToLive, null);
            }

            existing.MarkVisited();
            _sets++;

            deltaBytes = requiredDeltaBytes;
            return new CacheNumberResult(updated, version);
         }
         else
         {
            var newEstimatedBytes = CacheRecord.ComputeEstimatedBytes(key.Length, delta.ByteLength);
            if (tryReserveStrictBudget is not null && !tryReserveStrictBudget(newEstimatedBytes, 1))
            {
               return CreateMemoryLimitError();
            }

            var version = NextShardVersionUnsafe();
            var record = new CacheRecord(key.ToArray(), delta, version);
            if (timeToLive.HasValue)
            {
               record.ApplyExpiration(nowUtcTicks, timeToLive, null);
            }

            _entries.Add(record.Key, record);
            AddToHeadUnsafe(record);
            _sets++;

            deltaEntries = 1;
            deltaBytes = newEstimatedBytes;

            return new CacheNumberResult(delta, version);
         }
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }
   }

   public bool TryEvictSieve(
      long nowUtcTicks,
      long protectedVersion,
      bool evictVisitedOnSecondPass,
      out int reclaimedBytes,
      out bool wasExpired)
   {
      reclaimedBytes = 0;
      wasExpired = false;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         if (_tail is null)
         {
            return false;
         }

         var count = _entries.Count;
         if (!evictVisitedOnSecondPass && count <= 1 && _tail.IsVisited && !_tail.IsExpired(nowUtcTicks))
         {
            return false;
         }

         var candidate = _evictionHand ?? _tail;
         var maxSteps = evictVisitedOnSecondPass ? (count * 2) + 2 : count;

         for (var step = 0; step < maxSteps; step++)
         {
            if (candidate is null)
            {
               candidate = _tail;
               if (candidate is null)
               {
                  return false;
               }
            }

            if (candidate.Version == protectedVersion && protectedVersion != 0)
            {
               if (count <= 1)
               {
                  return false;
               }

               candidate = candidate.Previous ?? _tail;
               continue;
            }

            if (candidate.IsExpired(nowUtcTicks))
            {
               _evictionHand = candidate.Previous;
               wasExpired = true;
               reclaimedBytes = RemoveRecordUnsafe(candidate);
               _expirations++;
               return true;
            }

            if (candidate.IsVisited)
            {
               candidate.ClearVisited();
               candidate = candidate.Previous ?? _tail;
               continue;
            }

            _evictionHand = candidate.Previous;
            wasExpired = false;
            reclaimedBytes = RemoveRecordUnsafe(candidate);
            _evictions++;
            return true;
         }

         _evictionHand = candidate;
         return false;
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }
   }

   public int SweepExpired(long nowUtcTicks, int maxEntries, out long reclaimedBytes)
   {
      var removed = 0;
      reclaimedBytes = 0;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         if (_tail is null)
         {
            return 0;
         }

         var budget = maxEntries <= 0 ? _entries.Count : maxEntries;
         var inspected = 0;
         var current = _tail;

         while (current is not null && inspected < budget)
         {
            var previous = current.Previous;
            inspected++;

            if (current.IsExpired(nowUtcTicks))
            {
               reclaimedBytes += RemoveRecordUnsafe(current);
               removed++;
            }

            current = previous;
         }

         _expirations += removed;
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }

      return removed;
   }

   public void Clear(out long removedEntries, out long removedBytes)
   {
      removedEntries = 0;
      removedBytes = 0;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         var current = _head;
         while (current is not null)
         {
            removedEntries++;
            removedBytes += current.EstimatedBytes;

            var next = current.Next;
            current.Previous = null;
            current.Next = null;
            current = next;
         }

         _entries.Clear();
         _head = null;
         _tail = null;
         _evictionHand = null;
         Volatile.Write(ref _approximateCount, 0);
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }
   }

   public void AccumulateStats(
      ref long sets,
      ref long deletes,
      ref long expirations,
      ref long evictions)
   {
      _lock.EnterRead();
      try
      {
         sets += _sets;
         deletes += _deletes;
         expirations += _expirations;
         evictions += _evictions;
      }
      finally
      {
         _lock.ExitRead();
      }
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private static CacheEntrySnapshot BuildSnapshot(CacheRecord record, long expiresAtUtcTicks)
   {
      if (record.IsInline)
      {
         return new CacheEntrySnapshot(
            Found: true,
            IsInlinePrimitive: true,
            new CachePrimitiveValue(record.ValueKind, record.InlineLo, record.InlineHi, record.InlineLength),
            ReadOnlyMemory<byte>.Empty,
            record.Version,
            expiresAtUtcTicks,
            record.ValueKind);
      }

      return new CacheEntrySnapshot(
         Found: true,
         IsInlinePrimitive: false,
         default,
         record.Value,
         record.Version,
         expiresAtUtcTicks,
         record.ValueKind);
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private bool TryGetExpiredSlow(
      ReadOnlySpan<byte> key,
      long nowUtcTicks,
      out CacheGetResult result,
      out int expiredBytes)
   {
      expiredBytes = 0;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         if (!lookup.TryGetValue(key, out var record))
         {
            result = CacheGetResult.Miss;
            return false;
         }

         if (record.IsExpired(nowUtcTicks))
         {
            expiredBytes = RemoveRecordUnsafe(record);
            _expirations++;
            result = CacheGetResult.Miss;
            return false;
         }

         var expiresAt = record.RefreshSliding(nowUtcTicks);
         record.MarkVisited();

         result = new CacheGetResult(
            true,
            record.SnapshotPayload(),
            record.Version,
            expiresAt,
            record.ValueKind);
         return true;
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private bool TryGetSnapshotExpiredSlow(
      ReadOnlySpan<byte> key,
      long nowUtcTicks,
      out CacheEntrySnapshot result,
      out int expiredBytes)
   {
      expiredBytes = 0;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         if (!lookup.TryGetValue(key, out var record))
         {
            result = CacheEntrySnapshot.Miss;
            return false;
         }

         if (record.IsExpired(nowUtcTicks))
         {
            expiredBytes = RemoveRecordUnsafe(record);
            _expirations++;
            result = CacheEntrySnapshot.Miss;
            return false;
         }

         var expiresAt = record.RefreshSliding(nowUtcTicks);
         record.MarkVisited();

         result = BuildSnapshot(record, expiresAt);
         return true;
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private Result<CachePrimitiveGetResult, CacheError> GetPrimitiveExpiredSlow(
      ReadOnlySpan<byte> key,
      long nowUtcTicks,
      out int expiredBytes)
   {
      expiredBytes = 0;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         if (!lookup.TryGetValue(key, out var record))
         {
            return CachePrimitiveGetResult.Miss;
         }

         if (record.IsExpired(nowUtcTicks))
         {
            expiredBytes = RemoveRecordUnsafe(record);
            _expirations++;
            return CachePrimitiveGetResult.Miss;
         }

         if (!record.TrySnapshotPrimitive(out var primitive))
         {
            return CreatePrimitiveTypeMismatchError(record.ValueKind);
         }

         var expiresAt = record.RefreshSliding(nowUtcTicks);
         record.MarkVisited();

         return new CachePrimitiveGetResult(true, primitive, record.Version, expiresAt);
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private bool TryExistsExpiredSlow(
      ReadOnlySpan<byte> key,
      long nowUtcTicks,
      out CacheExistsResult result,
      out int expiredBytes)
   {
      expiredBytes = 0;

      var holdsWriteLock = _lock.EnterWrite();
      try
      {
         var lookup = _entries.GetAlternateLookup<ReadOnlySpan<byte>>();
         if (!lookup.TryGetValue(key, out var record))
         {
            result = CacheExistsResult.NotFound;
            return false;
         }

         if (record.IsExpired(nowUtcTicks))
         {
            expiredBytes = RemoveRecordUnsafe(record);
            _expirations++;
            result = CacheExistsResult.NotFound;
            return false;
         }

         result = new CacheExistsResult(true, record.Version, record.ExpiresAtUtcTicks);
         return true;
      }
      finally
      {
         _lock.ExitWrite(holdsWriteLock);
      }
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private static CacheError CreateMemoryLimitError()
   {
      return CacheError.Create(CacheErrorCode.MemoryLimitExceeded, "Cache memory or entry limit exceeded.");
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private static CacheError CreatePrimitiveTypeMismatchError(CacheValueKind actualKind)
   {
      return CacheError.Create(
         CacheErrorCode.TypeMismatch,
         $"Entry payload of kind '{actualKind}' is larger than inline primitive bounds.");
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private static CacheError CreateNumericTypeMismatchError(CacheValueKind existingKind, CacheValueKind deltaKind)
   {
      return CacheError.Create(
         CacheErrorCode.TypeMismatch,
         $"Existing cache entry of kind '{existingKind}' cannot be used for '{deltaKind}' arithmetic.");
   }

   private static bool CheckWritePreconditions(
      CacheEntryOptions options,
      CacheRecord? existing,
      out CacheSetResult conditionResult)
   {
      if (options.Condition == CacheSetCondition.IfNotExists && existing is not null)
      {
         conditionResult = new CacheSetResult(CacheWriteStatus.ConditionNotMet, existing.Version);
         return false;
      }

      if (options.Condition == CacheSetCondition.IfExists && existing is null)
      {
         conditionResult = new CacheSetResult(CacheWriteStatus.ConditionNotMet, 0);
         return false;
      }

      if (options.ExpectedVersion > 0 && (existing is null || existing.Version != options.ExpectedVersion))
      {
         conditionResult = new CacheSetResult(CacheWriteStatus.ConditionNotMet, existing?.Version ?? 0);
         return false;
      }

      conditionResult = default;
      return true;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private long NextShardVersionUnsafe()
   {
      _localVersionSeq++;
      return (_localVersionSeq << 10) | _shardId;
   }

   private int RemoveRecordUnsafe(CacheRecord record)
   {
      _entries.Remove(record.Key);
      UnlinkUnsafe(record);
      Volatile.Write(ref _approximateCount, _entries.Count);
      return record.EstimatedBytes;
   }

   private void AddToHeadUnsafe(CacheRecord record)
   {
      record.ClearVisited();
      record.Previous = null;
      record.Next = _head;

      if (_head is not null)
      {
         _head.Previous = record;
      }
      else
      {
         _tail = record;
      }

      _head = record;
      Volatile.Write(ref _approximateCount, _entries.Count);
   }

   private void UnlinkUnsafe(CacheRecord record)
   {
      if (ReferenceEquals(_evictionHand, record))
      {
         _evictionHand = record.Previous;
      }

      if (record.Previous is not null)
      {
         record.Previous.Next = record.Next;
      }
      else
      {
         _head = record.Next;
      }

      if (record.Next is not null)
      {
         record.Next.Previous = record.Previous;
      }
      else
      {
         _tail = record.Previous;
      }

      record.Previous = null;
      record.Next = null;
   }
}
