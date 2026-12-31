using System.IO.Pipelines;

namespace Beskar.Cache.Tests.Support;

internal sealed class GatedFlushDuplexPipe : IDuplexPipe
{
   public GatedFlushDuplexPipe(IDuplexPipe inner, Func<int, CancellationToken, ValueTask>? onBeforeFlush)
   {
      Input = inner.Input;
      Output = new GatedFlushPipeWriter(inner.Output, onBeforeFlush);
   }

   public PipeReader Input { get; }

   public PipeWriter Output { get; }
}
