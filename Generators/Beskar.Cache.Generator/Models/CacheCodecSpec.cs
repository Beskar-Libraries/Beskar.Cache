using Beskar.Cache.Generator.Helpers.Memory;

namespace Beskar.Cache.Generator.Models;

internal readonly record struct CacheCodecSpec(
   string Namespace,
   string Accessibility,
   TypeKindSpec TypeKind,
   bool IsReadOnly,
   string TypeName,
   string FullTypeName,
   string HintName,
   bool IsValueType,
   byte Version,
   SequenceArray<ContainingTypeSpec> ContainingTypes,
   SequenceArray<CodecMemberSpec> Members,
   SequenceArray<CodecCtorArgSpec> ConstructorArgs);
