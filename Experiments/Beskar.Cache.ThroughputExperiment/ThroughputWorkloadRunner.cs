using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Beskar.Cache.Client.Client;
using Beskar.Cache.Contracts.Extensions;
using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.ThroughputExperiment;

internal sealed class ThroughputWorkloadRunner
{
   private static readonly DateTimeOffset BaseTimestamp = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
   private static readonly DateOnly BaseDate = new(2026, 5, 4);
   private static readonly TimeOnly BaseTime = new(14, 30, 15, 250);
   private static readonly string[] DefaultFlags = ["aot", "binary", "beskar"];

   private readonly ThroughputExperimentOptions _options;
   private readonly ThroughputTelemetry _telemetry;

   private readonly string[] _int64Keys;
   private readonly string[] _decimalKeys;
   private readonly string[] _int128Keys;
   private readonly string[] _guidKeys;
   private readonly string[] _temporalKeys;
   private readonly string[] _miscPrimKeys;
   private readonly string[] _stringKeys;
   private readonly string[] _smallByteKeys;
   private readonly string[] _mediumByteKeys;
   private readonly string[] _largeByteKeys;
   private readonly string[] _jsonKeys;
   private readonly string[] _mathCounterKeys;
   private readonly string[][] _batchKeySlices;

   private readonly byte[] _smallBlob;
   private readonly byte[] _mediumBlob;
   private readonly byte[] _largeBlob;
   private readonly string[] _stringValues;
   private readonly Guid[] _guidValues;
   private readonly ThroughputPayloadModel[] _jsonModels;

   public ThroughputWorkloadRunner(ThroughputExperimentOptions options, ThroughputTelemetry telemetry)
   {
      _options = options;
      _telemetry = telemetry;

      var count = options.KeysPerCategory;
      _int64Keys = BuildKeys("tp:i64:", count);
      _decimalKeys = BuildKeys("tp:dec:", count);
      _int128Keys = BuildKeys("tp:i128:", count);
      _guidKeys = BuildKeys("tp:guid:", count);
      _temporalKeys = BuildKeys("tp:dto:", count);
      _miscPrimKeys = BuildKeys("tp:misc:", count);
      _stringKeys = BuildKeys("tp:str:", count);
      _smallByteKeys = BuildKeys("tp:b64:", count);
      _mediumByteKeys = BuildKeys("tp:b512:", count);
      _largeByteKeys = BuildKeys("tp:b4k:", Math.Max(64, count / 4));
      _jsonKeys = BuildKeys("tp:json:", count);
      _mathCounterKeys = BuildKeys("tp:math:", 128);

      var batchCount = Math.Max(1, count / options.BatchSize);
      _batchKeySlices = new string[batchCount][];
      for (var b = 0; b < batchCount; b++)
      {
         var slice = new string[options.BatchSize];
         for (var j = 0; j < options.BatchSize; j++)
         {
            slice[j] = _int64Keys[(b * options.BatchSize + j) % count];
         }

         _batchKeySlices[b] = slice;
      }

      _smallBlob = new byte[64];
      _mediumBlob = new byte[512];
      _largeBlob = new byte[4096];
      RandomNumberGenerator.Fill(_smallBlob);
      RandomNumberGenerator.Fill(_mediumBlob);
      RandomNumberGenerator.Fill(_largeBlob);

      _stringValues = new string[count];
      _guidValues = new Guid[count];
      _jsonModels = new ThroughputPayloadModel[count];

      for (var i = 0; i < count; i++)
      {
         _stringValues[i] = string.Create(CultureInfo.InvariantCulture, $"beskar-cache-tenant-{i:D6}-payload-utf8");
         _guidValues[i] = new Guid(i, (short)(i & 0x7FFF), (short)((i * 3) & 0x7FFF), 1, 2, 3, 4, 5, 6, 7, (byte)(i & 0xFF));
         _jsonModels[i] = new ThroughputPayloadModel(
            i,
            string.Create(CultureInfo.InvariantCulture, $"tenant-{i & 63}"),
            1000.25m + i,
            _guidValues[i],
            BaseTimestamp.AddSeconds(i),
            DefaultFlags);
      }
   }

