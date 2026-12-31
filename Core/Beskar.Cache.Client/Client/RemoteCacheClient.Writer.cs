using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using Beskar.Cache.Client.Internal;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Enums;

namespace Beskar.Cache.Client.Client;

public sealed partial class RemoteCacheClient
{
   private ValueTask<bool> TryDirectWriteKeyAndFlush(
      ConnectionLane lane,
      ActiveCacheConnection connection,
      CacheOpCode opCode,
      uint correlationId,
      ReadOnlySpan<byte> keyUtf8)
   {
      if (!connection.DisposeGuard.TryEnter())
      {
         Interlocked.Exchange(ref connection.WriterState, 0);
         return ValueTask.FromResult(false);
      }

      var pipeWriter = connection.Stream.Transport.Output;
      var ct = connection.LoopCts.Token;
      var maxBatch = connection.MaxWriteBatchSize;

      try
      {
         CacheFrameCodec.WriteKeyRequest(pipeWriter, opCode, correlationId, keyUtf8);
         return CompleteDirectWriteAfterEncode(lane, connection, pipeWriter, maxBatch, ct);
      }
      catch (OperationCanceledException)
      {
         Interlocked.Exchange(ref connection.WriterState, 0);
         ReleaseConnectionGuard(connection);
         return ValueTask.FromResult(false);
      }
      catch (Exception ex)
      {
         Interlocked.Exchange(ref connection.WriterState, 0);
         ReleaseConnectionGuard(connection);
         var error = CacheError.Create(CacheErrorCode.TransportError, ex.Message);
         _ = CloseConnectionInBackgroundAsync(lane, connection, error);
         return ValueTask.FromResult(false);
      }
   }

   private ValueTask<bool> TryDirectWriteAndFlush<TState>(
      ConnectionLane lane,
      ActiveCacheConnection connection,
      uint correlationId,
      TState state,
      Action<IBufferWriter<byte>, uint, TState> writeFrame)
   {
      if (!connection.DisposeGuard.TryEnter())
      {
         Interlocked.Exchange(ref connection.WriterState, 0);
         return ValueTask.FromResult(false);
      }

      var pipeWriter = connection.Stream.Transport.Output;
      var ct = connection.LoopCts.Token;
      var maxBatch = connection.MaxWriteBatchSize;

      try
      {
         writeFrame(pipeWriter, correlationId, state);
         return CompleteDirectWriteAfterEncode(lane, connection, pipeWriter, maxBatch, ct);
      }
      catch (OperationCanceledException)
      {
         Interlocked.Exchange(ref connection.WriterState, 0);
         ReleaseConnectionGuard(connection);
         return ValueTask.FromResult(false);
      }
      catch (Exception ex)
      {
         Interlocked.Exchange(ref connection.WriterState, 0);
         ReleaseConnectionGuard(connection);
         var error = CacheError.Create(CacheErrorCode.TransportError, ex.Message);
         _ = CloseConnectionInBackgroundAsync(lane, connection, error);
         return ValueTask.FromResult(false);
      }
   }

   private ValueTask<bool> CompleteDirectWriteAfterEncode(
      ConnectionLane lane,
      ActiveCacheConnection connection,
      PipeWriter pipeWriter,
      int maxBatch,
      CancellationToken ct)
   {
      var batched = 1;
      while (batched < maxBatch && connection.OutboundQueue.TryDequeue(out var queued))
      {
         try
         {
            WriteSpanChunked(pipeWriter, queued.WrittenSpan);
            batched++;
         }
         finally
         {
            ReturnFrameWriter(queued);
         }
      }

      var flushTask = pipeWriter.FlushAsync(ct);
      if (!flushTask.IsCompletedSuccessfully)
      {
         return FinishDirectFlushAndDrainAsync(lane, connection, pipeWriter, maxBatch, flushTask, ct);
      }

      var flushResult = flushTask.Result;
      if (flushResult.IsCanceled || flushResult.IsCompleted)
      {
         Interlocked.Exchange(ref connection.WriterState, 0);
         ReleaseConnectionGuard(connection);
         return ValueTask.FromResult(false);
      }

      if (connection.OutboundQueue.IsEmpty)
      {
         Interlocked.Exchange(ref connection.WriterState, 0);

         if (connection.OutboundQueue.IsEmpty || connection.IsClosed)
         {
            ReleaseConnectionGuard(connection);
            return ValueTask.FromResult(true);
         }

         if (Interlocked.CompareExchange(ref connection.WriterState, 1, 0) != 0)
         {
            ReleaseConnectionGuard(connection);
            return ValueTask.FromResult(true);
         }
      }

      ThreadPool.UnsafeQueueUserWorkItem(connection, preferLocal: false);
      return ValueTask.FromResult(true);
   }

