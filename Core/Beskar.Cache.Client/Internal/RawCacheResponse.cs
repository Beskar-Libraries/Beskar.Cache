using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Enums;

namespace Beskar.Cache.Client.Internal;

internal readonly struct RawCacheResponse
{
   private readonly InlineResponseBytes _inlineBytes;
   private readonly byte[]? _heapBody;
   private readonly int _bodyLength;

   public CacheResponseStatus Status { get; }

   public int BodyLength => _bodyLength;

   public CacheGetResult DecodedGet { get; }

   public bool HasDecodedGet { get; }

   public CachePrimitiveGetResult DecodedPrimitive { get; }

   public bool HasDecodedPrimitive { get; }

   public CacheError TransportError { get; }

   public bool HasTransportError { get; }

   [UnscopedRef]
   public ReadOnlySpan<byte> BodySpan => _heapBody is not null
      ? _heapBody.AsSpan(0, _bodyLength)
      : ((ReadOnlySpan<byte>)_inlineBytes)[.._bodyLength];

   private RawCacheResponse(
      CacheResponseStatus status,
      InlineResponseBytes inlineBytes,
      byte[]? heapBody,
      int bodyLength,
      CacheGetResult decodedGet,
      bool hasDecodedGet,
      CachePrimitiveGetResult decodedPrimitive,
      bool hasDecodedPrimitive,
      CacheError transportError,
      bool hasTransportError)
   {
      Status = status;
      _inlineBytes = inlineBytes;
      _heapBody = heapBody;
      _bodyLength = bodyLength;
      DecodedGet = decodedGet;
      HasDecodedGet = hasDecodedGet;
      DecodedPrimitive = decodedPrimitive;
      HasDecodedPrimitive = hasDecodedPrimitive;
      TransportError = transportError;
      HasTransportError = hasTransportError;
   }

   public static RawCacheResponse FromSequence(CacheResponseStatus status, in ReadOnlySequence<byte> body)
   {
      var length = (int)body.Length;
      if (length == 0)
      {
         return new RawCacheResponse(
            status,
            default,
            null,
            0,
            default,
            hasDecodedGet: false,
            default,
            hasDecodedPrimitive: false,
            default,
            hasTransportError: false);
      }

      if (length <= InlineResponseBytes.Length)
      {
         var inlineBytes = default(InlineResponseBytes);
         body.CopyTo(((Span<byte>)inlineBytes)[..length]);

         return new RawCacheResponse(
            status,
            inlineBytes,
            null,
            length,
            default,
            hasDecodedGet: false,
            default,
            hasDecodedPrimitive: false,
            default,
            hasTransportError: false);
      }

      return new RawCacheResponse(
         status,
         default,
         body.ToArray(),
         length,
         default,
         hasDecodedGet: false,
         default,
         hasDecodedPrimitive: false,
         default,
         hasTransportError: false);
   }

   public static RawCacheResponse FromDecodedGet(CacheGetResult result)
   {
      return new RawCacheResponse(
         CacheResponseStatus.Ok,
         default,
         null,
         0,
         result,
         hasDecodedGet: true,
         default,
         hasDecodedPrimitive: false,
         default,
         hasTransportError: false);
   }

   public static RawCacheResponse FromDecodedPrimitive(CachePrimitiveGetResult result)
   {
      return new RawCacheResponse(
         CacheResponseStatus.Ok,
         default,
         null,
         0,
         default,
         hasDecodedGet: false,
         result,
         hasDecodedPrimitive: true,
         default,
         hasTransportError: false);
   }

   public static RawCacheResponse FromTransportError(CacheError error)
   {
      return new RawCacheResponse(
         CacheResponseStatus.InternalError,
         default,
         null,
         0,
         default,
         hasDecodedGet: false,
         default,
         hasDecodedPrimitive: false,
         error,
         hasTransportError: true);
   }
}
