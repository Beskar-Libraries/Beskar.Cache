using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Contracts.Routing;
using Beskar.Cache.Engine.Options;
using Beskar.Memory.Results;

namespace Beskar.Cache.Engine.Clients;

/// <summary>
/// Two-tier L1 (local in-memory) + L2 (remote cache host) <see cref="ICacheClient"/> with
/// double-fenced per-stripe epoch guards preventing stale L2 backfills or out-of-order writes from corrupting L1,
/// synchronous L1 hit fast paths, and zero-allocation inline primitive support via <see cref="IInlinePrimitiveCacheClient"/>.
/// </summary>
public sealed partial class TieredCacheClient : ICacheClient, IInlinePrimitiveCacheClient
{
   private const int EpochStripeCount = 256;
   private const int EpochStripeMask = EpochStripeCount - 1;

   private static readonly CacheError DisposedError = CacheError.Create(CacheErrorCode.Disposed, "Tiered cache client has been disposed.");

   private readonly ICacheClient _local;
   private readonly ICacheEngine? _localEngine;

   private readonly IInlinePrimitiveCacheClient? _localInline;
   private readonly ICacheClient _remote;
   private readonly IInlinePrimitiveCacheClient? _remoteInline;
   private readonly ICacheInvalidationSubscriber? _invalidationSubscriber;
   private readonly InvalidationHandler? _invalidationHandler;

   private readonly TieredCacheOptions _options;
   private readonly Guid _localNodeId;

   private readonly long[] _stripeEpochs = new long[EpochStripeCount];
   private readonly Lock _serverInstanceLock = new();
   private readonly SemaphoreSlim? _invalidationGate;

   private Guid _lastServerInstanceId;
   private int _invalidationConnected;
   private int _invalidationStarted;
   private int _invalidationAutoStartQueued;
   private int _disposed;

   /// <summary>Initializes a new <see cref="TieredCacheClient"/> wrapping a local L1 client, remote L2 client, and optional invalidation subscriber.</summary>
   public TieredCacheClient(
      ICacheClient local,
      ICacheClient remote,
      TieredCacheOptions? options = null,
      ICacheInvalidationSubscriber? invalidationSubscriber = null)
   {
      ArgumentNullException.ThrowIfNull(local);
      ArgumentNullException.ThrowIfNull(remote);

      _options = options ?? new TieredCacheOptions();
      _options.ValidateAndThrow();

      _local = local;
      _localEngine = (local as InMemoryCacheClient)?.Engine;
      _localInline = local as IInlinePrimitiveCacheClient;
      _remote = remote;
      _remoteInline = remote as IInlinePrimitiveCacheClient;
      _invalidationSubscriber = invalidationSubscriber;
      _localNodeId = _options.LocalNodeId;

      if (invalidationSubscriber is not null)
      {
         _invalidationHandler = new InvalidationHandler(this);
         _invalidationGate = new SemaphoreSlim(1, 1);
         _invalidationConnected = invalidationSubscriber.IsConnected ? 1 : 0;
      }
      else
      {
         _invalidationConnected = 1;
      }
   }

   /// <summary>Gets the local L1 cache client.</summary>
   public ICacheClient Local => _local;

   /// <summary>Gets the remote L2 cache client.</summary>
   public ICacheClient Remote => _remote;

   /// <summary>Gets this tiered node's 16-byte identity used to suppress self-echo invalidations.</summary>
   public Guid LocalNodeId => _localNodeId;

   /// <summary>Gets a value indicating whether an attached invalidation subscriber is currently connected (always <c>true</c> if none is configured).</summary>
   public bool IsInvalidationConnected => _invalidationSubscriber is null || Volatile.Read(ref _invalidationConnected) != 0;

   internal bool IsLocalCacheEnabled =>
      _invalidationSubscriber is null
      || _options.DisconnectBehavior == CacheDisconnectBehavior.ServeStaleUntilReconnect
      || Volatile.Read(ref _invalidationConnected) != 0;

   /// <inheritdoc />
   public ValueTask<Result<CacheStats, CacheError>> GetStatsAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheStats, CacheError>>(DisposedError);
      }

      return _remote.GetStatsAsync(ct);
   }

   /// <inheritdoc />
   public async ValueTask<VoidResult<CacheError>> ClearAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      BumpAllStripes();
      _ = await _local.ClearAsync(CancellationToken.None).ConfigureAwait(false);

      var remoteResult = await _remote.ClearAsync(ct).ConfigureAwait(false);
      BumpAllStripes();
      _ = await _local.ClearAsync(CancellationToken.None).ConfigureAwait(false);

      return remoteResult;
   }

   /// <inheritdoc />
   public ValueTask<Result<TimeSpan, CacheError>> PingAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<TimeSpan, CacheError>>(DisposedError);
      }

      return _remote.PingAsync(ct);
   }

   /// <inheritdoc />
   public async ValueTask DisposeAsync()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      try
      {
         if (_invalidationSubscriber is not null)
         {
            try
            {
               await _invalidationSubscriber.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
               // ignored
            }

            if (_options.DisposeInvalidationSubscriberOnDispose)
            {
               await _invalidationSubscriber.DisposeAsync().ConfigureAwait(false);
            }
         }
      }
      finally
      {
         try
         {
            if (_options.DisposeLocalOnDispose)
            {
               await _local.DisposeAsync().ConfigureAwait(false);
            }
         }
         finally
         {
            if (_options.DisposeRemoteOnDispose)
            {
               await _remote.DisposeAsync().ConfigureAwait(false);
            }
         }
      }
   }

   private void BumpAllStripes()
   {
      for (var i = 0; i < _stripeEpochs.Length; i++)
      {
         Interlocked.Increment(ref _stripeEpochs[i]);
      }
   }

   private static int GetStripeIndex(string key) => CacheSlotCalculator.ComputeSlot(key) & EpochStripeMask;

   private static int GetStripeIndex(ReadOnlySpan<byte> key) => CacheSlotCalculator.ComputeSlot(key) & EpochStripeMask;

   private TimeSpan ComputeLocalBackfillTtl(long remoteExpiresAtUtcTicks)
   {
      if (remoteExpiresAtUtcTicks <= 0)
      {
         return _options.MaxLocalTimeToLive;
      }

      var remainingTicks = remoteExpiresAtUtcTicks - _options.TimeProvider.GetUtcNow().UtcTicks;
      if (remainingTicks <= 0)
      {
         return TimeSpan.Zero;
      }

      var cappedTicks = Math.Min(remainingTicks, _options.MaxLocalTimeToLive.Ticks);
      return TimeSpan.FromTicks(cappedTicks);
   }

   private TimeSpan ComputeLocalWriteTtl(CacheEntryOptions options)
   {
      var candidate = _options.MaxLocalTimeToLive;

      if (options.TimeToLive.HasValue && options.TimeToLive.Value < candidate)
      {
         candidate = options.TimeToLive.Value;
      }

      if (options.SlidingExpiration.HasValue && options.SlidingExpiration.Value < candidate)
      {
         candidate = options.SlidingExpiration.Value;
      }

      return candidate > TimeSpan.Zero ? candidate : TimeSpan.FromTicks(1);
   }
}
