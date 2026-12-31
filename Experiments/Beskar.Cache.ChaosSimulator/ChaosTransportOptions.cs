namespace Beskar.Cache.ChaosSimulator;

internal sealed class ChaosTransportOptions
{
   public string ProfileName { get; init; } = "Clean";

   public double ConnectFailureRate { get; init; }

   public TimeSpan MaxConnectDelay { get; init; } = TimeSpan.Zero;

   public double StreamOpenFailureRate { get; init; }

   public double SessionAbruptKillRate { get; init; }

   public TimeSpan SessionLifetimeMin { get; init; } = TimeSpan.FromMilliseconds(300);

   public TimeSpan SessionLifetimeMax { get; init; } = TimeSpan.FromMilliseconds(2000);

   public double WriteLatencyRate { get; init; }

   public TimeSpan MaxWriteLatency { get; init; } = TimeSpan.Zero;

   public double ReadLatencyRate { get; init; }

   public TimeSpan MaxReadLatency { get; init; } = TimeSpan.Zero;

   public double TrickleSplitRate { get; init; }

   public double CorruptionRate { get; init; }

   public ChaosTransportOptions WithoutCorruption()
   {
      if (CorruptionRate <= 0)
      {
         return this;
      }

      return new ChaosTransportOptions
      {
         ProfileName = ProfileName,
         ConnectFailureRate = ConnectFailureRate,
         MaxConnectDelay = MaxConnectDelay,
         StreamOpenFailureRate = StreamOpenFailureRate,
         SessionAbruptKillRate = SessionAbruptKillRate,
         SessionLifetimeMin = SessionLifetimeMin,
         SessionLifetimeMax = SessionLifetimeMax,
         WriteLatencyRate = WriteLatencyRate,
         MaxWriteLatency = MaxWriteLatency,
         ReadLatencyRate = ReadLatencyRate,
         MaxReadLatency = MaxReadLatency,
         TrickleSplitRate = TrickleSplitRate,
         CorruptionRate = 0
      };
   }

   public static ChaosTransportOptions FromProfile(ChaosProfileKind profile)
   {
      return profile switch
      {
         ChaosProfileKind.BaselineClean => new ChaosTransportOptions
         {
            ProfileName = "BaselineClean"
         },
         ChaosProfileKind.FlakyAndAbruptDisconnects => new ChaosTransportOptions
         {
            ProfileName = "FlakyAndAbruptDisconnects",
            ConnectFailureRate = 0.15,
            MaxConnectDelay = TimeSpan.FromMilliseconds(40),
            StreamOpenFailureRate = 0.08,
            SessionAbruptKillRate = 0.65,
            SessionLifetimeMin = TimeSpan.FromMilliseconds(150),
            SessionLifetimeMax = TimeSpan.FromMilliseconds(900)
         },
         ChaosProfileKind.SlowAndBackpressured => new ChaosTransportOptions
         {
            ProfileName = "SlowAndBackpressured",
            MaxConnectDelay = TimeSpan.FromMilliseconds(80),
            WriteLatencyRate = 0.25,
            MaxWriteLatency = TimeSpan.FromMilliseconds(45),
            ReadLatencyRate = 0.25,
            MaxReadLatency = TimeSpan.FromMilliseconds(45),
            TrickleSplitRate = 0.35
         },
         ChaosProfileKind.CorruptAndHostileFrames => new ChaosTransportOptions
         {
            ProfileName = "CorruptAndHostileFrames",
            CorruptionRate = 0.04,
            TrickleSplitRate = 0.15,
            SessionAbruptKillRate = 0.25,
            SessionLifetimeMin = TimeSpan.FromMilliseconds(250),
            SessionLifetimeMax = TimeSpan.FromMilliseconds(1200)
         },
         ChaosProfileKind.MemoryAndConnectionChurn => new ChaosTransportOptions
         {
            ProfileName = "MemoryAndConnectionChurn",
            ConnectFailureRate = 0.08,
            SessionAbruptKillRate = 0.75,
            SessionLifetimeMin = TimeSpan.FromMilliseconds(100),
            SessionLifetimeMax = TimeSpan.FromMilliseconds(450)
         },
         _ => new ChaosTransportOptions
         {
            ProfileName = "TotalChaos",
            ConnectFailureRate = 0.10,
            MaxConnectDelay = TimeSpan.FromMilliseconds(35),
            StreamOpenFailureRate = 0.05,
            SessionAbruptKillRate = 0.45,
            SessionLifetimeMin = TimeSpan.FromMilliseconds(200),
            SessionLifetimeMax = TimeSpan.FromMilliseconds(1200),
            WriteLatencyRate = 0.12,
            MaxWriteLatency = TimeSpan.FromMilliseconds(25),
            ReadLatencyRate = 0.12,
            MaxReadLatency = TimeSpan.FromMilliseconds(25),
            TrickleSplitRate = 0.18,
            CorruptionRate = 0.02
         }
      };
   }
}
