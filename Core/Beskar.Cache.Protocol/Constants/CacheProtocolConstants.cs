namespace Beskar.Cache.Protocol.Constants;

/// <summary>
/// Defines fixed framing constants for Beskar.Cache binary wire protocol v1.
/// </summary>
public static class CacheProtocolConstants
{
   /// <summary>Little-endian magic bytes ('B', 'C' = 0x42, 0x43).</summary>
   public const ushort Magic = 0x4342;

   /// <summary>Current binary protocol version.</summary>
   public const byte ProtocolVersion = 1;

   /// <summary>Fixed binary frame header size in bytes.</summary>
   public const int HeaderSize = 16;

   /// <summary>Fixed metadata overhead inside a <c>Set</c> request frame body before key and value bytes.</summary>
   public const int SetFixedMetadataSize = sizeof(byte) + sizeof(byte) + sizeof(long) + sizeof(long) + sizeof(long) + sizeof(ushort) + sizeof(int);

   /// <summary>Default maximum allowed frame body length (32 MiB).</summary>
   public const int DefaultMaxFrameBodyBytes = 32 * 1024 * 1024;

   /// <summary>Maximum number of keys allowed in a single batch frame.</summary>
   public const int MaxBatchKeyCount = 4096;

   /// <summary>Default TCP port for standalone Beskar.Cache hosts.</summary>
   public const int DefaultPort = 6380;
}
