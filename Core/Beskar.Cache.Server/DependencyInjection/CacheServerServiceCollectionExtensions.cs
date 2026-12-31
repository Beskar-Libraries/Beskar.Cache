using System.Net;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Server.Hosting;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Tcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShardedCacheEngine = Beskar.Cache.Engine.Engine.ShardedCacheEngine;

namespace Beskar.Cache.Server.DependencyInjection;

/// <summary>
/// Registers a hosted Beskar.Cache TCP or Memory server into an <see cref="IServiceCollection"/>.
/// </summary>
public static class CacheServerServiceCollectionExtensions
{
   extension(IServiceCollection services)
   {
      /// <summary>Registers a hosted <see cref="Server.CacheServer"/> listening on a TCP (or TLS) endpoint.</summary>
      public IServiceCollection AddBeskarCacheTcpServer(
         IPEndPoint endPoint,
         Action<CacheEngineOptions>? configureEngine = null,
         Action<CacheServerOptions>? configureServer = null,
         Action<TcpTransportOptions>? configureTcp = null)
      {
         ArgumentNullException.ThrowIfNull(services);
         ArgumentNullException.ThrowIfNull(endPoint);

         var engineOptions = new CacheEngineOptions();
         configureEngine?.Invoke(engineOptions);
         engineOptions.ValidateAndThrow();

         var serverOptions = new CacheServerOptions();
         configureServer?.Invoke(serverOptions);
         serverOptions.ValidateAndThrow();

         var tcpOptions = new TcpTransportOptions
         {
            NoDelay = true
         };
         configureTcp?.Invoke(tcpOptions);

         services.TryAddSingleton(engineOptions);
         services.TryAddSingleton(serverOptions);
         services.TryAddSingleton<ICacheEngine>(sp => new ShardedCacheEngine(sp.GetRequiredService<CacheEngineOptions>()));
         services.TryAddSingleton(sp => Server.CacheServer.CreateTcp(
            endPoint,
            sp.GetRequiredService<ICacheEngine>(),
            sp.GetRequiredService<CacheServerOptions>(),
            tcpOptions: tcpOptions,
            logger: sp.GetService<ILogger<Server.CacheServer>>(),
            invalidationPublisher: sp.GetService<ICacheInvalidationPublisher>()));
         services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, CacheServerHostedService>());

         return services;
      }

      /// <summary>Registers a hosted <see cref="Server.CacheServer"/> listening on an in-memory transport address.</summary>
      public IServiceCollection AddBeskarCacheMemoryServer(
         string address,
         Action<CacheEngineOptions>? configureEngine = null,
         Action<CacheServerOptions>? configureServer = null,
         Action<MemoryTransportOptions>? configureMemory = null)
      {
         ArgumentNullException.ThrowIfNull(services);
         ArgumentException.ThrowIfNullOrWhiteSpace(address);

         var engineOptions = new CacheEngineOptions();
         configureEngine?.Invoke(engineOptions);
         engineOptions.ValidateAndThrow();

         var serverOptions = new CacheServerOptions();
         configureServer?.Invoke(serverOptions);
         serverOptions.ValidateAndThrow();

         var memoryOptions = new MemoryTransportOptions();
         configureMemory?.Invoke(memoryOptions);

         services.TryAddSingleton(engineOptions);
         services.TryAddSingleton(serverOptions);
         services.TryAddSingleton<ICacheEngine>(sp => new ShardedCacheEngine(sp.GetRequiredService<CacheEngineOptions>()));
         services.TryAddSingleton(sp => Server.CacheServer.CreateMemory(
            address,
            sp.GetRequiredService<ICacheEngine>(),
            sp.GetRequiredService<CacheServerOptions>(),
            memoryOptions: memoryOptions,
            logger: sp.GetService<ILogger<Server.CacheServer>>(),
            invalidationPublisher: sp.GetService<ICacheInvalidationPublisher>()));
         services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, CacheServerHostedService>());

         return services;
      }
   }
}
