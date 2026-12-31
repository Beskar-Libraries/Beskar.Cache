using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Mqtt.Hosting;
using Beskar.Cache.Mqtt.Options;
using Beskar.Cache.Mqtt.Publisher;
using Beskar.Cache.Mqtt.Subscriber;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Beskar.Cache.Mqtt.DependencyInjection;

/// <summary>
/// Registers centralized MQTT v5.0 cache invalidation publisher and subscriber services into an <see cref="IServiceCollection"/>.
/// </summary>
public static class MqttCacheInvalidationServiceCollectionExtensions
{
   extension(IServiceCollection services)
   {
      /// <summary>
      /// Registers <see cref="MqttCacheInvalidationPublisher"/> as <see cref="ICacheInvalidationPublisher"/>
      /// for centralized invalidation broadcasting from <c>CacheServer</c>.
      /// </summary>
      public IServiceCollection AddBeskarMqttCacheInvalidationPublisher(Action<MqttCacheInvalidationOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(services);

         var options = new MqttCacheInvalidationOptions();
         configure?.Invoke(options);
         options.ValidateAndThrow();

         services.TryAddSingleton<ICacheInvalidationPublisher>(sp => new MqttCacheInvalidationPublisher(
            options,
            sp.GetService<ILogger<MqttCacheInvalidationPublisher>>()));

         return services;
      }

      /// <summary>
      /// Registers <see cref="MqttCacheInvalidationSubscriber"/> as <see cref="ICacheInvalidationSubscriber"/>
      /// and a hosted lifecycle service for <c>TieredCacheClient</c> L1 invalidation.
      /// </summary>
      public IServiceCollection AddBeskarMqttCacheInvalidationSubscriber(Action<MqttCacheInvalidationOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(services);

         var options = new MqttCacheInvalidationOptions();
         configure?.Invoke(options);
         options.ValidateAndThrow();

         services.TryAddSingleton<ICacheInvalidationSubscriber>(sp => new MqttCacheInvalidationSubscriber(
            options,
            sp.GetService<ILogger<MqttCacheInvalidationSubscriber>>()));
         services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, MqttCacheInvalidationHostedService>());

         return services;
      }
   }
}
