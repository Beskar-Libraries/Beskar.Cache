using System.Globalization;

namespace Beskar.Cache.ChaosSimulator;

internal sealed class ChaosSimulatorOptions
{
   public ChaosProfileKind Profile { get; set; } = ChaosProfileKind.TotalChaos;

   public int ConcurrentWorkers { get; set; } = 36;

   public int DurationSeconds { get; set; } = 15;

   public int ReportIntervalSeconds { get; set; } = 3;

   public int ServerMaxMemoryMb { get; set; } = 16;

   public int ServerMaxScratchMb { get; set; } = 8;

   public int HandshakeTimeoutMs { get; set; } = 350;

   public int Seed { get; set; } = 20261231;

   public bool ShowHelp { get; set; }

   public static ChaosSimulatorOptions Parse(string[] args)
   {
      var options = new ChaosSimulatorOptions();
      var hasExplicitArgs = args.Length > 0;

      for (var i = 0; i < args.Length; i++)
      {
         var arg = args[i];
         if (string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase)
            || string.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase))
         {
            options.ShowHelp = true;
            return options;
         }

         if (TryReadInt(args, ref i, "--profile", out var profileNum) && profileNum >= 1 && profileNum <= 6)
         {
            options.Profile = (ChaosProfileKind)profileNum;
         }
         else if (TryReadInt(args, ref i, "--clients", out var clients))
         {
            options.ConcurrentWorkers = Math.Clamp(clients, 7, 256);
         }
         else if (TryReadInt(args, ref i, "--duration", out var duration))
         {
            options.DurationSeconds = Math.Clamp(duration, 3, 3600);
         }
         else if (TryReadInt(args, ref i, "--interval", out var interval))
         {
            options.ReportIntervalSeconds = Math.Clamp(interval, 1, 60);
         }
         else if (TryReadInt(args, ref i, "--max-memory-mb", out var maxMemMb))
         {
            options.ServerMaxMemoryMb = Math.Clamp(maxMemMb, 2, 1024);
         }
         else if (TryReadInt(args, ref i, "--max-scratch-mb", out var maxScratchMb))
         {
            options.ServerMaxScratchMb = Math.Clamp(maxScratchMb, 1, 256);
         }
         else if (TryReadInt(args, ref i, "--handshake-timeout-ms", out var hsMs))
         {
            options.HandshakeTimeoutMs = Math.Clamp(hsMs, 100, 10_000);
         }
         else if (TryReadInt(args, ref i, "--seed", out var seed))
         {
            options.Seed = seed;
         }
      }

      if (!hasExplicitArgs && !Console.IsInputRedirected)
      {
         Console.WriteLine("Select Chaos Profile:");
         Console.WriteLine("  1. BaselineClean (clean link, all archetypes)");
         Console.WriteLine("  2. FlakyAndAbruptDisconnects (connect failures & mid-flight kills)");
         Console.WriteLine("  3. SlowAndBackpressured (latency jitter, trickle splits, slowloris)");
         Console.WriteLine("  4. CorruptAndHostileFrames (bit flips, fuzz frames, auth abuse)");
         Console.WriteLine("  5. MemoryAndConnectionChurn (rapid connect/kill churn & eviction thrashing)");
         Console.WriteLine("  6. TotalChaos (all profiles combined)");

         var chosen = PromptInt("Profile (1-6)", (int)options.Profile, 1, 6);
         options.Profile = (ChaosProfileKind)chosen;
         options.ConcurrentWorkers = PromptInt("Concurrent chaos workers", options.ConcurrentWorkers, 7, 256);
         options.DurationSeconds = PromptInt("Duration (seconds)", options.DurationSeconds, 3, 3600);
         options.ReportIntervalSeconds = PromptInt("Stats report interval (seconds)", options.ReportIntervalSeconds, 1, 60);
      }

      return options;
   }

   private static bool TryReadInt(string[] args, ref int index, string flag, out int value)
   {
      value = 0;
      if (!string.Equals(args[index], flag, StringComparison.OrdinalIgnoreCase) || index + 1 >= args.Length)
      {
         return false;
      }

      if (int.TryParse(args[index + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
      {
         index++;
         return true;
      }

      return false;
   }

   private static int PromptInt(string label, int defaultValue, int min, int max)
   {
      Console.Write(string.Create(CultureInfo.InvariantCulture, $"  {label} [{defaultValue}]: "));
      var input = Console.ReadLine();
      if (int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
      {
         return Math.Clamp(parsed, min, max);
      }

      return defaultValue;
   }
}
