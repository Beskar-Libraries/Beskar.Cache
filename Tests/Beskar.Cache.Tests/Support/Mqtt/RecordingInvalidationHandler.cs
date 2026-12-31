using System.Collections.Concurrent;
using System.Text;
using Beskar.Cache.Contracts.Interfaces;

namespace Beskar.Cache.Tests.Support.Mqtt;

internal sealed class RecordingInvalidationHandler : ICacheInvalidationHandler
{
   public ConcurrentQueue<(Guid ServerInstanceId, Guid OriginNodeId, string Key)> Keys { get; } = new();

   public ConcurrentQueue<(Guid ServerInstanceId, Guid OriginNodeId)> Clears { get; } = new();

   public ConcurrentQueue<bool> ConnectionStates { get; } = new();

   public void OnKeyInvalidated(Guid serverInstanceId, Guid originNodeId, ReadOnlySpan<byte> key)
   {
      Keys.Enqueue((serverInstanceId, originNodeId, Encoding.UTF8.GetString(key)));
   }

   public void OnClearInvalidated(Guid serverInstanceId, Guid originNodeId)
   {
      Clears.Enqueue((serverInstanceId, originNodeId));
   }

   public void OnConnectionStateChanged(bool isConnected)
   {
      ConnectionStates.Enqueue(isConnected);
   }
}
