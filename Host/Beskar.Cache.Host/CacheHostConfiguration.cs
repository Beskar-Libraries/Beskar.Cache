using System.Globalization;
using System.Net;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Protocol.Constants;

namespace Beskar.Cache.Host;

internal sealed class CacheHostConfiguration
{
   public IPAddress BindAddress { get; init; } = IPAddress.Loopback;

   public int Port { get; init; } = CacheProtocolConstants.DefaultPort;

   public long MaxMemoryMegabytes { get; init; } = 256;

   public long MaxScratchMegabytes { get; init; } = 64;

   public int HandshakeTimeoutMs { get; init; } = 10_000;

   public double EvictionTargetRatio { get; init; } = 0.95;

   public int ShardCount { get; init; } = Math.Clamp(Environment.ProcessorCount * 4, 16, 256);

   public int MaxConnections { get; init; } = 4096;

   public CacheEvictionPolicy EvictionPolicy { get; init; } = CacheEvictionPolicy.Sieve;

   public bool AllowClear { get; init; }

   public string? AuthToken { get; init; }

   public bool ShowHelp { get; init; }

   public static CacheHostConfiguration Parse(string[] args)
   {
      var hostStr = Environment.GetEnvironmentVariable("BESKAR_CACHE_HOST") ?? "127.0.0.1";
      var port = ParseInt(Environment.GetEnvironmentVariable("BESKAR_CACHE_PORT"), CacheProtocolConstants.DefaultPort);
      var maxMemMb = ParseLong(Environment.GetEnvironmentVariable("BESKAR_CACHE_MAX_MEMORY_MB"), 256);
      var maxScratchMb = ParseLong(Environment.GetEnvironmentVariable("BESKAR_CACHE_MAX_SCRATCH_MB"), 64);
      var handshakeTimeoutMs = ParseInt(Environment.GetEnvironmentVariable("BESKAR_CACHE_HANDSHAKE_TIMEOUT_MS"), 10_000);
      var evictionRatio = ParseDouble(Environment.GetEnvironmentVariable("BESKAR_CACHE_EVICTION_RATIO"), 0.95);
      var shards = ParseInt(Environment.GetEnvironmentVariable("BESKAR_CACHE_SHARDS"), Math.Clamp(Environment.ProcessorCount * 4, 16, 256));
      var maxConn = ParseInt(Environment.GetEnvironmentVariable("BESKAR_CACHE_MAX_CONNECTIONS"), 4096);
      var allowClear = ParseBool(Environment.GetEnvironmentVariable("BESKAR_CACHE_ALLOW_CLEAR"), false);
      var authToken = Environment.GetEnvironmentVariable("BESKAR_CACHE_AUTH_TOKEN");
      var eviction = CacheEvictionPolicy.Sieve;
      var showHelp = false;

      for (var i = 0; i < args.Length; i++)
      {
         var arg = args[i];
         if (arg.Equals("--help", StringComparison.OrdinalIgnoreCase) || arg.Equals("-h", StringComparison.OrdinalIgnoreCase))
         {
            showHelp = true;
         }
         else if (arg.Equals("--host", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            hostStr = args[++i];
         }
         else if (arg.Equals("--port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            port = ParseInt(args[++i], port);
         }
         else if (arg.Equals("--max-memory-mb", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            maxMemMb = ParseLong(args[++i], maxMemMb);
         }
         else if (arg.Equals("--max-scratch-mb", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            maxScratchMb = ParseLong(args[++i], maxScratchMb);
         }
         else if (arg.Equals("--handshake-timeout-ms", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            handshakeTimeoutMs = ParseInt(args[++i], handshakeTimeoutMs);
         }
         else if (arg.Equals("--eviction-ratio", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            evictionRatio = ParseDouble(args[++i], evictionRatio);
         }
         else if (arg.Equals("--shards", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            shards = ParseInt(args[++i], shards);
         }
         else if (arg.Equals("--max-connections", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            maxConn = ParseInt(args[++i], maxConn);
         }
         else if (arg.Equals("--auth-token", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            authToken = args[++i];
         }
         else if (arg.Equals("--allow-clear", StringComparison.OrdinalIgnoreCase))
         {
            allowClear = true;
         }
         else if (arg.Equals("--disallow-clear", StringComparison.OrdinalIgnoreCase))
         {
            allowClear = false;
         }
         else if (arg.Equals("--reject-on-full", StringComparison.OrdinalIgnoreCase))
         {
            eviction = CacheEvictionPolicy.RejectWrites;
         }
      }

      if (showHelp)
      {
         return new CacheHostConfiguration
         {
            ShowHelp = true
         };
      }

      if (!IPAddress.TryParse(hostStr, out var bindAddress))
      {
         throw new ArgumentException($"Invalid bind IP address '{hostStr}'.", nameof(args));
      }

      return new CacheHostConfiguration
      {
         BindAddress = bindAddress,
         Port = Math.Clamp(port, 0, 65535),
         MaxMemoryMegabytes = Math.Max(0, maxMemMb),
         MaxScratchMegabytes = Math.Max(0, maxScratchMb),
         HandshakeTimeoutMs = Math.Max(0, handshakeTimeoutMs),
         EvictionTargetRatio = Math.Clamp(evictionRatio, 0.55, 1.0),
         ShardCount = Math.Clamp(shards, 1, 1024),
         MaxConnections = Math.Max(1, maxConn),
         EvictionPolicy = eviction,
         AllowClear = allowClear,
         AuthToken = string.IsNullOrEmpty(authToken) ? null : authToken
      };
   }

   private static int ParseInt(string? raw, int fallback)
   {
      return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
         ? parsed
         : fallback;
   }

   private static long ParseLong(string? raw, long fallback)
   {
      return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
         ? parsed
         : fallback;
   }

   private static double ParseDouble(string? raw, double fallback)
   {
      return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
         && double.IsFinite(parsed)
         ? parsed
         : fallback;
   }

   private static bool ParseBool(string? raw, bool fallback)
   {
      return bool.TryParse(raw, out var parsed) ? parsed : fallback;
   }
}
