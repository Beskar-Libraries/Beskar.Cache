using System.Globalization;

namespace Beskar.Cache.MqttChaosSimulator;

internal sealed class MqttChaosOptions
{
   public int DurationSeconds { get; init; } = 10;

   public int TieredNodeCount { get; init; } = 4;

   public int KeySpaceSize { get; init; } = 64;

   public int WorkersPerNode { get; init; } = 2;

   public int BrokerRestartCount { get; init; } = 2;

   public int Seed { get; init; } = 1337;

   public int ReportIntervalSeconds { get; init; } = 2;

   public bool ShowHelp { get; init; }

   public static MqttChaosOptions Parse(string[] args)
   {
      var duration = 10;
      var nodes = 4;
      var keys = 64;
      var workersPerNode = 2;
      var brokerRestarts = 2;
      var seed = 1337;
      var reportInterval = 2;
      var showHelp = false;

      for (var i = 0; i < args.Length; i++)
      {
         var arg = args[i];
         if (arg.Equals("--help", StringComparison.OrdinalIgnoreCase) || arg.Equals("-h", StringComparison.OrdinalIgnoreCase))
         {
            showHelp = true;
         }
         else if (arg.Equals("--duration", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            duration = Math.Clamp(ParseInt(args[++i], duration), 2, 3600);
         }
         else if (arg.Equals("--nodes", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            nodes = Math.Clamp(ParseInt(args[++i], nodes), 2, 16);
         }
         else if (arg.Equals("--keys", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            keys = Math.Clamp(ParseInt(args[++i], keys), 8, 4096);
         }
         else if (arg.Equals("--workers-per-node", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            workersPerNode = Math.Clamp(ParseInt(args[++i], workersPerNode), 1, 16);
         }
         else if (arg.Equals("--broker-restarts", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            brokerRestarts = Math.Clamp(ParseInt(args[++i], brokerRestarts), 0, 20);
         }
         else if (arg.Equals("--seed", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            seed = ParseInt(args[++i], seed);
         }
         else if (arg.Equals("--report", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
         {
            reportInterval = Math.Clamp(ParseInt(args[++i], reportInterval), 1, 30);
         }
      }

      return new MqttChaosOptions
      {
         DurationSeconds = duration,
         TieredNodeCount = nodes,
         KeySpaceSize = keys,
         WorkersPerNode = workersPerNode,
         BrokerRestartCount = brokerRestarts,
         Seed = seed,
         ReportIntervalSeconds = reportInterval,
         ShowHelp = showHelp
      };
   }

   private static int ParseInt(string raw, int fallback)
   {
      return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
         ? parsed
         : fallback;
   }
}
