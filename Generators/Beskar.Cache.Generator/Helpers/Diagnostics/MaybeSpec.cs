using Beskar.Cache.Generator.Helpers.Memory;

namespace Beskar.Cache.Generator.Helpers.Diagnostics;

internal readonly record struct MaybeSpec<T>(
   bool HasValue,
   T Value,
   SequenceArray<DiagnosticSpec> Diagnostics);
