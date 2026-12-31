using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Mqtt.Internal;
using Beskar.Cache.Mqtt.Options;
using Beskar.Cache.Mqtt.Protocol;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Builders.Subscribing;
using Beskar.Mqtt.Common.Handlers.Contexts;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Beskar.Cache.Mqtt.Subscriber;

/// <summary>
/// MQTT v5.0 cache invalidation subscriber that receives compact binary invalidations on a single topic,
/// enforces <c>NoLocal</c> and non-retained delivery, and notifies an <see cref="ICacheInvalidationHandler"/>
/// on invalidations and connectivity transitions.
/// </summary>
public sealed partial class MqttCacheInvalidationSubscriber : ICacheInvalidationSubscriber
{
   private readonly MqttCacheInvalidationOptions _options;
   private readonly ILogger<MqttCacheInvalidationSubscriber> _logger;
   private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
   private readonly SemaphoreSlim _reconnectSignal = new(0, 1);

   private ICacheInvalidationHandler? _handler;
   private CancellationTokenSource? _runCts;
   private Task? _reconnectLoopTask;
   private IMqttClient? _client;
   private IDisposable? _messageReg;
   private IDisposable? _disconnectReg;
   private int _connected;
   private int _notifiedConnected;
   private int _started;
   private int _disposed;
   private long _receivedMessageCount;
   private long _rejectedMessageCount;

   /// <summary>Initializes a new <see cref="MqttCacheInvalidationSubscriber"/> with the specified MQTT options.</summary>
   public MqttCacheInvalidationSubscriber(
      MqttCacheInvalidationOptions options,
      ILogger<MqttCacheInvalidationSubscriber>? logger = null)
   {
      ArgumentNullException.ThrowIfNull(options);

      _options = options.Clone();
      _options.ValidateAndThrow();

      _logger = logger ?? NullLogger<MqttCacheInvalidationSubscriber>.Instance;
   }

   /// <inheritdoc />
   public bool IsConnected => Volatile.Read(ref _connected) != 0;

   /// <summary>Gets the total number of valid invalidation frames dispatched to the handler.</summary>
   public long ReceivedMessageCount => Volatile.Read(ref _receivedMessageCount);

   /// <summary>Gets the total number of malformed, retained, or wrong-topic messages rejected.</summary>
   public long RejectedMessageCount => Volatile.Read(ref _rejectedMessageCount);

   /// <inheritdoc />
   public async ValueTask StartAsync(ICacheInvalidationHandler handler, CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(handler);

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

         _handler = handler;
         var runCts = new CancellationTokenSource();
         _runCts = runCts;
         Volatile.Write(ref _started, 1);

         var connected = await TryConnectAndSubscribeAsync(ct).ConfigureAwait(false);
         if (!connected)
         {
            SignalReconnect();
         }

         _reconnectLoopTask = Task.Run(() => RunReconnectLoopAsync(runCts.Token), CancellationToken.None);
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

         SignalReconnect();

         var reconnectTask = Interlocked.Exchange(ref _reconnectLoopTask, null);
         if (reconnectTask is not null)
         {
            try
            {
               await reconnectTask.ConfigureAwait(false);
            }
            catch
            {
               // ignored
            }
         }

         var wasConnected = Interlocked.Exchange(ref _notifiedConnected, 0) != 0;
         await DisconnectClientAsync(ct).ConfigureAwait(false);

         if (wasConnected)
         {
            NotifyConnectionState(false);
         }

         Volatile.Write(ref _connected, 0);
         runCts?.Dispose();
      }
      finally
      {
         _lifecycleGate.Release();
      }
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

