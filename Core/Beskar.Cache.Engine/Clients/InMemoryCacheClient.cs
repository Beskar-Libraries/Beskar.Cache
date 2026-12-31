using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Interfaces;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Engine.Internal;
using Beskar.Memory.Results;

namespace Beskar.Cache.Engine.Clients;

/// <summary>
/// Zero-network <see cref="ICacheClient"/> operating directly on an in-process <see cref="ICacheEngine"/>,
/// with zero-allocation inline primitive support via <see cref="IInlinePrimitiveCacheClient"/>.
/// </summary>
public sealed class InMemoryCacheClient : ICacheClient, IInlinePrimitiveCacheClient
{
   private static readonly CacheError CancelledError = CacheError.Create(CacheErrorCode.Cancelled, "Operation was cancelled.");
   private static readonly CacheError DisposedError = CacheError.Create(CacheErrorCode.Disposed, "Cache client has been disposed.");
   private static readonly CacheError EmptyKeyError = CacheError.Create(CacheErrorCode.InvalidKey, "Cache key cannot be null or empty.");

   private readonly ICacheEngine _engine;
   private readonly bool _ownsEngine;
   private int _disposed;

   /// <summary>Initializes a new <see cref="InMemoryCacheClient"/> over the specified engine.</summary>
   public InMemoryCacheClient(ICacheEngine engine, bool ownsEngine = true)
   {
      ArgumentNullException.ThrowIfNull(engine);
      _engine = engine;
      _ownsEngine = ownsEngine;
   }

   /// <summary>Gets the underlying in-memory cache engine.</summary>
   public ICacheEngine Engine => _engine;

   /// <inheritdoc />
   public ValueTask<Result<CacheGetResult, CacheError>> GetAsync(string key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheGetResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheGetResult, CacheError>>(CancelledError);
      }

      if (string.IsNullOrEmpty(key))
      {
         return ValueTask.FromResult<Result<CacheGetResult, CacheError>>(EmptyKeyError);
      }

      Span<byte> stackBuffer = stackalloc byte[KeyEncodingHelper.StackAllocThreshold];
      using var rented = KeyEncodingHelper.RentUtf8Key(key, stackBuffer, out var byteLength);
      var keySpan = rented.Length > 0 ? rented.Span[..byteLength] : stackBuffer[..byteLength];

