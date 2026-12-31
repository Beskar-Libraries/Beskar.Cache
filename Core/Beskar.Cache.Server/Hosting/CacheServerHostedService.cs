using Beskar.Cache.Server.Server;
using Microsoft.Extensions.Hosting;

namespace Beskar.Cache.Server.Hosting;

/// <summary>
/// Hosts a <see cref="Server.CacheServer"/> inside a standard .NET Generic Host lifecycle.
/// </summary>
public sealed class CacheServerHostedService : IHostedService
{
   private readonly Server.CacheServer _server;

   /// <summary>Initializes a new <see cref="CacheServerHostedService"/> wrapping <paramref name="server"/>.</summary>
   public CacheServerHostedService(Server.CacheServer server)
   {
      ArgumentNullException.ThrowIfNull(server);
      _server = server;
   }

   /// <inheritdoc />
   public async Task StartAsync(CancellationToken cancellationToken)
   {
      var startResult = await _server.StartAsync(cancellationToken).ConfigureAwait(false);
      if (startResult.Failed)
      {
         throw new InvalidOperationException($"Failed to start Beskar.Cache server: {startResult.Error}");
      }
   }

   /// <inheritdoc />
   public async Task StopAsync(CancellationToken cancellationToken)
   {
      await _server.StopAsync(cancellationToken).ConfigureAwait(false);
   }
}
