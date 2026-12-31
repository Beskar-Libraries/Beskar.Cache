using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Beskar.Networking.Abstractions.Telemetry;

namespace Beskar.Cache.ThroughputExperiment;

internal sealed class ThroughputTelemetry : IDisposable
{
   private readonly MeterListener _meterListener = new();
   private readonly ConcurrentDictionary<string, long> _counters = new(StringComparer.Ordinal);
   private readonly ConcurrentDictionary<string, long> _gauges = new(StringComparer.Ordinal);

   private long _totalOps;
   private long _getOps;
   private long _setOps;
   private long _mathOps;
   private long _batchCalls;
   private long _batchItems;
   private long _primitiveOps;
   private long _stringOps;
   private long _bytesOps;
   private long _jsonOps;
   private long _errors;
   private long _integrityMismatches;

   public ThroughputTelemetry()
   {
      _meterListener.InstrumentPublished = (instrument, listener) =>
      {
         if (instrument.Meter.Name is TransportMetrics.MeterName
            or "Beskar.Cache.Server"
            or "Beskar.Cache.Client"
            or "Beskar.Cache.Engine")
         {
            listener.EnableMeasurementEvents(instrument);
         }
      };

      _meterListener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
      {
         if (instrument is UpDownCounter<long>)
         {
            _gauges.AddOrUpdate(instrument.Name, static (_, delta) => delta, static (_, prev, delta) => prev + delta, measurement);
         }
         else if (instrument is Counter<long>)
         {
            _counters.AddOrUpdate(instrument.Name, static (_, delta) => delta, static (_, prev, delta) => prev + delta, measurement);
         }
      });

      _meterListener.Start();
   }

   public LatencyHistogram WaveLatency { get; } = new();

   public long TotalOps => Volatile.Read(ref _totalOps);

   public long GetOps => Volatile.Read(ref _getOps);

   public long SetOps => Volatile.Read(ref _setOps);

   public long MathOps => Volatile.Read(ref _mathOps);

   public long BatchCalls => Volatile.Read(ref _batchCalls);

   public long BatchItems => Volatile.Read(ref _batchItems);

   public long PrimitiveOps => Volatile.Read(ref _primitiveOps);

   public long StringOps => Volatile.Read(ref _stringOps);

   public long BytesOps => Volatile.Read(ref _bytesOps);

   public long JsonOps => Volatile.Read(ref _jsonOps);

   public long Errors => Volatile.Read(ref _errors);

   public long IntegrityMismatches => Volatile.Read(ref _integrityMismatches);

   public void ResetCounters()
   {
      Interlocked.Exchange(ref _totalOps, 0);
      Interlocked.Exchange(ref _getOps, 0);
      Interlocked.Exchange(ref _setOps, 0);
      Interlocked.Exchange(ref _mathOps, 0);
      Interlocked.Exchange(ref _batchCalls, 0);
      Interlocked.Exchange(ref _batchItems, 0);
      Interlocked.Exchange(ref _primitiveOps, 0);
      Interlocked.Exchange(ref _stringOps, 0);
      Interlocked.Exchange(ref _bytesOps, 0);
      Interlocked.Exchange(ref _jsonOps, 0);
      Interlocked.Exchange(ref _errors, 0);
      Interlocked.Exchange(ref _integrityMismatches, 0);
      WaveLatency.Reset();
   }

   public void RecordPrimitiveGet()
   {
      Interlocked.Increment(ref _totalOps);
      Interlocked.Increment(ref _getOps);
      Interlocked.Increment(ref _primitiveOps);
   }

   public void RecordPrimitiveSet()
   {
      Interlocked.Increment(ref _totalOps);
      Interlocked.Increment(ref _setOps);
      Interlocked.Increment(ref _primitiveOps);
   }

   public void RecordStringGet()
   {
      Interlocked.Increment(ref _totalOps);
      Interlocked.Increment(ref _getOps);
      Interlocked.Increment(ref _stringOps);
   }

   public void RecordStringSet()
   {
      Interlocked.Increment(ref _totalOps);
      Interlocked.Increment(ref _setOps);
      Interlocked.Increment(ref _stringOps);
   }

   public void RecordBytesGet()
   {
      Interlocked.Increment(ref _totalOps);
      Interlocked.Increment(ref _getOps);
      Interlocked.Increment(ref _bytesOps);
   }

   public void RecordBytesSet()
   {
      Interlocked.Increment(ref _totalOps);
      Interlocked.Increment(ref _setOps);
      Interlocked.Increment(ref _bytesOps);
   }

   public void RecordJsonGet()
   {
      Interlocked.Increment(ref _totalOps);
      Interlocked.Increment(ref _getOps);
      Interlocked.Increment(ref _jsonOps);
   }

   public void RecordJsonSet()
   {
      Interlocked.Increment(ref _totalOps);
      Interlocked.Increment(ref _setOps);
      Interlocked.Increment(ref _jsonOps);
   }

   public void RecordMath()
   {
      Interlocked.Increment(ref _totalOps);
      Interlocked.Increment(ref _mathOps);
      Interlocked.Increment(ref _primitiveOps);
   }

   public void RecordBatch(int items)
   {
      Interlocked.Increment(ref _totalOps);
      Interlocked.Increment(ref _batchCalls);
      Interlocked.Add(ref _batchItems, items);
   }

   public void RecordError() => Interlocked.Increment(ref _errors);

   public void RecordMismatch() => Interlocked.Increment(ref _integrityMismatches);

   public long GetCounter(string name) => _counters.GetValueOrDefault(name, 0);

   public long GetGauge(string name) => _gauges.GetValueOrDefault(name, 0);

   public void Dispose()
   {
      _meterListener.Dispose();
   }
}
