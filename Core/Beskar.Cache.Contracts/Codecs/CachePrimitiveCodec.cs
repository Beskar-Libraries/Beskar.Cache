using System.Runtime.CompilerServices;
using Beskar.Cache.Contracts.Enums;
using Beskar.Cache.Contracts.Models;

namespace Beskar.Cache.Contracts.Codecs;

/// <summary>
/// Zero-reflection, compile-time monomorphized binary encoder, decoder, and atomic arithmetic engine
/// for all built-in .NET primitives, generic numbers, and date/time types.
/// </summary>
public static class CachePrimitiveCodec
{
   /// <summary>Returns the <see cref="CacheValueKind"/> corresponding to <typeparamref name="T"/>, or <see cref="CacheValueKind.RawBytes"/> if unsupported.</summary>
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static CacheValueKind GetValueKind<T>()
   {
      if (typeof(T) == typeof(bool)) return CacheValueKind.Boolean;
      if (typeof(T) == typeof(char)) return CacheValueKind.Char;
      if (typeof(T) == typeof(byte)) return CacheValueKind.Byte;
      if (typeof(T) == typeof(sbyte)) return CacheValueKind.SByte;
      if (typeof(T) == typeof(short)) return CacheValueKind.Int16;
      if (typeof(T) == typeof(ushort)) return CacheValueKind.UInt16;
      if (typeof(T) == typeof(int)) return CacheValueKind.Int32;
      if (typeof(T) == typeof(uint)) return CacheValueKind.UInt32;
      if (typeof(T) == typeof(long)) return CacheValueKind.Int64;
      if (typeof(T) == typeof(ulong)) return CacheValueKind.UInt64;
      if (typeof(T) == typeof(Int128)) return CacheValueKind.Int128;
      if (typeof(T) == typeof(UInt128)) return CacheValueKind.UInt128;
      if (typeof(T) == typeof(Half)) return CacheValueKind.Half;
      if (typeof(T) == typeof(float)) return CacheValueKind.Single;
      if (typeof(T) == typeof(double)) return CacheValueKind.Double;
      if (typeof(T) == typeof(decimal)) return CacheValueKind.Decimal;
      if (typeof(T) == typeof(Guid)) return CacheValueKind.Guid;
      if (typeof(T) == typeof(DateTime)) return CacheValueKind.DateTime;
      if (typeof(T) == typeof(DateTimeOffset)) return CacheValueKind.DateTimeOffset;
      if (typeof(T) == typeof(TimeSpan)) return CacheValueKind.TimeSpan;
      if (typeof(T) == typeof(DateOnly)) return CacheValueKind.DateOnly;
      if (typeof(T) == typeof(TimeOnly)) return CacheValueKind.TimeOnly;
      return CacheValueKind.RawBytes;
   }

   /// <summary>Gets whether <typeparamref name="T"/> is a supported built-in inline binary primitive.</summary>
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static bool IsSupportedPrimitive<T>()
   {
      return GetValueKind<T>() != CacheValueKind.RawBytes;
   }

   /// <summary>Gets whether <paramref name="kind"/> supports server-side atomic numeric arithmetic.</summary>
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static bool IsNumericKind(CacheValueKind kind)
   {
      return kind is >= CacheValueKind.Byte and <= CacheValueKind.Decimal;
   }

   /// <summary>Gets whether <paramref name="kind"/> is a fixed-width inline .NET primitive (up to 16 bytes).</summary>
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static bool IsInlinePrimitiveKind(CacheValueKind kind)
   {
      return kind is >= CacheValueKind.Boolean and <= CacheValueKind.TimeOnly;
   }

   /// <summary>Returns the exact wire byte length of a fixed-width primitive <paramref name="kind"/>, or -1 if variable length.</summary>
   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   public static int GetFixedByteLength(CacheValueKind kind)
   {
      return kind switch
      {
         CacheValueKind.Boolean or CacheValueKind.Byte or CacheValueKind.SByte => 1,
         CacheValueKind.Char or CacheValueKind.Int16 or CacheValueKind.UInt16 or CacheValueKind.Half => 2,
         CacheValueKind.Int32 or CacheValueKind.UInt32 or CacheValueKind.Single or CacheValueKind.DateOnly => 4,
         CacheValueKind.Int64 or CacheValueKind.UInt64 or CacheValueKind.Double or CacheValueKind.DateTime or CacheValueKind.TimeSpan or CacheValueKind.TimeOnly => 8,
         CacheValueKind.DateTimeOffset => 10,
         CacheValueKind.Int128 or CacheValueKind.UInt128 or CacheValueKind.Decimal or CacheValueKind.Guid => 16,
         _ => -1
      };
   }

