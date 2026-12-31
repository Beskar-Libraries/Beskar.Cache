namespace Beskar.Cache.Protocol.Enums;

/// <summary>
/// Bitmask of server capabilities advertised in the binary <c>Hello</c> handshake response.
/// </summary>
[Flags]
public enum CacheServerFeatures : uint
{
   /// <summary>No optional features advertised.</summary>
   None = 0,

   /// <summary>Server permits <see cref="CacheOpCode.Clear"/> commands.</summary>
   AllowClear = 1u << 0,

   /// <summary>Server preserves <c>CacheValueKind</c> metadata for all .NET primitives and JSON.</summary>
   TypedPrimitives = 1u << 1,

   /// <summary>Server supports <see cref="CacheOpCode.AddNumber"/> across all 14 .NET numeric types.</summary>
   AtomicGenericNumbers = 1u << 2,

   /// <summary>Server supports <see cref="CacheOpCode.DeleteIfVersion"/> compare-and-delete.</summary>
   CompareAndDelete = 1u << 3,

   /// <summary>Server supports <see cref="CacheOpCode.GetMany"/> and <see cref="CacheOpCode.DeleteMany"/>.</summary>
   BatchCommands = 1u << 4,

   /// <summary>Reserved for future cluster mode: server supports slot-based routing and redirects.</summary>
   ClusterRouting = 1u << 16
}
