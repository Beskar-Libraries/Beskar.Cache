namespace Beskar.Cache.ThroughputExperiment;

internal sealed class LatencyHistogram
{
   private static readonly int[] UpperBoundsUs =
   [
      10, 25, 50, 100, 200, 350, 500, 750, 1_000,
      1_500, 2_500, 5_000, 10_000, 25_000, 50_000, 100_000, 500_000
   ];

   private readonly long[] _buckets = new long[UpperBoundsUs.Length + 1];
   private long _count;
   private long _maxUs;

   public void RecordMicroseconds(double microseconds)
   {
      var us = (long)Math.Max(0, microseconds);
      var bucketIndex = UpperBoundsUs.Length;

      for (var i = 0; i < UpperBoundsUs.Length; i++)
      {
         if (us <= UpperBoundsUs[i])
         {
            bucketIndex = i;
            break;
         }
      }

      Interlocked.Increment(ref _buckets[bucketIndex]);
      Interlocked.Increment(ref _count);

      long currentMax;
      while (us > (currentMax = Volatile.Read(ref _maxUs)))
      {
         if (Interlocked.CompareExchange(ref _maxUs, us, currentMax) == currentMax)
         {
            break;
         }
      }
   }

   public void Reset()
   {
      Array.Clear(_buckets);
      Interlocked.Exchange(ref _count, 0);
      Interlocked.Exchange(ref _maxUs, 0);
   }

   public long MaxMicroseconds => Volatile.Read(ref _maxUs);

   public long GetPercentileMicroseconds(double percentile)
   {
      var total = Volatile.Read(ref _count);
      if (total == 0)
      {
         return 0;
      }

      var target = (long)Math.Ceiling(total * percentile);
      long cumulative = 0;

      for (var i = 0; i < UpperBoundsUs.Length; i++)
      {
         cumulative += Volatile.Read(ref _buckets[i]);
         if (cumulative >= target)
         {
            return UpperBoundsUs[i];
         }
      }

      return Volatile.Read(ref _maxUs);
   }
}
