using System.Runtime.CompilerServices;
using System.Threading.Tasks.Sources;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Enums;
using Beskar.Memory.Pools;

namespace Beskar.Cache.Client.Internal;

internal sealed class PendingCacheRequest : IValueTaskSource<RawCacheResponse>
{
   private ManualResetValueTaskSourceCore<RawCacheResponse> _core;
   private CancellationTokenRegistration _cancellationRegistration;

   private SemaphoreSlim? _inFlightGate;
   private CoreShardedObjectPool<PendingCacheRequest>? _ownerPool;

   private long _deadlineUtcTicks;
   private int _completed;
   private bool _hasCancellationRegistration;

   public PendingCacheRequest()
   {
      _core.RunContinuationsAsynchronously = true;
   }

   public CacheOpCode ExpectedOpCode { get; private set; }

   public bool DecodeAsPrimitive { get; private set; }

   public long DeadlineUtcTicks => Volatile.Read(ref _deadlineUtcTicks);

   public ActiveCacheConnection? Connection { get; private set; }

   public uint CorrelationId { get; private set; }

   public bool IsCompleted => Volatile.Read(ref _completed) != 0;

   public short Version => _core.Version;

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public void Prepare(
      ActiveCacheConnection? connection,
      uint correlationId,
      CacheOpCode expectedOpCode,
      bool decodeAsPrimitive,
      long deadlineUtcTicks,
      SemaphoreSlim inFlightGate,
      CoreShardedObjectPool<PendingCacheRequest> ownerPool)
   {
      Connection = connection;
      CorrelationId = correlationId;
      ExpectedOpCode = expectedOpCode;
      DecodeAsPrimitive = decodeAsPrimitive;
      Volatile.Write(ref _deadlineUtcTicks, deadlineUtcTicks);
      _cancellationRegistration = default;
      _hasCancellationRegistration = false;
      Volatile.Write(ref _inFlightGate, inFlightGate);
      Volatile.Write(ref _ownerPool, ownerPool);
      Volatile.Write(ref _completed, 0);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public void AttachCancellation(CancellationTokenRegistration registration)
   {
      _cancellationRegistration = registration;
      _hasCancellationRegistration = true;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public ValueTask<RawCacheResponse> AsValueTask()
   {
      return new ValueTask<RawCacheResponse>(this, _core.Version);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public void Complete(RawCacheResponse response)
   {
      if (Interlocked.Exchange(ref _completed, 1) == 0)
      {
         _core.SetResult(response);
      }
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public void Fail(CacheError error)
   {
      if (Interlocked.Exchange(ref _completed, 1) == 0)
      {
         _core.SetResult(RawCacheResponse.FromTransportError(error));
      }
   }

   public void ReleaseBeforeAwait(bool returnToPool)
   {
      var unregistered = TryUnregisterCancellation();
      var canReturn = returnToPool && unregistered;
      ReleaseInFlightGate();

      var pool = Interlocked.Exchange(ref _ownerPool, null);
      if (canReturn && pool is not null)
      {
         _core.Reset();
         pool.Return(this);
      }
   }

   public bool ResetForPool()
   {
      Connection = null;
      CorrelationId = 0;
      DecodeAsPrimitive = false;

      Volatile.Write(ref _deadlineUtcTicks, 0);

      _cancellationRegistration = default;
      _hasCancellationRegistration = false;

      Volatile.Write(ref _inFlightGate, null);
      Volatile.Write(ref _ownerPool, null);
      Volatile.Write(ref _completed, 0);
      return true;
   }

   public RawCacheResponse GetResult(short token)
   {
      var result = _core.GetResult(token);
      _core.Reset();

      var canReturn = TryUnregisterCancellation();
      ReleaseInFlightGate();

      var pool = Interlocked.Exchange(ref _ownerPool, null);
      if (canReturn && pool is not null)
      {
         pool.Return(this);
      }

      return result;
   }

   public ValueTaskSourceStatus GetStatus(short token)
   {
      return _core.GetStatus(token);
   }

   public void OnCompleted(
      Action<object?> continuation,
      object? state,
      short token,
      ValueTaskSourceOnCompletedFlags flags)
   {
      _core.OnCompleted(continuation, state, token, flags);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private bool TryUnregisterCancellation()
   {
      if (!_hasCancellationRegistration)
      {
         return true;
      }

      var ctr = _cancellationRegistration;
      _cancellationRegistration = default;
      _hasCancellationRegistration = false;
      return ctr.Unregister();
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private void ReleaseInFlightGate()
   {
      var gate = Interlocked.Exchange(ref _inFlightGate, null);
      if (gate is not null)
      {
         try
         {
            gate.Release();
         }
         catch (ObjectDisposedException)
         {
            // ignored
         }
      }
   }
}
