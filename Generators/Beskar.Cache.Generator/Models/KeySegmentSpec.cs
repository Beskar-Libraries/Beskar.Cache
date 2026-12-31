namespace Beskar.Cache.Generator.Models;

internal readonly record struct KeySegmentSpec(
   bool IsPlaceholder,
   string Text,
   KeyPlaceholderKindSpec PlaceholderKind,
   bool IsHashTag,
   bool IsNullable);
