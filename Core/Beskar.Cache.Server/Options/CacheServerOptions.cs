using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Server.Server;
using Beskar.Validation.Contracts.Attributes;
using Beskar.Validation.Contracts.Enums;
using Beskar.Validation.Engine;

namespace Beskar.Cache.Server.Options;

/// <summary>
/// Configures connection limits, binary frame bounds, authentication, and shutdown behavior for <see cref="Server.CacheServer"/>.
/// </summary>
[Validate]
public sealed partial class CacheServerOptions
{
   /// <summary>Gets or sets the maximum number of concurrent client connections accepted by the server.</summary>
   [Positive]
   public int MaxConnections { get; set; } = 4096;

   /// <summary>Gets or sets the maximum allowed binary frame body size in bytes.</summary>
   [Min(1024)]
   public int MaxFrameBodyBytes { get; set; } = CacheProtocolConstants.DefaultMaxFrameBodyBytes;

   /// <summary>
   /// Gets or sets the process-wide maximum transient scratch bytes allowed concurrently for reassembling
   /// multi-segment frames across all sessions (0 disables the throttle).
   /// </summary>
   [NonNegative]
   public long MaxInFlightScratchBytes { get; set; } = 64L * 1024 * 1024;

   /// <summary>
   /// Gets or sets the absolute deadline for a newly connected client to complete authentication when
   /// <see cref="AuthToken"/> is configured (<see cref="TimeSpan.Zero"/> disables the deadline).
   /// </summary>
   [Min("00:00:00")]
   public TimeSpan HandshakeTimeout { get; set; } = TimeSpan.FromSeconds(10);

   /// <summary>Gets or sets whether clients are permitted to execute <c>Clear</c> commands.</summary>
   public bool AllowClear { get; set; } = true;

   /// <summary>Gets or sets an optional shared authentication token required via the binary <c>Hello</c> handshake.</summary>
   [Sensitive]
   [MaxLength(ushort.MaxValue, Mode = StringLengthMode.Utf8Bytes)]
   public string? AuthToken { get; set; }

   /// <summary>Gets or sets the maximum time to wait for active sessions to drain during shutdown.</summary>
   [Min("00:00:00")]
   public TimeSpan ShutdownDrainTimeout { get; set; } = TimeSpan.FromSeconds(5);

   /// <summary>Validates all configured server bounds using <c>Beskar.Validation</c> and throws an <see cref="ArgumentException"/> if any option is invalid.</summary>
   public void ValidateAndThrow()
   {
      if (!this.TryValidate(out var failure))
      {
         throw new ArgumentException(failure.FormatSummary());
      }
   }
}
