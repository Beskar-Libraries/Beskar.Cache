using System.Net;
using System.Text;
using Beskar.Mqtt.Common.Interfaces;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Networking.Transports.Tcp;
using Beskar.Validation.Contracts.Attributes;
using Beskar.Validation.Engine;

namespace Beskar.Cache.Mqtt.Options;

/// <summary>
/// Configures MQTT v5.0 broker connectivity, topic routing, micro-batching, and backpressure behavior
/// for <c>Beskar.Cache.Mqtt</c> invalidation publishers and subscribers.
/// </summary>
[Validate]
public sealed partial class MqttCacheInvalidationOptions
{
   /// <summary>Gets or sets the MQTT broker host name or IP address.</summary>
   [NotEmpty]
   public string Host { get; set; } = "127.0.0.1";

   /// <summary>Gets or sets the MQTT broker TCP port (default 1883).</summary>
   [Range(1, 65535)]
   public int Port { get; set; } = 1883;

   /// <summary>Gets or sets the single MQTT topic used for invalidation frames (must not contain wildcard characters).</summary>
   [NotEmpty]
   public string Topic { get; set; } = "beskar/cache/inv";

   /// <summary>Gets or sets an optional MQTT client identifier (auto-generated when omitted).</summary>
   public string? ClientId { get; set; }

   /// <summary>Gets or sets an optional MQTT broker username.</summary>
   public string? Username { get; set; }

   /// <summary>Gets or sets an optional MQTT broker password.</summary>
   [Sensitive]
   public string? Password { get; set; }

   /// <summary>Gets or sets whether to enable TLS on the default TCP transport.</summary>
   public bool UseTls { get; set; }

   /// <summary>Gets or sets optional custom TCP/TLS transport options for MQTT broker connections.</summary>
   public TcpTransportOptions? TcpOptions { get; set; }

   /// <summary>Gets or sets an optional custom endpoint overriding <see cref="Host"/> and <see cref="Port"/> (e.g. for in-memory transports).</summary>
   public EndPoint? EndPoint { get; set; }

   /// <summary>Gets or sets an optional custom <see cref="IMqttClient"/> factory overriding the default TCP transport client.</summary>
   public Func<IMqttClient>? ClientFactory { get; set; }

   /// <summary>Gets or sets the MQTT quality of service level (<see cref="QualityOfServiceType.AtMostOnce"/> or <see cref="QualityOfServiceType.AtLeastOnce"/>).</summary>
   public QualityOfServiceType QualityOfService { get; set; } = QualityOfServiceType.AtLeastOnce;

   /// <summary>Gets or sets the MQTT v5.0 message expiry interval in seconds (1 to 86400).</summary>
   [Range(1, 86400)]
   public int MessageExpirySeconds { get; set; } = 60;

   /// <summary>Gets or sets the MQTT keep-alive interval in seconds (1 to 3600).</summary>
   [Range(1, 3600)]
   public int KeepAliveSeconds { get; set; } = 30;

   /// <summary>Gets or sets the timeout for connecting and subscribing to the MQTT broker.</summary>
   [GreaterThan("00:00:00")]
   public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);

   /// <summary>Gets or sets the initial exponential backoff delay before reconnecting after a broker disconnect.</summary>
   [GreaterThan("00:00:00")]
   public TimeSpan ReconnectBaseDelay { get; set; } = TimeSpan.FromMilliseconds(250);

   /// <summary>Gets or sets the maximum exponential backoff delay between reconnect attempts.</summary>
   [GreaterThan("00:00:00")]
   public TimeSpan ReconnectMaxDelay { get; set; } = TimeSpan.FromSeconds(10);

   /// <summary>Gets or sets the maximum number of queued pending key invalidations before triggering a fail-safe Clear fallback.</summary>
   [Range(16, 1_048_576)]
   public int MaxPendingKeys { get; set; } = 16_384;

   /// <summary>Gets or sets the maximum number of keys coalesced into a single MQTT <c>KeyBatch</c> payload.</summary>
   [Range(1, 4096)]
   public int MaxBatchSize { get; set; } = 128;

   /// <summary>Gets or sets the maximum coalescing wait window after receiving the first key in a batch.</summary>
   [Min("00:00:00")]
   public TimeSpan MaxBatchDelay { get; set; } = TimeSpan.FromMilliseconds(2);

   /// <summary>Gets or sets the maximum serialized MQTT payload size in bytes for a single invalidation frame.</summary>
   [Range(1024, 16 * 1024 * 1024)]
   public int MaxPayloadBytes { get; set; } = 65_536;

   /// <summary>Gets or sets an optional explicit 16-byte server instance identifier (auto-generated when empty).</summary>
   public Guid ServerInstanceId { get; set; }

   /// <summary>Gets or sets the clock provider used for batching delays and reconnect backoff timers.</summary>
   [NotNull]
   public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

   /// <summary>Validates all configured MQTT invalidation options and throws an <see cref="ArgumentException"/> on invalid configuration.</summary>
   public void ValidateAndThrow()
   {
      if (!this.TryValidate(out var failure))
      {
         throw new ArgumentException(failure.FormatSummary());
      }

      if (string.IsNullOrWhiteSpace(Host))
      {
         throw new ArgumentException("MQTT broker Host cannot be empty or whitespace.");
      }

      if (string.IsNullOrWhiteSpace(Topic)
         || Topic.Contains('#', StringComparison.Ordinal)
         || Topic.Contains('+', StringComparison.Ordinal)
         || Topic.Contains('\0', StringComparison.Ordinal)
         || Encoding.UTF8.GetByteCount(Topic) > 1024)
      {
         throw new ArgumentException("MQTT invalidation Topic must be a concrete non-wildcard topic (<= 1024 UTF-8 bytes) without '#', '+', or NUL characters.");
      }

      if (QualityOfService is not (QualityOfServiceType.AtMostOnce or QualityOfServiceType.AtLeastOnce))
      {
         throw new ArgumentException("MQTT invalidation QualityOfService must be AtMostOnce (0) or AtLeastOnce (1).");
      }

      if (ReconnectMaxDelay < ReconnectBaseDelay)
      {
         throw new ArgumentException("ReconnectMaxDelay must be greater than or equal to ReconnectBaseDelay.");
      }
   }

   internal MqttCacheInvalidationOptions Clone()
   {
      return new MqttCacheInvalidationOptions
      {
         Host = Host,
         Port = Port,
         Topic = Topic,
         ClientId = ClientId,
         Username = Username,
         Password = Password,
         UseTls = UseTls,
         TcpOptions = TcpOptions,
         EndPoint = EndPoint,
         ClientFactory = ClientFactory,
         QualityOfService = QualityOfService,
         MessageExpirySeconds = MessageExpirySeconds,
         KeepAliveSeconds = KeepAliveSeconds,
         ConnectTimeout = ConnectTimeout,
         ReconnectBaseDelay = ReconnectBaseDelay,
         ReconnectMaxDelay = ReconnectMaxDelay,
         MaxPendingKeys = MaxPendingKeys,
         MaxBatchSize = MaxBatchSize,
         MaxBatchDelay = MaxBatchDelay,
         MaxPayloadBytes = MaxPayloadBytes,
         ServerInstanceId = ServerInstanceId,
         TimeProvider = TimeProvider
      };
   }
}
