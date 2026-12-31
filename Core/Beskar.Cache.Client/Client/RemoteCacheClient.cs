using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Beskar.Cache.Client.Internal;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Client.Routing;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Enums;
using Beskar.Memory.Pools;
using Beskar.Memory.Results;
using Beskar.Networking.Abstractions.Interfaces;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Tcp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Beskar.Cache.Client.Client;

/// <summary>
/// Multiplexed, adaptive zero-hop pipelining, slot-affinitized binary cache client operating over any
/// <see cref="INetworkClient"/> transport (TCP, TLS, or Memory) from <c>Beskar.Networking</c>,
/// with zero-allocation inline primitive support via <see cref="IInlinePrimitiveCacheClient"/>.
/// </summary>
public sealed partial class RemoteCacheClient : ICacheClient, IInlinePrimitiveCacheClient
{
   private const int KeyStackThreshold = 256;
   private static readonly long CoalesceIdleWindowTicks = Math.Max(1L, Stopwatch.Frequency / 50_000L);
   private static readonly long CoalesceMaxBatchWaitTicks = Math.Max(1L, Stopwatch.Frequency / 10_000L);

   private static readonly CacheError TimeoutError = CacheError.Create(CacheErrorCode.Timeout, "Cache operation timed out.");
   private static readonly CacheError CancelledError = CacheError.Create(CacheErrorCode.Cancelled, "Operation was cancelled.");
   private static readonly CacheError DisposedError = CacheError.Create(CacheErrorCode.Disposed, "Cache client has been disposed.");
   private static readonly CacheError ClosedBeforeWriteError = CacheError.Create(CacheErrorCode.NotConnected, "Connection closed before write.");

   private static readonly Timer SystemClockRefreshTimer;
   private static long _systemCoarseUtcTicks;

   private static readonly Action<object?> CancellationCallback = static state =>
   {
      if (state is PendingCacheRequest request)
      {
         var conn = request.Connection;
         var corrId = request.CorrelationId;
         if (conn is not null && conn.TryRemovePending(corrId, out var removed))
         {
            removed.Fail(CancelledError);
         }
      }
   };

   private readonly ICacheEndpointRouter _router;
   private readonly Func<INetworkClient> _clientFactory;
   private readonly ILogger<RemoteCacheClient> _logger;
   private readonly TimeProvider _timeProvider;

   private readonly bool _useSystemCoarseClock;
   private readonly byte[]? _authTokenBytes;

   private readonly ConnectionLane[] _lanes;
   private readonly SemaphoreSlim _inFlightGate;
   private readonly CoreShardedObjectPool<PendingCacheRequest> _requestPool;
   private readonly DisposableCoreShardedObjectPool<RentedFrameWriter> _frameWriterPool;

   private readonly Action<RentedFrameWriter> _returnFrameWriterCallback;
   private readonly Action<ActiveCacheConnection> _executeScheduledDrainCallback;

   private readonly CancellationTokenSource _disposeCts = new();
   private readonly ITimer _deadlineSweepTimer;

   private readonly TimeSpan _connectTimeout;
   private readonly TimeSpan _operationTimeout;

   private readonly int _maxFrameBodyBytes;
   private readonly int _maxKeyLengthBytes;
   private readonly int _maxWriteBatchSize;
   private readonly bool _autoReconnect;

   private readonly Guid _clientNodeId;

   private CacheNodeMetadata? _nodeMetadata;
   private uint _nextCorrelationId;
   private int _disposed;

   static RemoteCacheClient()
   {
      Volatile.Write(ref _systemCoarseUtcTicks, DateTimeOffset.UtcNow.UtcTicks);

      using (ExecutionContext.SuppressFlow())
      {
         SystemClockRefreshTimer = new Timer(
            static _ => Volatile.Write(ref _systemCoarseUtcTicks, DateTimeOffset.UtcNow.UtcTicks),
            null,
            10,
            10);
      }
   }

