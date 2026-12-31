using System.Globalization;
using System.Net;
using System.Text;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Protocol.Constants;

namespace Beskar.Cache.Host;

internal sealed class CacheHostConfiguration
{
   private const long MaxMegabytes = long.MaxValue / (1024L * 1024L);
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

   public string? MqttHost { get; init; }

   public int MqttPort { get; init; } = 1883;

   public string MqttTopic { get; init; } = "beskar/cache/inv";

   public string? MqttUsername { get; init; }

   public string? MqttPassword { get; init; }

   public bool MqttUseTls { get; init; }

   public int MqttQos { get; init; } = 1;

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
      var mqttHost = Environment.GetEnvironmentVariable("BESKAR_CACHE_MQTT_HOST");
      var mqttPort = ParseInt(Environment.GetEnvironmentVariable("BESKAR_CACHE_MQTT_PORT"), 1883);
      var mqttTopic = Environment.GetEnvironmentVariable("BESKAR_CACHE_MQTT_TOPIC") ?? "beskar/cache/inv";
      var mqttUsername = Environment.GetEnvironmentVariable("BESKAR_CACHE_MQTT_USERNAME");
      var mqttPassword = Environment.GetEnvironmentVariable("BESKAR_CACHE_MQTT_PASSWORD");
      var mqttUseTls = ParseBool(Environment.GetEnvironmentVariable("BESKAR_CACHE_MQTT_TLS"), false);
      var mqttQos = ParseInt(Environment.GetEnvironmentVariable("BESKAR_CACHE_MQTT_QOS"), 1);
      var eviction = CacheEvictionPolicy.Sieve;
      var showHelp = false;

      for (var i = 0; i < args.Length; i++)
      {
         var arg = args[i];
         if (arg.Equals("--help", StringComparison.OrdinalIgnoreCase) || arg.Equals("-h", StringComparison.OrdinalIgnoreCase))
         {
            showHelp = true;
         }
         else if (arg.Equals("--host", StringComparison.OrdinalIgnoreCase))
         {
            hostStr = ReadRequiredArg(args, ref i, arg);
         }
         else if (arg.Equals("--port", StringComparison.OrdinalIgnoreCase))
         {
            port = ParseInt(ReadRequiredArg(args, ref i, arg), port);
         }
         else if (arg.Equals("--max-memory-mb", StringComparison.OrdinalIgnoreCase))
         {
            maxMemMb = ParseLong(ReadRequiredArg(args, ref i, arg), maxMemMb);
         }
         else if (arg.Equals("--max-scratch-mb", StringComparison.OrdinalIgnoreCase))
         {
            maxScratchMb = ParseLong(ReadRequiredArg(args, ref i, arg), maxScratchMb);
         }
         else if (arg.Equals("--handshake-timeout-ms", StringComparison.OrdinalIgnoreCase))
         {
            handshakeTimeoutMs = ParseInt(ReadRequiredArg(args, ref i, arg), handshakeTimeoutMs);
         }
         else if (arg.Equals("--eviction-ratio", StringComparison.OrdinalIgnoreCase))
         {
            evictionRatio = ParseDouble(ReadRequiredArg(args, ref i, arg), evictionRatio);
         }
         else if (arg.Equals("--shards", StringComparison.OrdinalIgnoreCase))
         {
            shards = ParseInt(ReadRequiredArg(args, ref i, arg), shards);
         }
         else if (arg.Equals("--max-connections", StringComparison.OrdinalIgnoreCase))
         {
            maxConn = ParseInt(ReadRequiredArg(args, ref i, arg), maxConn);
         }
         else if (arg.Equals("--auth-token", StringComparison.OrdinalIgnoreCase))
         {
            authToken = ReadRequiredArg(args, ref i, arg);
         }
         else if (arg.Equals("--mqtt-host", StringComparison.OrdinalIgnoreCase))
         {
            mqttHost = ReadRequiredArg(args, ref i, arg);
         }
         else if (arg.Equals("--mqtt-port", StringComparison.OrdinalIgnoreCase))
         {
            mqttPort = ParseInt(ReadRequiredArg(args, ref i, arg), mqttPort);
         }
         else if (arg.Equals("--mqtt-topic", StringComparison.OrdinalIgnoreCase))
         {
            mqttTopic = ReadRequiredArg(args, ref i, arg);
         }
         else if (arg.Equals("--mqtt-username", StringComparison.OrdinalIgnoreCase))
         {
            mqttUsername = ReadRequiredArg(args, ref i, arg);
         }
         else if (arg.Equals("--mqtt-password", StringComparison.OrdinalIgnoreCase))
         {
            mqttPassword = ReadRequiredArg(args, ref i, arg);
         }
         else if (arg.Equals("--mqtt-tls", StringComparison.OrdinalIgnoreCase))
         {
            mqttUseTls = true;
         }
         else if (arg.Equals("--mqtt-qos", StringComparison.OrdinalIgnoreCase))
         {
            mqttQos = ParseInt(ReadRequiredArg(args, ref i, arg), mqttQos);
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

      if (maxMemMb > MaxMegabytes)
      {
         throw new ArgumentException($"--max-memory-mb value '{maxMemMb}' overflows byte limit.", nameof(args));
      }

      if (maxScratchMb > MaxMegabytes)
      {
         throw new ArgumentException($"--max-scratch-mb value '{maxScratchMb}' overflows byte limit.", nameof(args));
      }

      if (!string.IsNullOrEmpty(authToken) && Encoding.UTF8.GetByteCount(authToken) > ushort.MaxValue)
      {
         throw new ArgumentException("Auth token UTF-8 byte length exceeds protocol limit (65535 bytes).", nameof(args));
      }

      var normalizedMqttHost = string.IsNullOrWhiteSpace(mqttHost) ? null : mqttHost.Trim();
      if (normalizedMqttHost is not null)
      {
         if (mqttPort is < 1 or > 65535)
         {
            throw new ArgumentException($"Invalid --mqtt-port '{mqttPort}' (must be 1..65535).", nameof(args));
         }

         if (mqttQos is not (0 or 1))
         {
            throw new ArgumentException($"Invalid --mqtt-qos '{mqttQos}' (must be 0 or 1).", nameof(args));
         }

         if (string.IsNullOrWhiteSpace(mqttTopic)
            || mqttTopic.Contains('#', StringComparison.Ordinal)
            || mqttTopic.Contains('+', StringComparison.Ordinal)
            || mqttTopic.Contains('\0', StringComparison.Ordinal))
         {
            throw new ArgumentException($"Invalid --mqtt-topic '{mqttTopic}'.", nameof(args));
         }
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
         AuthToken = string.IsNullOrEmpty(authToken) ? null : authToken,
         MqttHost = normalizedMqttHost,
         MqttPort = mqttPort,
         MqttTopic = mqttTopic,
         MqttUsername = string.IsNullOrEmpty(mqttUsername) ? null : mqttUsername,
         MqttPassword = string.IsNullOrEmpty(mqttPassword) ? null : mqttPassword,
         MqttUseTls = mqttUseTls,
         MqttQos = mqttQos
      };
   }

   private static string ReadRequiredArg(string[] args, ref int index, string flag)
   {
      if (index + 1 >= args.Length)
      {
         throw new ArgumentException($"Missing value for '{flag}'.", nameof(args));
      }

      return args[++index];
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
