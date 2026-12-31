# C# Code Style & Architecture Guidelines

This document defines the mandatory coding style, performance, and architecture guidelines for the `Beskar.Cache` repository.

## File & Type Organization
* **Strictly One Type Per File**: Never declare more than one top-level type (`class`, `struct`, `record`, `record struct`, `interface`, `enum`, or `delegate`) in a single `.cs` file. Small spec models, records, attributes, exceptions, and enums must each reside in their own dedicated file.
* **File Naming**: Every `.cs` file must match the name of the type it declares. Partial types split by responsibility must use `<TypeName>.<Responsibility>.cs`.
* **File-Scoped Namespaces & Clean `using` Directives**: Always use file-scoped namespaces (for example, `namespace Beskar.Cache.Engine;`). Never inline long namespace prefixes on type names; import namespaces with `using` directives instead.

## Indentation & Spacing
* **3-Space Indentation**: Always use exactly **3 spaces** for indentation across C# files and generated source output. Never use tabs or 4 spaces.
* **Line Endings**: Use LF (`\n`), UTF-8 without BOM, no trailing whitespace, and a final trailing newline (as enforced by `.editorconfig`).
* **Clean Vertical Spacing & Logical Blocks (No Code Blobs)**: Give code clean visual breathing room by separating distinct conceptual sections with a single blank line; never stack unrelated operations into a dense wall of code:
   * **General Methods**: Separate guard/validation checks, setup/arrange, distinct processing phases, control-flow blocks (`if`/`for`/`foreach`/`switch`/`try`), cleanup, and `return` statements with a single blank line.
   * **Fluent & Declarative Builders**: In DI registrations and option builders, separate each distinct concern with a blank line.
   * **Consistent Rhythm**: Use a single blank line between groups (never multiple consecutive blank lines) and avoid leading/trailing blank lines directly inside `{` or `}`.

## Code Clarity & C# Language Features
* **Precise & Self-Explaining**: Code must be expressive, readable, and clean. Type, method, and variable names should clearly state their intent.
* **Sharp XML Comments**: Document public APIs with sharp, concise, focused XML comments. For members, write single-line `<summary>` comments on one line (`/// <summary>Gets the entry count.</summary>`). Keep multi-line `<summary>` blocks for top-level type declarations.
* **Implicit Typing (`var`)**: Prefer `var` for local variable declarations whenever the type is clear.
* **Explicit `public` in Interfaces**: Always write an explicit `public` access modifier on every interface member (methods, properties, indexers, events, and `static abstract` members).
* **Extension Blocks (`extension(...)`)**: Always declare extension methods and properties using C# 14 `extension(...)` blocks rather than legacy `this T` extension method parameters.
* **Explicit Culture / `IFormatProvider`**: Always pass `CultureInfo.InvariantCulture` (or an explicit `IFormatProvider`) to `Parse`, `TryParse`, `ToString`, `TryFormat`, and formatting APIs whenever an overload accepts one; never pass `null` or depend on ambient thread culture.
* **Collection Expressions**: Prefer C# collection expressions (`[1, 2, 3]`, `[]`) over `new T[] { ... }`, `new[] { ... }`, or `Array.Empty<T>()`.
* **No `.Success!` & Avoid Null-Forgiving (`!`)**: Handle `Result<TSuccess, TError>` via `if (result.HasValue)` or `if (result.Failed)`. Avoid `!` in normal library, host, and example code.
* **Explicit `// ignored` in Empty `catch` Blocks**: Never leave an intentionally empty `catch` block blank in non-test code; always place `// ignored` inside the block.
* **Source-Generated `[LoggerMessage]` in `<TypeName>.Logs.cs`**: Never call boxing `ILogger` extension methods directly; declare compile-time `[LoggerMessage]` partial methods in `<TypeName>.Logs.cs`.
* **Security First**: Use `CryptographicOperations.FixedTimeEquals` for token/secret comparisons, zero sensitive key material inside `finally` blocks, validate all wire boundaries, and fail closed.

## Performance & Span-First Design
* **Prefer Span-Based Operations**: Default to `Span<T>`, `ReadOnlySpan<T>`, `Memory<T>`, `ReadOnlyMemory<T>`, and `IBufferWriter<T>` for binary framing, hashing, key routing, and primitive encoding instead of intermediate string or array allocations.
* **Stack & Pooled Memory**: Use `stackalloc` for small bounded scratch buffers and pooled/rented owners (`SpanOwner<T>`, `MemoryOwner<T>`, `BufferWriter<T>`, `CoreShardedObjectPool<T>`) for larger or variable-sized buffers, always disposing owners deterministically.
* **Zero Reflection & NativeAOT Ready**: Keep library hot paths reflection-free, trim-safe (`IsAotCompatible = true`), and low-allocation. Avoid LINQ, boxing, and closure captures in hot execution paths.

## Beskar.Memory & Ecosystem Usage
* **Use `Beskar.Memory` for Low-Level Primitives**: Prefer `Beskar.Memory` (`BufferWriter<T>`, `ByteReader`, `ByteWriter`, `SpanOwner<T>`, `MemoryOwner<T>`, `CoreShardedObjectPool<T>`, `DisposableCoreShardedObjectPool<T>`, `Result<TSuccess, TError>`, `VoidResult<TError>`).
* **Isolate Internal-Only Source Generators from NuGet Consumers**: Always reference internal-only generator packages (such as `Beskar.Memory.Code.EnumGenerator`) with `PrivateAssets="analyzers;build;buildTransitive"` so build-only analyzers never leak to downstream NuGet consumers.

## Testing Guidelines
* **Framework**: Use `TUnit` on `Microsoft.Testing.Platform`.
* **Deterministic Tests**: Keep tests 100% deterministic using injected `TimeProvider` / fake clocks, fixed seeds, explicit barriers, and isolated resources rather than wall-clock timing assumptions.
* **Test Naming without Underscores**: Test method names must **not** contain underscores (`_`); use PascalCase.
* **Zero Comments in Tests**: Test files must not contain any inline, block, or XML comments.
