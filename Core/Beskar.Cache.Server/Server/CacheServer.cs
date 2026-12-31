using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Server.Internal;
using Beskar.Cache.Server.Options;
using Beskar.Memory.Results;
using Beskar.Networking.Abstractions.Interfaces;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Tcp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ShardedCacheEngine = Beskar.Cache.Engine.Engine.ShardedCacheEngine;

namespace Beskar.Cache.Server.Server;

/// <summary>
/// High-concurrency binary cache server built over any <see cref="INetworkListener"/> (TCP, TLS, or Memory)
/// and backed by an <see cref="ICacheEngine"/>.
/// </summary>
public sealed partial class CacheServer : IAsyncDisposable
{
   private readonly INetworkListener _listener;
   private readonly ICacheEngine _engine;
   private readonly ShardedCacheEngine? _shardedEngine;
   private readonly CacheServerOptions _options;
   private readonly InFlightMemoryThrottle _memoryThrottle;
   private readonly ILogger<CacheServer> _logger;
   private readonly ICacheInvalidationPublisher? _invalidationPublisher;
   private readonly bool _ownsEngine;
   private readonly bool _ownsListener;
   private readonly bool _ownsInvalidationPublisher;
   private readonly int _maxFrameBodyBytes;
   private readonly bool _allowClear;
   private readonly TimeSpan _handshakeTimeout;
   private readonly byte[]? _authTokenBytes;
   private readonly ConcurrentDictionary<Guid, INetworkSession> _sessions = new();
   private readonly ConcurrentDictionary<Guid, Task> _sessionTasks = new();

   private CancellationTokenSource? _runCts;
   private Task? _acceptLoopTask;
   private int _activeConnections;
   private int _state;

   /// <summary>Initializes a new <see cref="CacheServer"/> over the specified listener and cache engine.</summary>
   public CacheServer(
      INetworkListener listener,
      ICacheEngine engine,
      CacheServerOptions? options = null,
      ILogger<CacheServer>? logger = null,
      bool ownsEngine = false,
      bool ownsListener = true,
      ICacheInvalidationPublisher? invalidationPublisher = null,
      bool ownsInvalidationPublisher = false)
   {
      ArgumentNullException.ThrowIfNull(listener);
      ArgumentNullException.ThrowIfNull(engine);

      _options = options ?? new CacheServerOptions();
      _options.ValidateAndThrow();

      _listener = listener;
      _engine = engine;
      _shardedEngine = engine as ShardedCacheEngine;
      _memoryThrottle = new InFlightMemoryThrottle(_options.MaxInFlightScratchBytes);
      _logger = logger ?? NullLogger<CacheServer>.Instance;
      _invalidationPublisher = invalidationPublisher;
      _ownsEngine = ownsEngine;
      _ownsListener = ownsListener;
      _ownsInvalidationPublisher = ownsInvalidationPublisher;
      _maxFrameBodyBytes = _options.MaxFrameBodyBytes;
      _allowClear = _options.AllowClear;
      _handshakeTimeout = _options.HandshakeTimeout;

      if (!string.IsNullOrEmpty(_options.AuthToken))
      {
         _authTokenBytes = Encoding.UTF8.GetBytes(_options.AuthToken);
      }
   }

   /// <summary>Gets the bound local endpoint of the underlying network listener.</summary>
   public EndPoint LocalAddress => _listener.LocalAddress;

   /// <summary>Gets a value indicating whether the server is currently accepting connections.</summary>
   public bool IsRunning => Volatile.Read(ref _state) == 1;

   /// <summary>Gets the number of currently active client sessions.</summary>
   public int ActiveConnectionCount => Volatile.Read(ref _activeConnections);

   /// <summary>Gets the underlying cache engine serving this host.</summary>
   public ICacheEngine Engine => _engine;

   /// <summary>Creates a <see cref="CacheServer"/> bound to a TCP (or TLS) endpoint using <see cref="TcpNetworkListener"/>.</summary>
   public static CacheServer CreateTcp(
      IPEndPoint endPoint,
      ICacheEngine? engine = null,
      CacheServerOptions? serverOptions = null,
      CacheEngineOptions? engineOptions = null,
      TcpTransportOptions? tcpOptions = null,
      ILogger<CacheServer>? logger = null,
      ICacheInvalidationPublisher? invalidationPublisher = null,
      bool ownsInvalidationPublisher = false)
   {
      ArgumentNullException.ThrowIfNull(endPoint);

      var effectiveTcp = tcpOptions ?? new TcpTransportOptions
      {
         NoDelay = true
      };

      var listener = new TcpNetworkListener(endPoint, effectiveTcp);
      var ownsEngine = engine is null;
      var effectiveEngine = engine ?? new ShardedCacheEngine(engineOptions);

      return new CacheServer(
         listener,
         effectiveEngine,
         serverOptions,
         logger,
         ownsEngine,
         ownsListener: true,
         invalidationPublisher,
         ownsInvalidationPublisher);
   }

