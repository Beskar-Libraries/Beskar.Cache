using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Internal;
using Beskar.Memory.Results;

namespace Beskar.Cache.Engine.Engine;

public sealed partial class ShardedCacheEngine
{
   /// <inheritdoc />
   public Result<CacheSetResult, CacheError> Set(
      ReadOnlySpan<byte> key,
      ReadOnlySpan<byte> value,
      CacheEntryOptions options = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return CacheError.Create(CacheErrorCode.Disposed, "Cache engine has been disposed.");
      }

      if (!TryValidateKey(key, out var keyError))
      {
         return keyError;
      }

      if (value.Length > _maxValueLengthBytes)
      {
         Interlocked.Increment(ref _rejections);
         return CreateValueTooLargeError(value.Length);
      }

      if (!TryValidateExpiration(options.TimeToLive, options.SlidingExpiration, out var ttlError))
      {
         return ttlError;
      }

      if (!TryValidateWriteOptions(options, out var optionsError))
      {
         return optionsError;
      }

      var estimatedEntryBytes = CacheRecord.ComputeEstimatedBytes(key.Length, value.Length);
      if (_maxMemoryBytes > 0 && estimatedEntryBytes > _maxMemoryBytes)
      {
         Interlocked.Increment(ref _rejections);
         return CreateSingleEntryMemoryLimitError(estimatedEntryBytes);
      }

      var shardIndex = GetShardIndex(key);
      var shard = _shards[shardIndex];
      var nowTicks = _clock.UtcTicks;
      var strictReject = _strictReject;

      var setResult = shard.Set(
         key,
         value,
         options,
         nowTicks,
         _recordExpirationCallback,
         strictReject ? _reserveStrictBudgetCallback : null,
         out var deltaEntries,
         out var deltaBytes);

      if (setResult.Failed)
      {
         if (setResult.Error.Code == CacheErrorCode.MemoryLimitExceeded)
         {
            Interlocked.Increment(ref _rejections);
         }

         return setResult.Error;
      }

      if (setResult.Success.IsStored)
      {
         CacheEngineMetrics.RecordSet();

         if (!strictReject)
         {
            ApplyEvictionBudgetUpdate(nowTicks, shardIndex, setResult.Success.Version, deltaEntries, deltaBytes);
         }
      }

