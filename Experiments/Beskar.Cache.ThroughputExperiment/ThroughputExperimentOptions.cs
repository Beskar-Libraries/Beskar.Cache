using System.Globalization;

namespace Beskar.Cache.ThroughputExperiment;

internal sealed class ThroughputExperimentOptions
{
   public int ClientCount { get; set; } = 16;

   public int PoolLanesPerClient { get; set; } = 2;

   public int WorkersPerClient { get; set; } = 2;

   public int PipelineDepth { get; set; } = 16;

   public int DurationSeconds { get; set; } = 12;

   public int WarmupSeconds { get; set; } = 2;

   public int ReadRatioPercent { get; set; } = 70;

   public int KeysPerCategory { get; set; } = 1024;

   public int BatchSize { get; set; } = 16;

   public bool UseMemoryTransport { get; set; }

   public bool UseAuth { get; set; } = true;

   public bool ShowHelp { get; set; }

   public static ThroughputExperimentOptions Parse(string[] args)
   {
      var options = new ThroughputExperimentOptions();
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

         if (TryReadInt(args, ref i, "--clients", out var clients))
         {
            options.ClientCount = Math.Clamp(clients, 1, 512);
         }
         else if (TryReadInt(args, ref i, "--lanes", out var lanes))
         {
            options.PoolLanesPerClient = Math.Clamp(lanes, 1, 32);
         }
         else if (TryReadInt(args, ref i, "--workers", out var workers))
         {
            options.WorkersPerClient = Math.Clamp(workers, 1, 32);
         }
         else if (TryReadInt(args, ref i, "--pipeline", out var pipeline))
         {
            options.PipelineDepth = Math.Clamp(pipeline, 1, 256);
         }
         else if (TryReadInt(args, ref i, "--duration", out var duration))
         {
            options.DurationSeconds = Math.Clamp(duration, 1, 3600);
         }
         else if (TryReadInt(args, ref i, "--warmup", out var warmup))
         {
            options.WarmupSeconds = Math.Clamp(warmup, 0, 60);
         }
         else if (TryReadInt(args, ref i, "--read-ratio", out var readRatio))
         {
            options.ReadRatioPercent = Math.Clamp(readRatio, 0, 100);
         }
         else if (TryReadInt(args, ref i, "--keys", out var keys))
         {
            options.KeysPerCategory = Math.Clamp(keys, 64, 100_000);
         }
         else if (TryReadInt(args, ref i, "--batch-size", out var batchSize))
         {
            options.BatchSize = Math.Clamp(batchSize, 2, 128);
         }
         else if (string.Equals(arg, "--memory", StringComparison.OrdinalIgnoreCase))
         {
            options.UseMemoryTransport = true;
         }
         else if (string.Equals(arg, "--no-auth", StringComparison.OrdinalIgnoreCase))
         {
            options.UseAuth = false;
         }
      }

      if (!hasExplicitArgs && !Console.IsInputRedirected)
      {
         Console.WriteLine("Press ENTER to accept defaults, or enter custom values:");
         Console.WriteLine();
         options.ClientCount = PromptInt("Clients (N distinct RemoteCacheClients)", options.ClientCount, 1, 512);
         options.PoolLanesPerClient = PromptInt("TCP pool lanes per client", options.PoolLanesPerClient, 1, 32);
         options.WorkersPerClient = PromptInt("Worker tasks per client", options.WorkersPerClient, 1, 32);
         options.PipelineDepth = PromptInt("Pipelined ops per worker wave", options.PipelineDepth, 1, 256);
         options.DurationSeconds = PromptInt("Duration (seconds)", options.DurationSeconds, 1, 3600);
         options.ReadRatioPercent = PromptInt("Read ratio (0-100%)", options.ReadRatioPercent, 0, 100);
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
