namespace Beskar.Cache.MqttChaosSimulator;

internal sealed class MqttChaosTelemetry
{
   private long _reads;
   private long _sets;
   private long _deletes;
   private long _touches;
   private long _increments;
   private long _clears;
   private long _externalWrites;
   private long _rogueMalformedSent;
   private long _rogueRetainedSent;
   private long _overflowBursts;
   private long _brokerRestarts;
   private long _disconnectedBypassChecks;
   private long _disconnectedBypassViolations;
   private long _unexpectedErrors;

   public long Reads => Volatile.Read(ref _reads);

   public long Sets => Volatile.Read(ref _sets);

   public long Deletes => Volatile.Read(ref _deletes);

   public long Touches => Volatile.Read(ref _touches);

   public long Increments => Volatile.Read(ref _increments);

   public long Clears => Volatile.Read(ref _clears);

   public long ExternalWrites => Volatile.Read(ref _externalWrites);

   public long RogueMalformedSent => Volatile.Read(ref _rogueMalformedSent);

   public long RogueRetainedSent => Volatile.Read(ref _rogueRetainedSent);

   public long OverflowBursts => Volatile.Read(ref _overflowBursts);

   public long BrokerRestarts => Volatile.Read(ref _brokerRestarts);

   public long DisconnectedBypassChecks => Volatile.Read(ref _disconnectedBypassChecks);

   public long DisconnectedBypassViolations => Volatile.Read(ref _disconnectedBypassViolations);

   public long UnexpectedErrors => Volatile.Read(ref _unexpectedErrors);

   public long TotalMutations => Sets + Deletes + Touches + Increments + Clears + ExternalWrites;

   public void RecordRead() => Interlocked.Increment(ref _reads);

   public void RecordSet() => Interlocked.Increment(ref _sets);

   public void RecordDelete() => Interlocked.Increment(ref _deletes);

   public void RecordTouch() => Interlocked.Increment(ref _touches);

   public void RecordIncrement() => Interlocked.Increment(ref _increments);

   public void RecordClear() => Interlocked.Increment(ref _clears);

   public void RecordExternalWrite() => Interlocked.Increment(ref _externalWrites);

   public void RecordRogueMalformed() => Interlocked.Increment(ref _rogueMalformedSent);

   public void RecordRogueRetained() => Interlocked.Increment(ref _rogueRetainedSent);

   public void RecordOverflowBurst() => Interlocked.Increment(ref _overflowBursts);

   public void RecordBrokerRestart() => Interlocked.Increment(ref _brokerRestarts);

   public void RecordDisconnectedBypassCheck() => Interlocked.Increment(ref _disconnectedBypassChecks);

   public void RecordDisconnectedBypassViolation() => Interlocked.Increment(ref _disconnectedBypassViolations);

   public void RecordUnexpectedError() => Interlocked.Increment(ref _unexpectedErrors);
}
