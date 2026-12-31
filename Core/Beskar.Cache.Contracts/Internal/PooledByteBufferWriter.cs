using System.Buffers;

namespace Beskar.Cache.Contracts.Internal;

internal sealed class PooledByteBufferWriter(int initialCapacity = 256) : IBufferWriter<byte>, IDisposable
{
   private byte[]? _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(initialCapacity, 64));
   private int _written;

   public ReadOnlyMemory<byte> WrittenMemory => _buffer?.AsMemory(0, _written) ?? ReadOnlyMemory<byte>.Empty;

   public void Advance(int count)
   {
      ArgumentOutOfRangeException.ThrowIfNegative(count);

      var buffer = _buffer ?? throw new ObjectDisposedException(nameof(PooledByteBufferWriter));
      if (_written > buffer.Length - count)
      {
         throw new InvalidOperationException("Cannot advance past the end of the buffer.");
      }

      _written += count;
   }

   public Memory<byte> GetMemory(int sizeHint = 0)
   {
      EnsureCapacity(sizeHint);
      var buffer = _buffer ?? throw new ObjectDisposedException(nameof(PooledByteBufferWriter));
      return buffer.AsMemory(_written);
   }

   public Span<byte> GetSpan(int sizeHint = 0)
   {
      EnsureCapacity(sizeHint);
      var buffer = _buffer ?? throw new ObjectDisposedException(nameof(PooledByteBufferWriter));
      return buffer.AsSpan(_written);
   }

   public void Dispose()
   {
      var buffer = Interlocked.Exchange(ref _buffer, null);
      if (buffer is not null)
      {
         ArrayPool<byte>.Shared.Return(buffer);
      }

      _written = 0;
   }

   private void EnsureCapacity(int sizeHint)
   {
      ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);

      var buffer = _buffer ?? throw new ObjectDisposedException(nameof(PooledByteBufferWriter));
      var required = Math.Max(sizeHint, 1);

      if (buffer.Length - _written >= required)
      {
         return;
      }

      var minRequired = checked(_written + required);
      var doubled = buffer.Length <= Array.MaxLength / 2 ? buffer.Length * 2 : Array.MaxLength;
      var newSize = Math.Max(doubled, minRequired);
      var next = ArrayPool<byte>.Shared.Rent(newSize);

      buffer.AsSpan(0, _written).CopyTo(next);
      ArrayPool<byte>.Shared.Return(buffer);

      _buffer = next;
   }
}
