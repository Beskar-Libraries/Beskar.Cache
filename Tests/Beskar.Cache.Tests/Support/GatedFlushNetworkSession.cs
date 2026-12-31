using System.Net;
using Beskar.Memory.Results;
using Beskar.Networking.Abstractions.Enums;
using Beskar.Networking.Abstractions.Errors;
using Beskar.Networking.Abstractions.Interfaces;
using Beskar.Networking.Abstractions.Models;

namespace Beskar.Cache.Tests.Support;

internal sealed class GatedFlushNetworkSession : INetworkSession
{
   private readonly INetworkSession _inner;
   private readonly Func<int, CancellationToken, ValueTask>? _onBeforeFlush;

   public GatedFlushNetworkSession(INetworkSession inner, Func<int, CancellationToken, ValueTask>? onBeforeFlush)
   {
      _inner = inner;
      _onBeforeFlush = onBeforeFlush;
   }

   public Guid Id => _inner.Id;

   public EndPoint RemoteAddress => _inner.RemoteAddress;

   public EndPoint LocalAddress => _inner.LocalAddress;

   public bool IsSupportingMultiplexing => _inner.IsSupportingMultiplexing;

   public bool IsSupportingUnidirectional => _inner.IsSupportingUnidirectional;

   public CancellationToken SessionClosedToken => _inner.SessionClosedToken;

   public INetworkPropertyStore Properties => _inner.Properties;

   public NetworkStats Stats => _inner.Stats;

   public DateTimeOffset CreatedAt => _inner.CreatedAt;

   public TransportKind Transport => _inner.Transport;

   public NetworkSecurityInfo SecurityInfo => _inner.SecurityInfo;

   public NetworkSessionStats SessionStats => _inner.SessionStats;

   public IReadOnlyCollection<INetworkStream> ActiveStreams => _inner.ActiveStreams;

   public ValueTask<Result<INetworkStream, NetworkCodeError>> AcceptStreamAsync(CancellationToken ct = default)
   {
      return _inner.AcceptStreamAsync(ct);
   }

   public async ValueTask<Result<INetworkStream, NetworkCodeError>> OpenStreamAsync(
      NetworkStreamDirection direction = NetworkStreamDirection.Bidirectional,
      CancellationToken ct = default)
   {
      var res = await _inner.OpenStreamAsync(direction, ct).ConfigureAwait(false);
      if (res.Failed)
      {
         return res.Error;
      }

      return new GatedFlushNetworkStream(res.Success, _onBeforeFlush);
   }

   public ValueTask DisposeAsync()
   {
      return _inner.DisposeAsync();
   }
}
