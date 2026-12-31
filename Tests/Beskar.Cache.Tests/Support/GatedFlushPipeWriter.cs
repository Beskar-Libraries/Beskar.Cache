using System.IO.Pipelines;

namespace Beskar.Cache.Tests.Support;

internal sealed class GatedFlushPipeWriter : PipeWriter
{
   private readonly PipeWriter _inner;
   private readonly Func<int, CancellationToken, ValueTask>? _onBeforeFlush;
   private int _flushNumber;

   public GatedFlushPipeWriter(PipeWriter inner, Func<int, CancellationToken, ValueTask>? onBeforeFlush)
   {
      _inner = inner;
      _onBeforeFlush = onBeforeFlush;
   }

   public override void Advance(int bytes) => _inner.Advance(bytes);

   public override void CancelPendingFlush() => _inner.CancelPendingFlush();

   public override void Complete(Exception? exception = null) => _inner.Complete(exception);

   public override async ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
   {
      var num = Interlocked.Increment(ref _flushNumber);
      if (_onBeforeFlush is not null)
      {
         await _onBeforeFlush(num, cancellationToken).ConfigureAwait(false);
      }

      return await _inner.FlushAsync(cancellationToken).ConfigureAwait(false);
   }

   public override Memory<byte> GetMemory(int sizeHint = 0) => _inner.GetMemory(sizeHint);

   public override Span<byte> GetSpan(int sizeHint = 0) => _inner.GetSpan(sizeHint);
}
