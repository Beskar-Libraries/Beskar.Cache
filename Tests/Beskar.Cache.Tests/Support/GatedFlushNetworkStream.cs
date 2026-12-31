using System.IO.Pipelines;
using Beskar.Networking.Abstractions.Enums;
using Beskar.Networking.Abstractions.Interfaces;
using Beskar.Networking.Abstractions.Models;
using Beskar.Networking.Abstractions.Threading;

namespace Beskar.Cache.Tests.Support;

internal sealed class GatedFlushNetworkStream : INetworkStream
{
   private readonly INetworkStream _inner;

   public GatedFlushNetworkStream(INetworkStream inner, Func<int, CancellationToken, ValueTask>? onBeforeFlush)
   {
      _inner = inner;
      Transport = new GatedFlushDuplexPipe(inner.Transport, onBeforeFlush);
   }

   public long StreamId => _inner.StreamId;

   public INetworkSession Session => _inner.Session;

   public NetworkStreamDirection Direction => _inner.Direction;

   public IDuplexPipe Transport { get; }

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

   public ValueTask DisposeAsync()
   {
      return _inner.DisposeAsync();
   }
}
