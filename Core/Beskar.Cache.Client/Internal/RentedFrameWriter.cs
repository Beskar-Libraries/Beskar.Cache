using System.Buffers;
using System.Runtime.CompilerServices;

namespace Beskar.Cache.Client.Internal;

internal sealed class RentedFrameWriter(int initialCapacity = RentedFrameWriter.DefaultInitialCapacity)
   : IBufferWriter<byte>, IDisposable
{
   private const int DefaultInitialCapacity = 256;
   private const int MaxPooledCapacity = 4096;

   private byte[] _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(initialCapacity, 64));
   private int _written;

   public int WrittenCount => _written;

   public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _written);

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public void Advance(int count)
   {
      _written += count;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public Memory<byte> GetMemory(int sizeHint = 0)
   {
      EnsureCapacity(sizeHint);
      return _buffer.AsMemory(_written);
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public Span<byte> GetSpan(int sizeHint = 0)
   {
      EnsureCapacity(sizeHint);
      return _buffer.AsSpan(_written);
   }

   public bool ResetForPool()
   {
      _written = 0;

      if (_buffer.Length == 0)
      {
         return false;
      }

      if (_buffer.Length > MaxPooledCapacity)
      {
         Dispose();
         return false;
      }

      return true;
   }

   public void Dispose()
   {
      var buffer = _buffer;
      _buffer = [];
      _written = 0;

      if (buffer.Length > 0)
      {
         ArrayPool<byte>.Shared.Return(buffer);
      }
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private void EnsureCapacity(int sizeHint)
   {
      var required = Math.Max(sizeHint, 1);
      if (_buffer.Length - _written >= required)
      {
         return;
      }

      Grow(required);
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private void Grow(int required)
   {
      var currentLength = _buffer.Length;
      var newSize = Math.Max(Math.Max(currentLength * 2, DefaultInitialCapacity), _written + required);
      var next = ArrayPool<byte>.Shared.Rent(newSize);

      if (_written > 0)
      {
         _buffer.AsSpan(0, _written).CopyTo(next);
      }

      if (currentLength > 0)
      {
         ArrayPool<byte>.Shared.Return(_buffer);
      }

      _buffer = next;
   }
}