      return ValueTask.FromResult(_engine.Get(keySpan));
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheGetResult, CacheError>> GetAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheGetResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheGetResult, CacheError>>(CancelledError);
      }

      return ValueTask.FromResult(_engine.Get(key.Span));
   }

   /// <inheritdoc />
   public ValueTask<Result<CachePrimitiveGetResult, CacheError>> GetPrimitiveAsync(string key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CachePrimitiveGetResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CachePrimitiveGetResult, CacheError>>(CancelledError);
      }

      if (string.IsNullOrEmpty(key))
      {
         return ValueTask.FromResult<Result<CachePrimitiveGetResult, CacheError>>(EmptyKeyError);
      }

      Span<byte> stackBuffer = stackalloc byte[KeyEncodingHelper.StackAllocThreshold];
      using var rented = KeyEncodingHelper.RentUtf8Key(key, stackBuffer, out var byteLength);
      var keySpan = rented.Length > 0 ? rented.Span[..byteLength] : stackBuffer[..byteLength];

      return ValueTask.FromResult(_engine.GetPrimitive(keySpan));
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      string key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheSetResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheSetResult, CacheError>>(CancelledError);
      }

      if (string.IsNullOrEmpty(key))
      {
         return ValueTask.FromResult<Result<CacheSetResult, CacheError>>(EmptyKeyError);
      }

      Span<byte> stackBuffer = stackalloc byte[KeyEncodingHelper.StackAllocThreshold];
      using var rented = KeyEncodingHelper.RentUtf8Key(key, stackBuffer, out var byteLength);
      var keySpan = rented.Length > 0 ? rented.Span[..byteLength] : stackBuffer[..byteLength];

      return ValueTask.FromResult(_engine.Set(keySpan, value.Span, options));
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheSetResult, CacheError>> SetAsync(
      ReadOnlyMemory<byte> key,
      ReadOnlyMemory<byte> value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheSetResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheSetResult, CacheError>>(CancelledError);
      }

      return ValueTask.FromResult(_engine.Set(key.Span, value.Span, options));
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheSetResult, CacheError>> SetPrimitiveAsync(
      string key,
      CachePrimitiveValue value,
      CacheEntryOptions options = default,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheSetResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheSetResult, CacheError>>(CancelledError);
      }

      if (string.IsNullOrEmpty(key))
      {
         return ValueTask.FromResult<Result<CacheSetResult, CacheError>>(EmptyKeyError);
      }

      Span<byte> stackBuffer = stackalloc byte[KeyEncodingHelper.StackAllocThreshold];
      using var rented = KeyEncodingHelper.RentUtf8Key(key, stackBuffer, out var byteLength);
      var keySpan = rented.Length > 0 ? rented.Span[..byteLength] : stackBuffer[..byteLength];

      return ValueTask.FromResult(_engine.SetPrimitive(keySpan, value, options));
   }

   /// <inheritdoc />
   public ValueTask<Result<bool, CacheError>> DeleteAsync(string key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<bool, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<bool, CacheError>>(CancelledError);
      }

      if (string.IsNullOrEmpty(key))
      {
         return ValueTask.FromResult<Result<bool, CacheError>>(EmptyKeyError);
      }

      Span<byte> stackBuffer = stackalloc byte[KeyEncodingHelper.StackAllocThreshold];
      using var rented = KeyEncodingHelper.RentUtf8Key(key, stackBuffer, out var byteLength);
      var keySpan = rented.Length > 0 ? rented.Span[..byteLength] : stackBuffer[..byteLength];

      return ValueTask.FromResult(_engine.Delete(keySpan));
   }

   /// <inheritdoc />
   public ValueTask<Result<bool, CacheError>> DeleteAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<bool, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<bool, CacheError>>(CancelledError);
      }

      return ValueTask.FromResult(_engine.Delete(key.Span));
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheDeleteResult, CacheError>> DeleteIfVersionAsync(
      string key,
      long expectedVersion,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheDeleteResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheDeleteResult, CacheError>>(CancelledError);
      }

      if (string.IsNullOrEmpty(key))
      {
         return ValueTask.FromResult<Result<CacheDeleteResult, CacheError>>(EmptyKeyError);
      }

      Span<byte> stackBuffer = stackalloc byte[KeyEncodingHelper.StackAllocThreshold];
      using var rented = KeyEncodingHelper.RentUtf8Key(key, stackBuffer, out var byteLength);
      var keySpan = rented.Length > 0 ? rented.Span[..byteLength] : stackBuffer[..byteLength];

      return ValueTask.FromResult(_engine.DeleteIfVersion(keySpan, expectedVersion));
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(string key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheExistsResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheExistsResult, CacheError>>(CancelledError);
      }

      if (string.IsNullOrEmpty(key))
      {
         return ValueTask.FromResult<Result<CacheExistsResult, CacheError>>(EmptyKeyError);
      }

      Span<byte> stackBuffer = stackalloc byte[KeyEncodingHelper.StackAllocThreshold];
      using var rented = KeyEncodingHelper.RentUtf8Key(key, stackBuffer, out var byteLength);
      var keySpan = rented.Length > 0 ? rented.Span[..byteLength] : stackBuffer[..byteLength];

      return ValueTask.FromResult(_engine.Exists(keySpan));
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheExistsResult, CacheError>> ExistsAsync(ReadOnlyMemory<byte> key, CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheExistsResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheExistsResult, CacheError>>(CancelledError);
      }

      return ValueTask.FromResult(_engine.Exists(key.Span));
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheTouchResult, CacheError>> TouchAsync(
      string key,
      TimeSpan? timeToLive,
      TimeSpan? slidingExpiration = null,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheTouchResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheTouchResult, CacheError>>(CancelledError);
      }

      if (string.IsNullOrEmpty(key))
      {
         return ValueTask.FromResult<Result<CacheTouchResult, CacheError>>(EmptyKeyError);
      }

      Span<byte> stackBuffer = stackalloc byte[KeyEncodingHelper.StackAllocThreshold];
      using var rented = KeyEncodingHelper.RentUtf8Key(key, stackBuffer, out var byteLength);
      var keySpan = rented.Length > 0 ? rented.Span[..byteLength] : stackBuffer[..byteLength];

      return ValueTask.FromResult(_engine.Touch(keySpan, timeToLive, slidingExpiration));
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheIncrementResult, CacheError>> IncrementAsync(
      string key,
      long delta = 1,
      TimeSpan? timeToLive = null,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheIncrementResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheIncrementResult, CacheError>>(CancelledError);
      }

      if (string.IsNullOrEmpty(key))
      {
         return ValueTask.FromResult<Result<CacheIncrementResult, CacheError>>(EmptyKeyError);
      }

      Span<byte> stackBuffer = stackalloc byte[KeyEncodingHelper.StackAllocThreshold];
      using var rented = KeyEncodingHelper.RentUtf8Key(key, stackBuffer, out var byteLength);
      var keySpan = rented.Length > 0 ? rented.Span[..byteLength] : stackBuffer[..byteLength];

      return ValueTask.FromResult(_engine.Increment(keySpan, delta, timeToLive));
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheNumberResult, CacheError>> AddNumberAsync(
      string key,
      CachePrimitiveValue delta,
      TimeSpan? timeToLive = null,
      CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheNumberResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheNumberResult, CacheError>>(CancelledError);
      }

      if (string.IsNullOrEmpty(key))
      {
         return ValueTask.FromResult<Result<CacheNumberResult, CacheError>>(EmptyKeyError);
      }

      Span<byte> stackBuffer = stackalloc byte[KeyEncodingHelper.StackAllocThreshold];
      using var rented = KeyEncodingHelper.RentUtf8Key(key, stackBuffer, out var byteLength);
      var keySpan = rented.Length > 0 ? rented.Span[..byteLength] : stackBuffer[..byteLength];

      return ValueTask.FromResult(_engine.AddNumber(keySpan, delta, timeToLive));
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheGetManyResult, CacheError>> GetManyAsync(
      IReadOnlyList<string> keys,
      CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(keys);

      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheGetManyResult, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheGetManyResult, CacheError>>(CancelledError);
      }

      if (keys.Count == 0)
      {
         return ValueTask.FromResult<Result<CacheGetManyResult, CacheError>>(CacheGetManyResult.Empty);
      }

      var items = new CacheGetResult[keys.Count];
      Span<byte> stackBuffer = stackalloc byte[KeyEncodingHelper.StackAllocThreshold];

      for (var i = 0; i < keys.Count; i++)
      {
         var key = keys[i];
         if (string.IsNullOrEmpty(key))
         {
            return ValueTask.FromResult<Result<CacheGetManyResult, CacheError>>(EmptyKeyError);
         }

         using var rented = KeyEncodingHelper.RentUtf8Key(key, stackBuffer, out var byteLength);
         var keySpan = rented.Length > 0 ? rented.Span[..byteLength] : stackBuffer[..byteLength];

         var entry = _engine.Get(keySpan);
         if (entry.Failed)
         {
            return ValueTask.FromResult<Result<CacheGetManyResult, CacheError>>(entry.Error);
         }

         items[i] = entry.Success;
      }

      return ValueTask.FromResult<Result<CacheGetManyResult, CacheError>>(new CacheGetManyResult(items));
   }

   /// <inheritdoc />
   public ValueTask<Result<int, CacheError>> DeleteManyAsync(
      IReadOnlyList<string> keys,
      CancellationToken ct = default)
   {
      ArgumentNullException.ThrowIfNull(keys);

      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<int, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<int, CacheError>>(CancelledError);
      }

      if (keys.Count == 0)
      {
         return ValueTask.FromResult<Result<int, CacheError>>(0);
      }

      for (var i = 0; i < keys.Count; i++)
      {
         if (string.IsNullOrEmpty(keys[i]))
         {
            return ValueTask.FromResult<Result<int, CacheError>>(EmptyKeyError);
         }
      }

      var deletedCount = 0;
      Span<byte> stackBuffer = stackalloc byte[KeyEncodingHelper.StackAllocThreshold];

      for (var i = 0; i < keys.Count; i++)
      {
         var key = keys[i];
         using var rented = KeyEncodingHelper.RentUtf8Key(key, stackBuffer, out var byteLength);
         var keySpan = rented.Length > 0 ? rented.Span[..byteLength] : stackBuffer[..byteLength];

         var deleted = _engine.Delete(keySpan);
         if (deleted.Failed)
         {
            return ValueTask.FromResult<Result<int, CacheError>>(deleted.Error);
         }

         if (deleted.Success)
         {
            deletedCount++;
         }
      }

      return ValueTask.FromResult<Result<int, CacheError>>(deletedCount);
   }

   /// <inheritdoc />
   public ValueTask<Result<CacheStats, CacheError>> GetStatsAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<CacheStats, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<CacheStats, CacheError>>(CancelledError);
      }

      return ValueTask.FromResult<Result<CacheStats, CacheError>>(_engine.GetStats());
   }

   /// <inheritdoc />
   public ValueTask<VoidResult<CacheError>> ClearAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<VoidResult<CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<VoidResult<CacheError>>(CancelledError);
      }

      _engine.Clear();
      return ValueTask.FromResult<VoidResult<CacheError>>(true);
   }

   /// <inheritdoc />
   public ValueTask<Result<TimeSpan, CacheError>> PingAsync(CancellationToken ct = default)
   {
      if (Volatile.Read(ref _disposed) != 0)
      {
         return ValueTask.FromResult<Result<TimeSpan, CacheError>>(DisposedError);
      }

      if (ct.IsCancellationRequested)
      {
         return ValueTask.FromResult<Result<TimeSpan, CacheError>>(CancelledError);
      }

      return ValueTask.FromResult<Result<TimeSpan, CacheError>>(TimeSpan.Zero);
   }

   /// <inheritdoc />
   public ValueTask DisposeAsync()
   {
      if (Interlocked.Exchange(ref _disposed, 1) != 0)
      {
         return ValueTask.CompletedTask;
      }

      if (_ownsEngine)
      {
         _engine.Dispose();
      }

      return ValueTask.CompletedTask;
   }
}