   /// <summary>Initializes a new <see cref="RemoteCacheClient"/> targeting <paramref name="endPoint"/>.</summary>
   public RemoteCacheClient(
      EndPoint endPoint,
      Func<INetworkClient> clientFactory,
      RemoteCacheClientOptions? options = null,
      ILogger<RemoteCacheClient>? logger = null)
      : this(new SingleNodeEndpointRouter(endPoint), clientFactory, options, logger)
   {
   }

   /// <summary>Initializes a new <see cref="RemoteCacheClient"/> using a pluggable <see cref="ICacheEndpointRouter"/>.</summary>
   public RemoteCacheClient(
      ICacheEndpointRouter router,
      Func<INetworkClient> clientFactory,
      RemoteCacheClientOptions? options = null,
      ILogger<RemoteCacheClient>? logger = null)
   {
      ArgumentNullException.ThrowIfNull(router);
      ArgumentNullException.ThrowIfNull(clientFactory);

      var resolvedOptions = options ?? new RemoteCacheClientOptions();
      resolvedOptions.ValidateAndThrow();

      _router = router;
      _clientFactory = clientFactory;
      _logger = logger ?? NullLogger<RemoteCacheClient>.Instance;
      _timeProvider = resolvedOptions.TimeProvider;
      _useSystemCoarseClock = ReferenceEquals(_timeProvider, TimeProvider.System);
      _connectTimeout = resolvedOptions.ConnectTimeout;
      _operationTimeout = resolvedOptions.OperationTimeout;
      _maxFrameBodyBytes = resolvedOptions.MaxFrameBodyBytes;
      _maxKeyLengthBytes = resolvedOptions.MaxKeyLengthBytes;
      _maxWriteBatchSize = resolvedOptions.MaxWriteBatchSize;
      _autoReconnect = resolvedOptions.AutoReconnect;
      _clientNodeId = resolvedOptions.ClientNodeId;

      _inFlightGate = new SemaphoreSlim(resolvedOptions.MaxInFlightRequests, resolvedOptions.MaxInFlightRequests);
      _lanes = new ConnectionLane[resolvedOptions.ConnectionPoolSize];

      for (var i = 0; i < _lanes.Length; i++)
      {
         _lanes[i] = new ConnectionLane();
      }

      var poolShards = Math.Clamp(Environment.ProcessorCount, 4, 32);
      var maxPooledRequests = Math.Clamp(resolvedOptions.MaxInFlightRequests, 256, 8192);
      var maxPooledWriters = Math.Clamp(resolvedOptions.MaxInFlightRequests / 2, 128, 2048);

      _requestPool = new CoreShardedObjectPool<PendingCacheRequest>(
         new ObjectPoolOptions<PendingCacheRequest>
         {
            FactoryFunc = static () => new PendingCacheRequest(),
            ReturnFunc = static request => request.ResetForPool(),
            MaxSize = maxPooledRequests
         },
         poolShards);

      _frameWriterPool = new DisposableCoreShardedObjectPool<RentedFrameWriter>(
         new ObjectPoolOptions<RentedFrameWriter>
         {
            FactoryFunc = static () => new RentedFrameWriter(),
            ReturnFunc = static writer => writer.ResetForPool(),
            MaxSize = maxPooledWriters
         },
         poolShards);

      _returnFrameWriterCallback = ReturnFrameWriter;
      _executeScheduledDrainCallback = ExecuteScheduledDrain;

      if (!string.IsNullOrEmpty(resolvedOptions.AuthToken))
      {
         _authTokenBytes = Encoding.UTF8.GetBytes(resolvedOptions.AuthToken);
      }

      var sweepPeriodMs = Math.Clamp((int)(_operationTimeout.TotalMilliseconds / 4.0), 10, 50);
      var sweepPeriod = TimeSpan.FromMilliseconds(sweepPeriodMs);

      using (ExecutionContext.SuppressFlow())
      {
         _deadlineSweepTimer = _timeProvider.CreateTimer(
            static state =>
            {
               if (state is RemoteCacheClient client)
               {
                  client.SweepExpiredDeadlines();
               }
            },
            this,
            sweepPeriod,
            sweepPeriod);
      }
   }

