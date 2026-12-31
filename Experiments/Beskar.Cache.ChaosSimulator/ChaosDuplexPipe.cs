using System.Buffers;
using System.IO.Pipelines;
using Beskar.Memory.Owners;

namespace Beskar.Cache.ChaosSimulator;

internal sealed class ChaosDuplexPipe : IDuplexPipe, IAsyncDisposable
{
   private readonly IDuplexPipe _inner;
   private readonly ChaosTransportOptions _options;
   private readonly Pipe _readPipe;
   private readonly Pipe _writePipe;
   private readonly CancellationTokenSource _cts = new();
   private readonly Task _readPumpTask;
   private readonly Task _writePumpTask;
   private int _disposed;

   public ChaosDuplexPipe(IDuplexPipe inner, ChaosTransportOptions options)
   {
      _inner = inner;
      _options = options;

      var pipeOpts = new PipeOptions(pauseWriterThreshold: 128 * 1024, resumeWriterThreshold: 64 * 1024);
      _readPipe = new Pipe(pipeOpts);
      _writePipe = new Pipe(pipeOpts);

      _readPumpTask = Task.Run(RunReadPumpAsync);
      _writePumpTask = Task.Run(RunWritePumpAsync);
   }

   public PipeReader Input => _readPipe.Reader;

   public PipeWriter Output => _writePipe.Writer;

   public async ValueTask DisposeAsync()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return;
      }

      try
      {
         await _cts.CancelAsync().ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }

      try
      {
         await Task.WhenAll(_readPumpTask, _writePumpTask).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
      }
      catch
      {
         // ignored
      }

      SafeCompletePipe(_readPipe);
      SafeCompletePipe(_writePipe);
      _cts.Dispose();
   }

   private async Task RunReadPumpAsync()
   {
      var ct = _cts.Token;

      try
      {
         while (!ct.IsCancellationRequested)
         {
            var result = await _inner.Input.ReadAsync(ct).ConfigureAwait(false);
            var buffer = result.Buffer;

            if (buffer.IsEmpty && result.IsCompleted)
            {
               break;
            }

            var length = (int)buffer.Length;
            if (length > 0)
            {
               using var rented = new MemoryOwner<byte>(length, clearArray: false);
               buffer.CopyTo(rented.Span);
               _inner.Input.AdvanceTo(buffer.End);

               if (_options.ReadLatencyRate > 0
                  && _options.MaxReadLatency > TimeSpan.Zero
                  && Random.Shared.NextDouble() < _options.ReadLatencyRate)
               {
                  var delayMs = Random.Shared.Next(1, Math.Max(2, (int)_options.MaxReadLatency.TotalMilliseconds + 1));
                  await Task.Delay(delayMs, ct).ConfigureAwait(false);
               }

               await _readPipe.Writer.WriteAsync(rented.Memory[..length], ct).ConfigureAwait(false);
            }
            else
            {
               _inner.Input.AdvanceTo(buffer.End);
            }

            if (result.IsCompleted)
            {
               break;
            }
         }
      }
      catch
      {
         // ignored
      }
      finally
      {
         try
         {
            await _readPipe.Writer.CompleteAsync().ConfigureAwait(false);
         }
         catch
         {
            // ignored
         }
      }
   }

   private async Task RunWritePumpAsync()
   {
      var ct = _cts.Token;

      try
      {
         while (!ct.IsCancellationRequested)
         {
            var result = await _writePipe.Reader.ReadAsync(ct).ConfigureAwait(false);
            var buffer = result.Buffer;

            if (buffer.IsEmpty && result.IsCompleted)
            {
               break;
            }

            var length = (int)buffer.Length;
            if (length > 0)
            {
               using var rented = new MemoryOwner<byte>(length, clearArray: false);
               var span = rented.Span[..length];
               buffer.CopyTo(span);
               _writePipe.Reader.AdvanceTo(buffer.End);

               if (_options.CorruptionRate > 0 && Random.Shared.NextDouble() < _options.CorruptionRate)
               {
                  var corruptIndex = Random.Shared.Next(length);
                  span[corruptIndex] ^= 0xFF;
               }

               if (_options.WriteLatencyRate > 0
                  && _options.MaxWriteLatency > TimeSpan.Zero
                  && Random.Shared.NextDouble() < _options.WriteLatencyRate)
               {
                  var delayMs = Random.Shared.Next(1, Math.Max(2, (int)_options.MaxWriteLatency.TotalMilliseconds + 1));
                  await Task.Delay(delayMs, ct).ConfigureAwait(false);
               }

               if (_options.TrickleSplitRate > 0 && length > 4 && Random.Shared.NextDouble() < _options.TrickleSplitRate)
               {
                  var offset = 0;
                  while (offset < length && !ct.IsCancellationRequested)
                  {
                     var chunk = Math.Min(Random.Shared.Next(1, 9), length - offset);
                     await _inner.Output.WriteAsync(rented.Memory.Slice(offset, chunk), ct).ConfigureAwait(false);
                     offset += chunk;
                     if (offset < length)
                     {
                        await Task.Delay(1, ct).ConfigureAwait(false);
                     }
                  }
               }
               else
               {
                  await _inner.Output.WriteAsync(rented.Memory[..length], ct).ConfigureAwait(false);
               }
            }
            else
            {
               _writePipe.Reader.AdvanceTo(buffer.End);
            }

            if (result.IsCompleted)
            {
               break;
            }
         }
      }
      catch
      {
         // ignored
      }
      finally
      {
         try
         {
            await _writePipe.Reader.CompleteAsync().ConfigureAwait(false);
         }
         catch
         {
            // ignored
         }
      }
   }

   private static void SafeCompletePipe(Pipe pipe)
   {
      try
      {
         pipe.Writer.Complete();
      }
      catch
      {
         // ignored
      }

      try
      {
         pipe.Reader.Complete();
      }
      catch
      {
         // ignored
      }
   }
}
