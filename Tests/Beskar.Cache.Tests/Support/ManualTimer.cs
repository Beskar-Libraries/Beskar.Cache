namespace Beskar.Cache.Tests.Support;

internal sealed class ManualTimer : ITimer
{
   private readonly ManualTimeProvider _owner;
   private readonly TimerCallback _callback;
   private readonly object? _state;
   private readonly Lock _gate = new();

   private long _nextDueTicks;
   private long _periodTicks;
   private bool _disposed;

   public ManualTimer(
      ManualTimeProvider owner,
      TimerCallback callback,
      object? state,
      TimeSpan dueTime,
      TimeSpan period)
   {
      _owner = owner;
      _callback = callback;
      _state = state;
      Change(dueTime, period);
   }

   public bool Change(TimeSpan dueTime, TimeSpan period)
   {
      using (_gate.EnterScope())
      {
         if (_disposed)
         {
            return false;
         }

         _nextDueTicks = dueTime == Timeout.InfiniteTimeSpan
            ? long.MaxValue
            : _owner.CurrentUtcTicks + Math.Max(0L, dueTime.Ticks);
         _periodTicks = period == Timeout.InfiniteTimeSpan || period <= TimeSpan.Zero
            ? 0L
            : period.Ticks;
         return true;
      }
   }

   public void FireIfDue(long nowTicks)
   {
      var shouldInvoke = false;

      using (_gate.EnterScope())
      {
         if (_disposed || _nextDueTicks == long.MaxValue || nowTicks < _nextDueTicks)
         {
            return;
         }

         shouldInvoke = true;
         _nextDueTicks = _periodTicks > 0L
            ? nowTicks + _periodTicks
            : long.MaxValue;
      }

      if (shouldInvoke)
      {
         _callback(_state);
      }
   }

   public void Dispose()
   {
      using (_gate.EnterScope())
      {
         if (_disposed)
         {
            return;
         }

         _disposed = true;
         _nextDueTicks = long.MaxValue;
      }

      _owner.UnregisterTimer(this);
   }

   public ValueTask DisposeAsync()
   {
      Dispose();
      return ValueTask.CompletedTask;
   }
}
