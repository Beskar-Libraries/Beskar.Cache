using Beskar.Cache.Protocol.Enums;

namespace Beskar.Cache.Protocol.Models;

/// <summary>
/// Represents the decoded 16-byte fixed binary frame header.
/// </summary>
public readonly record struct CacheFrameHeader(
   byte Version,
   byte Code,
   uint CorrelationId,
   uint Flags,
   int BodyLength)
{
   /// <summary>Gets the header code interpreted as a request <see cref="CacheOpCode"/>.</summary>
   public CacheOpCode OpCode => (CacheOpCode)Code;

   /// <summary>Gets the header code interpreted as a <see cref="CacheResponseStatus"/>.</summary>
   public CacheResponseStatus Status => (CacheResponseStatus)Code;
}
