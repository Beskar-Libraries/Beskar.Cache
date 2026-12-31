using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.Cache.Protocol.Enums;

/// <summary>
/// Identifies a binary wire request operation in Beskar.Cache protocol v1.
/// </summary>
[FastEnum]
public enum CacheOpCode : byte
{
   /// <summary>Liveness and round-trip latency probe.</summary>
   Ping = 0x01,

   /// <summary>Session handshake, capability negotiation, topology discovery, and optional authentication.</summary>
   Hello = 0x02,

   /// <summary>Reads a single key.</summary>
   Get = 0x10,

   /// <summary>Stores or updates a single key.</summary>
   Set = 0x11,

   /// <summary>Deletes a single key unconditionally.</summary>
   Delete = 0x12,

   /// <summary>Checks whether a key exists.</summary>
   Exists = 0x13,

   /// <summary>Refreshes or updates expiration metadata on an existing key.</summary>
   Touch = 0x14,

   /// <summary>Atomically increments or decrements a 64-bit integer counter.</summary>
   Increment = 0x15,

   /// <summary>Atomically adds a tagged binary numeric delta of any supported .NET numeric kind.</summary>
   AddNumber = 0x16,

   /// <summary>Atomically deletes a key only when its current version matches the expected version.</summary>
   DeleteIfVersion = 0x17,

   /// <summary>Reads multiple keys in a single binary frame.</summary>
   GetMany = 0x20,

   /// <summary>Deletes multiple keys in a single binary frame.</summary>
   DeleteMany = 0x21,

   /// <summary>Retrieves point-in-time server engine statistics.</summary>
   Stats = 0x30,

   /// <summary>Clears all entries in the server engine.</summary>
   Clear = 0x31
}
