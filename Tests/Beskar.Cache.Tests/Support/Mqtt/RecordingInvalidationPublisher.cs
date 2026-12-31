using System.Collections.Concurrent;
using System.Text;
using Beskar.Cache.Contracts.Interfaces;

namespace Beskar.Cache.Tests.Support.Mqtt;

internal sealed class RecordingInvalidationPublisher : ICacheInvalidationPublisher
{
   public bool ThrowOnPublish { get; set; }

   public bool IsConnected { get; private set; }

   public int StartCount { get; private set; }

   public int StopCount { get; private set; }

   public ConcurrentQueue<(string Key, Guid OriginNodeId)> Keys { get; } = new();

   public ConcurrentQueue<Guid> Clears { get; } = new();

   public ValueTask StartAsync(CancellationToken ct = default)
   {
      StartCount++;
      IsConnected = true;
      return ValueTask.CompletedTask;
   }

   public ValueTask StopAsync(CancellationToken ct = default)
   {
      StopCount++;
      IsConnected = false;
      return ValueTask.CompletedTask;
   }

   public void PublishKey(ReadOnlySpan<byte> key, Guid originNodeId)
   {
      if (ThrowOnPublish)
      {
         throw new InvalidOperationException("Simulated publisher failure.");
      }

      Keys.Enqueue((Encoding.UTF8.GetString(key), originNodeId));
   }

   public void PublishClear(Guid originNodeId)
   {
      if (ThrowOnPublish)
      {
         throw new InvalidOperationException("Simulated publisher failure.");
      }

      Clears.Enqueue(originNodeId);
   }

   public ValueTask DisposeAsync()
   {
      IsConnected = false;
      return ValueTask.CompletedTask;
   }
}
