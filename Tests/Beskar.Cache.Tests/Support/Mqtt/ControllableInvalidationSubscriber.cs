using System.Text;
using Beskar.Cache.Contracts.Interfaces;

namespace Beskar.Cache.Tests.Support.Mqtt;

internal sealed class ControllableInvalidationSubscriber : ICacheInvalidationSubscriber
{
   private ICacheInvalidationHandler? _handler;
   private int _connected;

   public bool StartConnected { get; init; } = true;

   public bool IsConnected => Volatile.Read(ref _connected) != 0;

   public int StartCalls { get; private set; }

   public int StopCalls { get; private set; }

   public ValueTask StartAsync(ICacheInvalidationHandler handler, CancellationToken ct = default)
   {
      _handler = handler;
      StartCalls++;
      if (StartConnected)
      {
         Volatile.Write(ref _connected, 1);
         handler.OnConnectionStateChanged(true);
      }

      return ValueTask.CompletedTask;
   }

   public ValueTask StopAsync(CancellationToken ct = default)
   {
      StopCalls++;
      if (Interlocked.Exchange(ref _connected, 0) != 0)
      {
         _handler?.OnConnectionStateChanged(false);
      }

      return ValueTask.CompletedTask;
   }

   public void EmitKey(Guid serverInstanceId, Guid originNodeId, string key)
   {
      _handler?.OnKeyInvalidated(serverInstanceId, originNodeId, Encoding.UTF8.GetBytes(key));
   }

   public void EmitClear(Guid serverInstanceId, Guid originNodeId)
   {
      _handler?.OnClearInvalidated(serverInstanceId, originNodeId);
   }

   public void SetConnected(bool isConnected)
   {
      Volatile.Write(ref _connected, isConnected ? 1 : 0);
      _handler?.OnConnectionStateChanged(isConnected);
   }

   public ValueTask DisposeAsync()
   {
      return StopAsync(CancellationToken.None);
   }
}
