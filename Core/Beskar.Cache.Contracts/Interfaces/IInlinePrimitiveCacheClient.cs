using Beskar.Cache.Contracts.Models;
using Beskar.Memory.Results;

namespace Beskar.Cache.Contracts.Interfaces;

/// <summary>
/// Optional zero-allocation inline primitive fast-path implemented by in-memory, tiered, and remote cache clients.
/// </summary>
public interface IInlinePrimitiveCacheClient
{
   /// <summary>Reads an inline primitive value directly without allocating a payload byte array.</summary>
   public ValueTask<Result<CachePrimitiveGetResult, CacheError>> GetPrimitiveAsync(
      string key,
      CancellationToken ct = default);

   /// <summary>Stores an inline primitive value directly without allocating a payload byte array.</summary>
   public ValueTask<Result<CacheSetResult, CacheError>> SetPrimitiveAsync(
      string key,
      CachePrimitiveValue value,
      CacheEntryOptions options = default,
      CancellationToken ct = default);
}
