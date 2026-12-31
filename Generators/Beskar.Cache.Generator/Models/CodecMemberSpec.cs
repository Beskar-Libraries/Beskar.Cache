namespace Beskar.Cache.Generator.Models;

internal readonly record struct CodecMemberSpec(
   string Name,
   string FullTypeName,
   CodecWireKindSpec WireKind,
   CodecCollectionKindSpec CollectionKind,
   string ElementFullTypeName,
   bool IsNullable,
   bool IsValueType,
   bool IsEnum,
   bool IsTypeSafeId,
   bool ElementIsNullable,
   bool ElementIsValueType,
   bool ElementIsEnum,
   bool ElementIsTypeSafeId,
   string ElementInnerTypeName,
   bool SetViaConstructor,
   bool AlsoSetInInitializer,
   bool IsInitOrRequired,
   int MinElementWireBytes);
