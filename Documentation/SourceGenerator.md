# Source Generator (`Beskar.Cache.Generator`)

Incremental `netstandard2.0` Roslyn generator bundled in `Beskar.Cache.Contracts` (flowed transitively by `Protocol`, `Engine`, `Client`, and `Server`). Runs two isolated `ForAttributeWithMetadataName` pipelines with immutable value-equatable models (no `.Collect()`, no `CompilationProvider`).

## Attributes

| Attribute | Target | Output |
| :--- | :--- | :--- |
| `[CacheKey(template, valueType, ...)]` | `partial` class/struct/record | `DefaultOptions`, `FormatKey()`, `TryFormatKeyUtf8(...)`, `ComputeSlot()`, C# 14 `extension(ICacheClient)` methods |
| `[CacheCodec(Version = 1)]` | `partial` class/struct/record | `public static ICacheCodec<T> CacheCodec`, `EncodeBinary(...)`, `TryDecodeBinary(...)` |
| `[CacheIgnore]` | Property/field | Excludes member from `[CacheCodec]` and suppresses `[CacheKey]` warning `BCG0014` |

## `[CacheKey]`

```csharp
[CacheKey("citadel:tenant:{TenantId}:session:{SessionId}", typeof(UserSessionRecord), HashTag = nameof(TenantId), SlidingSeconds = 900)]
public readonly partial record struct UserSessionKey(long TenantId, Guid SessionId);

[CacheKey("citadel:tenant:{TenantId}:credits", typeof(decimal), HashTag = nameof(TenantId), TtlSeconds = 300)]
public readonly partial record struct TenantCreditsKey(long TenantId);
```

- **Key formatting**: Uses `CultureInfo.InvariantCulture`. Wraps the `HashTag` placeholder in literal `{...}` braces. `TryFormatKeyUtf8` writes directly via `Utf8.TryWrite` (or UTF-8 literal copy for static keys). `ComputeSlot()` hashes a 256 B `stackalloc` UTF-8 span with fallback to `FormatKey()`.
- **Placeholder types**: `string`, all 22 `.NET` primitives (and `Nullable<T>`), enums, `[FastEnum]` (calls `ToFastString()`), and `[TypeSafeId]` / `ITypeSafeIdentifier<T>`.
- **Generated `ICacheClient` methods**: `GetAsync`, `SetAsync`, `DeleteAsync`, `DeleteIfVersionAsync`, `ExistsAsync`, `TouchAsync`, plus `AddAsync` (all 14 numeric primitives) and `SubtractAsync` (all 9 signed numeric primitives).
- **Value serialization priority**:
  1. `Codec = typeof(MyCodec)` (static `Instance` or cached `new MyCodec()`)
  2. `JsonContext = typeof(MyJsonContext)` (compiled `Default.<Prop>` or same-compilation `[JsonSerializable]` partial context, respecting `TypeInfoPropertyName`)
  3. `[CacheCodec]` on `valueType` (`TValue.CacheCodec`)
  4. `byte[]` / `ReadOnlyMemory<byte>`
  5. `string`
  6. Built-in 22 `.NET` inline primitives
  7. Error `BCG0008`

## `[CacheCodec]`

```csharp
[CacheCodec]
public readonly partial record struct GeoLocation(double Latitude, double Longitude, string Region);

[CacheCodec(Version = 1)]
public sealed partial record UserSessionRecord(
   Guid SessionId,
   long TenantId,
   string Email,
   UserRole Role,
   int? SeatNumber,
   GeoLocation Location,
   string[] Scopes)
{
   [CacheIgnore]
   public bool HasSeat => SeatNumber.HasValue;
}
```

- **Supported members**: All 22 `.NET` primitives, `string`, `byte[]`, enums, `[TypeSafeId]` / `ITypeSafeIdentifier<T>`, `Nullable<T>` / nullable references, nested `[CacheCodec]` types (acyclic; cycles report `BCG0013`), and `T[]` / `List<T>` / `IReadOnlyList<T>`.
- **Construction**: Positional constructors (records/primary ctors) or parameterless + accessible writable/init properties.
- **Wire layout & checks**: 1 B `Version` (`1..255`), little-endian `BinaryPrimitives` fields, `Int32` length prefixes (`-1` = `null`), 1 B presence tags (`0`/`1`) for nullable structs/nested codecs, `DateTimeOffset` as `Int64 UtcTicks` + `Int16 OffsetMinutes`. `TryDecode` checks version, slice/count bounds, `bool <= 1`, `decimal` flags/scale, date/time ranges, and rejects trailing bytes.

## Diagnostics

| Code | Severity | Cause |
| :--- | :--- | :--- |
| `BCG0001` | Error | Target type or enclosing container is not `partial` |
| `BCG0002` | Error | Unsupported kind (static, `ref struct`, abstract, interface, enum, or generic) |
| `BCG0003` | Error | File-local type or unresolved compiler error type |
| `BCG0004` | Error | Malformed `[CacheKey]` template (empty or unbalanced `{` / `}`) |
| `BCG0005` | Error | Placeholder missing matching accessible member or unsupported member type |
| `BCG0006` | Error | Negative expiration, conflicting seconds+milliseconds, or `TimeSpan` overflow |
| `BCG0007` | Error | `HashTag` does not match a template placeholder |
| `BCG0008` | Error | Value type requires `[CacheCodec]`, `JsonContext`, or `Codec` |
| `BCG0009` | Error | `JsonContext` does not derive from `JsonSerializerContext` or expose `JsonTypeInfo<T>` |
| `BCG0010` | Error | `Codec` does not implement `ICacheCodec<T>` or lacks `Instance`/parameterless ctor |
| `BCG0011` | Error | Unsupported `[CacheCodec]` member type or `Version == 0` |
| `BCG0012` | Error | No accessible constructor + setters to populate all non-ignored members |
| `BCG0013` | Error | Cyclic `[CacheCodec]` reference graph |
| `BCG0014` | Warning | Unused member on `[CacheKey]` type (add `[CacheIgnore]` if intentional) |
