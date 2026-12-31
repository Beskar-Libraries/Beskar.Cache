using System.Runtime.CompilerServices;

namespace Beskar.Cache.Server.Internal;

internal sealed class InFlightMemoryThrottle
{
   private readonly long _maxBytes;
   private long _reservedBytes;

   public InFlightMemoryThrottle(long maxBytes)
   {
      _maxBytes = maxBytes;
   }

   public long ReservedBytes => Interlocked.Read(ref _reservedBytes);

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public bool TryReserve(int bytes)
   {
      if (_maxBytes <= 0 || bytes <= 0)
      {
         return true;
      }

      while (true)
      {
         var current = Volatile.Read(ref _reservedBytes);
         var next = current + bytes;
         if (next > _maxBytes)
         {
            return false;
         }

         if (Interlocked.CompareExchange(ref _reservedBytes, next, current) == current)
         {
            return true;
         }
      }
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public void Release(int bytes)
   {
      if (_maxBytes <= 0 || bytes <= 0)
      {
         return;
      }

      Interlocked.Add(ref _reservedBytes, -bytes);
   }
}