      return setResult;
   }

   /// <inheritdoc />
   public Result<CacheSetResult, CacheError> SetPrimitive(
      ReadOnlySpan<byte> key,
      CachePrimitiveValue value,
      CacheEntryOptions options = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return CacheError.Create(CacheErrorCode.Disposed, "Cache engine has been disposed.");
      }

      if (!TryValidateKey(key, out var keyError))
      {
         return keyError;
      }

      if (!TryValidateExpiration(options.TimeToLive, options.SlidingExpiration, out var ttlError))
      {
         return ttlError;
      }

      var stampedOptions = options with { ValueKind = value.Kind };
      if (!TryValidateWriteOptions(stampedOptions, out var optionsError))
      {
         return optionsError;
      }

      if (value.ByteLength > _maxValueLengthBytes)
      {
         Interlocked.Increment(ref _rejections);
         return CreateValueTooLargeError(value.ByteLength);
      }

      var estimatedEntryBytes = CacheRecord.ComputeEstimatedBytes(key.Length, value.ByteLength);
      if (_maxMemoryBytes > 0 && estimatedEntryBytes > _maxMemoryBytes)
      {
         Interlocked.Increment(ref _rejections);
         return CreateSingleEntryMemoryLimitError(estimatedEntryBytes);
      }

      var shardIndex = GetShardIndex(key);
      var shard = _shards[shardIndex];
      var nowTicks = _clock.UtcTicks;
      var strictReject = _strictReject;

      var setResult = shard.SetPrimitive(
         key,
         value,
         stampedOptions,
         nowTicks,
         _recordExpirationCallback,
         strictReject ? _reserveStrictBudgetCallback : null,
         out var deltaEntries,
         out var deltaBytes);

      if (setResult.Failed)
      {
         if (setResult.Error.Code == CacheErrorCode.MemoryLimitExceeded)
         {
            Interlocked.Increment(ref _rejections);
         }

         return setResult.Error;
      }

      if (setResult.Success.IsStored)
      {
         CacheEngineMetrics.RecordSet();

         if (!strictReject)
         {
            ApplyEvictionBudgetUpdate(nowTicks, shardIndex, setResult.Success.Version, deltaEntries, deltaBytes);
         }
      }

      return setResult;
   }

   /// <inheritdoc />
   public Result<bool, CacheError> Delete(ReadOnlySpan<byte> key)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return CacheError.Create(CacheErrorCode.Disposed, "Cache engine has been disposed.");
      }

      if (!TryValidateKey(key, out var keyError))
      {
         return keyError;
      }

      var shard = GetShard(key);
      var nowTicks = _clock.UtcTicks;

      var removedLive = shard.Delete(key, nowTicks, out var removedBytes, out var wasExpired);
      if (removedBytes > 0)
      {
         Interlocked.Decrement(ref _entryCount);
         Interlocked.Add(ref _memoryBytes, -removedBytes);

         if (wasExpired)
         {
            CacheEngineMetrics.RecordExpirations(1);
         }
         else
         {
            CacheEngineMetrics.RecordDelete();
         }
      }

      return removedLive;
   }

   /// <inheritdoc />
   public Result<CacheDeleteResult, CacheError> DeleteIfVersion(ReadOnlySpan<byte> key, long expectedVersion)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return CacheError.Create(CacheErrorCode.Disposed, "Cache engine has been disposed.");
      }

      if (!TryValidateKey(key, out var keyError))
      {
         return keyError;
      }

      if (expectedVersion <= 0)
      {
         return CacheError.Create(CacheErrorCode.InvalidOperation, "ExpectedVersion must be greater than zero.");
      }

      var shard = GetShard(key);
      var nowTicks = _clock.UtcTicks;

      var result = shard.DeleteIfVersion(key, expectedVersion, nowTicks, out var removedBytes, out var wasExpired);
      if (removedBytes > 0)
      {
         Interlocked.Decrement(ref _entryCount);
         Interlocked.Add(ref _memoryBytes, -removedBytes);

         if (wasExpired)
         {
            CacheEngineMetrics.RecordExpirations(1);
         }
         else
         {
            CacheEngineMetrics.RecordDelete();
         }
      }

      return result;
   }

   /// <inheritdoc />
   public Result<CacheTouchResult, CacheError> Touch(
      ReadOnlySpan<byte> key,
      TimeSpan? timeToLive,
      TimeSpan? slidingExpiration = null)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return CacheError.Create(CacheErrorCode.Disposed, "Cache engine has been disposed.");
      }

      if (!TryValidateKey(key, out var keyError))
      {
         return keyError;
      }

      if (!TryValidateExpiration(timeToLive, slidingExpiration, out var ttlError))
      {
         return ttlError;
      }

      var shard = GetShard(key);
      var nowTicks = _clock.UtcTicks;

      shard.TryTouch(key, nowTicks, timeToLive, slidingExpiration, out var result, out var expiredBytes);
      if (expiredBytes > 0)
      {
         RecordSingleExpirationBudget(expiredBytes);
      }

      return result;
   }

   /// <inheritdoc />
   public Result<CacheIncrementResult, CacheError> Increment(
      ReadOnlySpan<byte> key,
      long delta = 1,
      TimeSpan? timeToLive = null)
   {
      var primitiveDelta = new CachePrimitiveValue(CacheValueKind.Int64, (ulong)delta, 0UL, sizeof(long));
      var added = AddNumber(key, primitiveDelta, timeToLive);
      if (added.Failed)
      {
         return added.Error;
      }

      return new CacheIncrementResult((long)added.Success.Value.Lo, added.Success.Version);
   }

   /// <inheritdoc />
   public Result<CacheNumberResult, CacheError> AddNumber(
      ReadOnlySpan<byte> key,
      CachePrimitiveValue delta,
      TimeSpan? timeToLive = null)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return CacheError.Create(CacheErrorCode.Disposed, "Cache engine has been disposed.");
      }

      if (!TryValidateKey(key, out var keyError))
      {
         return keyError;
      }

      if (!TryValidateExpiration(timeToLive, null, out var ttlError))
      {
         return ttlError;
      }

      if (!CachePrimitiveCodec.TryValidateNumericValue(delta, out var numericError))
      {
         return numericError;
      }

      if (delta.ByteLength > _maxValueLengthBytes)
      {
         Interlocked.Increment(ref _rejections);
         return CreateValueTooLargeError(delta.ByteLength);
      }

      var estimatedEntryBytes = CacheRecord.ComputeEstimatedBytes(key.Length, delta.ByteLength);
      if (_maxMemoryBytes > 0 && estimatedEntryBytes > _maxMemoryBytes)
      {
         Interlocked.Increment(ref _rejections);
         return CreateSingleEntryMemoryLimitError(estimatedEntryBytes);
      }

      var shardIndex = GetShardIndex(key);
      var shard = _shards[shardIndex];
      var nowTicks = _clock.UtcTicks;
      var strictReject = _strictReject;

      var addResult = shard.AddNumber(
         key,
         delta,
         timeToLive,
         nowTicks,
         _recordExpirationCallback,
         strictReject ? _reserveStrictBudgetCallback : null,
         out var deltaEntries,
         out var deltaBytes);

      if (addResult.Failed)
      {
         if (addResult.Error.Code == CacheErrorCode.MemoryLimitExceeded)
         {
            Interlocked.Increment(ref _rejections);
         }

         return addResult.Error;
      }

      CacheEngineMetrics.RecordSet();

      if (!strictReject)
      {
         ApplyEvictionBudgetUpdate(nowTicks, shardIndex, addResult.Success.Version, deltaEntries, deltaBytes);
      }

      return addResult;
   }
}
