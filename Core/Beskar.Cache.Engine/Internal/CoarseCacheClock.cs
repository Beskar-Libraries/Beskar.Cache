using System.Runtime.CompilerServices;

namespace Beskar.Cache.Engine.Internal;

internal readonly struct CoarseCacheClock
{
   private const int RefreshPeriodMilliseconds = 10;

   private static readonly Timer SystemRefreshTimer;
   private static long _systemUtcTicks;

   private readonly TimeProvider _timeProvider;
   private readonly bool _useSystemCoarse;

   static CoarseCacheClock()
   {
      Volatile.Write(ref _systemUtcTicks, DateTimeOffset.UtcNow.UtcTicks);

      using (ExecutionContext.SuppressFlow())
      {
         SystemRefreshTimer = new Timer(
            static _ => Volatile.Write(ref _systemUtcTicks, DateTimeOffset.UtcNow.UtcTicks),
            null,
            RefreshPeriodMilliseconds,
            RefreshPeriodMilliseconds);
      }
   }

   public CoarseCacheClock(TimeProvider timeProvider)
   {
      _timeProvider = timeProvider;
      _useSystemCoarse = ReferenceEquals(timeProvider, TimeProvider.System);
   }

   public long UtcTicks
   {
      [MethodImpl(MethodImplOptions.AggressiveInlining)]
      get => _useSystemCoarse
         ? Volatile.Read(ref _systemUtcTicks)
         : _timeProvider.GetUtcNow().UtcTicks;
   }
}
