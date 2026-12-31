using System.Net;
using Beskar.Memory.Results;
using Beskar.Networking.Abstractions.Enums;
using Beskar.Networking.Abstractions.Errors;
using Beskar.Networking.Abstractions.Interfaces;
using Beskar.Networking.Abstractions.Models;

namespace Beskar.Cache.Tests.Support;

internal sealed class SlowDisposeNetworkSession : INetworkSession
{
   private readonly INetworkSession _inner;
   private readonly TaskCompletionSource _disposeEntered;
   private readonly TaskCompletionSource _releaseDispose;

   public SlowDisposeNetworkSession(
      INetworkSession inner,
      TaskCompletionSource disposeEntered,
      TaskCompletionSource releaseDispose)
   {
      _inner = inner;
      _disposeEntered = disposeEntered;
      _releaseDispose = releaseDispose;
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
      return ValueTask.FromResult<Result<INetworkStream, NetworkCodeError>>(new NetworkCodeError(-1, "Immediate close."));
   }

   public ValueTask<Result<INetworkStream, NetworkCodeError>> OpenStreamAsync(
      NetworkStreamDirection direction = NetworkStreamDirection.Bidirectional,
      CancellationToken ct = default)
   {
      return _inner.OpenStreamAsync(direction, ct);
   }

   public async ValueTask DisposeAsync()
   {
      _disposeEntered.TrySetResult();
      await _releaseDispose.Task.ConfigureAwait(false);
      await _inner.DisposeAsync().ConfigureAwait(false);
   }
}
