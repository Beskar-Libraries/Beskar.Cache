using System.Net;
using Beskar.Memory.Results;
using Beskar.Networking.Abstractions.Enums;
using Beskar.Networking.Abstractions.Errors;
using Beskar.Networking.Abstractions.Interfaces;
using Beskar.Networking.Abstractions.Models;

namespace Beskar.Cache.Tests.Support;

internal sealed class AuditTestNetworkListener : INetworkListener
{
   private readonly INetworkListener _inner;
   private readonly TaskCompletionSource? _bindEntered;
   private readonly TaskCompletionSource? _releaseBind;
   private readonly Func<INetworkSession, INetworkSession>? _wrapSession;
   private readonly bool _throwOnDispose;

   public AuditTestNetworkListener(
      INetworkListener inner,
      TaskCompletionSource? bindEntered = null,
      TaskCompletionSource? releaseBind = null,
      Func<INetworkSession, INetworkSession>? wrapSession = null,
      bool throwOnDispose = false)
   {
      _inner = inner;
      _bindEntered = bindEntered;
      _releaseBind = releaseBind;
      _wrapSession = wrapSession;
      _throwOnDispose = throwOnDispose;
   }

   public int UnbindCallCount { get; private set; }

   public EndPoint LocalAddress => _inner.LocalAddress;

   public bool IsBound => _inner.IsBound;

   public TransportKind Transport => _inner.Transport;

   public NetworkListenerStats Stats => _inner.Stats;

   public async ValueTask<VoidResult<NetworkCodeError>> BindAsync(CancellationToken ct = default)
   {
      var result = await _inner.BindAsync(ct).ConfigureAwait(false);
      if (_bindEntered is not null)
      {
         _bindEntered.TrySetResult();
      }

      if (_releaseBind is not null)
      {
         await _releaseBind.Task.ConfigureAwait(false);
      }

      return result;
   }

   public ValueTask<VoidResult<NetworkCodeError>> UnbindAsync(CancellationToken ct = default)
   {
      UnbindCallCount++;
      return _inner.UnbindAsync(ct);
   }

   public async ValueTask<Result<INetworkSession, NetworkCodeError>> AcceptSessionAsync(CancellationToken ct = default)
   {
      var result = await _inner.AcceptSessionAsync(ct).ConfigureAwait(false);
      if (result.Failed || _wrapSession is null)
      {
         return result;
      }

      return new Result<INetworkSession, NetworkCodeError>(_wrapSession(result.Success));
   }

   public async ValueTask DisposeAsync()
   {
      await _inner.DisposeAsync().ConfigureAwait(false);
      if (_throwOnDispose)
      {
         throw new InvalidOperationException("Simulated listener dispose failure.");
      }
   }
}
