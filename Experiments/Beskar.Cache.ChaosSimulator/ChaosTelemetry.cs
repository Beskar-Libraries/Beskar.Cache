using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using Beskar.Networking.Abstractions.Telemetry;

namespace Beskar.Cache.ChaosSimulator;

internal sealed class ChaosTelemetry : IDisposable
{
   private readonly MeterListener _meterListener = new();
   private readonly ConcurrentDictionary<string, long> _counters = new(StringComparer.Ordinal);
   private readonly ConcurrentDictionary<string, long> _gauges = new(StringComparer.Ordinal);
   private readonly ConcurrentDictionary<string, long> _unexpectedErrorCodes = new(StringComparer.Ordinal);

   private long _opsSucceeded;
   private long _opsExpectedError;
   private long _opsUnexpectedError;
   private long _integrityChecksPassed;
   private long _dataIntegrityMismatches;
   private long _clientConnectionsCreated;
   private long _clientConnectionsDisposed;
   private long _abruptSessionKills;
   private long _slowlorisRejected;
   private long _hostileFramesSent;
   private long _authFailuresTriggered;
   private long _cancellationsTriggered;
   private long _evictionThrashWrites;
   private long _tieredOpsSucceeded;
   private long _unhandledExceptions;

   public ChaosTelemetry()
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

   public long OpsSucceeded => Volatile.Read(ref _opsSucceeded);

   public long OpsExpectedError => Volatile.Read(ref _opsExpectedError);

   public long OpsUnexpectedError => Volatile.Read(ref _opsUnexpectedError);

   public long IntegrityChecksPassed => Volatile.Read(ref _integrityChecksPassed);

   public long DataIntegrityMismatches => Volatile.Read(ref _dataIntegrityMismatches);

   public long ClientConnectionsCreated => Volatile.Read(ref _clientConnectionsCreated);

   public long ClientConnectionsDisposed => Volatile.Read(ref _clientConnectionsDisposed);

   public long AbruptSessionKills => Volatile.Read(ref _abruptSessionKills);

   public long SlowlorisRejected => Volatile.Read(ref _slowlorisRejected);

   public long HostileFramesSent => Volatile.Read(ref _hostileFramesSent);

   public long AuthFailuresTriggered => Volatile.Read(ref _authFailuresTriggered);

   public long CancellationsTriggered => Volatile.Read(ref _cancellationsTriggered);

   public long EvictionThrashWrites => Volatile.Read(ref _evictionThrashWrites);

   public long TieredOpsSucceeded => Volatile.Read(ref _tieredOpsSucceeded);

   public long UnhandledExceptions => Volatile.Read(ref _unhandledExceptions);

   public void RecordOpSuccess() => Interlocked.Increment(ref _opsSucceeded);

   public void RecordExpectedError() => Interlocked.Increment(ref _opsExpectedError);

   public void RecordUnexpectedError(string codeName)
   {
      Interlocked.Increment(ref _opsUnexpectedError);
      _unexpectedErrorCodes.AddOrUpdate(codeName, 1L, static (_, prev) => prev + 1L);
   }

   public string FormatUnexpectedErrorBreakdown()
   {
      if (_unexpectedErrorCodes.IsEmpty)
      {
         return "none";
      }

      return string.Join(
         ", ",
         _unexpectedErrorCodes.Select(static kv => string.Create(CultureInfo.InvariantCulture, $"{kv.Key}={kv.Value}")));
   }

   public void RecordIntegrityPass() => Interlocked.Increment(ref _integrityChecksPassed);

   public void RecordIntegrityMismatch() => Interlocked.Increment(ref _dataIntegrityMismatches);

   public void RecordClientCreated() => Interlocked.Increment(ref _clientConnectionsCreated);

   public void RecordClientDisposed() => Interlocked.Increment(ref _clientConnectionsDisposed);

   public void RecordAbruptSessionKill() => Interlocked.Increment(ref _abruptSessionKills);

   public void RecordSlowlorisRejected() => Interlocked.Increment(ref _slowlorisRejected);

   public void RecordHostileFrameSent() => Interlocked.Increment(ref _hostileFramesSent);

   public void RecordAuthFailureTriggered() => Interlocked.Increment(ref _authFailuresTriggered);

   public void RecordCancellationTriggered() => Interlocked.Increment(ref _cancellationsTriggered);

   public void RecordEvictionThrashWrite() => Interlocked.Increment(ref _evictionThrashWrites);

   public void RecordTieredOpSuccess() => Interlocked.Increment(ref _tieredOpsSucceeded);

   public void RecordUnhandledException() => Interlocked.Increment(ref _unhandledExceptions);

   public long GetCounter(string name) => _counters.GetValueOrDefault(name, 0);

   public long GetGauge(string name) => _gauges.GetValueOrDefault(name, 0);

   public void Dispose()
   {
      _meterListener.Dispose();
   }
}
