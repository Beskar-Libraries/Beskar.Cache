using System.Runtime.CompilerServices;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;

namespace Beskar.Cache.Engine.Internal;

internal sealed class CacheRecord
{
   public const int FixedOverheadBytes = 104;

   private long _expiresAtUtcTicks;
   private byte _visited;

   public byte[] Key { get; }

   public byte[] Value { get; set; }

   public CacheValueKind ValueKind { get; set; }

   public ulong InlineLo { get; set; }

   public ulong InlineHi { get; set; }

   public byte InlineLength { get; set; }

   public bool IsInline { get; set; }

   public long Version { get; set; }

   public long ExpiresAtUtcTicks
   {
      [MethodImpl(MethodImplOptions.AggressiveInlining)]
      get => Volatile.Read(ref _expiresAtUtcTicks);

      [MethodImpl(MethodImplOptions.AggressiveInlining)]
      set => Volatile.Write(ref _expiresAtUtcTicks, value);
   }

   public long SlidingIntervalTicks { get; set; }

   public long AbsoluteLimitUtcTicks { get; set; }

   public int EstimatedBytes { get; set; }

   public bool IsVisited
   {
      [MethodImpl(MethodImplOptions.AggressiveInlining)]
      get => Volatile.Read(ref _visited) != 0;
   }

   public CacheRecord? Previous { get; set; }

   public CacheRecord? Next { get; set; }

   public CacheRecord(byte[] key, byte[] value, CacheValueKind valueKind, long version)
   {
      Key = key;
      Value = value;
      ValueKind = valueKind;
      IsInline = false;
      Version = version;
      EstimatedBytes = ComputeEstimatedBytes(key.Length, value.Length);
   }

   public CacheRecord(byte[] key, CachePrimitiveValue primitive, long version)
   {
      Key = key;
      Value = [];
      ValueKind = primitive.Kind;
      InlineLo = primitive.Lo;
      InlineHi = primitive.Hi;
      InlineLength = primitive.ByteLength;
      IsInline = true;
      Version = version;
      EstimatedBytes = ComputeEstimatedBytes(key.Length, primitive.ByteLength);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static int ComputeEstimatedBytes(int keyLength, int valueLength)
   {
      return FixedOverheadBytes + keyLength + valueLength;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public bool IsExpired(long nowUtcTicks)
   {
      var expiresAt = Volatile.Read(ref _expiresAtUtcTicks);
      return expiresAt > 0 && nowUtcTicks >= expiresAt;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public void MarkVisited()
   {
      if (Volatile.Read(ref _visited) == 0)
      {
         Volatile.Write(ref _visited, 1);
      }
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public void ClearVisited()
   {
      if (Volatile.Read(ref _visited) != 0)
      {
         Volatile.Write(ref _visited, 0);
      }
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public ReadOnlyMemory<byte> SnapshotPayload()
   {
      if (!IsInline)
      {
         return Value;
      }

      return new CachePrimitiveValue(ValueKind, InlineLo, InlineHi, InlineLength).ToByteArray();
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public bool TrySnapshotPrimitive(out CachePrimitiveValue primitive)
   {
      if (IsInline)
      {
         primitive = new CachePrimitiveValue(ValueKind, InlineLo, InlineHi, InlineLength);
         return true;
      }

      if (Value.Length <= CachePrimitiveValue.MaxInlineBytes)
      {
         primitive = CachePrimitiveValue.FromSpan(ValueKind, Value);
         return true;
      }

      primitive = default;
      return false;
   }

   public void UpdateBytes(byte[] value, CacheValueKind kind, long version, int estimatedBytes)
   {
      Value = value;
      ValueKind = kind;
      InlineLo = 0;
      InlineHi = 0;
      InlineLength = 0;
      IsInline = false;
      Version = version;
      EstimatedBytes = estimatedBytes;
   }

   public void UpdatePrimitive(CachePrimitiveValue primitive, long version, int estimatedBytes)
   {
      Value = [];
      ValueKind = primitive.Kind;
      InlineLo = primitive.Lo;
      InlineHi = primitive.Hi;
      InlineLength = primitive.ByteLength;
      IsInline = true;
      Version = version;
      EstimatedBytes = estimatedBytes;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public long RefreshSliding(long nowUtcTicks)
   {
      var sliding = SlidingIntervalTicks;
      if (sliding <= 0)
      {
         return Volatile.Read(ref _expiresAtUtcTicks);
      }

      return RefreshSlidingSlow(nowUtcTicks, sliding);
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private long RefreshSlidingSlow(long nowUtcTicks, long slidingIntervalTicks)
   {
      var nextExpiry = SafeAddTicks(nowUtcTicks, slidingIntervalTicks);
      var absoluteLimit = AbsoluteLimitUtcTicks;
      if (absoluteLimit > 0 && nextExpiry > absoluteLimit)
      {
         nextExpiry = absoluteLimit;
      }

      while (true)
      {
         var current = Volatile.Read(ref _expiresAtUtcTicks);
         if (current >= nextExpiry)
         {
            return current;
         }

         if (Interlocked.CompareExchange(ref _expiresAtUtcTicks, nextExpiry, current) == current)
         {
            return nextExpiry;
         }
      }
   }

   public void ApplyExpiration(long nowUtcTicks, TimeSpan? timeToLive, TimeSpan? slidingExpiration)
   {
      var absoluteLimit = timeToLive.HasValue
         ? SafeAddTicks(nowUtcTicks, timeToLive.Value.Ticks)
         : 0L;
      var slidingTicks = slidingExpiration.HasValue
         ? slidingExpiration.Value.Ticks
         : 0L;

      AbsoluteLimitUtcTicks = absoluteLimit;
      SlidingIntervalTicks = slidingTicks;

      if (slidingTicks > 0)
      {
         var slidingLimit = SafeAddTicks(nowUtcTicks, slidingTicks);
         ExpiresAtUtcTicks = absoluteLimit > 0 && absoluteLimit < slidingLimit
            ? absoluteLimit
            : slidingLimit;
      }
      else
      {
         ExpiresAtUtcTicks = absoluteLimit;
      }
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static long SafeAddTicks(long baseTicks, long deltaTicks)
   {
      var maxTicks = DateTimeOffset.MaxValue.UtcTicks;
      return deltaTicks >= maxTicks - baseTicks ? maxTicks : baseTicks + deltaTicks;
   }
}
