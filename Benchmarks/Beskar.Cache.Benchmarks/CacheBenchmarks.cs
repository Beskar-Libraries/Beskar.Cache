using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using BenchmarkDotNet.Attributes;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Server.Server;

namespace Beskar.Cache.Benchmarks;

[MemoryDiagnoser]
public class CacheBenchmarks
{
   private static readonly byte[] KeyBytes = "tenant:42:session:user-991"u8.ToArray();
   private static readonly byte[] CounterKeyBytes = "ratelimit:tenant:42"u8.ToArray();
   private static readonly byte[] DecimalKeyBytes = "billing:balance:42"u8.ToArray();
   private static readonly byte[] PayloadBytes = new byte[128];
   private static readonly CachePrimitiveValue DecimalDelta = EncodeDecimal(0.25m);

   private const string KeyString = "tenant:42:session:user-991";
   private const string JsonKeyString = "tenant:42:json:session-1";

   private readonly ConcurrentDictionary<string, byte[]> _baselineDictionary = new(StringComparer.Ordinal);

   private ShardedCacheEngine? _engine;
   private InMemoryCacheClient? _inMemoryClient;
   private CacheServer? _memoryServer;
   private RemoteCacheClient? _memoryClient;
   private CacheServer? _tcpServer;
   private RemoteCacheClient? _tcpSingleClient;
   private RemoteCacheClient? _tcpPooledClient;
   private TieredCacheClient? _tieredClient;
   private string[] _batchKeys = [];
   private string[] _spreadKeys = [];
   private Task[] _pipelineTasks = [];

