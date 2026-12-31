using System.Diagnostics.Metrics;

namespace Beskar.Cache.Engine.Internal;

internal static class CacheEngineMetrics
{
   public static readonly Meter Meter = new("Beskar.Cache.Engine", "1.0.0");

   private static readonly Counter<long> HitsCounter = Meter.CreateCounter<long>(
      "beskar.cache.hits",
      unit: "{hit}",
      description: "Total cache read hits.");

   private static readonly Counter<long> MissesCounter = Meter.CreateCounter<long>(
      "beskar.cache.misses",
      unit: "{miss}",
      description: "Total cache read misses.");

   private static readonly Counter<long> SetsCounter = Meter.CreateCounter<long>(
      "beskar.cache.sets",
      unit: "{op}",
      description: "Total cache write operations.");

   private static readonly Counter<long> DeletesCounter = Meter.CreateCounter<long>(
      "beskar.cache.deletes",
      unit: "{op}",
      description: "Total cache delete operations.");

   private static readonly Counter<long> EvictionsCounter = Meter.CreateCounter<long>(
      "beskar.cache.evictions",
      unit: "{entry}",
      description: "Total cache SIEVE evictions.");

   private static readonly Counter<long> ExpirationsCounter = Meter.CreateCounter<long>(
      "beskar.cache.expirations",
      unit: "{entry}",
      description: "Total expired cache entries reclaimed.");

   public static void RecordHit()
   {
      if (HitsCounter.Enabled)
      {
         HitsCounter.Add(1);
      }
   }

   public static void RecordMiss()
   {
      if (MissesCounter.Enabled)
      {
         MissesCounter.Add(1);
      }
   }

   public static void RecordSet()
   {
      if (SetsCounter.Enabled)
      {
         SetsCounter.Add(1);
      }
   }

   public static void RecordDelete()
   {
      if (DeletesCounter.Enabled)
      {
         DeletesCounter.Add(1);
      }
   }

   public static void RecordEviction()
   {
      if (EvictionsCounter.Enabled)
      {
         EvictionsCounter.Add(1);
      }
   }

   public static void RecordExpirations(int count)
   {
      if (count > 0 && ExpirationsCounter.Enabled)
      {
         ExpirationsCounter.Add(count);
      }
   }
}
