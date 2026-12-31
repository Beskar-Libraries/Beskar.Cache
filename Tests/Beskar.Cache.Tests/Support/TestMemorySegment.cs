using System.Buffers;

namespace Beskar.Cache.Tests.Support;

internal sealed class TestMemorySegment : ReadOnlySequenceSegment<byte>
{
   public TestMemorySegment(ReadOnlyMemory<byte> memory)
   {
      Memory = memory;
   }

   public TestMemorySegment Append(ReadOnlyMemory<byte> memory)
   {
      var next = new TestMemorySegment(memory)
      {
         RunningIndex = RunningIndex + Memory.Length
      };

      Next = next;
      return next;
   }
}