   /// <summary>Gets the primary control endpoint of the target cache host.</summary>
   public EndPoint EndPoint => _router.ResolveControlEndPoint();

   /// <summary>Gets the endpoint router backing this client.</summary>
   public ICacheEndpointRouter Router => _router;

   /// <summary>Gets the server node metadata negotiated during the most recent <c>Hello</c> handshake.</summary>
   public CacheNodeMetadata? NodeMetadata => _nodeMetadata;

   /// <summary>Gets the client node identifier advertised during <c>Hello</c> handshakes (<see cref="Guid.Empty"/> if omitted).</summary>
   public Guid ClientNodeId => _clientNodeId;

   /// <summary>Gets a value indicating whether at least one pooled connection lane is currently open.</summary>
   public bool IsConnected
   {
      get
      {
         for (var i = 0; i < _lanes.Length; i++)
         {
            if (_lanes[i].IsConnected)
            {
               return true;
            }
         }

         return false;
      }
   }

   /// <summary>Creates a <see cref="RemoteCacheClient"/> over TCP (or TLS) using <see cref="TcpNetworkClient"/>.</summary>
   public static RemoteCacheClient CreateTcp(
      EndPoint endPoint,
      RemoteCacheClientOptions? options = null,
      TcpTransportOptions? tcpOptions = null,
      ILogger<RemoteCacheClient>? logger = null)
   {
      ArgumentNullException.ThrowIfNull(endPoint);

      var effectiveTcp = ConfigureClientTcpOptions(tcpOptions);
      return new RemoteCacheClient(endPoint, () => new TcpNetworkClient(effectiveTcp), options, logger);
   }

   /// <summary>Creates a <see cref="RemoteCacheClient"/> targeting a TCP host and port.</summary>
   public static RemoteCacheClient CreateTcp(
      string host,
      int port,
      RemoteCacheClientOptions? options = null,
      TcpTransportOptions? tcpOptions = null,
      ILogger<RemoteCacheClient>? logger = null)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(host);
      ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
      ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

      EndPoint endPoint = IPAddress.TryParse(host, out var ip)
         ? new IPEndPoint(ip, port)
         : new DnsEndPoint(host, port);

