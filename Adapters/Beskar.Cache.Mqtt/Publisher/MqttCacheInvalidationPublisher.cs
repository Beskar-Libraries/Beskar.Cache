using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Mqtt.Internal;
using Beskar.Cache.Mqtt.Options;
using Beskar.Cache.Mqtt.Protocol;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Common.Handlers.Contexts;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Beskar.Cache.Mqtt.Publisher;

/// <summary>
/// Centralized, non-blocking MQTT v5.0 cache invalidation publisher with bounded micro-batching,
/// automatic reconnect backoff, and fail-safe <c>Clear</c> fallback on queue overflow or broker interruption.
/// </summary>
public sealed partial class MqttCacheInvalidationPublisher : ICacheInvalidationPublisher
{
   private readonly MqttCacheInvalidationOptions _options;
   private readonly ILogger<MqttCacheInvalidationPublisher> _logger;
   private readonly byte[] _topicUtf8Bytes;
   private readonly Guid _serverInstanceId;
   private readonly Channel<MqttInvalidationPendingKey> _channel;
   private readonly SemaphoreSlim _signal = new(0, 1);
   private readonly Lock _clearLock = new();
   private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

   private CancellationTokenSource? _runCts;
   private Task? _workerTask;
   private IMqttClient? _client;
   private IDisposable? _disconnectReg;
   private bool _clearPending;
   private Guid _clearOriginNodeId;
   private int _universalClearPending;
   private int _needsReconnectClear;
   private int _hasConnectedOnce;
   private int _connected;
   private int _started;
   private int _disposed;
   private long _overflowCount;
   private long _publishedFrameCount;
   private long _publishedKeyCount;

   /// <summary>Initializes a new <see cref="MqttCacheInvalidationPublisher"/> with the specified MQTT invalidation options.</summary>
   public MqttCacheInvalidationPublisher(
      MqttCacheInvalidationOptions options,
      ILogger<MqttCacheInvalidationPublisher>? logger = null)
   {
      ArgumentNullException.ThrowIfNull(options);

      _options = options.Clone();
      _options.ValidateAndThrow();

      _logger = logger ?? NullLogger<MqttCacheInvalidationPublisher>.Instance;
      _topicUtf8Bytes = Encoding.UTF8.GetBytes(_options.Topic);
      _serverInstanceId = _options.ServerInstanceId != Guid.Empty
         ? _options.ServerInstanceId
         : Guid.CreateVersion7();

      _channel = Channel.CreateBounded<MqttInvalidationPendingKey>(new BoundedChannelOptions(_options.MaxPendingKeys)
      {
         SingleReader = true,
         SingleWriter = false,
         FullMode = BoundedChannelFullMode.Wait
      });
   }

   /// <summary>Gets the unique 16-byte server instance identifier embedded in every emitted invalidation frame.</summary>
   public Guid ServerInstanceId => _serverInstanceId;

   /// <inheritdoc />
   public bool IsConnected => Volatile.Read(ref _connected) != 0;

   /// <summary>Gets the cumulative count of queue overflow fallbacks collapsed into fail-safe <c>Clear</c> frames.</summary>
   public long OverflowCount => Volatile.Read(ref _overflowCount);

   /// <summary>Gets the total number of MQTT invalidation frames successfully published.</summary>
   public long PublishedFrameCount => Volatile.Read(ref _publishedFrameCount);

   /// <summary>Gets the total number of individual key invalidations published (excluding full <c>Clear</c> frames).</summary>
   public long PublishedKeyCount => Volatile.Read(ref _publishedKeyCount);

