using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Cache.Protocol.Enums;

/// <summary>
/// Identifies the binary wire response status code in Beskar.Cache protocol v1.
/// </summary>
[FastEnum]
public enum CacheResponseStatus : byte
{
   /// <summary>Operation succeeded.</summary>
   Ok = 0x00,

   /// <summary>Requested key was not found or has expired.</summary>
   NotFound = 0x01,

   /// <summary>Write or delete precondition (existence or expected version) failed.</summary>
   ConditionNotMet = 0x02,

   /// <summary>Request payload, key, or TTL was invalid.</summary>
   BadRequest = 0x80,

   /// <summary>Client failed or skipped required authentication.</summary>
   Unauthorized = 0x81,

   /// <summary>Value payload exceeded server limits.</summary>
   ValueTooLarge = 0x82,

   /// <summary>Server memory or entry limit was exceeded.</summary>
   MemoryLimitExceeded = 0x83,

   /// <summary>Operation is invalid for the target entry or disabled on the server.</summary>
   InvalidOperation = 0x84,

   /// <summary>Server is overloaded or rejecting new work.</summary>
   ServerBusy = 0x85,

   /// <summary>Stored value kind does not match the requested primitive or numeric operation.</summary>
   TypeMismatch = 0x86,

   /// <summary>Reserved for future cluster mode: target slot has permanently moved to another node.</summary>
   Moved = 0x90,

   /// <summary>Reserved for future cluster mode: target slot is migrating; retry once against redirect endpoint.</summary>
   Ask = 0x91,

   /// <summary>Reserved for future cluster mode: cluster quorum or slot coverage is currently unavailable.</summary>
   ClusterDown = 0x92,

   /// <summary>Unexpected internal server error.</summary>
   InternalError = 0xFF
}