   public async Task SeedAsync(RemoteCacheClient seederClient, CancellationToken ct)
   {
      var count = _options.KeysPerCategory;
      var inflight = new List<Task>(64);

      async Task FlushIfFullAsync()
      {
         if (inflight.Count >= 64)
         {
            await Task.WhenAll(inflight).ConfigureAwait(false);
            inflight.Clear();
         }
      }

      for (var i = 0; i < count; i++)
      {
         inflight.Add(EnsureStoredAsync(seederClient.SetValueAsync(_int64Keys[i], 10_000L + i, ct: ct)));
         inflight.Add(EnsureStoredAsync(seederClient.SetValueAsync(_decimalKeys[i], 500.125m + i, ct: ct)));
         inflight.Add(EnsureStoredAsync(seederClient.SetValueAsync(_int128Keys[i], new Int128((ulong)(i + 1), (ulong)(i * 17 + 9)), ct: ct)));
         inflight.Add(EnsureStoredAsync(seederClient.SetValueAsync(_guidKeys[i], _guidValues[i], ct: ct)));
         inflight.Add(EnsureStoredAsync(seederClient.SetValueAsync(_temporalKeys[i], BaseTimestamp.AddSeconds(i), ct: ct)));
         inflight.Add(EnsureStoredAsync(SetMiscPrimitiveAsync(seederClient, i, ct)));
         inflight.Add(EnsureStoredAsync(seederClient.SetStringAsync(_stringKeys[i], _stringValues[i], ct: ct)));
         inflight.Add(EnsureStoredAsync(seederClient.SetAsync(_smallByteKeys[i], _smallBlob, ct: ct)));
         inflight.Add(EnsureStoredAsync(seederClient.SetAsync(_mediumByteKeys[i], _mediumBlob, ct: ct)));
         inflight.Add(EnsureStoredAsync(seederClient.SetJsonAsync(_jsonKeys[i], _jsonModels[i], ThroughputJsonContext.Default.ThroughputPayloadModel, ct: ct)));

         if (i < _largeByteKeys.Length)
         {
            inflight.Add(EnsureStoredAsync(seederClient.SetAsync(_largeByteKeys[i], _largeBlob, ct: ct)));
         }

         await FlushIfFullAsync().ConfigureAwait(false);
      }

      for (var i = 0; i < _mathCounterKeys.Length; i++)
      {
         inflight.Add(EnsureStoredAsync(seederClient.SetValueAsync(_mathCounterKeys[i], 0m, ct: ct)));
         await FlushIfFullAsync().ConfigureAwait(false);
      }

      if (inflight.Count > 0)
      {
         await Task.WhenAll(inflight).ConfigureAwait(false);
      }
   }

   public async Task RunWorkerAsync(RemoteCacheClient client, int seed, CancellationToken ct)
   {
      var rng = new Random(seed);
      var pipelineDepth = _options.PipelineDepth;
      var readThreshold = _options.ReadRatioPercent;
      var wave = new Task[pipelineDepth];

      while (!ct.IsCancellationRequested)
      {
         var sw = Stopwatch.GetTimestamp();

         for (var slot = 0; slot < pipelineDepth; slot++)
         {
            var isRead = rng.Next(100) < readThreshold;
            var kindRoll = rng.Next(100);
            var idx = rng.Next(_options.KeysPerCategory);
            wave[slot] = DispatchOperationAsync(client, isRead, kindRoll, idx, ct);
         }

         try
         {
            await Task.WhenAll(wave).ConfigureAwait(false);
         }
         catch (OperationCanceledException) when (ct.IsCancellationRequested)
         {
            break;
         }

         var waveUs = Stopwatch.GetElapsedTime(sw).TotalMicroseconds;
         _telemetry.WaveLatency.RecordMicroseconds(waveUs / pipelineDepth);
      }
   }

