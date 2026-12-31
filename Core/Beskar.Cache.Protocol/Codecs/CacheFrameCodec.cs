using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;
using Beskar.Cache.Protocol.Constants;
using Beskar.Cache.Protocol.Enums;
using Beskar.Cache.Protocol.Models;

namespace Beskar.Cache.Protocol.Codecs;

/// <summary>
/// Zero-allocation binary frame reader and writer for Beskar.Cache protocol v1 over <see cref="IBufferWriter{T}"/> and <see cref="ReadOnlySequence{T}"/>.
/// </summary>
public static partial class CacheFrameCodec
{
   private const int SingleSpanThreshold = 4096;

   /// <summary>Attempts to parse a single complete binary frame from <paramref name="buffer"/>.</summary>
   public static bool TryReadFrame(
      ref ReadOnlySequence<byte> buffer,
      int maxBodyLength,
      out CacheFrameHeader header,
      out ReadOnlySequence<byte> body,
      out CacheError protocolError)
   {
      header = default;
      body = default;
      protocolError = default;

      if (buffer.Length < CacheProtocolConstants.HeaderSize)
      {
         return false;
      }

      Span<byte> headerBytes = stackalloc byte[CacheProtocolConstants.HeaderSize];
      buffer.Slice(0, CacheProtocolConstants.HeaderSize).CopyTo(headerBytes);

      var magic = BinaryPrimitives.ReadUInt16LittleEndian(headerBytes);
      if (magic != CacheProtocolConstants.Magic)
      {
         protocolError = CacheError.Create(CacheErrorCode.ProtocolError, "Invalid Beskar.Cache frame magic.");
         return false;
      }

      var version = headerBytes[2];
      if (version != CacheProtocolConstants.ProtocolVersion)
      {
         protocolError = CacheError.Create(
            CacheErrorCode.ProtocolError,
            string.Create(CultureInfo.InvariantCulture, $"Unsupported protocol version {version}."));
         return false;
      }

      var code = headerBytes[3];
      var correlationId = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[4..]);
      var flags = BinaryPrimitives.ReadUInt32LittleEndian(headerBytes[8..]);
      var bodyLength = BinaryPrimitives.ReadInt32LittleEndian(headerBytes[12..]);

      if (bodyLength < 0 || bodyLength > maxBodyLength)
      {
         protocolError = CacheError.Create(
            CacheErrorCode.ProtocolError,
            string.Create(CultureInfo.InvariantCulture, $"Frame body length {bodyLength} is outside allowed bounds [0..{maxBodyLength}]."));
         return false;
      }

      var totalLength = (long)CacheProtocolConstants.HeaderSize + bodyLength;
      if (buffer.Length < totalLength)
      {
         return false;
      }

      header = new CacheFrameHeader(version, code, correlationId, flags, bodyLength);
      body = buffer.Slice(CacheProtocolConstants.HeaderSize, bodyLength);
      buffer = buffer.Slice(totalLength);

      return true;
   }

   /// <summary>Writes the 16-byte binary header into <paramref name="destination"/>.</summary>
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static void WriteHeader(
      Span<byte> destination,
      byte code,
      uint correlationId,
      uint flags,
      int bodyLength)
   {
      BinaryPrimitives.WriteUInt16LittleEndian(destination, CacheProtocolConstants.Magic);
      destination[2] = CacheProtocolConstants.ProtocolVersion;
      destination[3] = code;
      BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], correlationId);
      BinaryPrimitives.WriteUInt32LittleEndian(destination[8..], flags);
      BinaryPrimitives.WriteInt32LittleEndian(destination[12..], bodyLength);
   }

   /// <summary>Validates that a wire <see cref="CacheValueKind"/> byte is within the defined protocol range.</summary>
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static bool IsValidValueKind(byte raw)
   {
      return raw <= (byte)CacheValueKind.JsonUtf8;
   }

   /// <summary>Validates that a wire <see cref="CacheTopologyMode"/> byte is within the defined protocol range.</summary>
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static bool IsValidTopologyMode(byte raw)
   {
      return raw <= (byte)CacheTopologyMode.Clustered;
   }

   /// <summary>Maps an engine <see cref="CacheErrorCode"/> to a wire <see cref="CacheResponseStatus"/>.</summary>
   public static CacheResponseStatus MapErrorCodeToStatus(CacheErrorCode code)
   {
      return code switch
      {
         CacheErrorCode.InvalidKey or CacheErrorCode.KeyTooLong or CacheErrorCode.InvalidTtl => CacheResponseStatus.BadRequest,
         CacheErrorCode.ValueTooLarge => CacheResponseStatus.ValueTooLarge,
         CacheErrorCode.MemoryLimitExceeded => CacheResponseStatus.MemoryLimitExceeded,
         CacheErrorCode.InvalidOperation => CacheResponseStatus.InvalidOperation,
         CacheErrorCode.TypeMismatch => CacheResponseStatus.TypeMismatch,
         CacheErrorCode.Unauthorized => CacheResponseStatus.Unauthorized,
         CacheErrorCode.ServerBusy => CacheResponseStatus.ServerBusy,
         CacheErrorCode.SlotRedirect => CacheResponseStatus.Moved,
         _ => CacheResponseStatus.InternalError
      };
   }

   /// <summary>Maps a wire <see cref="CacheResponseStatus"/> to a client <see cref="CacheErrorCode"/>.</summary>
   public static CacheErrorCode MapStatusToErrorCode(CacheResponseStatus status)
   {
      return status switch
      {
         CacheResponseStatus.BadRequest => CacheErrorCode.InvalidOperation,
         CacheResponseStatus.Unauthorized => CacheErrorCode.Unauthorized,
         CacheResponseStatus.ValueTooLarge => CacheErrorCode.ValueTooLarge,
         CacheResponseStatus.MemoryLimitExceeded => CacheErrorCode.MemoryLimitExceeded,
         CacheResponseStatus.InvalidOperation => CacheErrorCode.InvalidOperation,
         CacheResponseStatus.TypeMismatch => CacheErrorCode.TypeMismatch,
         CacheResponseStatus.ServerBusy => CacheErrorCode.ServerBusy,
         CacheResponseStatus.Moved or CacheResponseStatus.Ask => CacheErrorCode.SlotRedirect,
         CacheResponseStatus.ClusterDown => CacheErrorCode.NotConnected,
         _ => CacheErrorCode.InternalError
      };
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private static void ValidateKeyWireLength(int keyLength)
   {
      if ((uint)keyLength > ushort.MaxValue)
      {
         ThrowKeyTooLong(keyLength);
      }
   }

   [MethodImpl(MethodImplOptions.NoInlining)]
   private static void ThrowKeyTooLong(int keyLength)
   {
      throw new ArgumentOutOfRangeException(
         nameof(keyLength),
         string.Create(CultureInfo.InvariantCulture, $"Key length {keyLength} exceeds wire limit {ushort.MaxValue}."));
   }

   private static void WriteChunked(IBufferWriter<byte> writer, ReadOnlySpan<byte> data)
   {
      while (!data.IsEmpty)
      {
         var destination = writer.GetSpan(Math.Min(data.Length, SingleSpanThreshold));
         var count = Math.Min(data.Length, destination.Length);
         data[..count].CopyTo(destination);
         writer.Advance(count);
         data = data[count..];
      }
   }
}
