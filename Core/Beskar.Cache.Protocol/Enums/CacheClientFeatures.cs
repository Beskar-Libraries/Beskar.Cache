namespace Beskar.Cache.Protocol.Enums;

/// <summary>
/// Feature flags advertised by a client during the binary <c>Hello</c> handshake.
/// </summary>
[Flags]
public enum CacheClientFeatures : uint
{
   /// <summary>No optional client features advertised.</summary>
   None = 0,

   /// <summary>Client includes a 16-byte <see cref="Guid"/> node identifier immediately after the authentication token in <c>Hello</c>.</summary>
   NodeIdentity = 1u << 0
}
