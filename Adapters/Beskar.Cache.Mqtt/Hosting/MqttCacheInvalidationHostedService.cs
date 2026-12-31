using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Engine.Clients;
using Microsoft.Extensions.Hosting;

namespace Beskar.Cache.Mqtt.Hosting;

/// <summary>
/// Hosted service that starts and stops <see cref="TieredCacheClient"/> MQTT invalidation subscriptions
/// alongside the application host lifecycle.
/// </summary>
public sealed class MqttCacheInvalidationHostedService : IHostedService
{
   private readonly TieredCacheClient? _tieredClient;

   /// <summary>Initializes a new <see cref="MqttCacheInvalidationHostedService"/> resolving the tiered cache client from DI.</summary>
   public MqttCacheInvalidationHostedService(ICacheClient? cacheClient = null)
   {
      _tieredClient = cacheClient as TieredCacheClient;
   }

   /// <inheritdoc />
   public Task StartAsync(CancellationToken cancellationToken)
   {
      return _tieredClient is not null
         ? _tieredClient.StartInvalidationAsync(cancellationToken).AsTask()
         : Task.CompletedTask;
   }

   /// <inheritdoc />
   public Task StopAsync(CancellationToken cancellationToken)
   {
      return _tieredClient is not null
         ? _tieredClient.StopInvalidationAsync(cancellationToken).AsTask()
         : Task.CompletedTask;
   }
}