   private Task DispatchOperationAsync(
      RemoteCacheClient client,
      bool isRead,
      int kindRoll,
      int idx,
      CancellationToken ct)
   {
      if (kindRoll < 22)
      {
         return isRead
            ? ExecuteInt64GetAsync(client, idx, ct)
            : ExecuteInt64SetAsync(client, idx, ct);
      }

      if (kindRoll < 34)
      {
         return isRead
            ? ExecuteDecimalGetAsync(client, idx, ct)
            : ExecuteDecimalSetAsync(client, idx, ct);
      }

      if (kindRoll < 44)
      {
         return isRead
            ? ExecuteInt128GetAsync(client, idx, ct)
            : ExecuteInt128SetAsync(client, idx, ct);
      }

      if (kindRoll < 54)
      {
         return isRead
            ? ExecuteGuidGetAsync(client, idx, ct)
            : ExecuteGuidSetAsync(client, idx, ct);
      }

      if (kindRoll < 62)
      {
         return isRead
            ? ExecuteTemporalGetAsync(client, idx, ct)
            : ExecuteTemporalSetAsync(client, idx, ct);
      }

      if (kindRoll < 68)
      {
         return isRead
            ? ExecuteMiscPrimitiveGetAsync(client, idx, ct)
            : ExecuteMiscPrimitiveSetAsync(client, idx, ct);
      }

      if (kindRoll < 78)
      {
         return isRead
            ? ExecuteStringGetAsync(client, idx, ct)
            : ExecuteStringSetAsync(client, idx, ct);
      }

      if (kindRoll < 88)
      {
         return isRead
            ? ExecuteBytesGetAsync(client, idx, ct)
            : ExecuteBytesSetAsync(client, idx, ct);
      }

      if (kindRoll < 94)
      {
         return isRead
            ? ExecuteJsonGetAsync(client, idx, ct)
            : ExecuteJsonSetAsync(client, idx, ct);
      }

      if (kindRoll < 98)
      {
         return ExecuteAtomicMathAsync(client, idx & 127, ct);
      }

      return ExecuteGetManyBatchAsync(client, idx % _batchKeySlices.Length, ct);
   }

