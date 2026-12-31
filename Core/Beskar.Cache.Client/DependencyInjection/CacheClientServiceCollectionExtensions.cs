using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Engine;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Concurrency;
using Beskar.Cache.Engine.Options;
using Beskar.Networking.Transports.Memory;
using Beskar.Networking.Transports.Tcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using ShardedCacheEngine = Beskar.Cache.Engine.Engine.ShardedCacheEngine;

namespace Beskar.Cache.Client.DependencyInjection;

/// <summary>
/// Registers remote TCP, Memory-transport, or Tiered L1+L2 Beskar.Cache clients into an <see cref="IServiceCollection"/>.
/// </summary>
public static class CacheClientServiceCollectionExtensions
{
   extension(IServiceCollection services)
   {
      /// <summary>Registers a multiplexed <see cref="RemoteCacheClient"/> targeting a TCP (or TLS) cache server.</summary>
      public IServiceCollection AddBeskarTcpCacheClient(
         string host,
         int port,
         Action<RemoteCacheClientOptions>? configureClient = null,
         Action<TcpTransportOptions>? configureTcp = null)
      {
         ArgumentNullException.ThrowIfNull(services);
         ArgumentException.ThrowIfNullOrWhiteSpace(host);
         ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
         ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

         var clientOptions = new RemoteCacheClientOptions();
         configureClient?.Invoke(clientOptions);
         clientOptions.ValidateAndThrow();

         var tcpOptions = CreateClientTcpOptions(configureTcp);

         services.TryAddSingleton(clientOptions);
         services.TryAddSingleton(sp => RemoteCacheClient.CreateTcp(
            host,
            port,
            sp.GetRequiredService<RemoteCacheClientOptions>(),
            tcpOptions,
            sp.GetService<ILogger<RemoteCacheClient>>()));
         services.TryAddSingleton<ICacheClient>(sp => sp.GetRequiredService<RemoteCacheClient>());
         services.TryAddSingleton<CacheSingleFlight>();

         return services;
      }

      /// <summary>Registers a multiplexed <see cref="RemoteCacheClient"/> targeting an in-memory transport cache server.</summary>
      public IServiceCollection AddBeskarMemoryTransportCacheClient(
         string address,
         Action<RemoteCacheClientOptions>? configureClient = null,
         Action<MemoryTransportOptions>? configureMemory = null)
      {
         ArgumentNullException.ThrowIfNull(services);
         ArgumentException.ThrowIfNullOrWhiteSpace(address);

         var clientOptions = new RemoteCacheClientOptions();
         configureClient?.Invoke(clientOptions);
         clientOptions.ValidateAndThrow();

         var memoryOptions = new MemoryTransportOptions();
         configureMemory?.Invoke(memoryOptions);

         services.TryAddSingleton(clientOptions);
         services.TryAddSingleton(sp => RemoteCacheClient.CreateMemory(
            address,
            sp.GetRequiredService<RemoteCacheClientOptions>(),
            memoryOptions,
            sp.GetService<ILogger<RemoteCacheClient>>()));
         services.TryAddSingleton<ICacheClient>(sp => sp.GetRequiredService<RemoteCacheClient>());
         services.TryAddSingleton<CacheSingleFlight>();

         return services;
      }

      /// <summary>Registers a two-tier L1 (in-memory) + L2 (remote TCP) <see cref="TieredCacheClient"/> as <see cref="ICacheClient"/>.</summary>
      public IServiceCollection AddBeskarTieredTcpCacheClient(
         string host,
         int port,
         Action<CacheEngineOptions>? configureLocalEngine = null,
         Action<RemoteCacheClientOptions>? configureRemoteClient = null,
         Action<TieredCacheOptions>? configureTiered = null,
         Action<TcpTransportOptions>? configureTcp = null)
      {
         ArgumentNullException.ThrowIfNull(services);
         ArgumentException.ThrowIfNullOrWhiteSpace(host);
         ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
         ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

         var localOptions = new CacheEngineOptions
         {
            MaxMemoryBytes = 32L * 1024 * 1024
         };
         configureLocalEngine?.Invoke(localOptions);
         localOptions.ValidateAndThrow();

         var remoteOptions = new RemoteCacheClientOptions();
         configureRemoteClient?.Invoke(remoteOptions);
         remoteOptions.ValidateAndThrow();

         var tieredOptions = new TieredCacheOptions();
         configureTiered?.Invoke(tieredOptions);
         tieredOptions.ValidateAndThrow();

         var tcpOptions = CreateClientTcpOptions(configureTcp);

         services.TryAddSingleton<ICacheClient>(sp =>
         {
            var local = new InMemoryCacheClient(new ShardedCacheEngine(localOptions), ownsEngine: true);
            var remote = RemoteCacheClient.CreateTcp(
               host,
               port,
               remoteOptions,
               tcpOptions,
               sp.GetService<ILogger<RemoteCacheClient>>());

            return new TieredCacheClient(local, remote, tieredOptions);
         });
         services.TryAddSingleton<CacheSingleFlight>();

         return services;
      }
   }

   private static TcpTransportOptions CreateClientTcpOptions(Action<TcpTransportOptions>? configureTcp)
   {
      var tcpOptions = new TcpTransportOptions
      {
         NoDelay = true
      };

      tcpOptions.SocketOptions.IoQueueCount = 1;
      tcpOptions.StreamOptions.IoQueueCount = 1;
      configureTcp?.Invoke(tcpOptions);

      return tcpOptions;
   }
}