      return CreateTcp(endPoint, options, tcpOptions, logger);
   }

   /// <summary>Creates a <see cref="RemoteCacheClient"/> over the in-memory transport using <see cref="MemoryNetworkClient"/>.</summary>
   public static RemoteCacheClient CreateMemory(
      string address,
      RemoteCacheClientOptions? options = null,
      MemoryTransportOptions? memoryOptions = null,
      ILogger<RemoteCacheClient>? logger = null)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(address);

      var effectiveMemory = memoryOptions ?? new MemoryTransportOptions();
      return new RemoteCacheClient(
         new MemoryEndPoint(address),
         () => new MemoryNetworkClient(effectiveMemory),
         options,
         logger);
   }

   /// <summary>Establishes all configured connection pool lanes and completes the binary <c>Hello</c> handshake.</summary>
   public async ValueTask<VoidResult<CacheError>> ConnectAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return DisposedError;
      }

      for (var i = 0; i < _lanes.Length; i++)
      {
         var connectResult = await EnsureLaneConnectedAsync(
            _lanes[i],
            _router.ResolveControlEndPoint(),
            ct,
            forceConnect: true).ConfigureAwait(false);

         if (connectResult.Failed)
         {
            return connectResult.Error;
         }
      }

      return true;
   }

   /// <summary>Disconnects all active connection lanes cleanly.</summary>
   public async ValueTask DisconnectAsync()
   {
      for (var i = 0; i < _lanes.Length; i++)
      {
         var current = Interlocked.Exchange(ref _lanes[i].ActiveConnection, null);
         if (current is not null)
         {
            await current.CloseAsync(CacheError.Create(CacheErrorCode.NotConnected, "Client disconnected.")).ConfigureAwait(false);
         }
      }
   }

   /// <inheritdoc />
   public async ValueTask<Result<CacheStats, CacheError>> GetStatsAsync(CancellationToken ct = default)
   {
      var response = await ExecuteControlRequest(
         CacheOpCode.Stats,
         CacheOpCode.Stats,
         static (writer, corrId, op) => CacheFrameCodec.WriteEmptyRequest(writer, op, corrId),
         ct).ConfigureAwait(false);

      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.Status != CacheResponseStatus.Ok)
      {
         return DecodeError(response);
      }

      if (!CacheFrameCodec.TryDecodeStatsResponse(response.BodySpan, out var stats))
      {
         return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Stats response.");
      }

      return stats;
   }

   /// <inheritdoc />
   public async ValueTask<VoidResult<CacheError>> ClearAsync(CancellationToken ct = default)
   {
      var response = await ExecuteControlRequest(
         CacheOpCode.Clear,
         CacheOpCode.Clear,
         static (writer, corrId, op) => CacheFrameCodec.WriteEmptyRequest(writer, op, corrId),
         ct).ConfigureAwait(false);

      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.Status != CacheResponseStatus.Ok)
      {
         return DecodeError(response);
      }

      if (response.BodyLength != 0)
      {
         return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Clear response.");
      }

      return true;
   }

   /// <inheritdoc />
   public async ValueTask<Result<TimeSpan, CacheError>> PingAsync(CancellationToken ct = default)
   {
      var startTimestamp = Stopwatch.GetTimestamp();

      var response = await ExecuteControlRequest(
         CacheOpCode.Ping,
         startTimestamp,
         static (writer, corrId, ts) => CacheFrameCodec.WritePingRequest(writer, corrId, ts),
         ct).ConfigureAwait(false);

      if (response.HasTransportError)
      {
         return response.TransportError;
      }

      if (response.Status != CacheResponseStatus.Ok)
      {
         return DecodeError(response);
      }

      if (response.BodyLength != sizeof(long))
      {
         return CacheError.Create(CacheErrorCode.ProtocolError, "Malformed Ping response.");
      }

      return Stopwatch.GetElapsedTime(startTimestamp);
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
         try
         {
            await _disposeCts.CancelAsync().ConfigureAwait(false);
         }
         catch
         {
            // ignored
         }

         await _deadlineSweepTimer.DisposeAsync().ConfigureAwait(false);

         for (var i = 0; i < _lanes.Length; i++)
         {
            await _lanes[i].DisposeAsync().ConfigureAwait(false);
         }

         _frameWriterPool.Dispose();
         _inFlightGate.Dispose();
         _disposeCts.Dispose();
      }
      finally
      {
         if (_authTokenBytes is not null)
         {
            CryptographicOperations.ZeroMemory(_authTokenBytes);
         }
      }
   }

   internal static TcpTransportOptions ConfigureClientTcpOptions(TcpTransportOptions? tcpOptions = null)
   {
      var effectiveTcp = tcpOptions ?? new TcpTransportOptions
      {
         NoDelay = true
      };

      effectiveTcp.SocketOptions.IoQueueCount = 1;
      effectiveTcp.StreamOptions.IoQueueCount = 1;
      return effectiveTcp;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private long GetCurrentUtcTicks()
   {
      return _useSystemCoarseClock
         ? Volatile.Read(ref _systemCoarseUtcTicks)
         : _timeProvider.GetUtcNow().UtcTicks;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private uint NextCorrelationId()
   {
      var correlationId = Interlocked.Increment(ref _nextCorrelationId);
      if (correlationId == 0)
      {
         correlationId = Interlocked.Increment(ref _nextCorrelationId);
      }

      return correlationId;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private long ComputeDeadlineTicks(TimeSpan timeout)
   {
      return timeout > TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan
         ? GetCurrentUtcTicks() + timeout.Ticks
         : 0L;
   }
}
