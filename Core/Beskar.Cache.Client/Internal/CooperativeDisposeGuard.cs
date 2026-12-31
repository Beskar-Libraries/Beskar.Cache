using System.Runtime.CompilerServices;

namespace Beskar.Cache.Client.Internal;

internal sealed class CooperativeDisposeGuard
{
   private const int DisposedFlag = unchecked((int)0x8000_0000);
   private const int ActiveMask = 0x7FFF_FFFF;

   private int _state;

   public bool IsDisposed
   {
      [MethodImpl(MethodImplOptions.AggressiveInlining)]
      get => (Volatile.Read(ref _state) & DisposedFlag) != 0;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public bool TryEnter()
   {
      while (true)
      {
         var current = Volatile.Read(ref _state);
         if ((current & DisposedFlag) != 0)
         {
            return false;
         }

         if (Interlocked.CompareExchange(ref _state, current + 1, current) == current)
         {
            return true;
         }
      }
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public bool Exit()
   {
      var next = Interlocked.Decrement(ref _state);
      return next == DisposedFlag;
   }

   public bool TryBeginDispose(out bool canDisposeNow)
   {
      while (true)
      {
         var current = Volatile.Read(ref _state);
         if ((current & DisposedFlag) != 0)
         {
            canDisposeNow = false;
            return false;
         }

         var next = current | DisposedFlag;
         if (Interlocked.CompareExchange(ref _state, next, current) == current)
         {
            canDisposeNow = (current & ActiveMask) == 0;
            return true;
         }
      }
   }
}
