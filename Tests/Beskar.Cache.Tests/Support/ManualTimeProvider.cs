namespace Beskar.Cache.Tests.Support;

internal sealed class ManualTimeProvider : TimeProvider
{
   private readonly Lock _timersGate = new();
   private readonly List<ManualTimer> _timers = [];
   private long _utcTicks;

   public ManualTimeProvider(DateTimeOffset? initialUtc = null)
   {
      var initial = initialUtc ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
      _utcTicks = initial.UtcTicks;
   }

   internal long CurrentUtcTicks => Interlocked.Read(ref _utcTicks);

   public override DateTimeOffset GetUtcNow()
   {
      return new DateTimeOffset(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);
   }

   public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
   {
      var timer = new ManualTimer(this, callback, state, dueTime, period);
      using (_timersGate.EnterScope())
      {
         _timers.Add(timer);
      }

      return timer;
   }

   public void Advance(TimeSpan delta)
   {
      var now = Interlocked.Add(ref _utcTicks, delta.Ticks);

      ManualTimer[] snapshot;
      using (_timersGate.EnterScope())
      {
         snapshot = [.. _timers];
      }

      for (var i = 0; i < snapshot.Length; i++)
      {
         snapshot[i].FireIfDue(now);
      }
   }

   internal void UnregisterTimer(ManualTimer timer)
   {
      using (_timersGate.EnterScope())
      {
         _timers.Remove(timer);
      }
   }
}