   /// <inheritdoc />
   public async ValueTask StartAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
      try
      {
         if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _started) != 0)
         {
            return;
         }

         var runCts = new CancellationTokenSource();
         _runCts = runCts;
         Volatile.Write(ref _started, 1);

         await TryConnectAsync(ct).ConfigureAwait(false);
         _workerTask = Task.Run(() => RunWorkerAsync(runCts.Token), CancellationToken.None);
      }
      finally
      {
         _lifecycleGate.Release();
      }
   }

   /// <inheritdoc />
   public async ValueTask StopAsync(CancellationToken ct = default)
   {
      await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
      try
      {
         if (Volatile.Read(ref _started) == 0)
         {
            return;
         }

         Volatile.Write(ref _started, 0);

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

         SignalWorker();

         var worker = Interlocked.Exchange(ref _workerTask, null);
         if (worker is not null)
         {
            try
            {
               await worker.ConfigureAwait(false);
            }
            catch
            {
               // ignored
            }
         }

         await DisconnectClientAsync(ct).ConfigureAwait(false);
         runCts?.Dispose();
      }
      finally
      {
         _lifecycleGate.Release();
      }
   }

   /// <inheritdoc />
   public void PublishKey(ReadOnlySpan<byte> key, Guid originNodeId)
   {
      if (Volatile.Read(ref _disposed) != 0 || key.IsEmpty)
      {
         return;
      }

      if (key.Length > ushort.MaxValue
         || MqttInvalidationWireCodec.HeaderSize + MqttInvalidationWireCodec.GuidSize + sizeof(ushort) + key.Length > _options.MaxPayloadBytes)
      {
         MarkOverflowClear();
         return;
      }

      if (Volatile.Read(ref _universalClearPending) != 0)
      {
         return;
      }

      var item = new MqttInvalidationPendingKey(originNodeId, key.ToArray());
      if (!_channel.Writer.TryWrite(item))
      {
         MarkOverflowClear();
         return;
      }

      SignalWorker();
   }

   /// <inheritdoc />
   public void PublishClear(Guid originNodeId)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return;
      }

      lock (_clearLock)
      {
         if (!_clearPending)
         {
            _clearPending = true;
            _clearOriginNodeId = originNodeId;
         }
         else if (_clearOriginNodeId != originNodeId)
         {
            _clearOriginNodeId = Guid.Empty;
         }

         if (_clearOriginNodeId == Guid.Empty)
         {
            Volatile.Write(ref _universalClearPending, 1);
         }
      }

      SignalWorker();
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
         await StopAsync(CancellationToken.None).ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }
   }

   private void MarkOverflowClear()
   {
      Interlocked.Increment(ref _overflowCount);
      LogQueueOverflow(_logger);

      lock (_clearLock)
      {
         _clearPending = true;
         _clearOriginNodeId = Guid.Empty;
         Volatile.Write(ref _universalClearPending, 1);
      }

      SignalWorker();
   }

   private void MarkReconnectClear()
   {
      lock (_clearLock)
      {
         _clearPending = true;
         _clearOriginNodeId = Guid.Empty;
         Volatile.Write(ref _universalClearPending, 1);
      }

      SignalWorker();
   }

   private void SignalWorker()
   {
      try
      {
         if (_signal.CurrentCount == 0)
         {
            _signal.Release();
         }
      }
      catch (SemaphoreFullException)
      {
         // ignored
      }
      catch (ObjectDisposedException)
      {
         // ignored
      }
   }

   private async Task RunWorkerAsync(CancellationToken ct)
   {
      var buffer = new ArrayBufferWriter<byte>(Math.Min(_options.MaxPayloadBytes, 4096));
      var batch = new List<MqttInvalidationPendingKey>(Math.Min(_options.MaxBatchSize, 256));
      var uniqueOrigins = new HashSet<Guid>();
      var reconnectAttempt = 0;

      while (!ct.IsCancellationRequested)
      {
         if (Volatile.Read(ref _connected) == 0)
         {
            var connected = await TryConnectAsync(ct).ConfigureAwait(false);
            if (!connected)
            {
               var delay = MqttConnectionHelper.ComputeBackoffDelay(_options, reconnectAttempt++);
               try
               {
                  await Task.Delay(delay, _options.TimeProvider, ct).ConfigureAwait(false);
               }
               catch (OperationCanceledException)
               {
                  break;
               }

               continue;
            }

            reconnectAttempt = 0;
         }

         if (Interlocked.Exchange(ref _needsReconnectClear, 0) != 0)
         {
            MarkReconnectClear();
         }

         if (TryTakePendingClear(out var clearOrigin))
         {
            if (clearOrigin == Guid.Empty)
            {
               DiscardQueuedKeys();
            }

            buffer.ResetWrittenCount();
            MqttInvalidationWireCodec.WriteClear(buffer, _serverInstanceId, clearOrigin);

            var ok = await PublishFrameAsync(buffer.WrittenMemory, keyCount: 0, ct).ConfigureAwait(false);
            if (!ok)
            {
               MarkReconnectClear();
               await HandlePublishDisconnectAsync().ConfigureAwait(false);
            }

            continue;
         }

         if (!_channel.Reader.TryRead(out var first))
         {
            try
            {
               await _signal.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
               break;
            }

            continue;
         }

         batch.Clear();
         uniqueOrigins.Clear();
         batch.Add(first);
         uniqueOrigins.Add(first.OriginNodeId);

         var totalKeyBytes = first.Key.Length;

         if (_options.MaxBatchDelay > TimeSpan.Zero
            && batch.Count < _options.MaxBatchSize
            && _channel.Reader.Count == 0
            && Volatile.Read(ref _universalClearPending) == 0)
         {
            try
            {
               await Task.Delay(_options.MaxBatchDelay, _options.TimeProvider, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
               break;
            }
         }

         while (batch.Count < _options.MaxBatchSize && _channel.Reader.TryPeek(out var candidate))
         {
            var addsOrigin = !uniqueOrigins.Contains(candidate.OriginNodeId);
            if (addsOrigin && uniqueOrigins.Count >= MqttInvalidationWireCodec.MaxOriginsPerBatch)
            {
               break;
            }

            var nextOrigins = uniqueOrigins.Count + (addsOrigin ? 1 : 0);
            var nextTotalKeyBytes = totalKeyBytes + candidate.Key.Length;
            var nextEstimated = EstimateBatchBytes(nextOrigins, batch.Count + 1, nextTotalKeyBytes);

            if (nextEstimated > _options.MaxPayloadBytes)
            {
               break;
            }

            if (!_channel.Reader.TryRead(out var dequeued))
            {
               break;
            }

            batch.Add(dequeued);
            uniqueOrigins.Add(dequeued.OriginNodeId);
            totalKeyBytes = nextTotalKeyBytes;
         }

         if (Volatile.Read(ref _universalClearPending) != 0)
         {
            continue;
         }

         buffer.ResetWrittenCount();
         if (batch.Count == 1)
         {
            MqttInvalidationWireCodec.WriteSingleKey(buffer, _serverInstanceId, batch[0].OriginNodeId, batch[0].Key);
         }
         else
         {
            MqttInvalidationWireCodec.WriteKeyBatch(buffer, _serverInstanceId, CollectionsMarshal.AsSpan(batch));
         }

         var published = await PublishFrameAsync(buffer.WrittenMemory, batch.Count, ct).ConfigureAwait(false);
         if (!published)
         {
            MarkReconnectClear();
            await HandlePublishDisconnectAsync().ConfigureAwait(false);
         }
      }
   }

   private static int EstimateBatchBytes(int originCount, int keyCount, int totalKeyBytes)
   {
      return MqttInvalidationWireCodec.HeaderSize
         + sizeof(byte)
         + (originCount * MqttInvalidationWireCodec.GuidSize)
         + sizeof(ushort)
         + (keyCount * (sizeof(byte) + sizeof(ushort)))
         + totalKeyBytes;
   }

   private bool TryTakePendingClear(out Guid originNodeId)
   {
      lock (_clearLock)
      {
         if (!_clearPending)
         {
            originNodeId = Guid.Empty;
            return false;
         }

         originNodeId = _clearOriginNodeId;
         _clearPending = false;
         _clearOriginNodeId = Guid.Empty;
         Volatile.Write(ref _universalClearPending, 0);
         return true;
      }
   }

   private void DiscardQueuedKeys()
   {
      var count = _channel.Reader.Count;
      for (var i = 0; i < count; i++)
      {
         if (!_channel.Reader.TryRead(out _))
         {
            break;
         }
      }
   }

   private async Task<bool> TryConnectAsync(CancellationToken ct)
   {
      await DisconnectClientAsync(CancellationToken.None).ConfigureAwait(false);

      IMqttClient? client = null;
      IDisposable? disconnectReg = null;
      try
      {
         client = MqttConnectionHelper.CreateClient(_options);
         var capturedClient = client;
         disconnectReg = client.AddDisconnectedHandler((ctx, token) => OnClientDisconnectedAsync(capturedClient, ctx, token));

         var connectOptions = MqttConnectionHelper.BuildConnectOptions(_options, "pub");
         var result = await client.ConnectAsync(connectOptions, ct).ConfigureAwait(false);

         if (result.Failed || result.Success.ReasonCode != ConnectReasonCode.Success)
         {
            var reason = result.Failed ? result.Error.ToString() : result.Success.ReasonCode.ToString();
            LogConnectFailed(_logger, _options.Host, _options.Port, reason);
            disconnectReg.Dispose();
            await client.DisposeAsync().ConfigureAwait(false);
            return false;
         }

         Volatile.Write(ref _client, client);
         _disconnectReg = disconnectReg;

         var wasConnectedBefore = Interlocked.Exchange(ref _hasConnectedOnce, 1) != 0;
         if (wasConnectedBefore)
         {
            Volatile.Write(ref _needsReconnectClear, 1);
         }

         Volatile.Write(ref _connected, 1);
         LogConnected(_logger, _options.Host, _options.Port, _options.Topic, _serverInstanceId);
         return true;
      }
      catch (OperationCanceledException)
      {
         disconnectReg?.Dispose();
         if (client is not null)
         {
            try
            {
               await client.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
               // ignored
            }
         }

         return false;
      }
      catch (Exception ex)
      {
         LogConnectFailed(_logger, _options.Host, _options.Port, ex.Message);
         disconnectReg?.Dispose();
         if (client is not null)
         {
            try
            {
               await client.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
               // ignored
            }
         }

         return false;
      }
   }

   private ValueTask OnClientDisconnectedAsync(IMqttClient sourceClient, ClientDisconnectedContext context, CancellationToken ct)
   {
      if (!ReferenceEquals(sourceClient, Volatile.Read(ref _client)))
      {
         return ValueTask.CompletedTask;
      }

      Volatile.Write(ref _connected, 0);
      Volatile.Write(ref _needsReconnectClear, 1);
      LogDisconnected(_logger, _options.Host, _options.Port, context.ReasonString ?? context.ReasonCode.ToString());
      SignalWorker();
      return ValueTask.CompletedTask;
   }

   private async Task<bool> PublishFrameAsync(ReadOnlyMemory<byte> payload, int keyCount, CancellationToken ct)
   {
      var client = Volatile.Read(ref _client);
      if (client is null || !client.IsConnected)
      {
         return false;
      }

      try
      {
         var publishOptions = PublishOptions.Create()
            .WithTopic(_topicUtf8Bytes)
            .WithPayload(payload)
            .WithQualityOfService(_options.QualityOfService)
            .WithRetain(false)
            .WithMessageExpiryInterval((uint)_options.MessageExpirySeconds)
            .Build();

         var result = await client.PublishAsync(publishOptions, ct).ConfigureAwait(false);
         if (result.Failed)
         {
            LogPublishFailed(_logger, _options.Topic, result.Error.ToString());
            return false;
         }

         var code = result.Success.ReasonCode;
         if (code is not (PubAckReasonCode.Success or PubAckReasonCode.NoMatchingSubscribers))
         {
            LogPublishFailed(_logger, _options.Topic, code.ToString());
            return false;
         }

         Interlocked.Increment(ref _publishedFrameCount);
         if (keyCount > 0)
         {
            Interlocked.Add(ref _publishedKeyCount, keyCount);
         }

         return true;
      }
      catch (OperationCanceledException)
      {
         return false;
      }
      catch (Exception ex)
      {
         LogPublishFailed(_logger, _options.Topic, ex.Message);
         return false;
      }
   }

   private async Task HandlePublishDisconnectAsync()
   {
      Volatile.Write(ref _connected, 0);
      Volatile.Write(ref _needsReconnectClear, 1);
      await DisconnectClientAsync(CancellationToken.None).ConfigureAwait(false);
   }

   private async Task DisconnectClientAsync(CancellationToken ct)
   {
      Volatile.Write(ref _connected, 0);

      var disconnectReg = Interlocked.Exchange(ref _disconnectReg, null);
      disconnectReg?.Dispose();

      var client = Interlocked.Exchange(ref _client, null);
      if (client is null)
      {
         return;
      }

      try
      {
         if (client.IsConnected)
         {
            var disconnect = DisconnectOptions.Create()
               .WithReasonCode(DisconnectReasonCode.NormalDisconnection)
               .Build();
            await client.DisconnectAsync(disconnect, ct).ConfigureAwait(false);
         }
      }
      catch
      {
         // ignored
      }

      try
      {
         await client.DisposeAsync().ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }
   }
}
