namespace Beskar.Cache.Client.Internal;

internal sealed class ConnectionLane : IAsyncDisposable
{
   public SemaphoreSlim ConnectLock { get; } = new(1, 1);

   public ActiveCacheConnection? ActiveConnection;

   public bool IsConnected
   {
      get
      {
         var conn = Volatile.Read(ref ActiveConnection);
         return conn is not null && !conn.IsClosed;
      }
   }

   public async ValueTask DisposeAsync()
   {
      var lockAcquired = false;
      try
      {
         lockAcquired = await ConnectLock.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
      }
      catch (ObjectDisposedException)
      {
         // ignored
      }

      try
      {
         var conn = Interlocked.Exchange(ref ActiveConnection, null);
         if (conn is not null)
         {
            await conn.DisposeAsync().ConfigureAwait(false);
         }
      }
      finally
      {
         if (lockAcquired)
         {
            try
            {
               ConnectLock.Release();
            }
            catch (ObjectDisposedException)
            {
               // ignored
            }
         }
      }

      ConnectLock.Dispose();
   }
}
