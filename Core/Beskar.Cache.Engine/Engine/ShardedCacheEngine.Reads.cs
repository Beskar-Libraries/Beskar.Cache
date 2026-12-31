using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Internal;
using Beskar.Memory.Results;

namespace Beskar.Cache.Engine.Engine;

public sealed partial class ShardedCacheEngine
{
   /// <inheritdoc />
   public Result<CacheGetResult, CacheError> Get(ReadOnlySpan<byte> key)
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

      var found = shard.TryGet(key, nowTicks, out var result, out var expiredBytes);
      if (expiredBytes > 0)
      {
         RecordSingleExpirationBudget(expiredBytes);
      }

      if (found)
      {
         RecordHitCounter();
         CacheEngineMetrics.RecordHit();
      }
      else
      {
         RecordMissCounter();
         CacheEngineMetrics.RecordMiss();
      }

      return result;
   }

   /// <summary>
   /// Reads a zero-allocation entry snapshot carrying inline primitives directly on the stack for transport serialization.
   /// </summary>
   public Result<CacheEntrySnapshot, CacheError> GetSnapshot(ReadOnlySpan<byte> key)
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

      var found = shard.TryGetSnapshot(key, nowTicks, out var result, out var expiredBytes);
      if (expiredBytes > 0)
      {
         RecordSingleExpirationBudget(expiredBytes);
      }

      if (found)
      {
         RecordHitCounter();
         CacheEngineMetrics.RecordHit();
      }
      else
      {
         RecordMissCounter();
         CacheEngineMetrics.RecordMiss();
      }

      return result;
   }

   /// <inheritdoc />
   public Result<CachePrimitiveGetResult, CacheError> GetPrimitive(ReadOnlySpan<byte> key)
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

      var result = shard.GetPrimitive(key, nowTicks, out var expiredBytes);
      if (expiredBytes > 0)
      {
         RecordSingleExpirationBudget(expiredBytes);
      }

      if (result.HasValue)
      {
         if (result.Success.Found)
         {
            RecordHitCounter();
            CacheEngineMetrics.RecordHit();
         }
         else
         {
            RecordMissCounter();
            CacheEngineMetrics.RecordMiss();
         }
      }

      return result;
   }

   /// <inheritdoc />
   public Result<CacheExistsResult, CacheError> Exists(ReadOnlySpan<byte> key)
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

      shard.TryExists(key, nowTicks, out var result, out var expiredBytes);
      if (expiredBytes > 0)
      {
         RecordSingleExpirationBudget(expiredBytes);
      }

      return result;
   }
}
