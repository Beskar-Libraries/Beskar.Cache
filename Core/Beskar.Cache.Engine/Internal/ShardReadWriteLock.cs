using System.Runtime.CompilerServices;

namespace Beskar.Cache.Engine.Internal;

internal sealed class ShardReadWriteLock
{
   private const int WriterActiveBit = unchecked((int)0x8000_0000);
   private const int WriterWaitingBit = 0x4000_0000;
   private const int WriterMask = WriterActiveBit | WriterWaitingBit;

   private readonly Lock _writeLock = new();
   private int _state;

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public void EnterRead()
   {
      var current = Volatile.Read(ref _state);
      if ((current & WriterMask) == 0
         && Interlocked.CompareExchange(ref _state, current + 1, current) == current)
      {
         return;
      }

      EnterReadSlow();
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public void ExitRead()
   {
      Interlocked.Decrement(ref _state);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public bool EnterWrite()
   {
      if (Interlocked.CompareExchange(ref _state, WriterActiveBit, 0) == 0)
      {
         return false;
      }

      EnterWriteSlow();
      return true;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public void ExitWrite(bool holdsWriteLock)
   {
      Interlocked.And(ref _state, ~WriterActiveBit);

      if (holdsWriteLock)
      {
         _writeLock.Exit();
      }
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private void EnterReadSlow()
   {
      var spinner = new SpinWait();

      while (true)
      {
         var current = Volatile.Read(ref _state);
         if ((current & WriterMask) == 0)
         {
            if (Interlocked.CompareExchange(ref _state, current + 1, current) == current)
            {
               return;
            }
         }
         else
         {
            spinner.SpinOnce();
         }
      }
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private void EnterWriteSlow()
   {
      _writeLock.Enter();
      var spinner = new SpinWait();

      while (true)
      {
         var current = Volatile.Read(ref _state);
         if (current == 0)
         {
            if (Interlocked.CompareExchange(ref _state, WriterActiveBit, 0) == 0)
            {
               return;
            }
         }
         else if ((current & WriterWaitingBit) == 0)
         {
            Interlocked.Or(ref _state, WriterWaitingBit);
         }
         else if (current == WriterWaitingBit)
         {
            if (Interlocked.CompareExchange(ref _state, WriterActiveBit, WriterWaitingBit) == WriterWaitingBit)
            {
               return;
            }
         }
         else
         {
            spinner.SpinOnce();
         }
      }
   }
}
