using System.Net;
using Beskar.Memory.Results;
using Beskar.Networking.Abstractions.Enums;
using Beskar.Networking.Abstractions.Errors;
using Beskar.Networking.Abstractions.Interfaces;
using Beskar.Networking.Abstractions.Models;

namespace Beskar.Cache.ChaosSimulator;

internal sealed class ChaosNetworkClient : INetworkClient
{
   private readonly INetworkClient _inner;
   private readonly ChaosTransportOptions _options;
   private readonly ChaosTelemetry _telemetry;
   private ChaosNetworkSession? _activeSession;

   public ChaosNetworkClient(INetworkClient inner, ChaosTransportOptions options, ChaosTelemetry telemetry)
   {
      _inner = inner;
      _options = options;
      _telemetry = telemetry;
   }

   public TransportKind Transport => _inner.Transport;

   public bool IsConnected => _activeSession is not null && _inner.IsConnected;

   public NetworkClientStats Stats => _inner.Stats;

   public INetworkSession? Session => _activeSession;

   public EndPoint? LocalAddress => _inner.LocalAddress;

   public EndPoint? RemoteAddress => _inner.RemoteAddress;

   public async ValueTask<Result<INetworkSession, NetworkCodeError>> ConnectAsync(EndPoint endPoint, CancellationToken ct = default)
   {
      if (_options.ConnectFailureRate > 0 && Random.Shared.NextDouble() < _options.ConnectFailureRate)
      {
         return new NetworkCodeError(-100, "Chaos: simulated connect failure.");
      }

      if (_options.MaxConnectDelay > TimeSpan.Zero)
      {
         var delayMs = Random.Shared.Next(0, Math.Max(1, (int)_options.MaxConnectDelay.TotalMilliseconds));
         if (delayMs > 0)
         {
            await Task.Delay(delayMs, ct).ConfigureAwait(false);
         }
      }

      var result = await _inner.ConnectAsync(endPoint, ct).ConfigureAwait(false);
      if (result.Failed)
      {
         return result.Error;
      }

      var session = new ChaosNetworkSession(result.Success, _options, _telemetry);
      _activeSession = session;
      return session;
   }

   public async ValueTask DisconnectAsync(CancellationToken ct = default)
   {
      var session = Interlocked.Exchange(ref _activeSession, null);
      if (session is not null)
      {
         await session.DisposeAsync().ConfigureAwait(false);
      }

      await _inner.DisconnectAsync(ct).ConfigureAwait(false);
   }

   public async ValueTask DisposeAsync()
   {
      var session = Interlocked.Exchange(ref _activeSession, null);
      if (session is not null)
      {
         await session.DisposeAsync().ConfigureAwait(false);
      }

      await _inner.DisposeAsync().ConfigureAwait(false);
   }
}
