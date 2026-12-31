using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Cache.Tests.Support;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class Phase1OptimizationAndHardeningTests
{
   [Test]
   public async Task SieveEvictionTrimsToWatermarkAndPreservesHotKeys()
   {
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 1,
         MaxMemoryBytes = 0,
         MaxEntries = 40,
         EvictionPolicy = CacheEvictionPolicy.Sieve,
         EvictionTargetRatio = 0.80,
         ExpirationScanInterval = TimeSpan.Zero
      });

      for (var i = 0; i < 40; i++)
      {
         var key = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"sieve:k:{i}"));
         var res = engine.Set(key, "payload"u8);
         await Assert.That(res.HasValue && res.Success.IsStored).IsTrue();
      }

      var hotKey = "sieve:k:0"u8.ToArray();
      var hotHit = engine.Get(hotKey);
      await Assert.That(hotHit.HasValue && hotHit.Success.Found).IsTrue();

      var trigger = engine.Set("sieve:trigger"u8, "payload"u8);
      await Assert.That(trigger.HasValue && trigger.Success.IsStored).IsTrue();

      var stats = engine.GetStats();
      await Assert.That(stats.EntryCount).IsLessThanOrEqualTo(32L);
      await Assert.That(stats.Evictions).IsGreaterThanOrEqualTo(9L);

      var hotStillAlive = engine.Get(hotKey);
      await Assert.That(hotStillAlive.HasValue && hotStillAlive.Success.Found).IsTrue();
   }

   [Test]
   public async Task ShardReadWriteLockHandlesConcurrentHotKeyReadersAndWriters()
   {
      var clock = new ManualTimeProvider();
      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 1,
         MaxMemoryBytes = 64L * 1024 * 1024,
         TimeProvider = clock,
         ExpirationScanInterval = TimeSpan.Zero
      });

      var hotKey = "hot:shared:key"u8.ToArray();
      var slidingKey = "hot:sliding:key"u8.ToArray();
      var counterKey = "hot:counter:key"u8.ToArray();

      engine.Set(hotKey, "initial-payload"u8);
      engine.Set(slidingKey, "sliding-payload"u8, CacheEntryOptions.WithSliding(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1)));

      const int readerWorkers = 12;
      const int writerWorkers = 4;
      const int iterations = 2000;

      var tasks = new Task[readerWorkers + writerWorkers];

      for (var r = 0; r < readerWorkers; r++)
      {
         tasks[r] = Task.Run(() =>
         {
            for (var i = 0; i < iterations; i++)
            {
               var res = engine.Get(hotKey);
               if (res.Failed || !res.Success.Found)
               {
                  throw new InvalidOperationException($"Hot key read failed: {res}");
               }

               var slide = engine.Get(slidingKey);
               if (slide.Failed || !slide.Success.Found)
               {
                  throw new InvalidOperationException($"Sliding key read failed: {slide}");
               }
            }
         });
      }

      for (var w = 0; w < writerWorkers; w++)
      {
         var workerId = w;
         tasks[readerWorkers + w] = Task.Run(() =>
         {
            var payload = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"writer-{workerId}"));
            for (var i = 0; i < iterations; i++)
            {
               var set = engine.Set(hotKey, payload);
               if (set.Failed || !set.Success.IsStored)
               {
                  throw new InvalidOperationException($"Hot key write failed: {set}");
               }

               var inc = engine.Increment(counterKey, 1);
               if (inc.Failed)
               {
                  throw new InvalidOperationException($"Counter increment failed: {inc.Error}");
               }
            }
         });
      }

      await Task.WhenAll(tasks);

      var finalCounter = engine.Increment(counterKey, 0);
      await Assert.That(finalCounter.HasValue).IsTrue();
      await Assert.That(finalCounter.Success.Value).IsEqualTo((long)(writerWorkers * iterations));

      var stats = engine.GetStats();
      await Assert.That(stats.Hits).IsEqualTo((long)(readerWorkers * iterations * 2));
      await Assert.That(stats.EntryCount).IsEqualTo(3L);
   }

   [Test]
   public async Task RemoteTcpClientPooledContendedPipeliningRemainsConsistent()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(
         server.LocalAddress,
         new RemoteCacheClientOptions
         {
            ConnectionPoolSize = 4,
            MaxWriteBatchSize = 64,
            MaxInFlightRequests = 2048
         });

      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();

      var largeBlob = new byte[12 * 1024];
      new Random(42).NextBytes(largeBlob);

      const int workers = 32;
      const int opsPerWorker = 60;
      var tasks = new Task[workers];

      for (var w = 0; w < workers; w++)
      {
         var workerId = w;
         tasks[w] = Task.Run(async () =>
         {
            for (var i = 0; i < opsPerWorker; i++)
            {
               var key = string.Create(CultureInfo.InvariantCulture, $"pipe:{workerId}:{i}");
               if ((i & 7) == 0)
               {
                  var setBlob = await client.SetAsync(key, largeBlob);
                  if (setBlob.Failed || !setBlob.Success.IsStored)
                  {
                     throw new InvalidOperationException($"Blob set failed: {setBlob}");
                  }

                  var getBlob = await client.GetAsync(key);
                  if (getBlob.Failed || !getBlob.Success.Found || !getBlob.Success.Value.Span.SequenceEqual(largeBlob))
                  {
                     throw new InvalidOperationException($"Blob get mismatch for {key}");
                  }
               }
               else
               {
                  var setVal = await client.SetValueAsync(key, (long)(workerId * 1000 + i));
                  if (setVal.Failed || !setVal.Success.IsStored)
                  {
                     throw new InvalidOperationException($"Long set failed: {setVal}");
                  }

                  var getVal = await client.GetValueAsync<long>(key);
                  if (getVal.Failed || !getVal.Success.Found || getVal.Success.Value != (long)(workerId * 1000 + i))
                  {
                     throw new InvalidOperationException($"Long get mismatch for {key}");
                  }
               }

               var inc = await client.IncrementAsync("pipe:global:counter", 1);
               if (inc.Failed)
               {
                  throw new InvalidOperationException($"Increment failed: {inc.Error}");
               }
            }
         });
      }

      await Task.WhenAll(tasks);

      var finalCount = await client.IncrementAsync("pipe:global:counter", 0);
      await Assert.That(finalCount.HasValue).IsTrue();
      await Assert.That(finalCount.Success.Value).IsEqualTo((long)(workers * opsPerWorker));
   }

   [Test]
   public async Task RemoteTcpClientPreCancelledTokenDoesNotBreakConnection()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      await using var client = RemoteCacheClient.CreateTcp(server.LocalAddress);
      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();

      using var cts = new CancellationTokenSource();
      await cts.CancelAsync();

      var cancelled = await client.GetAsync("cancel:key", cts.Token);
      await Assert.That(cancelled.Failed).IsTrue();
      await Assert.That(cancelled.Error.Code).IsEqualTo(CacheErrorCode.Cancelled);

      var afterSet = await client.SetStringAsync("cancel:after", "still-healthy");
      await Assert.That(afterSet.HasValue && afterSet.Success.IsStored).IsTrue();

      var afterGet = await client.GetStringAsync("cancel:after");
      await Assert.That(afterGet.HasValue && afterGet.Success.Found).IsTrue();
      await Assert.That(afterGet.Success.Value).IsEqualTo("still-healthy");
   }

   [Test]
   public async Task RemoteTcpClientTimesOutAgainstSilentServer()
   {
      using var silentListener = new TcpListener(IPAddress.Loopback, 0);
      silentListener.Start();
      var endPoint = (IPEndPoint)silentListener.LocalEndpoint;
      var acceptTask = silentListener.AcceptTcpClientAsync();

      await using var client = RemoteCacheClient.CreateTcp(
         endPoint,
         new RemoteCacheClientOptions
         {
            ConnectTimeout = TimeSpan.FromMilliseconds(150),
            OperationTimeout = TimeSpan.FromMilliseconds(150),
            AutoReconnect = false
         });

      var connectResult = await client.ConnectAsync();
      await Assert.That(connectResult.Failed).IsTrue();
      await Assert.That(connectResult.Error.Code).IsEqualTo(CacheErrorCode.Timeout);

      using var accepted = await acceptTask.WaitAsync(TimeSpan.FromSeconds(2));
   }

   [Test]
   public async Task ServerHandshakeTimeoutClosesSilentUnauthenticatedClient()
   {
      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         serverOptions: new CacheServerOptions
         {
            AuthToken = "require-handshake",
            HandshakeTimeout = TimeSpan.FromMilliseconds(150)
         });

      await Assert.That((await server.StartAsync()).HasValue).IsTrue();
      var endpoint = (IPEndPoint)server.LocalAddress;

      using var silentClient = new TcpClient();
      await silentClient.ConnectAsync(endpoint.Address, endpoint.Port);

      await using var stream = silentClient.GetStream();
      var buffer = new byte[16];
      using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
      var bytesRead = await stream.ReadAsync(buffer, timeoutCts.Token);

      await Assert.That(bytesRead).IsEqualTo(0);
   }

   [Test]
   public async Task RemoteTcpClientCoarseDeadlineSweeperTimesOutStalledOperation()
   {
      using var listener = new TcpListener(IPAddress.Loopback, 0);
      listener.Start();
      var endPoint = (IPEndPoint)listener.LocalEndpoint;

      var serverTask = Task.Run(async () =>
      {
         using var tcp = await listener.AcceptTcpClientAsync();
         await using var stream = tcp.GetStream();

         var headerBytes = new byte[CacheProtocolConstants.HeaderSize];
         await stream.ReadExactlyAsync(headerBytes);

         var corrId = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes.AsSpan(4, 4));
         var bodyLen = BinaryPrimitives.ReadInt32LittleEndian(headerBytes.AsSpan(12, 4));
         if (bodyLen > 0)
         {
            var body = new byte[bodyLen];
            await stream.ReadExactlyAsync(body);
         }

         var writer = new ArrayBufferWriter<byte>(64);
         CacheFrameCodec.WriteHelloResponse(writer, corrId, 1024 * 1024, 0, CacheTopologyMode.Standalone, 0);
         await stream.WriteAsync(writer.WrittenMemory);
         await stream.FlushAsync();

         var discard = new byte[64];
         try
         {
            while (await stream.ReadAsync(discard) > 0)
            {
            }
         }
         catch
         {
         }
      });

      await using var client = RemoteCacheClient.CreateTcp(
         endPoint,
         new RemoteCacheClientOptions
         {
            ConnectTimeout = TimeSpan.FromSeconds(2),
            OperationTimeout = TimeSpan.FromMilliseconds(120),
            AutoReconnect = false
         });

      var connected = await client.ConnectAsync();
      await Assert.That(connected.HasValue).IsTrue();

      var timedOut = await client.GetAsync("stalled:key");
      await Assert.That(timedOut.Failed).IsTrue();
      await Assert.That(timedOut.Error.Code).IsEqualTo(CacheErrorCode.Timeout);

      await client.DisposeAsync();
      await serverTask.WaitAsync(TimeSpan.FromSeconds(3));
   }
}
