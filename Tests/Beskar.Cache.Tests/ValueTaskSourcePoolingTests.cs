using System.Globalization;
using System.Net;
using System.Threading.Tasks.Sources;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Internal;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Enums;
using Beskar.Cache.Server.Server;
using Beskar.Memory.Pools;
using Beskar.Memory.Results;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class ValueTaskSourcePoolingTests
{
   [Test]
   public async Task StaleTokenGetResultDoesNotCorruptReusedPooledRequest()
   {
      var pool = CreateSingleShardPool(maxSize: 4);
      using var gateA = new SemaphoreSlim(0, 1);
      using var gateB = new SemaphoreSlim(0, 1);
      using var ctsB = new CancellationTokenSource();

      var reqA = pool.Get(null);
      reqA.Prepare(null, 100, CacheOpCode.Get, decodeAsPrimitive: false, deadlineUtcTicks: 0, gateA, pool);
      var tokenA = reqA.Version;
      var vtA = reqA.AsValueTask();

      reqA.Complete(RawCacheResponse.FromDecodedPrimitive(
         new CachePrimitiveGetResult(true, EncodeInt64(111L), 1, 0)));

      var resA = await vtA;
      await Assert.That(unchecked((long)resA.DecodedPrimitive.Value.Lo)).IsEqualTo(111L);
      await Assert.That(gateA.CurrentCount).IsEqualTo(1);

      var reqB = pool.Get(null);
      await Assert.That(ReferenceEquals(reqA, reqB)).IsTrue();

      var ctsBCallbackState = new int[1];
      reqB.Prepare(null, 200, CacheOpCode.Get, decodeAsPrimitive: false, deadlineUtcTicks: 0, gateB, pool);
      reqB.AttachCancellation(ctsB.Token.UnsafeRegister(
         static s =>
         {
            if (s is int[] arr)
            {
               Interlocked.Increment(ref arr[0]);
            }
         },
         ctsBCallbackState));
      var tokenB = reqB.Version;
      await Assert.That(tokenB).IsNotEqualTo(tokenA);

      var vtB = reqB.AsValueTask();

      await Assert.That(() => reqB.GetResult(tokenA)).Throws<InvalidOperationException>();
      await Assert.That(() => reqB.GetStatus(tokenA)).Throws<InvalidOperationException>();
      await Assert.That(() => reqB.OnCompleted(static _ => { }, null, tokenA, ValueTaskSourceOnCompletedFlags.None))
         .Throws<InvalidOperationException>();

      await Assert.That(gateB.CurrentCount).IsEqualTo(0);
      await Assert.That(reqB.CorrelationId).IsEqualTo(200u);
      await Assert.That(Volatile.Read(ref ctsBCallbackState[0])).IsEqualTo(0);

      var probe = pool.Get(null);
      await Assert.That(ReferenceEquals(probe, reqB)).IsFalse();

      reqB.Complete(RawCacheResponse.FromDecodedPrimitive(
         new CachePrimitiveGetResult(true, EncodeInt64(222L), 2, 0)));

      var resB = await vtB;
      await Assert.That(unchecked((long)resB.DecodedPrimitive.Value.Lo)).IsEqualTo(222L);
      await Assert.That(gateB.CurrentCount).IsEqualTo(1);

      var reqC = pool.Get(null);
      await Assert.That(ReferenceEquals(reqC, reqB)).IsTrue();
   }

   [Test]
   public async Task CancelledTokenUnregisterFailurePreventsCancellationCallbackAbaAndDeadlock()
   {
      var pool = CreateSingleShardPool(maxSize: 4);
      using var gate = new SemaphoreSlim(0, 1);
      using var cts = new CancellationTokenSource();
      using var callbackEntered = new ManualResetEventSlim(false);
      using var releaseCallback = new ManualResetEventSlim(false);

      var req = pool.Get(null);
      req.Prepare(null, 777, CacheOpCode.Get, decodeAsPrimitive: false, deadlineUtcTicks: 0, gate, pool);

      uint observedCorrelationAfterUnblock = 0;
      req.AttachCancellation(cts.Token.UnsafeRegister(
         state =>
         {
            if (state is PendingCacheRequest pending)
            {
               callbackEntered.Set();
               releaseCallback.Wait();
               observedCorrelationAfterUnblock = pending.CorrelationId;
            }
         },
         req));

      var vt = req.AsValueTask();

      var cancelTask = Task.Run(() => cts.Cancel());
      await Assert.That(callbackEntered.Wait(TimeSpan.FromSeconds(3))).IsTrue();

      req.Complete(RawCacheResponse.FromDecodedPrimitive(
         new CachePrimitiveGetResult(true, EncodeInt64(555L), 1, 0)));

      var result = await vt.AsTask().WaitAsync(TimeSpan.FromSeconds(3));
      await Assert.That(unchecked((long)result.DecodedPrimitive.Value.Lo)).IsEqualTo(555L);
      await Assert.That(gate.CurrentCount).IsEqualTo(1);

      var next = pool.Get(null);
      await Assert.That(ReferenceEquals(next, req)).IsFalse();

      releaseCallback.Set();
      await cancelTask.WaitAsync(TimeSpan.FromSeconds(3));

      await Assert.That(observedCorrelationAfterUnblock).IsEqualTo(777u);
   }

   [Test]
   public async Task PoolReusesInstanceAndClearsRetainedPayloadReferencesOnReset()
   {
      var pool = CreateSingleShardPool(maxSize: 4);
      using var gate = new SemaphoreSlim(0, 1);

      var (originalRef, payloadWeakRef) = await CompleteLargePayloadAndReturnAsync(pool, gate);
      await Assert.That(gate.CurrentCount).IsEqualTo(1);

      var reused = pool.Get(null);
      await Assert.That(ReferenceEquals(originalRef, reused)).IsTrue();

      for (var i = 0; i < 5 && payloadWeakRef.IsAlive; i++)
      {
         GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
         GC.WaitForPendingFinalizers();
      }

      await Assert.That(payloadWeakRef.IsAlive).IsFalse();
      GC.KeepAlive(reused);
   }

   [Test]
   public async Task ReleaseBeforeAwaitIsIdempotentAndNeverDoubleReleasesGateOrPool()
   {
      var pool = CreateSingleShardPool(maxSize: 4);
      using var gate = new SemaphoreSlim(0, 1);
      using var cts = new CancellationTokenSource();

      var req = pool.Get(null);
      req.Prepare(null, 300, CacheOpCode.Set, decodeAsPrimitive: false, deadlineUtcTicks: 0, gate, pool);
      req.AttachCancellation(cts.Token.UnsafeRegister(static _ => { }, null));

      req.ReleaseBeforeAwait(returnToPool: true);
      req.ReleaseBeforeAwait(returnToPool: true);

      await Assert.That(gate.CurrentCount).IsEqualTo(1);

      var first = pool.Get(null);
      var second = pool.Get(null);
      await Assert.That(ReferenceEquals(first, req)).IsTrue();
      await Assert.That(ReferenceEquals(first, second)).IsFalse();

      using var gateNoReturn = new SemaphoreSlim(0, 1);
      var reqNoReturn = pool.Get(null);
      reqNoReturn.Prepare(null, 301, CacheOpCode.Set, decodeAsPrimitive: false, deadlineUtcTicks: 0, gateNoReturn, pool);
      reqNoReturn.ReleaseBeforeAwait(returnToPool: false);
      reqNoReturn.Complete(RawCacheResponse.FromTransportError(CacheError.Create(CacheErrorCode.NotConnected, "closed")));

      await Assert.That(gateNoReturn.CurrentCount).IsEqualTo(1);
      var third = pool.Get(null);
      await Assert.That(ReferenceEquals(third, reqNoReturn)).IsFalse();
   }

   [Test]
   public async Task PooledRequestHandlesVersionWrapAroundBeyondShortMaxWithoutLeak()
   {
      var pool = CreateSingleShardPool(maxSize: 2);
      using var gate = new SemaphoreSlim(1, 1);

      var firstInstance = pool.Get(null);
      pool.Return(firstInstance);

      const int iterations = 70_000;
      for (var i = 0; i < iterations; i++)
      {
         await Assert.That(gate.Wait(0)).IsTrue();

         var req = pool.Get(null);
         await Assert.That(ReferenceEquals(req, firstInstance)).IsTrue();

         req.Prepare(null, (uint)(i + 1), CacheOpCode.Get, decodeAsPrimitive: true, deadlineUtcTicks: 0, gate, pool);
         var vt = req.AsValueTask();

         req.Complete(RawCacheResponse.FromDecodedPrimitive(
            new CachePrimitiveGetResult(true, EncodeInt64(i), i + 1, 0)));

         var res = await vt;
         await Assert.That(unchecked((long)res.DecodedPrimitive.Value.Lo)).IsEqualTo(i);
         await Assert.That(gate.CurrentCount).IsEqualTo(1);
      }
   }

   [Test]
   public async Task RemoteTcpClientConcurrentCancelAndCompletionRaceHasZeroAbaAndZeroGateLeaks()
   {
      await using var server = CacheServer.CreateTcp(new IPEndPoint(IPAddress.Loopback, 0));
      await Assert.That((await server.StartAsync()).HasValue).IsTrue();

      const int maxInFlight = 64;
      await using var client = RemoteCacheClient.CreateTcp(
         server.LocalAddress,
         new RemoteCacheClientOptions
         {
            ConnectionPoolSize = 4,
            MaxInFlightRequests = maxInFlight,
            MaxWriteBatchSize = 64,
            OperationTimeout = TimeSpan.FromSeconds(5)
         });

      await Assert.That((await client.ConnectAsync()).HasValue).IsTrue();

      const int keyCount = 64;
      var keys = new string[keyCount];
      for (var i = 0; i < keyCount; i++)
      {
         keys[i] = string.Create(CultureInfo.InvariantCulture, $"aba:key:{i}");
         var expected = 0x5000_0000L + i;
         var set = await client.SetValueAsync(keys[i], expected);
         await Assert.That(set.HasValue && set.Success.IsStored).IsTrue();
      }

      const int workerCount = 16;
      const int opsPerWorker = 250;
      long succeeded = 0;
      long cancelled = 0;
      var workerTasks = new Task[workerCount];

      for (var w = 0; w < workerCount; w++)
      {
         var workerId = w;
         workerTasks[w] = Task.Run(async () =>
         {
            var rng = new Random(1337 + workerId * 97);

            for (var iter = 0; iter < opsPerWorker; iter++)
            {
               var keyIndex = rng.Next(keyCount);
               var expectedValue = 0x5000_0000L + keyIndex;
               var mode = iter & 3;

               if (mode == 0)
               {
                  var res = await client.GetValueAsync<long>(keys[keyIndex]);
                  if (!res.HasValue || !res.Success.Found || res.Success.Value != expectedValue)
                  {
                     throw new InvalidOperationException(
                        string.Create(
                           CultureInfo.InvariantCulture,
                           $"ABA or mismatch on normal read key={keyIndex} expected={expectedValue} failed={res.Failed} err={res.Error.Code}"));
                  }

                  Interlocked.Increment(ref succeeded);
               }
               else if (mode == 1)
               {
                  using var cts = new CancellationTokenSource();
                  var userCallbackRan = 0;
                  using var userReg = cts.Token.Register(() => Interlocked.Exchange(ref userCallbackRan, 1));

                  var getTask = client.GetValueAsync<long>(keys[keyIndex], cts.Token).AsTask();
                  var cancelTask = Task.Run(() => cts.Cancel());
                  var res = await getTask;
                  await cancelTask;

                  if (res.HasValue)
                  {
                     if (!res.Success.Found || res.Success.Value != expectedValue)
                     {
                        throw new InvalidOperationException(
                           string.Create(
                              CultureInfo.InvariantCulture,
                              $"ABA mismatch on cancel race key={keyIndex} expected={expectedValue} actual={res.Success.Value}"));
                     }

                     Interlocked.Increment(ref succeeded);
                  }
                  else
                  {
                     if (res.Error.Code != CacheErrorCode.Cancelled)
                     {
                        throw new InvalidOperationException(
                           string.Create(CultureInfo.InvariantCulture, $"Unexpected error code during cancel race: {res.Error.Code}"));
                     }

                     Interlocked.Increment(ref cancelled);
                  }
               }
               else if (mode == 2)
               {
                  using var cts = new CancellationTokenSource();
                  await cts.CancelAsync();
                  var res = await client.GetValueAsync<long>(keys[keyIndex], cts.Token);
                  if (!res.Failed || res.Error.Code != CacheErrorCode.Cancelled)
                  {
                     throw new InvalidOperationException(
                        string.Create(CultureInfo.InvariantCulture, $"Expected Cancelled for pre-cancelled token, got failed={res.Failed} code={res.Error.Code}"));
                  }

                  Interlocked.Increment(ref cancelled);
               }
               else
               {
                  using var cts = new CancellationTokenSource();
                  var res = await client.GetValueAsync<long>(keys[keyIndex], cts.Token);
                  if (!res.HasValue || !res.Success.Found || res.Success.Value != expectedValue)
                  {
                     throw new InvalidOperationException(
                        string.Create(
                           CultureInfo.InvariantCulture,
                           $"ABA or mismatch on non-cancelled CT read key={keyIndex} expected={expectedValue}"));
                  }

                  Interlocked.Increment(ref succeeded);
               }
            }
         });
      }

      await Task.WhenAll(workerTasks).WaitAsync(TimeSpan.FromSeconds(15));
      await Assert.That(succeeded + cancelled).IsEqualTo(workerCount * opsPerWorker);
      await Assert.That(succeeded).IsGreaterThan(0L);
      await Assert.That(cancelled).IsGreaterThan(0L);

      var wave = new Task<Result<CacheTypedGetResult<long>, CacheError>>[maxInFlight];
      for (var i = 0; i < maxInFlight; i++)
      {
         wave[i] = client.GetValueAsync<long>(keys[i]).AsTask();
      }

      var waveResults = await Task.WhenAll(wave).WaitAsync(TimeSpan.FromSeconds(5));
      for (var i = 0; i < maxInFlight; i++)
      {
         await Assert.That(waveResults[i].HasValue && waveResults[i].Success.Found).IsTrue();
         await Assert.That(waveResults[i].Success.Value).IsEqualTo(0x5000_0000L + i);
      }
   }

   private static async Task<(PendingCacheRequest Instance, WeakReference PayloadRef)> CompleteLargePayloadAndReturnAsync(
      CoreShardedObjectPool<PendingCacheRequest> pool,
      SemaphoreSlim gate)
   {
      var req = pool.Get(null);
      req.Prepare(null, 500, CacheOpCode.Get, decodeAsPrimitive: false, deadlineUtcTicks: 0, gate, pool);
      var vt = req.AsValueTask();

      var largePayload = new byte[8192];
      Array.Fill(largePayload, (byte)0xAB);
      var weakRef = new WeakReference(largePayload);

      req.Complete(RawCacheResponse.FromDecodedGet(new CacheGetResult(true, largePayload, 1, 0, CacheValueKind.RawBytes)));
      largePayload = null;

      var result = await vt;
      await Assert.That(result.DecodedGet.Value.Length).IsEqualTo(8192);
      return (req, weakRef);
   }

   private static CachePrimitiveValue EncodeInt64(long value)
   {
      return new CachePrimitiveValue(CacheValueKind.Int64, unchecked((ulong)value), 0, sizeof(long));
   }

   private static CoreShardedObjectPool<PendingCacheRequest> CreateSingleShardPool(int maxSize)
   {
      return new CoreShardedObjectPool<PendingCacheRequest>(
         new ObjectPoolOptions<PendingCacheRequest>
         {
            FactoryFunc = static () => new PendingCacheRequest(),
            ReturnFunc = static request => request.ResetForPool(),
            MaxSize = maxSize
         },
         shardCount: 1);
   }
}