   private void SignalReconnect()
   {
      try
      {
         if (_reconnectSignal.CurrentCount == 0)
         {
            _reconnectSignal.Release();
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

   private async Task RunReconnectLoopAsync(CancellationToken ct)
   {
      var attempt = 0;

      while (!ct.IsCancellationRequested)
      {
         if (Volatile.Read(ref _connected) != 0)
         {
            attempt = 0;
            try
            {
               await _reconnectSignal.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
               break;
            }

            continue;
         }

         var delay = MqttConnectionHelper.ComputeBackoffDelay(_options, attempt++);
         try
         {
            await Task.Delay(delay, _options.TimeProvider, ct).ConfigureAwait(false);
         }
         catch (OperationCanceledException)
         {
            break;
         }

         if (Volatile.Read(ref _connected) == 0)
         {
            var connected = await TryConnectAndSubscribeAsync(ct).ConfigureAwait(false);
            if (connected)
            {
               attempt = 0;
            }
         }
      }
   }

   private async Task<bool> TryConnectAndSubscribeAsync(CancellationToken ct)
   {
      await DisconnectClientAsync(CancellationToken.None).ConfigureAwait(false);

      IMqttClient? client = null;
      IDisposable? messageReg = null;
      IDisposable? disconnectReg = null;

      try
      {
         client = MqttConnectionHelper.CreateClient(_options);
         var capturedClient = client;

         messageReg = client.AddMessageReceiveHandler((ctx, token) => OnMessageReceivedAsync(capturedClient, ctx, token));
         disconnectReg = client.AddDisconnectedHandler((ctx, token) => OnClientDisconnectedAsync(capturedClient, ctx, token));

         var connectOptions = MqttConnectionHelper.BuildConnectOptions(_options, "sub");
         var connectResult = await client.ConnectAsync(connectOptions, ct).ConfigureAwait(false);

         if (connectResult.Failed || connectResult.Success.ReasonCode != ConnectReasonCode.Success)
         {
            var reason = connectResult.Failed ? connectResult.Error.ToString() : connectResult.Success.ReasonCode.ToString();
            LogConnectFailed(_logger, _options.Host, _options.Port, reason);
            DisposeRegistrations(messageReg, disconnectReg);
            await client.DisposeAsync().ConfigureAwait(false);
            return false;
         }

         var subscribeOptions = SubscribeOptions.Create()
            .WithTopicFilter(
               _options.Topic,
               _options.QualityOfService,
               noLocal: true,
               retainAsPublished: true,
               retainHandling: RetainHandlingType.DoNotSend)
            .Build();

         var subResult = await client.SubscribeAsync(subscribeOptions, ct).ConfigureAwait(false);
         if (subResult.Failed
            || subResult.Success.Subscriptions.Count == 0
            || !MqttConnectionHelper.IsSubscribeGranted(subResult.Success.Subscriptions[0].ReasonCode))
         {
            var reason = subResult.Failed
               ? subResult.Error.ToString()
               : subResult.Success.Subscriptions.Count == 0
                  ? "No subscription result returned."
                  : subResult.Success.Subscriptions[0].ReasonCode.ToString();

            LogConnectFailed(_logger, _options.Host, _options.Port, reason);
            DisposeRegistrations(messageReg, disconnectReg);
            await SafeDisconnectAndDisposeAsync(client).ConfigureAwait(false);
            return false;
         }

         Volatile.Write(ref _client, client);
         _messageReg = messageReg;
         _disconnectReg = disconnectReg;

         Volatile.Write(ref _notifiedConnected, 1);
         NotifyConnectionState(true);
         Volatile.Write(ref _connected, 1);
         LogConnected(_logger, _options.Host, _options.Port, _options.Topic);
         return true;
      }
      catch (OperationCanceledException)
      {
         DisposeRegistrations(messageReg, disconnectReg);
         if (client is not null)
         {
            await SafeDisconnectAndDisposeAsync(client).ConfigureAwait(false);
         }

         return false;
      }
      catch (Exception ex)
      {
         LogConnectFailed(_logger, _options.Host, _options.Port, ex.Message);
         DisposeRegistrations(messageReg, disconnectReg);
         if (client is not null)
         {
            await SafeDisconnectAndDisposeAsync(client).ConfigureAwait(false);
         }

         return false;
      }
   }

   private ValueTask OnMessageReceivedAsync(IMqttClient sourceClient, MessageReceiveContext context, CancellationToken ct)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.CompletedTask;
      }

      var activeClient = Volatile.Read(ref _client);
      if (activeClient is not null && !ReferenceEquals(sourceClient, activeClient))
      {
         return ValueTask.CompletedTask;
      }

      var message = context.Message;
      if (message.Retain || !string.Equals(message.Topic, _options.Topic, StringComparison.Ordinal))
      {
         Interlocked.Increment(ref _rejectedMessageCount);
         LogIgnoredPayload(_logger, message.Topic);
         return ValueTask.CompletedTask;
      }

      var handler = _handler;
      if (handler is null)
      {
         return ValueTask.CompletedTask;
      }

      try
      {
         if (MqttInvalidationWireCodec.TryDispatch(message.Payload.Span, handler))
         {
            Interlocked.Increment(ref _receivedMessageCount);
         }
         else
         {
            Interlocked.Increment(ref _rejectedMessageCount);
            LogIgnoredPayload(_logger, message.Topic);
         }
      }
      catch (Exception ex)
      {
         LogHandlerError(_logger, ex.Message);
      }

      return ValueTask.CompletedTask;
   }

   private ValueTask OnClientDisconnectedAsync(IMqttClient sourceClient, ClientDisconnectedContext context, CancellationToken ct)
   {
      if (!ReferenceEquals(sourceClient, Volatile.Read(ref _client)))
      {
         return ValueTask.CompletedTask;
      }

      var wasConnected = Interlocked.Exchange(ref _notifiedConnected, 0) != 0;
      LogDisconnected(_logger, _options.Host, _options.Port, context.ReasonString ?? context.ReasonCode.ToString());

      if (wasConnected)
      {
         NotifyConnectionState(false);
      }

      Volatile.Write(ref _connected, 0);
      SignalReconnect();
      return ValueTask.CompletedTask;
   }

   private void NotifyConnectionState(bool isConnected)
   {
      var handler = _handler;
      if (handler is null)
      {
         return;
      }

      try
      {
         handler.OnConnectionStateChanged(isConnected);
      }
      catch (Exception ex)
      {
         LogHandlerError(_logger, ex.Message);
      }
   }

   private async Task DisconnectClientAsync(CancellationToken ct)
   {
      var msgReg = Interlocked.Exchange(ref _messageReg, null);
      var discReg = Interlocked.Exchange(ref _disconnectReg, null);
      DisposeRegistrations(msgReg, discReg);

      var client = Interlocked.Exchange(ref _client, null);
      if (client is not null)
      {
         await SafeDisconnectAndDisposeAsync(client, ct).ConfigureAwait(false);
      }
   }

   private static void DisposeRegistrations(IDisposable? messageReg, IDisposable? disconnectReg)
   {
      try
      {
         messageReg?.Dispose();
      }
      catch
      {
         // ignored
      }

      try
      {
         disconnectReg?.Dispose();
      }
      catch
      {
         // ignored
      }
   }

   private static async Task SafeDisconnectAndDisposeAsync(IMqttClient client, CancellationToken ct = default)
   {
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
