using System.Net;
using Beskar.Memory.Results;
using Beskar.Networking.Abstractions.Enums;
using Beskar.Networking.Abstractions.Errors;
using Beskar.Networking.Abstractions.Interfaces;
using Beskar.Networking.Abstractions.Models;

namespace Beskar.Cache.Tests.Support;

internal sealed class GatedFlushNetworkClient : INetworkClient
{
   private readonly INetworkClient _inner;
   private readonly Func<int, CancellationToken, ValueTask>? _onBeforeFlush;

   public GatedFlushNetworkClient(INetworkClient inner, Func<int, CancellationToken, ValueTask>? onBeforeFlush)
   {
      _inner = inner;
      _onBeforeFlush = onBeforeFlush;
   }

   public TransportKind Transport => _inner.Transport;

   public bool IsConnected => _inner.IsConnected;

   public NetworkClientStats Stats => _inner.Stats;

   public INetworkSession? Session => _inner.Session;

   public EndPoint? LocalAddress => _inner.LocalAddress;

   public EndPoint? RemoteAddress => _inner.RemoteAddress;

   public async ValueTask<Result<INetworkSession, NetworkCodeError>> ConnectAsync(EndPoint endPoint, CancellationToken ct = default)
   {
      var res = await _inner.ConnectAsync(endPoint, ct).ConfigureAwait(false);
      if (res.Failed)
      {
         return res.Error;
      }

      return new GatedFlushNetworkSession(res.Success, _onBeforeFlush);
   }

   public ValueTask DisconnectAsync(CancellationToken ct = default)
   {
      return _inner.DisconnectAsync(ct);
   }

   public ValueTask DisposeAsync()
   {
      return _inner.DisposeAsync();
   }
}
