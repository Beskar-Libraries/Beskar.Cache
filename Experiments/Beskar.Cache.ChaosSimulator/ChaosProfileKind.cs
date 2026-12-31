namespace Beskar.Cache.ChaosSimulator;

internal enum ChaosProfileKind
{
   BaselineClean = 1,
   FlakyAndAbruptDisconnects = 2,
   SlowAndBackpressured = 3,
   CorruptAndHostileFrames = 4,
   MemoryAndConnectionChurn = 5,
   TotalChaos = 6
}
