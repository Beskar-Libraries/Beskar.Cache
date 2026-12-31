using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Client.Options;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Engine;
using Beskar.Cache.Engine.Options;
using Beskar.Cache.Mqtt.Options;
using Beskar.Cache.Mqtt.Publisher;
using Beskar.Cache.Server.Options;
using Beskar.Cache.Server.Server;
using Beskar.Mqtt.Client;
using Beskar.Mqtt.Common.Builders.Connecting;
using Beskar.Mqtt.Common.Builders.Disconnecting;
using Beskar.Mqtt.Common.Builders.Publishing;
using Beskar.Mqtt.Protocol.Enums;
using Beskar.Mqtt.Server;
using Beskar.Mqtt.Server.Options;
using Beskar.Networking.Transports.Tcp;

namespace Beskar.Cache.MqttChaosSimulator;

internal static class Program
{
   private const string AuthSecret = "beskar-mqtt-chaos-secret";

   public static async Task<int> Main(string[] args)
   {
      var options = MqttChaosOptions.Parse(args);
      if (options.ShowHelp)
      {
         PrintUsage();
         return 0;
      }

      var mqttPort = GetFreeLoopbackPort();
      var topic = "beskar/chaos/inv/" + Guid.NewGuid().ToString("N");
      var keys = BuildKeys(options.KeySpaceSize);
      var keyBytes = keys.Select(Encoding.UTF8.GetBytes).ToArray();

      Console.ForegroundColor = ConsoleColor.Cyan;
      Console.WriteLine("================================================================================");
      Console.WriteLine("         BESKAR.CACHE.MQTT MULTI-NODE INVALIDATION CHAOS SIMULATOR");
      Console.WriteLine("================================================================================");
      Console.ResetColor();

      Console.WriteLine(string.Create(
         CultureInfo.InvariantCulture,
         $"  Nodes={options.TieredNodeCount} | Workers/Node={options.WorkersPerNode} | Keys={options.KeySpaceSize} | Duration={options.DurationSeconds}s | BrokerRestarts={options.BrokerRestartCount} | Seed={options.Seed}"));
      Console.WriteLine();

      var brokerHolder = new BrokerBox(CreateBroker(mqttPort));
      await brokerHolder.Current.StartAsync().ConfigureAwait(false);
      Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[Broker] Embedded MQTT v5.0 broker listening on 127.0.0.1:{mqttPort}"));

      var telemetry = new MqttChaosTelemetry();

      await using var publisher = new MqttCacheInvalidationPublisher(new MqttCacheInvalidationOptions
      {
         Host = "127.0.0.1",
         Port = mqttPort,
         Topic = topic,
         MaxPendingKeys = 256,
         MaxBatchSize = 64,
         MaxBatchDelay = TimeSpan.FromMilliseconds(2),
         ReconnectBaseDelay = TimeSpan.FromMilliseconds(50),
         ReconnectMaxDelay = TimeSpan.FromMilliseconds(250)
      });

      using var engine = new ShardedCacheEngine(new CacheEngineOptions
      {
         ShardCount = 32,
         MaxMemoryBytes = 64 * 1024 * 1024,
         ExpirationScanInterval = TimeSpan.FromMilliseconds(250)
      });

      await using var server = CacheServer.CreateTcp(
         new IPEndPoint(IPAddress.Loopback, 0),
         engine,
         new CacheServerOptions
         {
            AuthToken = AuthSecret,
            AllowClear = true,
            MaxConnections = 256
         },
         invalidationPublisher: publisher,
         ownsInvalidationPublisher: false);

      var started = await server.StartAsync().ConfigureAwait(false);
      if (started.Failed)
      {
         Console.Error.WriteLine($"CacheServer start failed: {started.Error}");
         await brokerHolder.DisposeAsync().ConfigureAwait(false);
         return 1;
      }

      Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[Server] CacheServer bound on {server.LocalAddress} (ServerInstanceId={publisher.ServerInstanceId})"));

      var nodes = new MqttChaosNode[options.TieredNodeCount];
      try
      {
         for (var i = 0; i < nodes.Length; i++)
         {
            nodes[i] = new MqttChaosNode(i, Guid.CreateVersion7(), server.LocalAddress, AuthSecret, mqttPort, topic);
            await nodes[i].StartAsync(CancellationToken.None).ConfigureAwait(false);
         }

         await WaitUntilAsync(() => publisher.IsConnected && nodes.All(n => n.Subscriber.IsConnected), TimeSpan.FromSeconds(5)).ConfigureAwait(false);
         Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[Cluster] All {nodes.Length} tiered L1+L2 nodes connected and subscribed to '{topic}'."));
         Console.WriteLine();

         await using var externalClient = RemoteCacheClient.CreateTcp(
            server.LocalAddress,
            new RemoteCacheClientOptions
            {
               AuthToken = AuthSecret,
               ConnectionPoolSize = 2,
               AutoReconnect = true
            });

         var extConn = await externalClient.ConnectAsync().ConfigureAwait(false);
         if (extConn.Failed)
         {
            throw new InvalidOperationException($"External client failed to connect: {extConn.Error}");
         }

         using var runCts = new CancellationTokenSource();
         var tasks = new List<Task>();

         for (var n = 0; n < nodes.Length; n++)
         {
            var node = nodes[n];
            for (var w = 0; w < options.WorkersPerNode; w++)
            {
               var seed = options.Seed + (n * 1009) + (w * 37);
               tasks.Add(Task.Run(() => RunTieredWorkerAsync(node, keys, telemetry, seed, runCts.Token)));
            }
         }

         tasks.Add(Task.Run(() => RunExternalWriterAsync(externalClient, keys, telemetry, options.Seed + 99991, runCts.Token)));
         tasks.Add(Task.Run(() => RunRogueMqttAttackerAsync(mqttPort, topic, telemetry, options.Seed + 77773, runCts.Token)));
         tasks.Add(Task.Run(() => RunOverflowBurstInjectorAsync(publisher, telemetry, runCts.Token)));
         tasks.Add(Task.Run(() => RunBrokerRestartChaosAsync(brokerHolder, mqttPort, nodes, externalClient, keys, options, telemetry, runCts.Token)));
         tasks.Add(Task.Run(() => RunReporterAsync(publisher, nodes, telemetry, options.ReportIntervalSeconds, runCts.Token)));

         var sw = Stopwatch.StartNew();
         await Task.Delay(TimeSpan.FromSeconds(options.DurationSeconds)).ConfigureAwait(false);
         await runCts.CancelAsync().ConfigureAwait(false);

         try
         {
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false);
         }
         catch (OperationCanceledException)
         {
            // ignored
         }
         catch (Exception ex)
         {
            Console.Error.WriteLine($"[Shutdown] Task drain error: {ex.Message}");
            telemetry.RecordUnexpectedError();
         }

         sw.Stop();

         if (brokerHolder.IsDown)
         {
            await brokerHolder.RestartAsync(mqttPort).ConfigureAwait(false);
         }

         Console.WriteLine();
         Console.WriteLine("[Verify] Waiting for publisher and all tiered subscribers to reconnect...");
         await WaitUntilAsync(() => publisher.IsConnected && nodes.All(n => n.Subscriber.IsConnected), TimeSpan.FromSeconds(10)).ConfigureAwait(false);

         var convergenceOk = await VerifyPostChaosConvergenceAsync(nodes, externalClient, engine, keys, keyBytes).ConfigureAwait(false);
         var selfEchoOk = await VerifyWriterSelfEchoPreservationAsync(nodes).ConfigureAwait(false);

         var totalRejected = nodes.Sum(n => n.Subscriber.RejectedMessageCount);
         var totalReceived = nodes.Sum(n => n.Subscriber.ReceivedMessageCount);

         Console.WriteLine();
         Console.WriteLine("================================================================================");
         Console.WriteLine("                     MQTT CHAOS VERIFICATION SUMMARY");
         Console.WriteLine("================================================================================");
         Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Elapsed                : {sw.Elapsed.TotalSeconds:F2}s"));
         Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Cache Traffic          : Reads={telemetry.Reads:N0} | Sets={telemetry.Sets:N0} | Del={telemetry.Deletes:N0} | Touch={telemetry.Touches:N0} | Inc={telemetry.Increments:N0} | Clear={telemetry.Clears:N0} | ExtRaw={telemetry.ExternalWrites:N0}"));
         Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  MQTT Publisher         : Frames={publisher.PublishedFrameCount:N0} | Keys={publisher.PublishedKeyCount:N0} | Overflows={publisher.OverflowCount:N0} (Bursts={telemetry.OverflowBursts})"));
         Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  MQTT Subscribers (all) : ValidFrames={totalReceived:N0} | RejectedRogue={totalRejected:N0} (SentMalformed={telemetry.RogueMalformedSent}, SentRetained={telemetry.RogueRetainedSent})"));
         Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Broker Restarts        : {telemetry.BrokerRestarts} | BypassChecks={telemetry.DisconnectedBypassChecks} | BypassViolations={telemetry.DisconnectedBypassViolations}"));
         Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Post-Chaos Convergence : {(convergenceOk ? "PASS (0 stale L1 entries)" : "FAIL")}"));
         Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Writer Self-Echo Keep  : {(selfEchoOk ? "PASS" : "FAIL")}"));
         Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Unexpected Errors      : {telemetry.UnexpectedErrors}"));

         for (var i = 0; i < nodes.Length; i++)
         {
            await nodes[i].DisposeAsync().ConfigureAwait(false);
         }

         await externalClient.DisposeAsync().ConfigureAwait(false);

         var drainDeadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 5;
         while (server.ActiveConnectionCount > 0 && Stopwatch.GetTimestamp() < drainDeadline)
         {
            await Task.Delay(25).ConfigureAwait(false);
         }

         var leakFree = server.ActiveConnectionCount == 0;
         Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"  Session Leak Audit     : ActiveConnections={server.ActiveConnectionCount} ({(leakFree ? "PASS" : "FAIL")})"));
         Console.WriteLine("================================================================================");

         var passed = convergenceOk
            && selfEchoOk
            && leakFree
            && telemetry.DisconnectedBypassViolations == 0
            && telemetry.UnexpectedErrors == 0
            && (telemetry.RogueMalformedSent + telemetry.RogueRetainedSent == 0 || totalRejected > 0);

         Console.ForegroundColor = passed ? ConsoleColor.Green : ConsoleColor.Red;
         Console.WriteLine(passed
            ? "RESULT: PASS - Zero stale L1 entries, zero bypass violations, zero session leaks."
            : "RESULT: FAIL - One or more chaos invariants failed.");
         Console.ResetColor();

         return passed ? 0 : 1;
      }
      finally
      {
         for (var i = 0; i < nodes.Length; i++)
         {
            if (nodes[i] is not null)
            {
               try
               {
                  await nodes[i].DisposeAsync().ConfigureAwait(false);
               }
               catch
               {
                  // ignored
               }
            }
         }

         await brokerHolder.DisposeAsync().ConfigureAwait(false);
      }
   }

   private static async Task RunTieredWorkerAsync(
      MqttChaosNode node,
      string[] keys,
      MqttChaosTelemetry telemetry,
      int seed,
      CancellationToken ct)
   {
      var rng = new Random(seed);
      var counterKey = "chaos:cnt:shared";
      var seq = 0;

      while (!ct.IsCancellationRequested)
      {
         try
         {
            var op = rng.Next(100);
            var key = keys[rng.Next(keys.Length)];

            if (op < 45)
            {
               var res = await node.TieredClient.GetStringAsync(key, ct).ConfigureAwait(false);
               if (res.HasValue)
               {
                  telemetry.RecordRead();
               }
            }
            else if (op < 75)
            {
               var val = string.Create(CultureInfo.InvariantCulture, $"n{node.Index}-s{++seq}");
               var res = await node.TieredClient.SetStringAsync(key, val, CacheEntryOptions.WithTtl(TimeSpan.FromMinutes(2)), ct).ConfigureAwait(false);
               if (res.HasValue)
               {
                  telemetry.RecordSet();
               }
            }
            else if (op < 85)
            {
               var res = await node.TieredClient.DeleteAsync(key, ct).ConfigureAwait(false);
               if (res.HasValue)
               {
                  telemetry.RecordDelete();
               }
            }
            else if (op < 92)
            {
               var res = await node.TieredClient.TouchAsync(key, TimeSpan.FromMinutes(3), ct: ct).ConfigureAwait(false);
               if (res.HasValue)
               {
                  telemetry.RecordTouch();
               }
            }
            else if (op < 98)
            {
               var res = await node.TieredClient.IncrementAsync(counterKey, 1, TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
               if (res.HasValue)
               {
                  telemetry.RecordIncrement();
               }
            }
            else
            {
               var res = await node.TieredClient.ClearAsync(ct).ConfigureAwait(false);
               if (res.HasValue)
               {
                  telemetry.RecordClear();
               }
            }
         }
         catch (OperationCanceledException) when (ct.IsCancellationRequested)
         {
            break;
         }
         catch
         {
            telemetry.RecordUnexpectedError();
         }
      }
   }

   private static async Task RunExternalWriterAsync(
      RemoteCacheClient externalClient,
      string[] keys,
      MqttChaosTelemetry telemetry,
      int seed,
      CancellationToken ct)
   {
      var rng = new Random(seed);
      var seq = 0;

      while (!ct.IsCancellationRequested)
      {
         try
         {
            var key = keys[rng.Next(keys.Length)];
            var val = string.Create(CultureInfo.InvariantCulture, $"ext-{++seq}");
            var res = await externalClient.SetStringAsync(key, val, CacheEntryOptions.WithTtl(TimeSpan.FromMinutes(2)), ct).ConfigureAwait(false);
            if (res.HasValue)
            {
               telemetry.RecordExternalWrite();
            }

            await Task.Delay(5, ct).ConfigureAwait(false);
         }
         catch (OperationCanceledException) when (ct.IsCancellationRequested)
         {
            break;
         }
         catch
         {
            telemetry.RecordUnexpectedError();
         }
      }
   }

   private static async Task RunRogueMqttAttackerAsync(
      int mqttPort,
      string topic,
      MqttChaosTelemetry telemetry,
      int seed,
      CancellationToken ct)
   {
      var rng = new Random(seed);

      while (!ct.IsCancellationRequested)
      {
         try
         {
            await using var rogue = MqttClientFactory.CreateTcp(new TcpTransportOptions { NoDelay = true });
            var connectResult = await rogue.ConnectAsync(
               ConnectOptions.Create(new IPEndPoint(IPAddress.Loopback, mqttPort))
                  .WithProtocolVersion(MqttProtocolVersion.V50)
                  .WithCleanSession(true)
                  .WithClientId("chaos-rogue-" + Guid.CreateVersion7().ToString("N"))
                  .WithTimeout(TimeSpan.FromSeconds(2))
                  .Build(),
               ct).ConfigureAwait(false);

            if (connectResult.Failed || connectResult.Success.ReasonCode != ConnectReasonCode.Success)
            {
               await Task.Delay(100, ct).ConfigureAwait(false);
               continue;
            }

            for (var i = 0; i < 15 && !ct.IsCancellationRequested && rogue.IsConnected; i++)
            {
               var attack = rng.Next(4);
               ReadOnlyMemory<byte> payload;
               var retain = false;

               if (attack == 0)
               {
                  var junk = new byte[rng.Next(1, 24)];
                  rng.NextBytes(junk);
                  junk[0] = 99;
                  payload = junk;
               }
               else if (attack == 1)
               {
                  var rawKey = "rogue:k"u8;
                  var withTrailing = new byte[18 + 16 + 2 + rawKey.Length + 3];
                  withTrailing[0] = 1;
                  withTrailing[1] = 1;
                  Guid.CreateVersion7().TryWriteBytes(withTrailing.AsSpan(2, 16));
                  BinaryPrimitives.WriteUInt16LittleEndian(withTrailing.AsSpan(34, 2), (ushort)rawKey.Length);
                  rawKey.CopyTo(withTrailing.AsSpan(36));
                  payload = withTrailing;
               }
               else if (attack == 2)
               {
                  payload = new byte[18] { 1, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
               }
               else
               {
                  var retainedClear = new byte[34];
                  retainedClear[0] = 1;
                  retainedClear[1] = 3;
                  Guid.CreateVersion7().TryWriteBytes(retainedClear.AsSpan(2, 16));
                  payload = retainedClear;
                  retain = true;
               }

               var pub = await rogue.PublishAsync(
                  PublishOptions.Create()
                     .WithTopic(topic)
                     .WithPayload(payload)
                     .WithQualityOfService(QualityOfServiceType.AtMostOnce)
                     .WithRetain(retain)
                     .Build(),
                  ct).ConfigureAwait(false);

               if (pub.HasValue)
               {
                  if (retain)
                  {
                     telemetry.RecordRogueRetained();
                  }
                  else
                  {
                     telemetry.RecordRogueMalformed();
                  }
               }

               await Task.Delay(40, ct).ConfigureAwait(false);
            }

            if (rogue.IsConnected)
            {
               await rogue.DisconnectAsync(
                  DisconnectOptions.Create().WithReasonCode(DisconnectReasonCode.NormalDisconnection).Build(),
                  CancellationToken.None).ConfigureAwait(false);
            }
         }
         catch (OperationCanceledException) when (ct.IsCancellationRequested)
         {
            break;
         }
         catch
         {
            try
            {
               await Task.Delay(100, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
               break;
            }
         }
      }
   }

   private static async Task RunOverflowBurstInjectorAsync(
      MqttCacheInvalidationPublisher publisher,
      MqttChaosTelemetry telemetry,
      CancellationToken ct)
   {
      while (!ct.IsCancellationRequested)
      {
         try
         {
            await Task.Delay(TimeSpan.FromSeconds(2.5), ct).ConfigureAwait(false);
            var burstOrigin = Guid.CreateVersion7();

            for (var i = 0; i < 600; i++)
            {
               publisher.PublishKey("overflow:burst:key"u8, burstOrigin);
            }

            telemetry.RecordOverflowBurst();
         }
         catch (OperationCanceledException) when (ct.IsCancellationRequested)
         {
            break;
         }
      }
   }

   private static async Task RunBrokerRestartChaosAsync(
      BrokerBox brokerHolder,
      int mqttPort,
      MqttChaosNode[] nodes,
      RemoteCacheClient externalClient,
      string[] keys,
      MqttChaosOptions options,
      MqttChaosTelemetry telemetry,
      CancellationToken ct)
   {
      if (options.BrokerRestartCount == 0)
      {
         return;
      }

      var intervalMs = Math.Max(1200, (options.DurationSeconds * 1000) / (options.BrokerRestartCount + 1));

      for (var r = 0; r < options.BrokerRestartCount && !ct.IsCancellationRequested; r++)
      {
         try
         {
            await Task.Delay(intervalMs, ct).ConfigureAwait(false);

            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[Chaos] Killing MQTT broker (restart #{r + 1}/{options.BrokerRestartCount})..."));
            Console.ResetColor();

            await brokerHolder.KillAsync().ConfigureAwait(false);

            await WaitUntilAsync(() => nodes.All(n => !n.Subscriber.IsConnected), TimeSpan.FromSeconds(4)).ConfigureAwait(false);

            var probeKey = keys[0];
            var downVal = string.Create(CultureInfo.InvariantCulture, $"while-down-{r}");
            _ = await externalClient.SetStringAsync(probeKey, downVal, ct: ct).ConfigureAwait(false);

            for (var i = 0; i < nodes.Length; i++)
            {
               telemetry.RecordDisconnectedBypassCheck();
               var read = await nodes[i].TieredClient.GetStringAsync(probeKey, ct).ConfigureAwait(false);
               if (nodes[i].LocalEngine.GetStats().EntryCount > 0
                  || (read.HasValue
                     && read.Success.Found
                     && read.Success.Value is { } actualVal
                     && actualVal != downVal
                     && !actualVal.StartsWith("n", StringComparison.Ordinal)
                     && !actualVal.StartsWith("ext-", StringComparison.Ordinal)))
               {
                  telemetry.RecordDisconnectedBypassViolation();
               }
            }

            await Task.Delay(350, ct).ConfigureAwait(false);
            await brokerHolder.RestartAsync(mqttPort).ConfigureAwait(false);
            telemetry.RecordBrokerRestart();

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"[Chaos] MQTT broker restarted on 127.0.0.1:{mqttPort}."));
            Console.ResetColor();
         }
         catch (OperationCanceledException) when (ct.IsCancellationRequested)
         {
            break;
         }
         catch
         {
            telemetry.RecordUnexpectedError();
            if (brokerHolder.IsDown)
            {
               try
               {
                  await brokerHolder.RestartAsync(mqttPort).ConfigureAwait(false);
               }
               catch
               {
                  // ignored
               }
            }
         }
      }
   }

   private static async Task RunReporterAsync(
      MqttCacheInvalidationPublisher publisher,
      MqttChaosNode[] nodes,
      MqttChaosTelemetry telemetry,
      int intervalSeconds,
      CancellationToken ct)
   {
      while (!ct.IsCancellationRequested)
      {
         try
         {
            await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), ct).ConfigureAwait(false);
            var connectedSubs = nodes.Count(n => n.Subscriber.IsConnected);
            var recv = nodes.Sum(n => n.Subscriber.ReceivedMessageCount);
            var rej = nodes.Sum(n => n.Subscriber.RejectedMessageCount);

            Console.WriteLine(string.Create(
               CultureInfo.InvariantCulture,
               $"[Tick] PubConn={publisher.IsConnected} SubConn={connectedSubs}/{nodes.Length} | Ops(R={telemetry.Reads:N0}, Mut={telemetry.TotalMutations:N0}) | Mqtt(PubFrames={publisher.PublishedFrameCount:N0}, Overflows={publisher.OverflowCount}, SubRecv={recv:N0}, RogueRej={rej:N0})"));
         }
         catch (OperationCanceledException) when (ct.IsCancellationRequested)
         {
            break;
         }
      }
   }

   private static async Task<bool> VerifyPostChaosConvergenceAsync(
      MqttChaosNode[] nodes,
      RemoteCacheClient externalClient,
      ShardedCacheEngine serverEngine,
      string[] keys,
      byte[][] keyBytes)
   {
      for (var k = 0; k < keys.Length; k++)
      {
         var warm = await nodes[k % nodes.Length].TieredClient.GetStringAsync(keys[k]).ConfigureAwait(false);
         if (warm.Failed)
         {
            return false;
         }
      }

      var expected = new string?[keys.Length];
      for (var k = 0; k < keys.Length; k++)
      {
         if (k % 3 == 0)
         {
            var val = string.Create(CultureInfo.InvariantCulture, $"final-tiered-{k}");
            var writerNode = nodes[k % nodes.Length];
            var set = await writerNode.TieredClient.SetStringAsync(keys[k], val).ConfigureAwait(false);
            if (set.Failed)
            {
               return false;
            }

            expected[k] = val;
         }
         else if (k % 3 == 1)
         {
            var val = string.Create(CultureInfo.InvariantCulture, $"final-ext-{k}");
            var set = await externalClient.SetStringAsync(keys[k], val).ConfigureAwait(false);
            if (set.Failed)
            {
               return false;
            }

            expected[k] = val;
         }
         else
         {
            var del = await externalClient.DeleteAsync(keys[k]).ConfigureAwait(false);
            if (del.Failed)
            {
               return false;
            }

            expected[k] = null;
         }
      }

      var deadline = DateTime.UtcNow.AddSeconds(6);
      while (DateTime.UtcNow < deadline)
      {
         if (AllNodesMatchExpected(nodes, keys, keyBytes, expected, serverEngine))
         {
            return true;
         }

         await Task.Delay(25).ConfigureAwait(false);
      }

      return AllNodesMatchExpected(nodes, keys, keyBytes, expected, serverEngine);
   }

   private static bool AllNodesMatchExpected(
      MqttChaosNode[] nodes,
      string[] keys,
      byte[][] keyBytes,
      string?[] expected,
      ShardedCacheEngine serverEngine)
   {
      for (var k = 0; k < keys.Length; k++)
      {
         var truth = serverEngine.Get(keyBytes[k]);
         var expectedVal = expected[k];

         if (expectedVal is null)
         {
            if (truth.HasValue && truth.Success.Found)
            {
               return false;
            }
         }
         else
         {
            if (truth.Failed || !truth.Success.Found || Encoding.UTF8.GetString(truth.Success.Value.Span) != expectedVal)
            {
               return false;
            }
         }

         for (var n = 0; n < nodes.Length; n++)
         {
            var l1 = nodes[n].LocalEngine.Get(keyBytes[k]);
            if (l1.Failed)
            {
               return false;
            }

            if (l1.Success.Found)
            {
               if (expectedVal is null)
               {
                  return false;
               }

               var actual = Encoding.UTF8.GetString(l1.Success.Value.Span);
               if (!string.Equals(actual, expectedVal, StringComparison.Ordinal))
               {
                  return false;
               }
            }
         }
      }

      return true;
   }

   private static async Task<bool> VerifyWriterSelfEchoPreservationAsync(MqttChaosNode[] nodes)
   {
      const string markerKey = "chaos:self-echo:marker";
      var markerBytes = Encoding.UTF8.GetBytes(markerKey);

      _ = await nodes[0].TieredClient.SetStringAsync(markerKey, "initial").ConfigureAwait(false);
      for (var i = 1; i < nodes.Length; i++)
      {
         _ = await nodes[i].TieredClient.GetStringAsync(markerKey).ConfigureAwait(false);
      }

      var recvBefore = nodes[1].Subscriber.ReceivedMessageCount;
      var updated = await nodes[0].TieredClient.SetStringAsync(markerKey, "writer-kept").ConfigureAwait(false);
      if (updated.Failed)
      {
         return false;
      }

      var converged = await WaitUntilBoolAsync(
         () => nodes[1].Subscriber.ReceivedMessageCount > recvBefore
            && nodes.Skip(1).All(n => !n.LocalEngine.Exists(markerBytes).Success.Exists),
         TimeSpan.FromSeconds(5)).ConfigureAwait(false);

      if (!converged)
      {
         return false;
      }

      await Task.Delay(50).ConfigureAwait(false);
      var writerL1 = nodes[0].LocalEngine.Get(markerBytes);
      return writerL1.HasValue
         && writerL1.Success.Found
         && Encoding.UTF8.GetString(writerL1.Success.Value.Span) == "writer-kept";
   }

   private static string[] BuildKeys(int count)
   {
      var arr = new string[count];
      for (var i = 0; i < count; i++)
      {
         arr[i] = string.Create(CultureInfo.InvariantCulture, $"chaos:item:{i}");
      }

      return arr;
   }

   private static MqttServer CreateBroker(int port)
   {
      var serverOptions = new MqttServerOptionsBuilder()
         .WithMaxConnections(256)
         .Build();

      return MqttServerFactory.CreateBuilder(serverOptions)
         .UseTcp(new IPEndPoint(IPAddress.Loopback, port), new TcpTransportOptions { NoDelay = true })
         .WithDefaultClientIdGenerator()
         .Build();
   }

   private static int GetFreeLoopbackPort()
   {
      using var listener = new TcpListener(IPAddress.Loopback, 0);
      listener.Start();
      return ((IPEndPoint)listener.LocalEndpoint).Port;
   }

   private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
   {
      if (!await WaitUntilBoolAsync(predicate, timeout).ConfigureAwait(false))
      {
         throw new TimeoutException("Timed out waiting for cluster state.");
      }
   }

   private static async Task<bool> WaitUntilBoolAsync(Func<bool> predicate, TimeSpan timeout)
   {
      var deadline = DateTime.UtcNow + timeout;
      while (!predicate() && DateTime.UtcNow < deadline)
      {
         await Task.Delay(15).ConfigureAwait(false);
      }

      return predicate();
   }

   private static void PrintUsage()
   {
      Console.WriteLine("Beskar.Cache.Mqtt Multi-Node Invalidation Chaos Simulator");
      Console.WriteLine("  --duration <sec>         Chaos duration in seconds (default: 10)");
      Console.WriteLine("  --nodes <count>          Number of tiered L1+L2 app nodes (default: 4)");
      Console.WriteLine("  --keys <count>           Shared hot keyspace size (default: 64)");
      Console.WriteLine("  --workers-per-node <n>   Concurrent chaos workers per node (default: 2)");
      Console.WriteLine("  --broker-restarts <n>    Live MQTT broker kill/restart cycles (default: 2)");
      Console.WriteLine("  --seed <int>             Deterministic PRNG seed (default: 1337)");
      Console.WriteLine("  --report <sec>           Telemetry print interval (default: 2)");
   }

   private sealed class BrokerBox(MqttServer initial) : IAsyncDisposable
   {
      private readonly SemaphoreSlim _gate = new(1, 1);
      private MqttServer? _current = initial;

      public MqttServer Current => _current ?? throw new InvalidOperationException("Broker is stopped.");

      public bool IsDown => Volatile.Read(ref _current) is null;

      public async Task KillAsync()
      {
         await _gate.WaitAsync().ConfigureAwait(false);
         try
         {
            var old = Interlocked.Exchange(ref _current, null);
            if (old is not null)
            {
               await old.DisposeAsync().ConfigureAwait(false);
            }
         }
         finally
         {
            _gate.Release();
         }
      }

      public async Task RestartAsync(int port)
      {
         await _gate.WaitAsync().ConfigureAwait(false);
         try
         {
            var old = Interlocked.Exchange(ref _current, null);
            if (old is not null)
            {
               await old.DisposeAsync().ConfigureAwait(false);
            }

            var next = CreateBroker(port);
            await next.StartAsync().ConfigureAwait(false);
            Volatile.Write(ref _current, next);
         }
         finally
         {
            _gate.Release();
         }
      }

      public async ValueTask DisposeAsync()
      {
         await KillAsync().ConfigureAwait(false);
         _gate.Dispose();
      }
   }
}
