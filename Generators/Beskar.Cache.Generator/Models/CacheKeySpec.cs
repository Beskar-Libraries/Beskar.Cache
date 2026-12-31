using Beskar.Cache.Generator.Helpers.Memory;

namespace Beskar.Cache.Generator.Models;

internal readonly record struct CacheKeySpec(
   string Namespace,
   string Accessibility,
   TypeKindSpec TypeKind,
   bool IsReadOnly,
   string TypeName,
   string FullTypeName,
   string HintName,
   string ExtensionClassName,
   bool IsPubliclyAccessible,
   SequenceArray<ContainingTypeSpec> ContainingTypes,
   SequenceArray<KeySegmentSpec> Segments,
   SequenceArray<string> ExtraNamespaces,
   bool HasPlaceholders,
   string ValueFullTypeName,
   KeyValueStrategySpec ValueStrategy,
   bool IsAtomicNumber,
   bool IsSignedAtomicNumber,
   string CodecOrContextExpression,
   long TtlTicks,
   long SlidingTicks);
