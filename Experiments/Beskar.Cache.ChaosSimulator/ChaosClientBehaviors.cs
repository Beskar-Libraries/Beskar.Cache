using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Codecs;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Clients;
using Beskar.Cache.Engine.Concurrency;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Protocol.Codecs;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;
using Beskar.Memory.Results;
using Beskar.Networking.Transports.Tcp;

namespace Beskar.Cache.ChaosSimulator;

internal static class ChaosClientBehaviors
{
   public static async Task RunWorkerLoopAsync(
      int workerId,
      ChaosClientKind kind,
      IPEndPoint serverEndPoint,
      string authToken,
      ChaosTransportOptions transportOptions,
      ChaosTelemetry telemetry,
      int seed,
      CancellationToken ct)
   {
      var rng = new Random(seed);

      try
      {
         switch (kind)
         {
            case ChaosClientKind.IntegritySentinel:
               await RunIntegritySentinelAsync(workerId, serverEndPoint, authToken, telemetry, ct).ConfigureAwait(false);
               break;
            case ChaosClientKind.FastMixedChurner:
               await RunFastMixedChurnerAsync(workerId, serverEndPoint, authToken, transportOptions, telemetry, rng, ct).ConfigureAwait(false);
               break;
            case ChaosClientKind.CancellationStormer:
               await RunCancellationStormerAsync(workerId, serverEndPoint, authToken, transportOptions.WithoutCorruption(), telemetry, rng, ct).ConfigureAwait(false);
               break;
            case ChaosClientKind.SlowTrickleClient:
               await RunSlowTrickleClientAsync(serverEndPoint, telemetry, rng, ct).ConfigureAwait(false);
               break;
            case ChaosClientKind.ProtocolFuzzerAndAuthAbuser:
               await RunProtocolFuzzerAndAuthAbuserAsync(serverEndPoint, authToken, telemetry, rng, ct).ConfigureAwait(false);
               break;
            case ChaosClientKind.EvictionAndScratchThrasher:
               await RunEvictionAndScratchThrasherAsync(workerId, serverEndPoint, authToken, telemetry, rng, ct).ConfigureAwait(false);
               break;
            case ChaosClientKind.TieredCoherenceWorker:
               await RunTieredCoherenceWorkerAsync(workerId, serverEndPoint, authToken, transportOptions.WithoutCorruption(), telemetry, rng, ct).ConfigureAwait(false);
               break;
         }
      }
      catch (OperationCanceledException) when (ct.IsCancellationRequested)
      {
         // ignored
      }
      catch (Exception ex)
      {
         telemetry.RecordUnhandledException();
         Console.Error.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"[UNHANDLED] Worker {workerId} ({kind}): {ex.GetType().Name}: {ex.Message}"));
      }
   }

   private static async Task RunIntegritySentinelAsync(
      int workerId,
      IPEndPoint serverEndPoint,
      string authToken,
      ChaosTelemetry telemetry,
      CancellationToken ct)
   {
      telemetry.RecordClientCreated();
      await using var client = RemoteCacheClient.CreateTcp(
         serverEndPoint,
         new RemoteCacheClientOptions
         {
            ConnectionPoolSize = 2,
            AuthToken = authToken,
            OperationTimeout = TimeSpan.FromSeconds(4),
            ConnectTimeout = TimeSpan.FromSeconds(4),
            AutoReconnect = true
         });

      try
      {
         long seq = 0;
         var prefix = string.Create(CultureInfo.InvariantCulture, $"{{sentinel:{workerId}}}:");
         var keyLong = prefix + "i64";
         var keyDecimal = prefix + "dec";
         var keyInt128 = prefix + "i128";
         var keyGuid = prefix + "guid";
         var keyDto = prefix + "dto";
         var keyDate = prefix + "date";
         var keyStr = prefix + "str";
         var keyBytes = prefix + "bytes";
         var keyJson = prefix + "json";
         var keyCas = prefix + "cas";

         while (!ct.IsCancellationRequested)
         {
            seq++;
            var expectedLong = 0x1000_0000L + seq;
            var expectedDec = 1234.50m + (seq & 1023) * 0.125m;
            var expectedInt128 = new Int128((ulong)workerId + 1, (ulong)seq * 31);
            var expectedGuid = new Guid((int)seq, (short)workerId, 42, 1, 2, 3, 4, 5, 6, 7, 8);
            var expectedDto = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.FromHours(1)).AddSeconds(seq);
            var expectedDate = new DateOnly(2026, 1, 1).AddDays((int)(seq % 360));
            var expectedStr = string.Create(CultureInfo.InvariantCulture, $"sentinel-{workerId}-seq-{seq}");
            var expectedBytes = new byte[128];
            BinaryPrimitives.WriteInt64LittleEndian(expectedBytes, expectedLong);
            BinaryPrimitives.WriteInt64LittleEndian(expectedBytes.AsSpan(120), seq);
            var expectedJson = new ChaosPayloadModel(seq, prefix, expectedDec, expectedGuid, expectedDto);

            var s1 = await client.SetValueAsync(keyLong, expectedLong, ct: ct).ConfigureAwait(false);
            var s2 = await client.SetValueAsync(keyDecimal, expectedDec, ct: ct).ConfigureAwait(false);
            var s3 = await client.SetValueAsync(keyInt128, expectedInt128, ct: ct).ConfigureAwait(false);
            var s4 = await client.SetValueAsync(keyGuid, expectedGuid, ct: ct).ConfigureAwait(false);
            var s5 = await client.SetValueAsync(keyDto, expectedDto, ct: ct).ConfigureAwait(false);
            var s6 = await client.SetValueAsync(keyDate, expectedDate, ct: ct).ConfigureAwait(false);
            var s7 = await client.SetStringAsync(keyStr, expectedStr, ct: ct).ConfigureAwait(false);
            var s8 = await client.SetAsync(keyBytes, expectedBytes, ct: ct).ConfigureAwait(false);
            var s9 = await client.SetJsonAsync(keyJson, expectedJson, ChaosJsonContext.Default.ChaosPayloadModel, ct: ct).ConfigureAwait(false);
            var s10 = await client.SetValueAsync(keyCas, seq, ct: ct).ConfigureAwait(false);

            if (s1.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(s1.Error, telemetry, ct);
            if (s2.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(s2.Error, telemetry, ct);
            if (s3.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(s3.Error, telemetry, ct);
            if (s4.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(s4.Error, telemetry, ct);
            if (s5.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(s5.Error, telemetry, ct);
            if (s6.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(s6.Error, telemetry, ct);
            if (s7.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(s7.Error, telemetry, ct);
            if (s8.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(s8.Error, telemetry, ct);
            if (s9.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(s9.Error, telemetry, ct);

            if (s10.HasValue && s10.Success.IsStored)
            {
               telemetry.RecordOpSuccess();
               var casOk = await client.SetValueAsync(
                  keyCas,
                  seq + 1,
                  CacheEntryOptions.CompareAndSwap(s10.Success.Version),
                  ct).ConfigureAwait(false);

               if (casOk.HasValue && casOk.Success.IsStored)
               {
                  telemetry.RecordOpSuccess();
               }
            }

            await VerifyValueAsync(client.GetValueAsync<long>(keyLong, ct), expectedLong, telemetry, ct).ConfigureAwait(false);
            await VerifyValueAsync(client.GetValueAsync<decimal>(keyDecimal, ct), expectedDec, telemetry, ct).ConfigureAwait(false);
            await VerifyValueAsync(client.GetValueAsync<Int128>(keyInt128, ct), expectedInt128, telemetry, ct).ConfigureAwait(false);
            await VerifyValueAsync(client.GetValueAsync<Guid>(keyGuid, ct), expectedGuid, telemetry, ct).ConfigureAwait(false);
            await VerifyValueAsync(client.GetValueAsync<DateTimeOffset>(keyDto, ct), expectedDto, telemetry, ct).ConfigureAwait(false);
            await VerifyValueAsync(client.GetValueAsync<DateOnly>(keyDate, ct), expectedDate, telemetry, ct).ConfigureAwait(false);

            var gStr = await client.GetStringAsync(keyStr, ct).ConfigureAwait(false);
            if (gStr.HasValue)
            {
               if (gStr.Success.Found && !string.Equals(gStr.Success.Value, expectedStr, StringComparison.Ordinal))
               {
                  telemetry.RecordIntegrityMismatch();
               }
               else
               {
                  telemetry.RecordIntegrityPass();
               }

               telemetry.RecordOpSuccess();
            }
            else
            {
               TrackCacheError(gStr.Error, telemetry, ct);
            }

            var gBytes = await client.GetAsync(keyBytes, ct).ConfigureAwait(false);
            if (gBytes.HasValue)
            {
               if (gBytes.Success.Found && !gBytes.Success.Value.Span.SequenceEqual(expectedBytes))
               {
                  telemetry.RecordIntegrityMismatch();
               }
               else
               {
                  telemetry.RecordIntegrityPass();
               }

               telemetry.RecordOpSuccess();
            }
            else
            {
               TrackCacheError(gBytes.Error, telemetry, ct);
            }

            var gJson = await client.GetJsonAsync(keyJson, ChaosJsonContext.Default.ChaosPayloadModel, ct).ConfigureAwait(false);
            if (gJson.HasValue)
            {
               if (gJson.Success.Found && (gJson.Success.Value is null || gJson.Success.Value.Sequence != seq || gJson.Success.Value.Amount != expectedDec))
               {
                  telemetry.RecordIntegrityMismatch();
               }
               else
               {
                  telemetry.RecordIntegrityPass();
               }

               telemetry.RecordOpSuccess();
            }
            else
            {
               TrackCacheError(gJson.Error, telemetry, ct);
            }

            await Task.Delay(5, ct).ConfigureAwait(false);
         }
      }
      finally
      {
         telemetry.RecordClientDisposed();
      }
   }

   private static async Task RunFastMixedChurnerAsync(
      int workerId,
      IPEndPoint serverEndPoint,
      string authToken,
      ChaosTransportOptions transportOptions,
      ChaosTelemetry telemetry,
      Random rng,
      CancellationToken ct)
   {
      var batchKeys = new string[8];
      for (var i = 0; i < batchKeys.Length; i++)
      {
         batchKeys[i] = string.Create(CultureInfo.InvariantCulture, $"churn:{workerId}:{i}");
      }

      while (!ct.IsCancellationRequested)
      {
         telemetry.RecordClientCreated();
         var poolSize = rng.Next(1, 4);
         var client = CreateChaosClient(serverEndPoint, authToken, transportOptions, telemetry, poolSize, maxInFlight: 256);

         try
         {
            var burstRounds = rng.Next(4, 16);
            for (var r = 0; r < burstRounds && !ct.IsCancellationRequested; r++)
            {
               var key = batchKeys[rng.Next(batchKeys.Length)];
               var roll = rng.Next(100);

               if (roll < 30)
               {
                  var res = await client.SetValueAsync(key, (long)rng.Next(1, 100_000), CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(5)), ct).ConfigureAwait(false);
                  if (res.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(res.Error, telemetry, ct, transportOptions.CorruptionRate > 0);
               }
               else if (roll < 55)
               {
                  var res = await client.GetValueAsync<long>(key, ct).ConfigureAwait(false);
                  if (res.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(res.Error, telemetry, ct, transportOptions.CorruptionRate > 0);
               }
               else if (roll < 70)
               {
                  var res = await client.IncrementAsync(string.Create(CultureInfo.InvariantCulture, $"churn:cnt:{workerId & 7}"), 1, ct: ct).ConfigureAwait(false);
                  if (res.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(res.Error, telemetry, ct, transportOptions.CorruptionRate > 0);
               }
               else if (roll < 80)
               {
                  var res = await client.AddNumberAsync(string.Create(CultureInfo.InvariantCulture, $"churn:dec:{workerId & 7}"), 1.25m, ct: ct).ConfigureAwait(false);
                  if (res.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(res.Error, telemetry, ct, transportOptions.CorruptionRate > 0);
               }
               else if (roll < 88)
               {
                  var res = await client.GetManyAsync(batchKeys, ct).ConfigureAwait(false);
                  if (res.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(res.Error, telemetry, ct, transportOptions.CorruptionRate > 0);
               }
               else if (roll < 94)
               {
                  var res = await client.TouchAsync(key, TimeSpan.FromSeconds(3), ct: ct).ConfigureAwait(false);
                  if (res.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(res.Error, telemetry, ct, transportOptions.CorruptionRate > 0);
               }
               else
               {
                  var res = await client.DeleteAsync(key, ct).ConfigureAwait(false);
                  if (res.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(res.Error, telemetry, ct, transportOptions.CorruptionRate > 0);
               }
            }

            if (rng.Next(4) == 0 && !ct.IsCancellationRequested)
            {
               var fireAndDrop = new Task[8];
               for (var i = 0; i < fireAndDrop.Length; i++)
               {
                  fireAndDrop[i] = client.GetAsync(batchKeys[i], ct).AsTask();
               }

               await client.DisposeAsync().ConfigureAwait(false);
               try
               {
                  await Task.WhenAll(fireAndDrop).ConfigureAwait(false);
               }
               catch
               {
                  // ignored
               }
            }
         }
         finally
         {
            await client.DisposeAsync().ConfigureAwait(false);
            telemetry.RecordClientDisposed();
         }

         await Task.Delay(rng.Next(5, 30), ct).ConfigureAwait(false);
      }
   }

   private static async Task RunCancellationStormerAsync(
      int workerId,
      IPEndPoint serverEndPoint,
      string authToken,
      ChaosTransportOptions transportOptions,
      ChaosTelemetry telemetry,
      Random rng,
      CancellationToken ct)
   {
      telemetry.RecordClientCreated();
      var client = CreateChaosClient(serverEndPoint, authToken, transportOptions, telemetry, poolSize: 2, maxInFlight: 64);

      try
      {
         var keys = new string[32];
         for (var i = 0; i < keys.Length; i++)
         {
            keys[i] = string.Create(CultureInfo.InvariantCulture, $"aba-storm:{workerId}:{i}");
         }

         while (!ct.IsCancellationRequested)
         {
            var idx = rng.Next(keys.Length);
            var expected = 0x7A00_0000L + workerId * 1000L + idx;
            var setRes = await client.SetValueAsync(keys[idx], expected, ct: ct).ConfigureAwait(false);
            if (setRes.HasValue) telemetry.RecordOpSuccess(); else TrackCacheError(setRes.Error, telemetry, ct);

            var wave = new Task[12];
            for (var slot = 0; slot < wave.Length; slot++)
            {
               var targetIdx = (idx + slot) % keys.Length;
               var targetKey = keys[targetIdx];
               var targetExpected = 0x7A00_0000L + workerId * 1000L + targetIdx;
               var mode = rng.Next(4);

               wave[slot] = ExecuteCancelRaceOpAsync(client, targetKey, targetExpected, mode, telemetry, ct);
            }

            await Task.WhenAll(wave).ConfigureAwait(false);
         }
      }
      finally
      {
         await client.DisposeAsync().ConfigureAwait(false);
         telemetry.RecordClientDisposed();
      }
   }

   private static async Task ExecuteCancelRaceOpAsync(
      RemoteCacheClient client,
      string key,
      long expected,
      int mode,
      ChaosTelemetry telemetry,
      CancellationToken outerCt)
   {
      using var linked = CancellationTokenSource.CreateLinkedTokenSource(outerCt);

      if (mode == 0)
      {
         await linked.CancelAsync().ConfigureAwait(false);
         telemetry.RecordCancellationTriggered();
         var res = await client.GetValueAsync<long>(key, linked.Token).ConfigureAwait(false);
         if (res.Failed) TrackCacheError(res.Error, telemetry, outerCt);
         return;
      }

      if (mode == 1)
      {
         var callbackFlag = 0;
         using var reg = linked.Token.Register(() => Interlocked.Exchange(ref callbackFlag, 1));
         var pending = client.GetValueAsync<long>(key, linked.Token).AsTask();
         var cancelTask = Task.Run(() =>
         {
            telemetry.RecordCancellationTriggered();
            linked.Cancel();
         });

         var res = await pending.ConfigureAwait(false);
         await cancelTask.ConfigureAwait(false);

         if (res.HasValue)
         {
            if (res.Success.Found && res.Success.Value != expected)
            {
               telemetry.RecordIntegrityMismatch();
            }
            else
            {
               telemetry.RecordIntegrityPass();
            }

            telemetry.RecordOpSuccess();
         }
         else
         {
            TrackCacheError(res.Error, telemetry, outerCt);
         }

         return;
      }

      var normalRes = await client.GetValueAsync<long>(key, linked.Token).ConfigureAwait(false);
      if (normalRes.HasValue)
      {
         if (normalRes.Success.Found && normalRes.Success.Value != expected)
         {
            telemetry.RecordIntegrityMismatch();
         }
         else
         {
            telemetry.RecordIntegrityPass();
         }

         telemetry.RecordOpSuccess();
      }
      else
      {
         TrackCacheError(normalRes.Error, telemetry, outerCt);
      }
   }

   private static async Task RunSlowTrickleClientAsync(
      IPEndPoint serverEndPoint,
      ChaosTelemetry telemetry,
      Random rng,
      CancellationToken ct)
   {
      while (!ct.IsCancellationRequested)
      {
         try
         {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
            {
               NoDelay = true
            };

            await socket.ConnectAsync(serverEndPoint, ct).ConfigureAwait(false);
            var mode = rng.Next(3);

            if (mode == 0)
            {
               byte[] partial = [0x42, 0x43, 0x01];
               await socket.SendAsync(partial, SocketFlags.None, ct).ConfigureAwait(false);

               var recv = new byte[64];
               using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
               waitCts.CancelAfter(TimeSpan.FromSeconds(2));

               try
               {
                  var read = await socket.ReceiveAsync(recv, SocketFlags.None, waitCts.Token).ConfigureAwait(false);
                  if (read == 0)
                  {
                     telemetry.RecordSlowlorisRejected();
                  }
               }
               catch (SocketException)
               {
                  telemetry.RecordSlowlorisRejected();
               }
               catch (OperationCanceledException)
               {
                  // ignored
               }
            }
            else if (mode == 1)
            {
               var bw = new ArrayBufferWriter<byte>(64);
               CacheFrameCodec.WriteHelloRequest(bw, 1, 0, ReadOnlySpan<byte>.Empty);
               var bytes = bw.WrittenMemory;

               for (var i = 0; i < Math.Min(bytes.Length, 10) && !ct.IsCancellationRequested; i++)
               {
                  await socket.SendAsync(bytes.Slice(i, 1), SocketFlags.None, ct).ConfigureAwait(false);
                  await Task.Delay(rng.Next(15, 45), ct).ConfigureAwait(false);
               }

               socket.LingerState = new LingerOption(true, 0);
               telemetry.RecordAbruptSessionKill();
            }
            else
            {
               socket.LingerState = new LingerOption(true, 0);
               telemetry.RecordAbruptSessionKill();
            }
         }
         catch (OperationCanceledException) when (ct.IsCancellationRequested)
         {
            break;
         }
         catch
         {
            telemetry.RecordExpectedError();
         }

         await Task.Delay(rng.Next(20, 80), ct).ConfigureAwait(false);
      }
   }

   private static async Task RunProtocolFuzzerAndAuthAbuserAsync(
      IPEndPoint serverEndPoint,
      string validAuthToken,
      ChaosTelemetry telemetry,
      Random rng,
      CancellationToken ct)
   {
      while (!ct.IsCancellationRequested)
      {
         var mode = rng.Next(4);

         if (mode == 0)
         {
            telemetry.RecordClientCreated();
            await using var badAuthClient = RemoteCacheClient.CreateTcp(
               serverEndPoint,
               new RemoteCacheClientOptions
               {
                  ConnectionPoolSize = 1,
                  AuthToken = "wrong-chaos-secret",
                  ConnectTimeout = TimeSpan.FromSeconds(2),
                  OperationTimeout = TimeSpan.FromSeconds(2),
                  AutoReconnect = false
               });

            try
            {
               var res = await badAuthClient.ConnectAsync(ct).ConfigureAwait(false);
               if (res.Failed && res.Error.Code == CacheErrorCode.Unauthorized)
               {
                  telemetry.RecordAuthFailureTriggered();
                  telemetry.RecordExpectedError();
               }
               else if (res.HasValue)
               {
                  telemetry.RecordIntegrityMismatch();
               }
            }
            finally
            {
               telemetry.RecordClientDisposed();
            }
         }
         else
         {
            try
            {
               using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
               {
                  NoDelay = true
               };

               await socket.ConnectAsync(serverEndPoint, ct).ConfigureAwait(false);
               var payload = BuildHostileFrame(mode, validAuthToken, rng);
               await socket.SendAsync(payload, SocketFlags.None, ct).ConfigureAwait(false);
               telemetry.RecordHostileFrameSent();

               var drain = new byte[128];
               using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
               readCts.CancelAfter(250);
               try
               {
                  _ = await socket.ReceiveAsync(drain, SocketFlags.None, readCts.Token).ConfigureAwait(false);
               }
               catch
               {
                  // ignored
               }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
               break;
            }
            catch
            {
               telemetry.RecordExpectedError();
            }
         }

         await Task.Delay(rng.Next(15, 60), ct).ConfigureAwait(false);
      }
   }

   private static byte[] BuildHostileFrame(int mode, string validAuthToken, Random rng)
   {
      if (mode == 1)
      {
         var randomGarbage = new byte[rng.Next(16, 96)];
         rng.NextBytes(randomGarbage);
         return randomGarbage;
      }

      if (mode == 2)
      {
         var oversized = new byte[CacheProtocolConstants.HeaderSize];
         BinaryPrimitives.WriteUInt16LittleEndian(oversized, CacheProtocolConstants.Magic);
         oversized[2] = CacheProtocolConstants.ProtocolVersion;
         oversized[3] = (byte)CacheOpCode.Get;
         BinaryPrimitives.WriteUInt32LittleEndian(oversized.AsSpan(4), 1u);
         BinaryPrimitives.WriteInt32LittleEndian(oversized.AsSpan(12), int.MaxValue);
         return oversized;
      }

      var bw = new ArrayBufferWriter<byte>(128);
      var tokenBytes = Encoding.UTF8.GetBytes(validAuthToken);
      CacheFrameCodec.WriteHelloRequest(bw, 1, 0, tokenBytes);

      var badGet = new byte[CacheProtocolConstants.HeaderSize + 10];
      BinaryPrimitives.WriteUInt16LittleEndian(badGet, CacheProtocolConstants.Magic);
      badGet[2] = CacheProtocolConstants.ProtocolVersion;
      badGet[3] = (byte)CacheOpCode.Get;
      BinaryPrimitives.WriteUInt32LittleEndian(badGet.AsSpan(4), 2u);
      BinaryPrimitives.WriteInt32LittleEndian(badGet.AsSpan(12), 10);
      BinaryPrimitives.WriteUInt16LittleEndian(badGet.AsSpan(16), 2);
      badGet[18] = (byte)'a';
      badGet[19] = (byte)'b';
      badGet[20] = 0xDE;
      badGet[21] = 0xAD;
      bw.Write(badGet);

      return bw.WrittenSpan.ToArray();
   }

   private static async Task RunEvictionAndScratchThrasherAsync(
      int workerId,
      IPEndPoint serverEndPoint,
      string authToken,
      ChaosTelemetry telemetry,
      Random rng,
      CancellationToken ct)
   {
      telemetry.RecordClientCreated();
      await using var client = RemoteCacheClient.CreateTcp(
         serverEndPoint,
         new RemoteCacheClientOptions
         {
            ConnectionPoolSize = 2,
            AuthToken = authToken,
            OperationTimeout = TimeSpan.FromSeconds(5),
            AutoReconnect = true
         });

      byte[][] payloads =
      [
         new byte[4 * 1024],
         new byte[16 * 1024],
         new byte[64 * 1024],
         new byte[128 * 1024]
      ];

      for (var i = 0; i < payloads.Length; i++)
      {
         rng.NextBytes(payloads[i]);
      }

      try
      {
         var counter = 0;
         while (!ct.IsCancellationRequested)
         {
            var key = string.Create(CultureInfo.InvariantCulture, $"thrash:{workerId}:{counter++ & 511}");
            var blob = payloads[rng.Next(payloads.Length)];
            var ttl = TimeSpan.FromMilliseconds(rng.Next(60, 450));

            var res = await client.SetAsync(key, blob, CacheEntryOptions.WithTtl(ttl), ct).ConfigureAwait(false);
            if (res.HasValue)
            {
               telemetry.RecordEvictionThrashWrite();
               telemetry.RecordOpSuccess();
            }
            else
            {
               TrackCacheError(res.Error, telemetry, ct);
            }

            if ((counter & 7) == 0)
            {
               var read = await client.GetAsync(key, ct).ConfigureAwait(false);
               if (read.HasValue)
               {
                  if (read.Success.Found && read.Success.Value.Length != blob.Length)
                  {
                     telemetry.RecordIntegrityMismatch();
                  }

                  telemetry.RecordOpSuccess();
               }
               else
               {
                  TrackCacheError(read.Error, telemetry, ct);
               }
            }
         }
      }
      finally
      {
         telemetry.RecordClientDisposed();
      }
   }

   private static async Task RunTieredCoherenceWorkerAsync(
      int workerId,
      IPEndPoint serverEndPoint,
      string authToken,
      ChaosTransportOptions transportOptions,
      ChaosTelemetry telemetry,
      Random rng,
      CancellationToken ct)
   {
      telemetry.RecordClientCreated();
      using var l1Engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 16,
         MaxEntries = 512,
         MaxMemoryBytes = 2L * 1024 * 1024,
         ExpirationScanInterval = TimeSpan.FromMilliseconds(200)
      });

      var l1Client = new InMemoryCacheClient(l1Engine, ownsEngine: false);
      var l2 = CreateChaosClient(serverEndPoint, authToken, transportOptions, telemetry, poolSize: 2, maxInFlight: 128);
      await using var tiered = new TieredCacheClient(
         l1Client,
         l2,
         new TieredCacheOptions
         {
            MaxLocalTimeToLive = TimeSpan.FromMilliseconds(350),
            PopulateLocalOnWrite = true,
            DisposeLocalOnDispose = true,
            DisposeRemoteOnDispose = true
         });

      var singleFlight = new CacheSingleFlight();

      try
      {
         var seq = 0L;
         while (!ct.IsCancellationRequested)
         {
            seq++;
            var key = string.Create(CultureInfo.InvariantCulture, $"tiered:{workerId}:{seq & 31}");
            var expected = 0x3300_0000L + seq;

            var setRes = await tiered.SetValueAsync(key, expected, CacheEntryOptions.WithTtl(TimeSpan.FromSeconds(3)), ct).ConfigureAwait(false);
            if (setRes.HasValue)
            {
               telemetry.RecordTieredOpSuccess();
               telemetry.RecordOpSuccess();
            }
            else
            {
               TrackCacheError(setRes.Error, telemetry, ct);
            }

            var getRes = await tiered.GetValueAsync<long>(key, ct).ConfigureAwait(false);
            if (getRes.HasValue)
            {
               if (getRes.Success.Found && getRes.Success.Value != expected)
               {
                  telemetry.RecordIntegrityMismatch();
               }

               telemetry.RecordTieredOpSuccess();
               telemetry.RecordOpSuccess();
            }
            else
            {
               TrackCacheError(getRes.Error, telemetry, ct);
            }

            if ((seq & 15) == 0)
            {
               var sfKey = string.Create(CultureInfo.InvariantCulture, $"sf:{workerId}:{seq & 7}");
               var sfTasks = new Task<Result<long, CacheError>>[4];
               for (var i = 0; i < sfTasks.Length; i++)
               {
                  sfTasks[i] = singleFlight.GetOrCreateAsync(
                     tiered,
                     sfKey,
                     Int64CacheCodec.Instance,
                     async token =>
                     {
                        await Task.Delay(2, token).ConfigureAwait(false);
                        return expected;
                     },
                     CacheEntryOptions.WithTtl(TimeSpan.FromMilliseconds(300)),
                     ct).AsTask();
               }

               var values = await Task.WhenAll(sfTasks).ConfigureAwait(false);
               for (var i = 0; i < values.Length; i++)
               {
                  if (values[i].HasValue)
                  {
                     telemetry.RecordTieredOpSuccess();
                  }
                  else
                  {
                     TrackCacheError(values[i].Error, telemetry, ct);
                  }
               }
            }

            await Task.Delay(rng.Next(2, 12), ct).ConfigureAwait(false);
         }
      }
      finally
      {
         telemetry.RecordClientDisposed();
      }
   }

   private static RemoteCacheClient CreateChaosClient(
      IPEndPoint serverEndPoint,
      string authToken,
      ChaosTransportOptions transportOptions,
      ChaosTelemetry telemetry,
      int poolSize,
      int maxInFlight)
   {
      var tcpOptions = new TcpTransportOptions
      {
         NoDelay = true
      };
      tcpOptions.SocketOptions.IoQueueCount = 1;
      tcpOptions.StreamOptions.IoQueueCount = 1;

      return new RemoteCacheClient(
         serverEndPoint,
         () => new ChaosNetworkClient(new TcpNetworkClient(tcpOptions), transportOptions, telemetry),
         new RemoteCacheClientOptions
         {
            ConnectionPoolSize = poolSize,
            MaxInFlightRequests = maxInFlight,
            ConnectTimeout = TimeSpan.FromMilliseconds(900),
            OperationTimeout = TimeSpan.FromMilliseconds(1200),
            AutoReconnect = true,
            AuthToken = authToken
         });
   }

   private static async Task VerifyValueAsync<T>(
      ValueTask<Result<CacheTypedGetResult<T>, CacheError>> task,
      T expected,
      ChaosTelemetry telemetry,
      CancellationToken ct)
      where T : IEquatable<T>
   {
      var res = await task.ConfigureAwait(false);
      if (res.HasValue)
      {
         if (res.Success.Found && !expected.Equals(res.Success.Value))
         {
            telemetry.RecordIntegrityMismatch();
         }
         else
         {
            telemetry.RecordIntegrityPass();
         }

         telemetry.RecordOpSuccess();
      }
      else
      {
         TrackCacheError(res.Error, telemetry, ct);
      }
   }

   private static void TrackCacheError(
      CacheError error,
      ChaosTelemetry telemetry,
      CancellationToken ct,
      bool allowCorruptBadRequest = false)
   {
      if (ct.IsCancellationRequested)
      {
         return;
      }

      switch (error.Code)
      {
         case CacheErrorCode.Cancelled:
         case CacheErrorCode.Timeout:
         case CacheErrorCode.NotConnected:
         case CacheErrorCode.TransportError:
         case CacheErrorCode.Disposed:
         case CacheErrorCode.ServerBusy:
         case CacheErrorCode.Unauthorized:
         case CacheErrorCode.ProtocolError:
            telemetry.RecordExpectedError();
            break;
         case CacheErrorCode.InvalidOperation when allowCorruptBadRequest:
         case CacheErrorCode.InvalidKey when allowCorruptBadRequest:
         case CacheErrorCode.InvalidTtl when allowCorruptBadRequest:
         case CacheErrorCode.KeyTooLong when allowCorruptBadRequest:
         case CacheErrorCode.ValueTooLarge when allowCorruptBadRequest:
         case CacheErrorCode.TypeMismatch when allowCorruptBadRequest:
            telemetry.RecordExpectedError();
            break;
         default:
            telemetry.RecordUnexpectedError(error.Code.ToString());
            break;
      }
   }
}