   private async ValueTask<bool> FinishDirectFlushAndDrainAsync(
      ConnectionLane lane,
      ActiveCacheConnection connection,
      PipeWriter pipeWriter,
      int maxBatch,
      ValueTask<FlushResult> pendingFlush,
      CancellationToken ct)
   {
      var releaseOnExit = true;

      try
      {
         var flushResult = await pendingFlush.ConfigureAwait(false);
         if (flushResult.IsCanceled || flushResult.IsCompleted)
         {
            return false;
         }

         if (connection.OutboundQueue.IsEmpty)
         {
            Interlocked.Exchange(ref connection.WriterState, 0);

            if (connection.OutboundQueue.IsEmpty || connection.IsClosed)
            {
               releaseOnExit = false;
               ReleaseConnectionGuard(connection);
               return true;
            }

            if (Interlocked.CompareExchange(ref connection.WriterState, 1, 0) != 0)
            {
               releaseOnExit = false;
               ReleaseConnectionGuard(connection);
               return true;
            }
         }

         releaseOnExit = false;
         ThreadPool.UnsafeQueueUserWorkItem(connection, preferLocal: false);
         return true;
      }
      catch (OperationCanceledException)
      {
         return false;
      }
      catch (Exception ex)
      {
         var error = CacheError.Create(CacheErrorCode.TransportError, ex.Message);
         _ = CloseConnectionInBackgroundAsync(lane, connection, error);
         return false;
      }
      finally
      {
         if (releaseOnExit)
         {
            Interlocked.Exchange(ref connection.WriterState, 0);
            ReleaseConnectionGuard(connection);
         }
      }
   }

   private bool TryEnqueueKeyFrameAndScheduleDrain(
      ActiveCacheConnection connection,
      CacheOpCode opCode,
      uint correlationId,
      ReadOnlySpan<byte> keyUtf8)
   {
      var frameWriter = _frameWriterPool.Get(null);
      var enqueued = false;

      try
      {
         CacheFrameCodec.WriteKeyRequest(frameWriter, opCode, correlationId, keyUtf8);

         if (connection.IsClosed)
         {
            return false;
         }

         connection.OutboundQueue.Enqueue(frameWriter);
         enqueued = true;
      }
      finally
      {
         if (!enqueued)
         {
            ReturnFrameWriter(frameWriter);
         }
      }

      return CompleteContendedEnqueue(connection);
   }

   private bool TryEnqueueFrameAndScheduleDrain<TState>(
      ActiveCacheConnection connection,
      uint correlationId,
      TState state,
      Action<IBufferWriter<byte>, uint, TState> writeFrame)
   {
      var frameWriter = _frameWriterPool.Get(null);
      var enqueued = false;

      try
      {
         writeFrame(frameWriter, correlationId, state);

         if (connection.IsClosed)
         {
            return false;
         }

         connection.OutboundQueue.Enqueue(frameWriter);
         enqueued = true;
      }
      finally
      {
         if (!enqueued)
         {
            ReturnFrameWriter(frameWriter);
         }
      }

      return CompleteContendedEnqueue(connection);
   }

   private static bool CompleteContendedEnqueue(ActiveCacheConnection connection)
   {
      if (connection.IsClosed)
      {
         connection.DrainOutboundQueue();
         return false;
      }

      if (Interlocked.CompareExchange(ref connection.WriterState, 1, 0) == 0)
      {
         if (!connection.DisposeGuard.TryEnter())
         {
            Interlocked.Exchange(ref connection.WriterState, 0);
            connection.DrainOutboundQueue();
            return false;
         }

         ThreadPool.UnsafeQueueUserWorkItem(connection, preferLocal: false);
      }

      return true;
   }

