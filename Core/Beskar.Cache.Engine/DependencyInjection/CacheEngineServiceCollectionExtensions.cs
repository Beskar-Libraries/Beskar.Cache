using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Concurrency;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Beskar.Cache.Engine.DependencyInjection;

/// <summary>
/// Registers the in-memory Beskar.Cache engine and client services into an <see cref="IServiceCollection"/>.
/// </summary>
public static class CacheEngineServiceCollectionExtensions
{
   extension(IServiceCollection services)
   {
      /// <summary>Registers <see cref="Engine.ShardedCacheEngine"/> and <see cref="InMemoryCacheClient"/> as singletons.</summary>
      public IServiceCollection AddBeskarInMemoryCache(Action<CacheEngineOptions>? configure = null)
      {
         ArgumentNullException.ThrowIfNull(services);

         var options = new CacheEngineOptions();
         configure?.Invoke(options);
         options.ValidateAndThrow();

         services.TryAddSingleton(options);
         services.TryAddSingleton<ICacheEngine>(sp => new Engine.ShardedCacheEngine(sp.GetRequiredService<CacheEngineOptions>()));
         services.TryAddSingleton<ICacheClient>(sp => new InMemoryCacheClient(sp.GetRequiredService<ICacheEngine>(), ownsEngine: false));
         services.TryAddSingleton<CacheSingleFlight>();

         return services;
      }
   }
}
