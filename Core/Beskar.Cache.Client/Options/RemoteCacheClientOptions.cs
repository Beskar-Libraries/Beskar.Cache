using Beskar.Cache.Protocol.Constants;
using Beskar.Validation.Contracts.Attributes;
using Beskar.Validation.Contracts.Enums;
using Beskar.Validation.Engine;
using RemoteCacheClient = Beskar.Cache.Client.Client.RemoteCacheClient;

namespace Beskar.Cache.Client.Options;

/// <summary>
/// Configures connection timeouts, reconnection, slot-affinitized connection pooling, outbound write batching,
/// multiplexing concurrency, and authentication for <see cref="RemoteCacheClient"/>.
/// </summary>
[Validate]
public sealed partial class RemoteCacheClientOptions
{
   /// <summary>Gets or sets the timeout for establishing a transport connection and completing the binary <c>Hello</c> handshake.</summary>
   [GreaterThan("00:00:00")]
   public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);

   /// <summary>Gets or sets the default per-operation timeout awaiting a binary server response.</summary>
   [GreaterThan("00:00:00")]
   public TimeSpan OperationTimeout { get; set; } = TimeSpan.FromSeconds(5);

   /// <summary>Gets or sets whether the client automatically connects or reconnects on demand when disconnected.</summary>
   public bool AutoReconnect { get; set; } = true;

   /// <summary>
   /// Gets or sets the number of parallel persistent connections opened per target host (1..64).
   /// Keys are deterministically pinned to lanes by CRC-16 slot so per-key FIFO ordering is strictly preserved.
   /// </summary>
   [Range(1, 64)]
   public int ConnectionPoolSize { get; set; } = 1;

   /// <summary>Gets or sets the maximum number of queued outbound frames coalesced per socket flush.</summary>
   [Positive]
   public int MaxWriteBatchSize { get; set; } = 64;

   /// <summary>Gets or sets the maximum number of concurrent in-flight multiplexed requests allowed across the client.</summary>
   [Positive]
   public int MaxInFlightRequests { get; set; } = 4096;

   /// <summary>Gets or sets the maximum allowed binary frame body size in bytes.</summary>
   [Min(1024)]
   public int MaxFrameBodyBytes { get; set; } = CacheProtocolConstants.DefaultMaxFrameBodyBytes;

   /// <summary>Gets or sets the maximum UTF-8 key length accepted before sending.</summary>
   [Range(1, ushort.MaxValue)]
   public int MaxKeyLengthBytes { get; set; } = 1024;

   /// <summary>Gets or sets an optional shared authentication token sent during the binary <c>Hello</c> handshake.</summary>
   [Sensitive]
   [MaxLength(ushort.MaxValue, Mode = StringLengthMode.Utf8Bytes)]
   public string? AuthToken { get; set; }

   /// <summary>
   /// Gets or sets an optional 16-byte client node identifier advertised in the binary <c>Hello</c> handshake
   /// so centralized invalidation publishers can tag mutations with this node's origin identity.
   /// </summary>
   public Guid ClientNodeId { get; set; }

   /// <summary>Gets or sets the clock provider used for operation deadline sweeping and deterministic timeout testing.</summary>
   [NotNull]
   public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

   /// <summary>Validates all configured client bounds using <c>Beskar.Validation</c> and throws an <see cref="ArgumentException"/> if any option is invalid.</summary>
   public void ValidateAndThrow()
   {
      if (!this.TryValidate(out var failure))
      {
         throw new ArgumentException(failure.FormatSummary());
      }
   }
}