   [GlobalSetup]
   public async Task Setup()
   {
      Array.Fill(PayloadBytes, (byte)0x5A);
      _baselineDictionary[KeyString] = PayloadBytes;

      _engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 64,
         MaxMemoryBytes = 128L * 1024 * 1024,
         ExpirationScanInterval = TimeSpan.Zero
      });

      _engine.Set(KeyBytes, PayloadBytes);
      _engine.Increment(CounterKeyBytes, 1);
      _engine.AddNumber(DecimalKeyBytes, EncodeDecimal(100.00m));

      _batchKeys = new string[16];
      for (var i = 0; i < _batchKeys.Length; i++)
      {
         _batchKeys[i] = string.Create(CultureInfo.InvariantCulture, $"batch:key:{i}");
      }

      _spreadKeys = new string[64];
      for (var i = 0; i < _spreadKeys.Length; i++)
      {
         _spreadKeys[i] = string.Create(CultureInfo.InvariantCulture, $"spread:key:{i}");
      }

      _inMemoryClient = new InMemoryCacheClient(_engine, ownsEngine: false);
      await _inMemoryClient.SetJsonAsync(
         JsonKeyString,
         new BenchmarkSessionDto(42, "citadel", 1250.75m, Guid.CreateVersion7(), ["admin", "operator"]),
         BenchmarkJsonContext.Default.BenchmarkSessionDto);

      for (var i = 0; i < _batchKeys.Length; i++)
      {
         await _inMemoryClient.SetAsync(_batchKeys[i], PayloadBytes);
      }

      for (var i = 0; i < _spreadKeys.Length; i++)
      {
         await _inMemoryClient.SetAsync(_spreadKeys[i], PayloadBytes);
      }

      var memAddress = string.Create(CultureInfo.InvariantCulture, $"bench-cache-{Guid.NewGuid():N}");
      _memoryServer = CacheServer.CreateMemory(memAddress, _engine);
      await _memoryServer.StartAsync();
      _memoryClient = RemoteCacheClient.CreateMemory(memAddress);
      await _memoryClient.ConnectAsync();

      _tcpServer = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0), _engine);
      await _tcpServer.StartAsync();

      _tcpSingleClient = RemoteCacheClient.CreateTcp(_tcpServer.LocalAddress);
      await _tcpSingleClient.ConnectAsync();

      _tcpPooledClient = RemoteCacheClient.CreateTcp(
         _tcpServer.LocalAddress,
         new RemoteCacheClientOptions
         {
            ConnectionPoolSize = 4,
            MaxWriteBatchSize = 64
         });
      await _tcpPooledClient.ConnectAsync();

      var l1Engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 16,
         ExpirationScanInterval = TimeSpan.Zero
      });
      var l1Client = new InMemoryCacheClient(l1Engine, ownsEngine: true);
      _tieredClient = new TieredCacheClient(l1Client, _tcpSingleClient, new TieredCacheOptions
      {
         DisposeLocalOnDispose = true,
         DisposeRemoteOnDispose = false
      });

      await _tieredClient.GetAsync(KeyString);
      _pipelineTasks = new Task[64];
   }

   [GlobalCleanup]
   public async Task Cleanup()
   {
      if (_tieredClient is not null)
      {
         await _tieredClient.DisposeAsync();
      }

      if (_tcpPooledClient is not null)
      {
         await _tcpPooledClient.DisposeAsync();
      }

      if (_tcpSingleClient is not null)
      {
         await _tcpSingleClient.DisposeAsync();
      }

      if (_tcpServer is not null)
      {
         await _tcpServer.DisposeAsync();
      }

      if (_memoryClient is not null)
      {
         await _memoryClient.DisposeAsync();
      }

      if (_memoryServer is not null)
      {
         await _memoryServer.DisposeAsync();
      }

      if (_inMemoryClient is not null)
      {
         await _inMemoryClient.DisposeAsync();
      }

      _engine?.Dispose();
   }

   [Benchmark]
   public int ConcurrentDictionaryBaselineGet()
   {
      return _baselineDictionary.TryGetValue(KeyString, out var value) ? value.Length : -1;
   }

   [Benchmark(Baseline = true)]
   public int EngineSpanGetHit()
   {
      var engine = _engine ?? throw new InvalidOperationException("Benchmark not initialized.");
      var result = engine.Get(KeyBytes);
      return result.HasValue ? result.Success.Value.Length : -1;
   }

   [Benchmark]
   public decimal EngineInlinePrimitiveGetDecimal()
   {
      var engine = _engine ?? throw new InvalidOperationException("Benchmark not initialized.");
      var result = engine.GetPrimitive(DecimalKeyBytes);
      if (result.HasValue && result.Success.Found && CachePrimitiveCodec.TryDecode<decimal>(result.Success.Value, out var value))
      {
         return value;
      }

      return -1m;
   }

   [Benchmark]
   public long EngineSpanIncrement()
   {
      var engine = _engine ?? throw new InvalidOperationException("Benchmark not initialized.");
      var result = engine.Increment(CounterKeyBytes, 1);
      return result.HasValue ? result.Success.Value : -1;
   }

   [Benchmark]
   public long EngineAtomicDecimalAdd()
   {
      var engine = _engine ?? throw new InvalidOperationException("Benchmark not initialized.");
      var result = engine.AddNumber(DecimalKeyBytes, DecimalDelta);
      return result.HasValue ? result.Success.Version : -1;
   }

   [Benchmark]
   public async Task<int> InMemoryClientGetHit()
   {
      var client = _inMemoryClient ?? throw new InvalidOperationException("Benchmark not initialized.");
      var result = await client.GetAsync(KeyString);
      return result.HasValue ? result.Success.Value.Length : -1;
   }

   [Benchmark]
   public async Task<int> InMemoryClientJsonGetHit()
   {
      var client = _inMemoryClient ?? throw new InvalidOperationException("Benchmark not initialized.");
      var result = await client.GetJsonAsync(JsonKeyString, BenchmarkJsonContext.Default.BenchmarkSessionDto);
      return result.HasValue && result.Success.Found && result.Success.Value is { } dto ? dto.Id : -1;
   }

   [Benchmark]
   public async Task<int> TieredClientL1Hit()
   {
      var client = _tieredClient ?? throw new InvalidOperationException("Benchmark not initialized.");
      var result = await client.GetAsync(KeyString);
      return result.HasValue ? result.Success.Value.Length : -1;
   }

   [Benchmark]
   public async Task<int> RemoteMemoryTransportGetHit()
   {
      var client = _memoryClient ?? throw new InvalidOperationException("Benchmark not initialized.");
      var result = await client.GetAsync(KeyString);
      return result.HasValue ? result.Success.Value.Length : -1;
   }

   [Benchmark]
   public async Task<int> RemoteTcpGetHit()
   {
      var client = _tcpSingleClient ?? throw new InvalidOperationException("Benchmark not initialized.");
      var result = await client.GetAsync(KeyString);
      return result.HasValue ? result.Success.Value.Length : -1;
   }

   [Benchmark]
   public async Task<long> RemoteTcpIncrementHit()
   {
      var client = _tcpSingleClient ?? throw new InvalidOperationException("Benchmark not initialized.");
      var result = await client.IncrementAsync("ratelimit:tenant:42", 1);
      return result.HasValue ? result.Success.Value : -1;
   }

   [Benchmark]
   public async Task<decimal> RemoteTcpInlinePrimitiveGetDecimal()
   {
      var client = _tcpSingleClient ?? throw new InvalidOperationException("Benchmark not initialized.");
      var result = await client.GetPrimitiveAsync("billing:balance:42");
      if (result.HasValue && result.Success.Found && CachePrimitiveCodec.TryDecode<decimal>(result.Success.Value, out var value))
      {
         return value;
      }

      return -1m;
   }

   [Benchmark]
   public async Task<int> RemoteTcpGetMany16()
   {
      var client = _tcpSingleClient ?? throw new InvalidOperationException("Benchmark not initialized.");
      var result = await client.GetManyAsync(_batchKeys);
      return result.HasValue ? result.Success.Count : -1;
   }

   [Benchmark(OperationsPerInvoke = 64)]
   public async Task RemoteTcpPooled4Pipelined64Get()
   {
      var client = _tcpPooledClient ?? throw new InvalidOperationException("Benchmark not initialized.");
      for (var i = 0; i < _pipelineTasks.Length; i++)
      {
         _pipelineTasks[i] = client.GetAsync(_spreadKeys[i]).AsTask();
      }

      await Task.WhenAll(_pipelineTasks);
   }

   private static CachePrimitiveValue EncodeDecimal(decimal value)
   {
      CachePrimitiveCodec.TryEncode(in value, out var encoded);
      return encoded;
   }
}
