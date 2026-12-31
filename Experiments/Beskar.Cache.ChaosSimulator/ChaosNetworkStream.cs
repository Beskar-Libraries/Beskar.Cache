using System.IO.Pipelines;
using Beskar.Networking.Abstractions.Enums;
using Beskar.Networking.Abstractions.Interfaces;
using Beskar.Networking.Abstractions.Models;
using Beskar.Networking.Abstractions.Threading;

namespace Beskar.Cache.ChaosSimulator;

internal sealed class ChaosNetworkStream : INetworkStream
{
   private readonly INetworkStream _inner;
   private readonly ChaosNetworkSession _session;
   private readonly ChaosDuplexPipe _chaosPipe;

   public ChaosNetworkStream(INetworkStream inner, ChaosNetworkSession session, ChaosTransportOptions options)
   {
      _inner = inner;
      _session = session;
      _chaosPipe = new ChaosDuplexPipe(inner.Transport, options);
   }

   public long StreamId => _inner.StreamId;

   public INetworkSession Session => _session;

   public NetworkStreamDirection Direction => _inner.Direction;

   public IDuplexPipe Transport => _chaosPipe;

   public DateTimeOffset CreatedAt => _inner.CreatedAt;

   public NetworkStats Stats
   {
      get => _inner.Stats;
      set => _inner.Stats = value;
   }

   public ValueTask<LockReleaser> AcquireWriterLock(CancellationToken cancellationToken = default)
   {
      return _inner.AcquireWriterLock(cancellationToken);
   }

   public async ValueTask DisposeAsync()
   {
      await _chaosPipe.DisposeAsync().ConfigureAwait(false);
      await _inner.DisposeAsync().ConfigureAwait(false);
   }
}
