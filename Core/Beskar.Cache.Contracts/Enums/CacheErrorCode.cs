using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Cache.Contracts.Enums;

/// <summary>
/// Categorizes errors returned by Beskar.Cache engines, wire codecs, and clients.
/// </summary>
[FastEnum]
public enum CacheErrorCode : byte
{
   /// <summary>No error occurred.</summary>
   None = 0,

   /// <summary>The supplied key is empty or invalid.</summary>
   InvalidKey = 1,

   /// <summary>The supplied key exceeds the configured maximum byte length.</summary>
   KeyTooLong = 2,

   /// <summary>The supplied value exceeds the configured maximum byte length.</summary>
   ValueTooLarge = 3,

   /// <summary>The supplied expiration or sliding window is invalid.</summary>
   InvalidTtl = 4,

   /// <summary>The requested operation is not valid for the target entry or server configuration.</summary>
   InvalidOperation = 5,

   /// <summary>The cache reached its memory or entry limit and rejected the write.</summary>
   MemoryLimitExceeded = 6,

   /// <summary>The value failed to encode or decode using the configured codec.</summary>
   SerializationFailed = 7,

   /// <summary>The stored entry kind did not match the requested primitive or numeric type.</summary>
   TypeMismatch = 8,

   /// <summary>The remote cache client is not connected to a cache server.</summary>
   NotConnected = 9,

   /// <summary>The operation timed out before a response was received.</summary>
   Timeout = 10,

   /// <summary>An underlying transport failure interrupted the operation.</summary>
   TransportError = 11,

   /// <summary>A malformed or incompatible binary protocol frame was encountered.</summary>
   ProtocolError = 12,

   /// <summary>Authentication with the cache server failed or is required.</summary>
   Unauthorized = 13,

   /// <summary>The server or client concurrency limit is saturated.</summary>
   ServerBusy = 14,

   /// <summary>The cache engine or client has been disposed.</summary>
   Disposed = 15,

   /// <summary>The operation was cancelled by the caller.</summary>
   Cancelled = 16,

   /// <summary>The target key slot is owned by another node in a future clustered deployment.</summary>
   SlotRedirect = 17,

   /// <summary>An unexpected internal error occurred.</summary>
   InternalError = 255
}