   /// <summary>Creates a <see cref="CacheServer"/> bound to an in-memory transport address using <see cref="MemoryNetworkListener"/>.</summary>
   public static CacheServer CreateMemory(
      string address,
      ICacheEngine? engine = null,
      CacheServerOptions? serverOptions = null,
      CacheEngineOptions? engineOptions = null,
      MemoryTransportOptions? memoryOptions = null,
      ILogger<CacheServer>? logger = null,
      ICacheInvalidationPublisher? invalidationPublisher = null,
      bool ownsInvalidationPublisher = false)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(address);

      var listener = new MemoryNetworkListener(new MemoryEndPoint(address), memoryOptions ?? new MemoryTransportOptions());
      var ownsEngine = engine is null;
      var effectiveEngine = engine ?? new ShardedCacheEngine(engineOptions);

      return new CacheServer(
         listener,
         effectiveEngine,
         serverOptions,
         logger,
         ownsEngine,
         ownsListener: true,
         invalidationPublisher,
         ownsInvalidationPublisher);
   }

   /// <summary>Binds the listener and begins accepting binary cache client sessions.</summary>
   public async ValueTask<VoidResult<CacheError>> StartAsync(CancellationToken ct = default)
   {
      if (Interlocked.CompareExchange(ref _state, 1, 0) != 0)
      {
         return CacheError.Create(CacheErrorCode.InvalidOperation, "Cache server is already running or disposed.");
      }

      var bindResult = await _listener.BindAsync(ct).ConfigureAwait(false);
      if (bindResult.Failed)
      {
         Interlocked.CompareExchange(ref _state, 0, 1);
         return CacheError.Create(CacheErrorCode.TransportError, bindResult.Error.Message);
      }

      if (Volatile.Read(ref _state) != 1)
      {
         try
         {
            await _listener.UnbindAsync(CancellationToken.None).ConfigureAwait(false);
         }
         catch
         {
            // ignored
         }

         return CacheError.Create(CacheErrorCode.InvalidOperation, "Cache server was stopped or disposed while starting.");
      }

      if (_invalidationPublisher is not null)
      {
         try
         {
            await _invalidationPublisher.StartAsync(ct).ConfigureAwait(false);
         }
         catch (Exception ex)
         {
            LogInvalidationError(_logger, ex.Message);
         }
      }

      var runCts = new CancellationTokenSource();
      _runCts = runCts;
      _acceptLoopTask = Task.Run(() => AcceptLoopAsync(runCts.Token), CancellationToken.None);

      LogServerStarted(_logger, _listener.LocalAddress, _listener.Transport.ToString());
      return true;
   }

   /// <summary>Stops accepting new connections and drains active client sessions gracefully.</summary>
   public async ValueTask StopAsync(CancellationToken ct = default)
   {
      var previousState = Interlocked.CompareExchange(ref _state, 2, 1);
      if (previousState != 1)
      {
         return;
      }

      var runCts = Interlocked.Exchange(ref _runCts, null);
      if (runCts is not null)
      {
         try
         {
            await runCts.CancelAsync().ConfigureAwait(false);
         }
         catch
         {
            // ignored
         }
      }

      try
      {
         await _listener.UnbindAsync(ct).ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }

      var acceptTask = Interlocked.Exchange(ref _acceptLoopTask, null);
      if (acceptTask is not null)
      {
         try
         {
            await acceptTask.ConfigureAwait(false);
         }
         catch
         {
            // ignored
         }
      }

      foreach (var session in _sessions.Values)
      {
         try
         {
            await session.DisposeAsync().ConfigureAwait(false);
         }
         catch
         {
            // ignored
         }
      }

      var activeTasks = _sessionTasks.Values.ToArray();
      if (activeTasks.Length > 0)
      {
         try
         {
            using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (_options.ShutdownDrainTimeout > TimeSpan.Zero)
            {
               drainCts.CancelAfter(_options.ShutdownDrainTimeout);
            }

            await Task.WhenAll(activeTasks).WaitAsync(drainCts.Token).ConfigureAwait(false);
         }
         catch
         {
            // ignored
         }
      }

      if (_invalidationPublisher is not null)
      {
         try
         {
            await _invalidationPublisher.StopAsync(ct).ConfigureAwait(false);
         }
         catch
         {
            // ignored
         }
      }

      runCts?.Dispose();
      LogServerStopped(_logger, _listener.LocalAddress);
   }

   /// <inheritdoc />
   public async ValueTask DisposeAsync()
   {
      try
      {
         await StopAsync().ConfigureAwait(false);

         Volatile.Write(ref _state, 3);

         try
         {
            if (_ownsListener)
            {
               await _listener.DisposeAsync().ConfigureAwait(false);
            }
         }
         finally
         {
            try
            {
               if (_ownsInvalidationPublisher && _invalidationPublisher is not null)
               {
                  await _invalidationPublisher.DisposeAsync().ConfigureAwait(false);
               }
            }
            finally
            {
               if (_ownsEngine)
               {
                  _engine.Dispose();
               }
            }
         }
      }
      finally
      {
         if (_authTokenBytes is not null)
         {
            CryptographicOperations.ZeroMemory(_authTokenBytes);
         }
      }
   }
}
