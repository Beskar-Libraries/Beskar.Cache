using Beskar.Cache.Generator.Helpers.Memory;

namespace Beskar.Cache.Generator.Helpers.Diagnostics;

internal readonly record struct DiagnosticSpec(
   string DiagnosticId,
   SequenceArray<string> Arguments,
   LocationSpec? Location = null,
   string? DeduplicationKey = null);
