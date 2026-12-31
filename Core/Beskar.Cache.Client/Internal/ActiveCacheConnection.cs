using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Networking.Abstractions.Interfaces;
using Beskar.Networking.Transports.Memory;

namespace Beskar.Cache.Client.Internal;

internal sealed class ActiveCacheConnection : IThreadPoolWorkItem, IAsyncDisposable
{
   private readonly Action<RentedFrameWriter> _returnFrameWriter;
   private readonly Action<ActiveCacheConnection> _executeScheduledDrain;
   private readonly CancellationToken _sessionClosedToken;

   private int _inFlightCount;
   private int _closed;

   public int WriterState;

   public ActiveCacheConnection(
      ConnectionLane lane,
      INetworkClient networkClient,
      INetworkSession session,
      INetworkStream stream,
      int maxFrameBodyBytes,
      int maxWriteBatchSize,
      Action<RentedFrameWriter> returnFrameWriter,
      Action<ActiveCacheConnection> executeScheduledDrain)
   {
      Lane = lane;
      NetworkClient = networkClient;
      Session = session;
      Stream = stream;
      _sessionClosedToken = session.SessionClosedToken;
      ServerMaxFrameBodyBytes = maxFrameBodyBytes;
      MaxWriteBatchSize = maxWriteBatchSize;
      EnableWriteCoalescing = networkClient is not MemoryNetworkClient;
      _returnFrameWriter = returnFrameWriter;
      _executeScheduledDrain = executeScheduledDrain;
      LoopCts = new CancellationTokenSource();
   }

   public ConnectionLane Lane { get; }

   public INetworkClient NetworkClient { get; }

   public INetworkSession Session { get; }

   public INetworkStream Stream { get; }

   public CancellationTokenSource LoopCts { get; }

   public CooperativeDisposeGuard DisposeGuard { get; } = new();

   public ConcurrentQueue<RentedFrameWriter> OutboundQueue { get; } = new();

   public ConcurrentDictionary<uint, PendingCacheRequest> Pending { get; } = new();

   public int ServerMaxFrameBodyBytes { get; set; }

   public int MaxWriteBatchSize { get; }

   public bool EnableWriteCoalescing { get; }

   public CacheNodeMetadata NodeMetadata { get; set; }

   public Task? ReceiveLoopTask { get; set; }

   public bool IsClosed => Volatile.Read(ref _closed) != 0
      || DisposeGuard.IsDisposed
      || _sessionClosedToken.IsCancellationRequested;

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public int RegisterPending(uint correlationId, PendingCacheRequest request)
   {
      Pending[correlationId] = request;
      return Interlocked.Increment(ref _inFlightCount);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public bool TryRemovePending(uint correlationId, [NotNullWhen(true)] out PendingCacheRequest? request)
   {
      if (Pending.TryRemove(correlationId, out request))
      {
         Interlocked.Decrement(ref _inFlightCount);
         return true;
      }

      return false;
   }

   void IThreadPoolWorkItem.Execute()
   {
      _executeScheduledDrain(this);
   }

   public void FailAllPending(CacheError error)
   {
      foreach (var pair in Pending)
      {
         if (TryRemovePending(pair.Key, out var request))
         {
            request.Fail(error);
         }
      }
   }

   public void DrainOutboundQueue()
   {
      while (OutboundQueue.TryDequeue(out var dropped))
      {
         _returnFrameWriter(dropped);
      }
   }

   public void CompleteDeferredDispose()
   {
      DrainOutboundQueue();

      try
      {
         LoopCts.Dispose();
      }
      catch
      {
         // ignored
      }
   }

   public async ValueTask CloseAsync(CacheError reason)
   {
      if (Interlocked.Exchange(ref _closed, 1) != 0)
      {
         return;
      }

      DrainOutboundQueue();
      FailAllPending(reason);

      try
      {
         await LoopCts.CancelAsync().ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }

      try
      {
         await Session.DisposeAsync().ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }

      try
      {
         await NetworkClient.DisposeAsync().ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }

      var receiveTask = ReceiveLoopTask;
      if (receiveTask is not null && !receiveTask.IsCompleted)
      {
         try
         {
            await receiveTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
         }
         catch
         {
            // ignored
         }
      }

      DrainOutboundQueue();
      FailAllPending(reason);

      if (DisposeGuard.TryBeginDispose(out var canDisposeNow) && canDisposeNow)
      {
         CompleteDeferredDispose();
      }
   }

   public ValueTask DisposeAsync()
   {
      return CloseAsync(CacheError.Create(CacheErrorCode.Disposed, "Connection closed."));
   }
}
