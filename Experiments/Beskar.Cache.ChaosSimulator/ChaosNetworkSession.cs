using System.Net;
using Beskar.Memory.Results;
using Beskar.Networking.Abstractions.Enums;
using Beskar.Networking.Abstractions.Errors;
using Beskar.Networking.Abstractions.Interfaces;
using Beskar.Networking.Abstractions.Models;

namespace Beskar.Cache.ChaosSimulator;

internal sealed class ChaosNetworkSession : INetworkSession
{
   private readonly INetworkSession _inner;
   private readonly ChaosTransportOptions _options;
   private readonly ChaosTelemetry _telemetry;
   private readonly CancellationTokenSource _sessionClosedCts = new();
   private readonly CancellationTokenRegistration _innerClosedReg;
   private readonly List<ChaosNetworkStream> _streams = [];
   private readonly Lock _lock = new();
   private int _disposed;

   public ChaosNetworkSession(INetworkSession inner, ChaosTransportOptions options, ChaosTelemetry telemetry)
   {
      _inner = inner;
      _options = options;
      _telemetry = telemetry;
      _innerClosedReg = _inner.SessionClosedToken.Register(static state =>
      {
         if (state is CancellationTokenSource cts)
         {
            try
            {
               cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
               // ignored
            }
         }
      }, _sessionClosedCts);

      if (_options.SessionAbruptKillRate > 0 && Random.Shared.NextDouble() < _options.SessionAbruptKillRate)
      {
         var minMs = Math.Max(80, (int)_options.SessionLifetimeMin.TotalMilliseconds);
         var maxMs = Math.Max(minMs + 50, (int)_options.SessionLifetimeMax.TotalMilliseconds);
         var lifetimeMs = Random.Shared.Next(minMs, maxMs);
         _ = ScheduleAbruptKillAsync(lifetimeMs);
      }
   }

   public Guid Id => _inner.Id;

   public EndPoint RemoteAddress => _inner.RemoteAddress;

   public EndPoint LocalAddress => _inner.LocalAddress;

   public bool IsSupportingMultiplexing => _inner.IsSupportingMultiplexing;

   public bool IsSupportingUnidirectional => _inner.IsSupportingUnidirectional;

   public CancellationToken SessionClosedToken => _sessionClosedCts.Token;

   public INetworkPropertyStore Properties => _inner.Properties;

   public NetworkStats Stats => _inner.Stats;

   public DateTimeOffset CreatedAt => _inner.CreatedAt;

   public TransportKind Transport => _inner.Transport;

   public NetworkSecurityInfo SecurityInfo => _inner.SecurityInfo;

   public NetworkSessionStats SessionStats => _inner.SessionStats;

   public IReadOnlyCollection<INetworkStream> ActiveStreams
   {
      get
      {
         lock (_lock)
         {
            return [.. _streams];
         }
      }
   }

   public async ValueTask<Result<INetworkStream, NetworkCodeError>> AcceptStreamAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return new NetworkCodeError(-201, "Chaos session disposed.");
      }

      using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _sessionClosedCts.Token);
      var result = await _inner.AcceptStreamAsync(linked.Token).ConfigureAwait(false);
      if (result.Failed)
      {
         return result.Error;
      }

      var stream = new ChaosNetworkStream(result.Success, this, _options);
      lock (_lock)
      {
         _streams.Add(stream);
      }

      return stream;
   }

   public async ValueTask<Result<INetworkStream, NetworkCodeError>> OpenStreamAsync(
      NetworkStreamDirection direction = NetworkStreamDirection.Bidirectional,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return new NetworkCodeError(-201, "Chaos session disposed.");
      }

      if (_options.StreamOpenFailureRate > 0 && Random.Shared.NextDouble() < _options.StreamOpenFailureRate)
      {
         return new NetworkCodeError(-200, "Chaos: simulated stream open failure.");
      }

      using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _sessionClosedCts.Token);
      var result = await _inner.OpenStreamAsync(direction, linked.Token).ConfigureAwait(false);
      if (result.Failed)
      {
         return result.Error;
      }

      var stream = new ChaosNetworkStream(result.Success, this, _options);
      lock (_lock)
      {
         _streams.Add(stream);
      }

      return stream;
   }

   public async ValueTask DisposeAsync()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      _innerClosedReg.Dispose();

      try
      {
         await _sessionClosedCts.CancelAsync().ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }

      List<ChaosNetworkStream> toDispose;
      lock (_lock)
      {
         toDispose = [.. _streams];
         _streams.Clear();
      }

      for (var i = 0; i < toDispose.Count; i++)
      {
         try
         {
            await toDispose[i].DisposeAsync().ConfigureAwait(false);
         }
         catch
         {
            // ignored
         }
      }

      try
      {
         await _inner.DisposeAsync().ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }

      _sessionClosedCts.Dispose();
   }

   private async Task ScheduleAbruptKillAsync(int lifetimeMs)
   {
      try
      {
         await Task.Delay(lifetimeMs, _sessionClosedCts.Token).ConfigureAwait(false);
      }
      catch
      {
         return;
      }

      if (Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      _telemetry.RecordAbruptSessionKill();
      await DisposeAsync().ConfigureAwait(false);
   }
}