   private void ExecuteScheduledDrain(ActiveCacheConnection connection)
   {
      _ = DrainLoopWhileOwningWriterAsync(
         connection.Lane,
         connection,
         connection.Stream.Transport.Output,
         connection.MaxWriteBatchSize,
         connection.LoopCts.Token);
   }

   private async ValueTask<bool> DrainLoopWhileOwningWriterAsync(
      ConnectionLane lane,
      ActiveCacheConnection connection,
      PipeWriter pipeWriter,
      int maxBatch,
      CancellationToken ct)
   {
      var ownsWriter = true;

      try
      {
         while (!connection.IsClosed)
         {
            var batched = 0;
            var batchStartTicks = 0L;

            while (batched < maxBatch)
            {
               if (connection.OutboundQueue.TryDequeue(out var queued))
               {
                  if (batched == 0 && connection.EnableWriteCoalescing)
                  {
                     batchStartTicks = Stopwatch.GetTimestamp();
                  }

                  try
                  {
                     WriteSpanChunked(pipeWriter, queued.WrittenSpan);
                     batched++;
                  }
                  finally
                  {
                     ReturnFrameWriter(queued);
                  }

                  continue;
               }

               if (batched == 0 || !connection.EnableWriteCoalescing || connection.IsClosed)
               {
                  break;
               }

               var idleStartTicks = Stopwatch.GetTimestamp();
               if (idleStartTicks - batchStartTicks >= CoalesceMaxBatchWaitTicks)
               {
                  break;
               }

               var spinner = new SpinWait();
               var gotMore = false;
               while (!connection.IsClosed && !ct.IsCancellationRequested)
               {
                  if (!connection.OutboundQueue.IsEmpty)
                  {
                     gotMore = true;
                     break;
                  }

                  var nowTicks = Stopwatch.GetTimestamp();
                  if (nowTicks - idleStartTicks >= CoalesceIdleWindowTicks
                     || nowTicks - batchStartTicks >= CoalesceMaxBatchWaitTicks)
                  {
                     break;
                  }

                  spinner.SpinOnce(sleep1Threshold: -1);
               }

               if (!gotMore)
               {
                  break;
               }
            }

            if (batched > 0)
            {
               var flushResult = await pipeWriter.FlushAsync(ct).ConfigureAwait(false);
               if (flushResult.IsCanceled || flushResult.IsCompleted)
               {
                  return false;
               }

               continue;
            }

            ownsWriter = false;
            Interlocked.Exchange(ref connection.WriterState, 0);

            if (connection.OutboundQueue.IsEmpty || connection.IsClosed)
            {
               return true;
            }

            if (Interlocked.CompareExchange(ref connection.WriterState, 1, 0) != 0)
            {
               return true;
            }

            ownsWriter = true;
         }

         connection.DrainOutboundQueue();
         return false;
      }
      catch (OperationCanceledException)
      {
         return false;
      }
      catch (Exception ex)
      {
         var error = CacheError.Create(CacheErrorCode.TransportError, ex.Message);
         _ = CloseConnectionInBackgroundAsync(lane, connection, error);
         return false;
      }
      finally
      {
         if (ownsWriter)
         {
            Interlocked.Exchange(ref connection.WriterState, 0);
         }

         ReleaseConnectionGuard(connection);
      }
   }

   private void ReturnFrameWriter(RentedFrameWriter writer)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         writer.Dispose();
         return;
      }

      try
      {
         _frameWriterPool.Return(writer);
      }
      catch (ObjectDisposedException)
      {
         writer.Dispose();
      }
   }

   private static void WriteSpanChunked(IBufferWriter<byte> writer, ReadOnlySpan<byte> data)
   {
      while (!data.IsEmpty)
      {
         var destination = writer.GetSpan(Math.Min(data.Length, 4096));
         var count = Math.Min(data.Length, destination.Length);
         data[..count].CopyTo(destination);
         writer.Advance(count);
         data = data[count..];
      }
   }
}
