namespace Beskar.Cache.Generator.Models;

internal readonly record struct ContainingTypeSpec(
   string Accessibility,
   TypeKindSpec TypeKind,
   string Name,
   bool IsReadOnly);