   /// <summary>Encodes a built-in .NET primitive into a stack-allocated <see cref="CachePrimitiveValue"/> with zero heap allocations.</summary>
   public static bool TryEncode<T>(in T value, out CachePrimitiveValue encoded)
   {
      if (typeof(T) == typeof(bool))
      {
         var v = Unsafe.As<T, bool>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.Boolean, v ? 1UL : 0UL, 0UL, 1);
         return true;
      }

      if (typeof(T) == typeof(char))
      {
         var v = Unsafe.As<T, char>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.Char, v, 0UL, 2);
         return true;
      }

      if (typeof(T) == typeof(byte))
      {
         var v = Unsafe.As<T, byte>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.Byte, v, 0UL, 1);
         return true;
      }

      if (typeof(T) == typeof(sbyte))
      {
         var v = Unsafe.As<T, sbyte>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.SByte, unchecked((byte)v), 0UL, 1);
         return true;
      }

      if (typeof(T) == typeof(short))
      {
         var v = Unsafe.As<T, short>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.Int16, unchecked((ushort)v), 0UL, 2);
         return true;
      }

      if (typeof(T) == typeof(ushort))
      {
         var v = Unsafe.As<T, ushort>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.UInt16, v, 0UL, 2);
         return true;
      }

      if (typeof(T) == typeof(int))
      {
         var v = Unsafe.As<T, int>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.Int32, unchecked((uint)v), 0UL, 4);
         return true;
      }

      if (typeof(T) == typeof(uint))
      {
         var v = Unsafe.As<T, uint>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.UInt32, v, 0UL, 4);
         return true;
      }

      if (typeof(T) == typeof(long))
      {
         var v = Unsafe.As<T, long>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.Int64, unchecked((ulong)v), 0UL, 8);
         return true;
      }

      if (typeof(T) == typeof(ulong))
      {
         var v = Unsafe.As<T, ulong>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.UInt64, v, 0UL, 8);
         return true;
      }

      if (typeof(T) == typeof(Int128))
      {
         var v = Unsafe.As<T, Int128>(ref Unsafe.AsRef(in value));
         var lo = unchecked((ulong)v);
         var hi = unchecked((ulong)(v >> 64));
         encoded = new CachePrimitiveValue(CacheValueKind.Int128, lo, hi, 16);
         return true;
      }

      if (typeof(T) == typeof(UInt128))
      {
         var v = Unsafe.As<T, UInt128>(ref Unsafe.AsRef(in value));
         var lo = unchecked((ulong)v);
         var hi = unchecked((ulong)(v >> 64));
         encoded = new CachePrimitiveValue(CacheValueKind.UInt128, lo, hi, 16);
         return true;
      }

      if (typeof(T) == typeof(Half))
      {
         var v = Unsafe.As<T, Half>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.Half, BitConverter.HalfToUInt16Bits(v), 0UL, 2);
         return true;
      }

      if (typeof(T) == typeof(float))
      {
         var v = Unsafe.As<T, float>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.Single, BitConverter.SingleToUInt32Bits(v), 0UL, 4);
         return true;
      }

      if (typeof(T) == typeof(double))
      {
         var v = Unsafe.As<T, double>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.Double, BitConverter.DoubleToUInt64Bits(v), 0UL, 8);
         return true;
      }

      if (typeof(T) == typeof(decimal))
      {
         var v = Unsafe.As<T, decimal>(ref Unsafe.AsRef(in value));
         Span<int> bits = stackalloc int[4];
         decimal.GetBits(v, bits);
         var lo = unchecked((uint)bits[0]) | ((ulong)unchecked((uint)bits[1]) << 32);
         var hi = unchecked((uint)bits[2]) | ((ulong)unchecked((uint)bits[3]) << 32);
         encoded = new CachePrimitiveValue(CacheValueKind.Decimal, lo, hi, 16);
         return true;
      }

      if (typeof(T) == typeof(Guid))
      {
         var v = Unsafe.As<T, Guid>(ref Unsafe.AsRef(in value));
         Span<byte> buf = stackalloc byte[16];
         v.TryWriteBytes(buf, bigEndian: false, out _);
         encoded = CachePrimitiveValue.FromSpan(CacheValueKind.Guid, buf);
         return true;
      }

      if (typeof(T) == typeof(DateTime))
      {
         var v = Unsafe.As<T, DateTime>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.DateTime, unchecked((ulong)v.ToBinary()), 0UL, 8);
         return true;
      }

      if (typeof(T) == typeof(DateTimeOffset))
      {
         var v = Unsafe.As<T, DateTimeOffset>(ref Unsafe.AsRef(in value));
         var offsetMinutes = checked((short)(v.Offset.Ticks / TimeSpan.TicksPerMinute));
         encoded = new CachePrimitiveValue(CacheValueKind.DateTimeOffset, unchecked((ulong)v.UtcTicks), unchecked((ushort)offsetMinutes), 10);
         return true;
      }

      if (typeof(T) == typeof(TimeSpan))
      {
         var v = Unsafe.As<T, TimeSpan>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.TimeSpan, unchecked((ulong)v.Ticks), 0UL, 8);
         return true;
      }

      if (typeof(T) == typeof(DateOnly))
      {
         var v = Unsafe.As<T, DateOnly>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.DateOnly, unchecked((uint)v.DayNumber), 0UL, 4);
         return true;
      }

      if (typeof(T) == typeof(TimeOnly))
      {
         var v = Unsafe.As<T, TimeOnly>(ref Unsafe.AsRef(in value));
         encoded = new CachePrimitiveValue(CacheValueKind.TimeOnly, unchecked((ulong)v.Ticks), 0UL, 8);
         return true;
      }

      encoded = default;
      return false;
   }

   /// <summary>Decodes a <see cref="CachePrimitiveValue"/> into <typeparamref name="T"/> with strict type-tag checking.</summary>
   public static bool TryDecode<T>(in CachePrimitiveValue primitive, out T value)
      where T : struct
   {
      var expectedKind = GetValueKind<T>();
      if (expectedKind == CacheValueKind.RawBytes)
      {
         value = default;
         return false;
      }

      if (primitive.Kind != CacheValueKind.RawBytes && primitive.Kind != expectedKind)
      {
         value = default;
         return false;
      }

      var expectedLen = GetFixedByteLength(expectedKind);
      if (primitive.ByteLength != expectedLen)
      {
         value = default;
         return false;
      }

      return TryDecodeUnchecked(primitive, out value);
   }

   /// <summary>Decodes a raw binary span and wire <see cref="CacheValueKind"/> into <typeparamref name="T"/>.</summary>
   public static bool TryDecode<T>(ReadOnlySpan<byte> payload, CacheValueKind wireKind, out T value)
      where T : struct
   {
      var expectedKind = GetValueKind<T>();
      if (expectedKind == CacheValueKind.RawBytes)
      {
         value = default;
         return false;
      }

      if (wireKind != CacheValueKind.RawBytes && wireKind != expectedKind)
      {
         value = default;
         return false;
      }

      var expectedLen = GetFixedByteLength(expectedKind);
      if (payload.Length != expectedLen)
      {
         value = default;
         return false;
      }

      var primitive = CachePrimitiveValue.FromSpan(expectedKind, payload);
      return TryDecodeUnchecked(primitive, out value);
   }

   /// <summary>Executes checked atomic arithmetic (<paramref name="current"/> + <paramref name="delta"/>) for all 14 .NET numeric kinds.</summary>
   public static bool TryAddAtomic(
      in CachePrimitiveValue current,
      in CachePrimitiveValue delta,
      out CachePrimitiveValue updated,
      out CacheError error)
   {
      updated = default;
      error = default;

      if (!IsNumericKind(delta.Kind) || delta.ByteLength != GetFixedByteLength(delta.Kind))
      {
         error = CacheError.Create(CacheErrorCode.InvalidOperation, $"Unsupported numeric kind '{delta.Kind}'.");
         return false;
      }

      if (current.Kind != delta.Kind)
      {
         if (current.Kind == CacheValueKind.RawBytes && current.ByteLength == delta.ByteLength)
         {
            var reinterpreted = new CachePrimitiveValue(delta.Kind, current.Lo, current.Hi, current.ByteLength);
            return TryAddSameKind(reinterpreted, delta, out updated, out error);
         }

         error = CacheError.Create(
            CacheErrorCode.TypeMismatch,
            $"Cannot apply '{delta.Kind}' arithmetic to entry of kind '{current.Kind}'.");
         return false;
      }

      return TryAddSameKind(current, delta, out updated, out error);
   }

   /// <summary>Validates that a numeric delta (such as a floating-point value) is finite and well-formed before creating a new entry.</summary>
   public static bool TryValidateNumericValue(in CachePrimitiveValue value, out CacheError error)
   {
      error = default;

      if (!IsNumericKind(value.Kind) || value.ByteLength != GetFixedByteLength(value.Kind))
      {
         error = CacheError.Create(CacheErrorCode.InvalidOperation, $"Unsupported numeric kind '{value.Kind}'.");
         return false;
      }

      switch (value.Kind)
      {
         case CacheValueKind.Half:
            var h = BitConverter.UInt16BitsToHalf((ushort)value.Lo);
            if (!Half.IsFinite(h))
            {
               error = CacheError.Create(CacheErrorCode.InvalidOperation, "Half value must be finite.");
               return false;
            }

            return true;

         case CacheValueKind.Single:
            var f = BitConverter.UInt32BitsToSingle((uint)value.Lo);
            if (!float.IsFinite(f))
            {
               error = CacheError.Create(CacheErrorCode.InvalidOperation, "Single value must be finite.");
               return false;
            }

            return true;

         case CacheValueKind.Double:
            var d = BitConverter.UInt64BitsToDouble(value.Lo);
            if (!double.IsFinite(d))
            {
               error = CacheError.Create(CacheErrorCode.InvalidOperation, "Double value must be finite.");
               return false;
            }

            return true;

         case CacheValueKind.Decimal:
            if (!TryReadDecimal(value, out _))
            {
               error = CacheError.Create(CacheErrorCode.InvalidOperation, "Invalid decimal binary representation.");
               return false;
            }

            return true;

         default:
            return true;
      }
   }

   private static bool TryAddSameKind(
      in CachePrimitiveValue current,
      in CachePrimitiveValue delta,
      out CachePrimitiveValue updated,
      out CacheError error)
   {
      updated = default;
      error = default;

      try
      {
         switch (delta.Kind)
         {
            case CacheValueKind.Byte:
            {
               var sum = checked((byte)((byte)current.Lo + (byte)delta.Lo));
               updated = new CachePrimitiveValue(CacheValueKind.Byte, sum, 0UL, 1);
               return true;
            }

            case CacheValueKind.SByte:
            {
               var left = unchecked((sbyte)(byte)current.Lo);
               var right = unchecked((sbyte)(byte)delta.Lo);
               var sum = checked((sbyte)(left + right));
               updated = new CachePrimitiveValue(CacheValueKind.SByte, unchecked((byte)sum), 0UL, 1);
               return true;
            }

            case CacheValueKind.Int16:
            {
               var left = unchecked((short)(ushort)current.Lo);
               var right = unchecked((short)(ushort)delta.Lo);
               var sum = checked((short)(left + right));
               updated = new CachePrimitiveValue(CacheValueKind.Int16, unchecked((ushort)sum), 0UL, 2);
               return true;
            }

            case CacheValueKind.UInt16:
            {
               var left = (ushort)current.Lo;
               var right = (ushort)delta.Lo;
               var sum = checked((ushort)(left + right));
               updated = new CachePrimitiveValue(CacheValueKind.UInt16, sum, 0UL, 2);
               return true;
            }

            case CacheValueKind.Int32:
            {
               var left = unchecked((int)(uint)current.Lo);
               var right = unchecked((int)(uint)delta.Lo);
               var sum = checked(left + right);
               updated = new CachePrimitiveValue(CacheValueKind.Int32, unchecked((uint)sum), 0UL, 4);
               return true;
            }

            case CacheValueKind.UInt32:
            {
               var left = (uint)current.Lo;
               var right = (uint)delta.Lo;
               var sum = checked(left + right);
               updated = new CachePrimitiveValue(CacheValueKind.UInt32, sum, 0UL, 4);
               return true;
            }

            case CacheValueKind.Int64:
            {
               var left = unchecked((long)current.Lo);
               var right = unchecked((long)delta.Lo);
               var sum = checked(left + right);
               updated = new CachePrimitiveValue(CacheValueKind.Int64, unchecked((ulong)sum), 0UL, 8);
               return true;
            }

            case CacheValueKind.UInt64:
            {
               var sum = checked(current.Lo + delta.Lo);
               updated = new CachePrimitiveValue(CacheValueKind.UInt64, sum, 0UL, 8);
               return true;
            }

            case CacheValueKind.Int128:
            {
               var left = new Int128(current.Hi, current.Lo);
               var right = new Int128(delta.Hi, delta.Lo);
               var sum = checked(left + right);
               updated = new CachePrimitiveValue(CacheValueKind.Int128, unchecked((ulong)sum), unchecked((ulong)(sum >> 64)), 16);
               return true;
            }

            case CacheValueKind.UInt128:
            {
               var left = new UInt128(current.Hi, current.Lo);
               var right = new UInt128(delta.Hi, delta.Lo);
               var sum = checked(left + right);
               updated = new CachePrimitiveValue(CacheValueKind.UInt128, unchecked((ulong)sum), unchecked((ulong)(sum >> 64)), 16);
               return true;
            }

            case CacheValueKind.Half:
            {
               var left = BitConverter.UInt16BitsToHalf((ushort)current.Lo);
               var right = BitConverter.UInt16BitsToHalf((ushort)delta.Lo);
               var sum = (Half)((float)left + (float)right);
               if (!Half.IsFinite(sum))
               {
                  error = CacheError.Create(CacheErrorCode.InvalidOperation, "Half arithmetic resulted in a non-finite value.");
                  return false;
               }

               updated = new CachePrimitiveValue(CacheValueKind.Half, BitConverter.HalfToUInt16Bits(sum), 0UL, 2);
               return true;
            }

            case CacheValueKind.Single:
            {
               var left = BitConverter.UInt32BitsToSingle((uint)current.Lo);
               var right = BitConverter.UInt32BitsToSingle((uint)delta.Lo);
               var sum = left + right;
               if (!float.IsFinite(sum))
               {
                  error = CacheError.Create(CacheErrorCode.InvalidOperation, "Single arithmetic resulted in a non-finite value.");
                  return false;
               }

               updated = new CachePrimitiveValue(CacheValueKind.Single, BitConverter.SingleToUInt32Bits(sum), 0UL, 4);
               return true;
            }

            case CacheValueKind.Double:
            {
               var left = BitConverter.UInt64BitsToDouble(current.Lo);
               var right = BitConverter.UInt64BitsToDouble(delta.Lo);
               var sum = left + right;
               if (!double.IsFinite(sum))
               {
                  error = CacheError.Create(CacheErrorCode.InvalidOperation, "Double arithmetic resulted in a non-finite value.");
                  return false;
               }

               updated = new CachePrimitiveValue(CacheValueKind.Double, BitConverter.DoubleToUInt64Bits(sum), 0UL, 8);
               return true;
            }

            case CacheValueKind.Decimal:
            {
               if (!TryReadDecimal(current, out var left) || !TryReadDecimal(delta, out var right))
               {
                  error = CacheError.Create(CacheErrorCode.InvalidOperation, "Invalid decimal binary representation.");
                  return false;
               }

               var sum = checked(left + right);
               TryEncode(in sum, out updated);
               return true;
            }

            default:
               error = CacheError.Create(CacheErrorCode.InvalidOperation, $"Unsupported numeric kind '{delta.Kind}'.");
               return false;
         }
      }
      catch (OverflowException)
      {
         error = CacheError.Create(CacheErrorCode.InvalidOperation, $"Arithmetic overflow for numeric kind '{delta.Kind}'.");
         return false;
      }
   }

   private static bool TryDecodeUnchecked<T>(in CachePrimitiveValue primitive, out T value)
      where T : struct
   {
      if (typeof(T) == typeof(bool))
      {
         var b = (byte)primitive.Lo;
         if (b > 1)
         {
            value = default;
            return false;
         }

         var decoded = b == 1;
         value = Unsafe.As<bool, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(char))
      {
         var decoded = (char)(ushort)primitive.Lo;
         value = Unsafe.As<char, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(byte))
      {
         var decoded = (byte)primitive.Lo;
         value = Unsafe.As<byte, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(sbyte))
      {
         var decoded = unchecked((sbyte)(byte)primitive.Lo);
         value = Unsafe.As<sbyte, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(short))
      {
         var decoded = unchecked((short)(ushort)primitive.Lo);
         value = Unsafe.As<short, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(ushort))
      {
         var decoded = (ushort)primitive.Lo;
         value = Unsafe.As<ushort, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(int))
      {
         var decoded = unchecked((int)(uint)primitive.Lo);
         value = Unsafe.As<int, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(uint))
      {
         var decoded = (uint)primitive.Lo;
         value = Unsafe.As<uint, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(long))
      {
         var decoded = unchecked((long)primitive.Lo);
         value = Unsafe.As<long, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(ulong))
      {
         var decoded = primitive.Lo;
         value = Unsafe.As<ulong, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(Int128))
      {
         var decoded = new Int128(primitive.Hi, primitive.Lo);
         value = Unsafe.As<Int128, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(UInt128))
      {
         var decoded = new UInt128(primitive.Hi, primitive.Lo);
         value = Unsafe.As<UInt128, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(Half))
      {
         var decoded = BitConverter.UInt16BitsToHalf((ushort)primitive.Lo);
         value = Unsafe.As<Half, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(float))
      {
         var decoded = BitConverter.UInt32BitsToSingle((uint)primitive.Lo);
         value = Unsafe.As<float, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(double))
      {
         var decoded = BitConverter.UInt64BitsToDouble(primitive.Lo);
         value = Unsafe.As<double, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(decimal))
      {
         if (!TryReadDecimal(primitive, out var decoded))
         {
            value = default;
            return false;
         }

         value = Unsafe.As<decimal, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(Guid))
      {
         Span<byte> buf = stackalloc byte[16];
         primitive.WriteBytes(buf);
         var decoded = new Guid(buf, bigEndian: false);
         value = Unsafe.As<Guid, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(DateTime))
      {
         try
         {
            var decoded = DateTime.FromBinary(unchecked((long)primitive.Lo));
            value = Unsafe.As<DateTime, T>(ref decoded);
            return true;
         }
         catch (ArgumentException)
         {
            value = default;
            return false;
         }
      }

      if (typeof(T) == typeof(DateTimeOffset))
      {
         try
         {
            var utcTicks = unchecked((long)primitive.Lo);
            var offsetMinutes = unchecked((short)(ushort)primitive.Hi);
            var offset = TimeSpan.FromMinutes(offsetMinutes);
            var utc = new DateTimeOffset(utcTicks, TimeSpan.Zero);
            var decoded = utc.ToOffset(offset);
            value = Unsafe.As<DateTimeOffset, T>(ref decoded);
            return true;
         }
         catch (ArgumentOutOfRangeException)
         {
            value = default;
            return false;
         }
      }

      if (typeof(T) == typeof(TimeSpan))
      {
         var decoded = new TimeSpan(unchecked((long)primitive.Lo));
         value = Unsafe.As<TimeSpan, T>(ref decoded);
         return true;
      }

      if (typeof(T) == typeof(DateOnly))
      {
         try
         {
            var decoded = DateOnly.FromDayNumber(unchecked((int)(uint)primitive.Lo));
            value = Unsafe.As<DateOnly, T>(ref decoded);
            return true;
         }
         catch (ArgumentOutOfRangeException)
         {
            value = default;
            return false;
         }
      }

      if (typeof(T) == typeof(TimeOnly))
      {
         try
         {
            var decoded = new TimeOnly(unchecked((long)primitive.Lo));
            value = Unsafe.As<TimeOnly, T>(ref decoded);
            return true;
         }
         catch (ArgumentOutOfRangeException)
         {
            value = default;
            return false;
         }
      }

      value = default;
      return false;
   }

   [MethodImpl(MethodImplOptions.AggressiveInlining)]
   private static bool TryReadDecimal(in CachePrimitiveValue primitive, out decimal value)
   {
      var lo = unchecked((int)(uint)primitive.Lo);
      var mid = unchecked((int)(uint)(primitive.Lo >> 32));
      var hi = unchecked((int)(uint)primitive.Hi);
      var flags = unchecked((int)(uint)(primitive.Hi >> 32));

      if ((flags & 0x7F00FFFF) != 0)
      {
         value = 0m;
         return false;
      }

      var scale = (byte)((flags >> 16) & 0xFF);
      if (scale > 28)
      {
         value = 0m;
         return false;
      }

      var isNegative = (flags & unchecked((int)0x80000000)) != 0;
      value = new decimal(lo, mid, hi, isNegative, scale);
      return true;
   }
}