   private async Task ExecuteInt64GetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await client.GetValueAsync<long>(_int64Keys[idx], ct).ConfigureAwait(false);
      if (res.HasValue)
      {
         if (!res.Success.Found || res.Success.Value != 10_000L + idx)
         {
            _telemetry.RecordMismatch();
         }

         _telemetry.RecordPrimitiveGet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteInt64SetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await client.SetValueAsync(_int64Keys[idx], 10_000L + idx, ct: ct).ConfigureAwait(false);
      if (res.HasValue && res.Success.IsStored)
      {
         _telemetry.RecordPrimitiveSet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteDecimalGetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await client.GetValueAsync<decimal>(_decimalKeys[idx], ct).ConfigureAwait(false);
      if (res.HasValue)
      {
         if (!res.Success.Found || res.Success.Value != 500.125m + idx)
         {
            _telemetry.RecordMismatch();
         }

         _telemetry.RecordPrimitiveGet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteDecimalSetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await client.SetValueAsync(_decimalKeys[idx], 500.125m + idx, ct: ct).ConfigureAwait(false);
      if (res.HasValue && res.Success.IsStored)
      {
         _telemetry.RecordPrimitiveSet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteInt128GetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var expected = new Int128((ulong)(idx + 1), (ulong)(idx * 17 + 9));
      var res = await client.GetValueAsync<Int128>(_int128Keys[idx], ct).ConfigureAwait(false);
      if (res.HasValue)
      {
         if (!res.Success.Found || res.Success.Value != expected)
         {
            _telemetry.RecordMismatch();
         }

         _telemetry.RecordPrimitiveGet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteInt128SetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var expected = new Int128((ulong)(idx + 1), (ulong)(idx * 17 + 9));
      var res = await client.SetValueAsync(_int128Keys[idx], expected, ct: ct).ConfigureAwait(false);
      if (res.HasValue && res.Success.IsStored)
      {
         _telemetry.RecordPrimitiveSet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteGuidGetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await client.GetValueAsync<Guid>(_guidKeys[idx], ct).ConfigureAwait(false);
      if (res.HasValue)
      {
         if (!res.Success.Found || res.Success.Value != _guidValues[idx])
         {
            _telemetry.RecordMismatch();
         }

         _telemetry.RecordPrimitiveGet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteGuidSetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await client.SetValueAsync(_guidKeys[idx], _guidValues[idx], ct: ct).ConfigureAwait(false);
      if (res.HasValue && res.Success.IsStored)
      {
         _telemetry.RecordPrimitiveSet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteTemporalGetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await client.GetValueAsync<DateTimeOffset>(_temporalKeys[idx], ct).ConfigureAwait(false);
      if (res.HasValue)
      {
         if (!res.Success.Found || res.Success.Value != BaseTimestamp.AddSeconds(idx))
         {
            _telemetry.RecordMismatch();
         }

         _telemetry.RecordPrimitiveGet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteTemporalSetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await client.SetValueAsync(_temporalKeys[idx], BaseTimestamp.AddSeconds(idx), ct: ct).ConfigureAwait(false);
      if (res.HasValue && res.Success.IsStored)
      {
         _telemetry.RecordPrimitiveSet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteMiscPrimitiveGetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var ok = (idx & 3) switch
      {
         0 => await VerifyAsync(client.GetValueAsync<DateOnly>(_miscPrimKeys[idx], ct), BaseDate.AddDays(idx & 255)).ConfigureAwait(false),
         1 => await VerifyAsync(client.GetValueAsync<TimeOnly>(_miscPrimKeys[idx], ct), BaseTime.AddMinutes(idx & 63)).ConfigureAwait(false),
         2 => await VerifyAsync(client.GetValueAsync<Half>(_miscPrimKeys[idx], ct), (Half)((idx & 15) + 0.5f)).ConfigureAwait(false),
         _ => await VerifyAsync(client.GetValueAsync<TimeSpan>(_miscPrimKeys[idx], ct), TimeSpan.FromMilliseconds(idx + 1)).ConfigureAwait(false)
      };

      if (ok)
      {
         _telemetry.RecordPrimitiveGet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteMiscPrimitiveSetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await SetMiscPrimitiveAsync(client, idx, ct).ConfigureAwait(false);
      if (res.HasValue && res.Success.IsStored)
      {
         _telemetry.RecordPrimitiveSet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private ValueTask<Result<CacheSetResult, CacheError>> SetMiscPrimitiveAsync(
      RemoteCacheClient client,
      int idx,
      CancellationToken ct)
   {
      return (idx & 3) switch
      {
         0 => client.SetValueAsync(_miscPrimKeys[idx], BaseDate.AddDays(idx & 255), ct: ct),
         1 => client.SetValueAsync(_miscPrimKeys[idx], BaseTime.AddMinutes(idx & 63), ct: ct),
         2 => client.SetValueAsync(_miscPrimKeys[idx], (Half)((idx & 15) + 0.5f), ct: ct),
         _ => client.SetValueAsync(_miscPrimKeys[idx], TimeSpan.FromMilliseconds(idx + 1), ct: ct)
      };
   }

   private async Task<bool> VerifyAsync<T>(
      ValueTask<Result<CacheTypedGetResult<T>, CacheError>> task,
      T expected)
      where T : IEquatable<T>
   {
      var res = await task.ConfigureAwait(false);
      if (res.Failed)
      {
         return false;
      }

      if (!res.Success.Found || !expected.Equals(res.Success.Value))
      {
         _telemetry.RecordMismatch();
      }

      return true;
   }

   private async Task ExecuteStringGetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await client.GetStringAsync(_stringKeys[idx], ct).ConfigureAwait(false);
      if (res.HasValue)
      {
         if (!res.Success.Found || !string.Equals(res.Success.Value, _stringValues[idx], StringComparison.Ordinal))
         {
            _telemetry.RecordMismatch();
         }

         _telemetry.RecordStringGet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteStringSetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await client.SetStringAsync(_stringKeys[idx], _stringValues[idx], ct: ct).ConfigureAwait(false);
      if (res.HasValue && res.Success.IsStored)
      {
         _telemetry.RecordStringSet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteBytesGetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var tier = idx % 10;
      var (key, expectedLen) = tier < 6
         ? (_smallByteKeys[idx], _smallBlob.Length)
         : tier < 9
            ? (_mediumByteKeys[idx], _mediumBlob.Length)
            : (_largeByteKeys[idx % _largeByteKeys.Length], _largeBlob.Length);

      var res = await client.GetAsync(key, ct).ConfigureAwait(false);
      if (res.HasValue)
      {
         if (!res.Success.Found || res.Success.Value.Length != expectedLen)
         {
            _telemetry.RecordMismatch();
         }

         _telemetry.RecordBytesGet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteBytesSetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var tier = idx % 10;
      var (key, blob) = tier < 6
         ? (_smallByteKeys[idx], _smallBlob)
         : tier < 9
            ? (_mediumByteKeys[idx], _mediumBlob)
            : (_largeByteKeys[idx % _largeByteKeys.Length], _largeBlob);

      var res = await client.SetAsync(key, blob, ct: ct).ConfigureAwait(false);
      if (res.HasValue && res.Success.IsStored)
      {
         _telemetry.RecordBytesSet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteJsonGetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await client.GetJsonAsync(_jsonKeys[idx], ThroughputJsonContext.Default.ThroughputPayloadModel, ct).ConfigureAwait(false);
      if (res.HasValue)
      {
         if (!res.Success.Found || res.Success.Value is null || res.Success.Value.Id != idx)
         {
            _telemetry.RecordMismatch();
         }

         _telemetry.RecordJsonGet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteJsonSetAsync(RemoteCacheClient client, int idx, CancellationToken ct)
   {
      var res = await client.SetJsonAsync(_jsonKeys[idx], _jsonModels[idx], ThroughputJsonContext.Default.ThroughputPayloadModel, ct: ct).ConfigureAwait(false);
      if (res.HasValue && res.Success.IsStored)
      {
         _telemetry.RecordJsonSet();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteAtomicMathAsync(RemoteCacheClient client, int counterIndex, CancellationToken ct)
   {
      var res = await client.AddNumberAsync(_mathCounterKeys[counterIndex], 0.25m, ct: ct).ConfigureAwait(false);
      if (res.HasValue)
      {
         _telemetry.RecordMath();
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private async Task ExecuteGetManyBatchAsync(RemoteCacheClient client, int sliceIndex, CancellationToken ct)
   {
      var slice = _batchKeySlices[sliceIndex];
      var res = await client.GetManyAsync(slice, ct).ConfigureAwait(false);
      if (res.HasValue)
      {
         if (res.Success.Count != slice.Length)
         {
            _telemetry.RecordMismatch();
         }

         _telemetry.RecordBatch(slice.Length);
      }
      else if (!ct.IsCancellationRequested)
      {
         _telemetry.RecordError();
      }
   }

   private static async Task EnsureStoredAsync(ValueTask<Result<CacheSetResult, CacheError>> task)
   {
      var result = await task.ConfigureAwait(false);
      if (result.Failed || !result.Success.IsStored)
      {
         throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Seed failed: {result.Error.Code} {result.Error.Message}"));
      }
   }

   private static string[] BuildKeys(string prefix, int count)
   {
      var keys = new string[count];
      for (var i = 0; i < count; i++)
      {
         keys[i] = string.Create(CultureInfo.InvariantCulture, $"{prefix}{i:D5}");
      }

      return keys;
   }
}
