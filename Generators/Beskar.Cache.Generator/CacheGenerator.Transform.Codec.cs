using Beskar.Cache.Generator.Helpers.Diagnostics;
using Beskar.Cache.Generator.Helpers.Memory;
using Beskar.Cache.Generator.Models;
using Microsoft.CodeAnalysis;

namespace Beskar.Cache.Generator;

public sealed partial class CacheGenerator
{
   private static MaybeSpec<CacheCodecSpec> TransformCacheCodec(
      GeneratorAttributeSyntaxContext context,
      CancellationToken ct)
   {
      ct.ThrowIfCancellationRequested();

      if (context.TargetSymbol is not INamedTypeSymbol typeSymbol)
      {
         return DiagnosticBuilder<CacheCodecSpec>.CreateEmpty();
      }

      var typeLocation = context.TargetNode.GetLocation();

      if (HasFileLocalOrErrorContainer(typeSymbol))
      {
         return DiagnosticBuilder<CacheCodecSpec>.CreateSingle(
            DiagInaccessibleOrErrorType,
            typeLocation,
            typeSymbol.Name);
      }

      if (typeSymbol.IsStatic
         || typeSymbol.IsRefLikeType
         || typeSymbol.IsAbstract
         || typeSymbol.TypeKind is not (TypeKind.Class or TypeKind.Struct)
         || IsOpenOrGenericContainer(typeSymbol))
      {
         return DiagnosticBuilder<CacheCodecSpec>.CreateSingle(
            DiagUnsupportedTypeKind,
            typeLocation,
            typeSymbol.Name,
            "[CacheCodec]");
      }

      if (!IsAllDeclarationsPartial(typeSymbol, ct))
      {
         return DiagnosticBuilder<CacheCodecSpec>.CreateSingle(
            DiagNotPartial,
            typeLocation,
            typeSymbol.Name,
            "[CacheCodec]");
      }

      if (context.Attributes.Length == 0)
      {
         return DiagnosticBuilder<CacheCodecSpec>.CreateEmpty();
      }

      var attr = context.Attributes[0];
      var attrLocation = attr.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? typeLocation;

      byte version = 1;
      for (var i = 0; i < attr.NamedArguments.Length; i++)
      {
         if (string.Equals(attr.NamedArguments[i].Key, "Version", StringComparison.Ordinal)
            && attr.NamedArguments[i].Value.Value is byte v)
         {
            version = v;
         }
      }

      using var diag = DiagnosticBuilder<CacheCodecSpec>.Create(4);

      if (version == 0)
      {
         diag.Add(DiagUnsupportedCodecMember, attrLocation, typeSymbol.Name, "Version", "Version must be between 1 and 255.");
         return diag.Build();
      }

      var rawProps = CollectCodecProperties(typeSymbol, ct);
      var visitedGraph = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default) { typeSymbol };

      if (!CheckNoCycles(typeSymbol, rawProps, visitedGraph, typeLocation, diag, ct))
      {
         return diag.Build();
      }

      var memberSpecs = new List<CodecMemberSpec>(rawProps.Count);
      var hasError = false;

      for (var i = 0; i < rawProps.Count; i++)
      {
         ct.ThrowIfCancellationRequested();
         var prop = rawProps[i];
         var propLoc = prop.Locations.Length > 0 ? prop.Locations[0] : typeLocation;

         if (HasErrorType(prop.Type))
         {
            diag.Add(DiagInaccessibleOrErrorType, propLoc, prop.Name);
            hasError = true;
            continue;
         }

         if (!TryMapCodecMember(prop, ct, out var memberSpec, out var reason))
         {
            diag.Add(DiagUnsupportedCodecMember, propLoc, typeSymbol.Name, prop.Name, reason);
            hasError = true;
            continue;
         }

         memberSpecs.Add(memberSpec);
      }

      if (hasError)
      {
         return diag.Build();
      }

      if (!TryResolveCodecConstruction(typeSymbol, rawProps, memberSpecs, typeLocation, diag, out var ctorArgs))
      {
         return diag.Build();
      }

      var spec = new CacheCodecSpec(
         Namespace: GetNamespaceName(typeSymbol),
         Accessibility: GetAccessibilityText(typeSymbol.DeclaredAccessibility),
         TypeKind: GetTypeKindSpec(typeSymbol),
         IsReadOnly: typeSymbol.IsReadOnly,
         TypeName: typeSymbol.Name,
         FullTypeName: GetFullTypeName(typeSymbol),
         HintName: BuildHintName(typeSymbol, "CacheCodec"),
         IsValueType: typeSymbol.IsValueType,
         Version: version,
         ContainingTypes: ExtractContainingTypes(typeSymbol),
         Members: new SequenceArray<CodecMemberSpec>(memberSpecs.ToArray()),
         ConstructorArgs: ctorArgs);

      return diag.Build(spec);
   }

   private static List<IPropertySymbol> CollectCodecProperties(INamedTypeSymbol typeSymbol, CancellationToken ct)
   {
      var hierarchy = new List<INamedTypeSymbol>(4);
      var current = typeSymbol;

      while (current is not null && current.SpecialType != SpecialType.System_Object && current.SpecialType != SpecialType.System_ValueType)
      {
         hierarchy.Add(current);
         current = current.BaseType;
      }

      var mostDerivedByName = new Dictionary<string, IPropertySymbol>(StringComparer.Ordinal);
      for (var h = 0; h < hierarchy.Count; h++)
      {
         ct.ThrowIfCancellationRequested();
         var members = hierarchy[h].GetMembers();

         for (var i = 0; i < members.Length; i++)
         {
            if (members[i] is not IPropertySymbol prop
               || prop.IsStatic
               || prop.IsIndexer
               || prop.IsImplicitlyDeclared
               || string.Equals(prop.Name, "EqualityContract", StringComparison.Ordinal))
            {
               continue;
            }

            if (!mostDerivedByName.ContainsKey(prop.Name))
            {
               mostDerivedByName[prop.Name] = prop;
            }
         }
      }

      hierarchy.Reverse();

      var result = new List<IPropertySymbol>(12);
      var seenNames = new HashSet<string>(StringComparer.Ordinal);

      for (var h = 0; h < hierarchy.Count; h++)
      {
         ct.ThrowIfCancellationRequested();
         var members = hierarchy[h].GetMembers();

         for (var i = 0; i < members.Length; i++)
         {
            if (members[i] is not IPropertySymbol declaredProp
               || declaredProp.IsStatic
               || declaredProp.IsIndexer
               || declaredProp.IsImplicitlyDeclared
               || string.Equals(declaredProp.Name, "EqualityContract", StringComparison.Ordinal))
            {
               continue;
            }

            if (!seenNames.Add(declaredProp.Name))
            {
               continue;
            }

            if (!mostDerivedByName.TryGetValue(declaredProp.Name, out var prop))
            {
               continue;
            }

            if (prop.GetMethod is null
               || prop.GetMethod.DeclaredAccessibility == Accessibility.Private
               || HasAttribute(prop, CacheIgnoreAttributeMetadata))
            {
               continue;
            }

            if (prop.SetMethod is null && !IsConstructorParameterProperty(typeSymbol, prop.Name))
            {
               continue;
            }

            result.Add(prop);
         }
      }

      return result;
   }

   private static bool IsConstructorParameterProperty(INamedTypeSymbol typeSymbol, string propertyName)
   {
      for (var i = 0; i < typeSymbol.InstanceConstructors.Length; i++)
      {
         var ctor = typeSymbol.InstanceConstructors[i];
         if (ctor.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
         {
            continue;
         }

         for (var p = 0; p < ctor.Parameters.Length; p++)
         {
            if (string.Equals(ctor.Parameters[p].Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
               return true;
            }
         }
      }

      return false;
   }

   private static bool CheckNoCycles(
      INamedTypeSymbol rootType,
      List<IPropertySymbol> props,
      HashSet<ITypeSymbol> visiting,
      Location location,
      DiagnosticBuilder<CacheCodecSpec> diag,
      CancellationToken ct)
   {
      for (var i = 0; i < props.Count; i++)
      {
         ct.ThrowIfCancellationRequested();
         var nested = UnwrapToNestedCodecType(props[i].Type);
         if (nested is null)
         {
            continue;
         }

         if (!visiting.Add(nested))
         {
            diag.Add(DiagCyclicCodecGraph, location, rootType.Name, nested.Name);
            return false;
         }

         var nestedProps = CollectCodecProperties(nested, ct);
         if (!CheckNoCycles(rootType, nestedProps, visiting, location, diag, ct))
         {
            return false;
         }

         visiting.Remove(nested);
      }

      return true;
   }

   private static INamedTypeSymbol? UnwrapToNestedCodecType(ITypeSymbol type)
   {
      var current = type.WithNullableAnnotation(NullableAnnotation.None);

      if (current is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
      {
         current = nullable.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.None);
      }

      if (current is IArrayTypeSymbol arr)
      {
         current = arr.ElementType.WithNullableAnnotation(NullableAnnotation.None);
      }
      else if (current is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } gen
         && GetMetadataFullName(gen.OriginalDefinition) is "System.Collections.Generic.List`1" or "System.Collections.Generic.IReadOnlyList`1")
      {
         current = gen.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.None);
      }

      if (current is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } innerNull)
      {
         current = innerNull.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.None);
      }

      if (current is INamedTypeSymbol named && HasAttribute(named, CacheCodecAttributeMetadata))
      {
         return named;
      }

      return null;
   }

   private static bool TryMapCodecMember(
      IPropertySymbol prop,
      CancellationToken ct,
      out CodecMemberSpec spec,
      out string failureReason)
   {
      spec = default;
      failureReason = string.Empty;

      var type = prop.Type;
      var isNullable = type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated;
      var nonNullType = type.WithNullableAnnotation(NullableAnnotation.None);

      if (nonNullType is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte })
      {
         spec = new CodecMemberSpec(
            prop.Name,
            "byte[]",
            CodecWireKindSpec.ByteArray,
            CodecCollectionKindSpec.None,
            string.Empty,
            isNullable,
            IsValueType: false,
            IsEnum: false,
            IsTypeSafeId: false,
            ElementIsNullable: false,
            ElementIsValueType: false,
            ElementIsEnum: false,
            ElementIsTypeSafeId: false,
            ElementInnerTypeName: string.Empty,
            SetViaConstructor: false,
            AlsoSetInInitializer: false,
            IsInitOrRequired: prop.IsRequired || (prop.SetMethod?.IsInitOnly ?? false),
            MinElementWireBytes: 0);
         return true;
      }

      if (TryUnwrapCollection(nonNullType, out var collectionKind, out var elementType))
      {
         var elemNullable = elementType.IsReferenceType && elementType.NullableAnnotation == NullableAnnotation.Annotated;
         var elemTarget = elementType.WithNullableAnnotation(NullableAnnotation.None);

         if (elemTarget is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } elemNullableT)
         {
            elemNullable = true;
            elemTarget = elemNullableT.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.None);
         }

         if (!TryClassifyScalarWireType(
            elemTarget,
            out var elemWireKind,
            out var elemIsEnum,
            out var elemIsTypeSafeId,
            out var elemInnerTypeName))
         {
            failureReason = $"Collection element type '{elementType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is not supported.";
            return false;
         }

         var minElemWireBytes = ComputeMinElementWireBytes(
            elemTarget,
            elemWireKind,
            elemNullable,
            elemTarget.IsValueType,
            elemIsTypeSafeId,
            ct);

         spec = new CodecMemberSpec(
            prop.Name,
            GetFullTypeName(nonNullType),
            elemWireKind,
            collectionKind,
            GetFullTypeName(elemTarget),
            isNullable,
            IsValueType: false,
            IsEnum: false,
            IsTypeSafeId: false,
            ElementIsNullable: elemNullable,
            ElementIsValueType: elemTarget.IsValueType,
            ElementIsEnum: elemIsEnum,
            ElementIsTypeSafeId: elemIsTypeSafeId,
            ElementInnerTypeName: elemInnerTypeName,
            SetViaConstructor: false,
            AlsoSetInInitializer: false,
            IsInitOrRequired: prop.IsRequired || (prop.SetMethod?.IsInitOnly ?? false),
            MinElementWireBytes: minElemWireBytes);
         return true;
      }

      var scalarTarget = nonNullType;
      if (scalarTarget is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableScalar)
      {
         isNullable = true;
         scalarTarget = nullableScalar.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.None);
      }

      if (!TryClassifyScalarWireType(
         scalarTarget,
         out var wireKind,
         out var isEnum,
         out var isTypeSafeId,
         out var innerTypeName))
      {
         failureReason = $"Property type '{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is not supported (use primitives, string, byte[], enums, [TypeSafeId], arrays/List/IReadOnlyList, or nested [CacheCodec] types).";
         return false;
      }

      spec = new CodecMemberSpec(
         prop.Name,
         GetFullTypeName(scalarTarget),
         wireKind,
         CodecCollectionKindSpec.None,
         innerTypeName,
         isNullable,
         IsValueType: scalarTarget.IsValueType,
         IsEnum: isEnum,
         IsTypeSafeId: isTypeSafeId,
         ElementIsNullable: false,
         ElementIsValueType: false,
         ElementIsEnum: false,
         ElementIsTypeSafeId: false,
         ElementInnerTypeName: string.Empty,
         SetViaConstructor: false,
         AlsoSetInInitializer: false,
         IsInitOrRequired: prop.IsRequired || (prop.SetMethod?.IsInitOnly ?? false),
         MinElementWireBytes: 0);
      return true;
   }

   private static int ComputeMinElementWireBytes(
      ITypeSymbol elementTarget,
      CodecWireKindSpec wireKind,
      bool isNullable,
      bool isValueType,
      bool isTypeSafeId,
      CancellationToken ct)
   {
      if (wireKind == CodecWireKindSpec.String && !isTypeSafeId)
      {
         return 4;
      }

      if (wireKind == CodecWireKindSpec.ByteArray)
      {
         return 4;
      }

      if (wireKind == CodecWireKindSpec.NestedCodec)
      {
         if (isNullable || !isValueType)
         {
            return 1;
         }

         if (elementTarget is INamedTypeSymbol nestedNamed)
         {
            return ComputeNestedStructMinWireBytes(nestedNamed, ct);
         }

         return 0;
      }

      if (isNullable)
      {
         return 1;
      }

      var prefix = isTypeSafeId && !isValueType ? 1 : 0;
      return prefix + GetPrimitiveMinWireBytes(wireKind);
   }

   private static int ComputeNestedStructMinWireBytes(INamedTypeSymbol structSymbol, CancellationToken ct)
   {
      var props = CollectCodecProperties(structSymbol, ct);
      var total = 0;

      for (var i = 0; i < props.Count; i++)
      {
         ct.ThrowIfCancellationRequested();
         var prop = props[i];
         var type = prop.Type;
         var isNullable = type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated;
         var nonNullType = type.WithNullableAnnotation(NullableAnnotation.None);

         int memberMin;
         if (nonNullType is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte }
            || TryUnwrapCollection(nonNullType, out _, out _))
         {
            memberMin = 4;
         }
         else
         {
            var scalarTarget = nonNullType;
            if (scalarTarget is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableScalar)
            {
               isNullable = true;
               scalarTarget = nullableScalar.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.None);
            }

            if (!TryClassifyScalarWireType(scalarTarget, out var wireKind, out _, out var isTypeSafeId, out _))
            {
               continue;
            }

            memberMin = ComputeMinElementWireBytes(scalarTarget, wireKind, isNullable, scalarTarget.IsValueType, isTypeSafeId, ct);
         }

         if (total > int.MaxValue - memberMin)
         {
            return int.MaxValue;
         }

         total += memberMin;
      }

      return total;
   }

   private static int GetPrimitiveMinWireBytes(CodecWireKindSpec kind)
   {
      return kind switch
      {
         CodecWireKindSpec.Bool or CodecWireKindSpec.Byte or CodecWireKindSpec.SByte => 1,
         CodecWireKindSpec.Int16 or CodecWireKindSpec.UInt16 or CodecWireKindSpec.Char or CodecWireKindSpec.Half => 2,
         CodecWireKindSpec.Int32 or CodecWireKindSpec.UInt32 or CodecWireKindSpec.Single or CodecWireKindSpec.DateOnly
            or CodecWireKindSpec.String or CodecWireKindSpec.ByteArray => 4,
         CodecWireKindSpec.Int64 or CodecWireKindSpec.UInt64 or CodecWireKindSpec.Double or CodecWireKindSpec.DateTime
            or CodecWireKindSpec.TimeOnly or CodecWireKindSpec.TimeSpan => 8,
         CodecWireKindSpec.DateTimeOffset => 10,
         CodecWireKindSpec.Int128 or CodecWireKindSpec.UInt128 or CodecWireKindSpec.Decimal or CodecWireKindSpec.Guid => 16,
         _ => 0
      };
   }

   private static bool TryUnwrapCollection(
      ITypeSymbol type,
      out CodecCollectionKindSpec collectionKind,
      out ITypeSymbol elementType)
   {
      if (type is IArrayTypeSymbol { Rank: 1 } arr)
      {
         collectionKind = CodecCollectionKindSpec.Array;
         elementType = arr.ElementType;
         return true;
      }

      if (type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } gen)
      {
         var meta = GetMetadataFullName(gen.OriginalDefinition);
         if (string.Equals(meta, "System.Collections.Generic.List`1", StringComparison.Ordinal))
         {
            collectionKind = CodecCollectionKindSpec.List;
            elementType = gen.TypeArguments[0];
            return true;
         }

         if (string.Equals(meta, "System.Collections.Generic.IReadOnlyList`1", StringComparison.Ordinal))
         {
            collectionKind = CodecCollectionKindSpec.ReadOnlyList;
            elementType = gen.TypeArguments[0];
            return true;
         }
      }

      collectionKind = CodecCollectionKindSpec.None;
      elementType = null!;
      return false;
   }

   private static bool TryClassifyScalarWireType(
      ITypeSymbol type,
      out CodecWireKindSpec wireKind,
      out bool isEnum,
      out bool isTypeSafeId,
      out string innerTypeName)
   {
      isEnum = false;
      isTypeSafeId = false;
      innerTypeName = string.Empty;

      if (type.TypeKind == TypeKind.Enum && type is INamedTypeSymbol enumNamed && enumNamed.EnumUnderlyingType is { } underlyingEnum)
      {
         if (TryMapPrimitiveWireKind(underlyingEnum, out wireKind))
         {
            isEnum = true;
            innerTypeName = GetFullTypeName(underlyingEnum);
            return true;
         }

         wireKind = default;
         return false;
      }

      if (TryGetTypeSafeIdUnderlyingType(type, out var idUnderlying))
      {
         if (idUnderlying.SpecialType == SpecialType.System_String)
         {
            wireKind = CodecWireKindSpec.String;
            isTypeSafeId = true;
            innerTypeName = "string";
            return true;
         }

         if (TryMapPrimitiveWireKind(idUnderlying, out wireKind))
         {
            isTypeSafeId = true;
            innerTypeName = GetFullTypeName(idUnderlying);
            return true;
         }

         wireKind = default;
         return false;
      }

      if (type.SpecialType == SpecialType.System_String)
      {
         wireKind = CodecWireKindSpec.String;
         return true;
      }

      if (type is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte })
      {
         wireKind = CodecWireKindSpec.ByteArray;
         return true;
      }

      if (TryMapPrimitiveWireKind(type, out wireKind))
      {
         return true;
      }

      if (type is INamedTypeSymbol named && HasAttribute(named, CacheCodecAttributeMetadata))
      {
         wireKind = CodecWireKindSpec.NestedCodec;
         innerTypeName = GetFullTypeName(named);
         return true;
      }

      wireKind = default;
      return false;
   }

   private static bool TryMapPrimitiveWireKind(ITypeSymbol type, out CodecWireKindSpec wireKind)
   {
      switch (type.SpecialType)
      {
         case SpecialType.System_Boolean:
            wireKind = CodecWireKindSpec.Bool;
            return true;
         case SpecialType.System_Byte:
            wireKind = CodecWireKindSpec.Byte;
            return true;
         case SpecialType.System_SByte:
            wireKind = CodecWireKindSpec.SByte;
            return true;
         case SpecialType.System_Int16:
            wireKind = CodecWireKindSpec.Int16;
            return true;
         case SpecialType.System_UInt16:
            wireKind = CodecWireKindSpec.UInt16;
            return true;
         case SpecialType.System_Int32:
            wireKind = CodecWireKindSpec.Int32;
            return true;
         case SpecialType.System_UInt32:
            wireKind = CodecWireKindSpec.UInt32;
            return true;
         case SpecialType.System_Int64:
            wireKind = CodecWireKindSpec.Int64;
            return true;
         case SpecialType.System_UInt64:
            wireKind = CodecWireKindSpec.UInt64;
            return true;
         case SpecialType.System_Single:
            wireKind = CodecWireKindSpec.Single;
            return true;
         case SpecialType.System_Double:
            wireKind = CodecWireKindSpec.Double;
            return true;
         case SpecialType.System_Decimal:
            wireKind = CodecWireKindSpec.Decimal;
            return true;
         case SpecialType.System_Char:
            wireKind = CodecWireKindSpec.Char;
            return true;
         case SpecialType.System_DateTime:
            wireKind = CodecWireKindSpec.DateTime;
            return true;
      }

      if (type is INamedTypeSymbol named)
      {
         switch (GetMetadataFullName(named))
         {
            case "System.Int128":
               wireKind = CodecWireKindSpec.Int128;
               return true;
            case "System.UInt128":
               wireKind = CodecWireKindSpec.UInt128;
               return true;
            case "System.Half":
               wireKind = CodecWireKindSpec.Half;
               return true;
            case "System.DateTimeOffset":
               wireKind = CodecWireKindSpec.DateTimeOffset;
               return true;
            case "System.DateOnly":
               wireKind = CodecWireKindSpec.DateOnly;
               return true;
            case "System.TimeOnly":
               wireKind = CodecWireKindSpec.TimeOnly;
               return true;
            case "System.TimeSpan":
               wireKind = CodecWireKindSpec.TimeSpan;
               return true;
            case "System.Guid":
               wireKind = CodecWireKindSpec.Guid;
               return true;
         }
      }

      wireKind = default;
      return false;
   }

   private static bool TryResolveCodecConstruction(
      INamedTypeSymbol typeSymbol,
      List<IPropertySymbol> rawProps,
      List<CodecMemberSpec> memberSpecs,
      Location location,
      DiagnosticBuilder<CacheCodecSpec> diag,
      out SequenceArray<CodecCtorArgSpec> resolvedArgs)
   {
      resolvedArgs = new SequenceArray<CodecCtorArgSpec>([]);

      var propIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
      var propIndexExact = new Dictionary<string, int>(StringComparer.Ordinal);
      for (var i = 0; i < rawProps.Count; i++)
      {
         propIndexByName[rawProps[i].Name] = i;
         propIndexExact[rawProps[i].Name] = i;
      }

      var requiredMemberNames = CollectRequiredMemberNames(typeSymbol);
      IMethodSymbol? bestCtor = null;
      List<CodecCtorArgSpec>? bestArgs = null;
      HashSet<int>? bestAlsoInit = null;
      var bestMatchedCount = -1;

      for (var i = 0; i < typeSymbol.InstanceConstructors.Length; i++)
      {
         var ctor = typeSymbol.InstanceConstructors[i];
         if (ctor.IsImplicitlyDeclared && ctor.Parameters.Length == 1 && SymbolEqualityComparer.Default.Equals(ctor.Parameters[0].Type, typeSymbol))
         {
            continue;
         }

         if (ctor.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
         {
            continue;
         }

         var args = new List<CodecCtorArgSpec>(ctor.Parameters.Length);
         var matchedSet = new HashSet<int>();
         var allParamsValid = true;

         for (var p = 0; p < ctor.Parameters.Length; p++)
         {
            var param = ctor.Parameters[p];
            if (param.RefKind is RefKind.Ref or RefKind.Out
               || !propIndexByName.TryGetValue(param.Name, out var memberIdx)
               || !SymbolEqualityComparer.Default.Equals(
                  param.Type.WithNullableAnnotation(NullableAnnotation.None),
                  rawProps[memberIdx].Type.WithNullableAnnotation(NullableAnnotation.None)))
            {
               allParamsValid = false;
               break;
            }

            args.Add(new CodecCtorArgSpec(param.Name, memberIdx));
            matchedSet.Add(memberIdx);
         }

         if (!allParamsValid)
         {
            continue;
         }

         var allRemainingWritable = true;
         for (var m = 0; m < rawProps.Count; m++)
         {
            if (matchedSet.Contains(m))
            {
               continue;
            }

            if (!IsSetterAccessibleInsideContainingType(rawProps[m], typeSymbol))
            {
               allRemainingWritable = false;
               break;
            }
         }

         if (!allRemainingWritable)
         {
            continue;
         }

         var alsoInit = new HashSet<int>();
         var setsRequired = HasAttribute(ctor, SetsRequiredMembersAttributeMetadata);
         if (!setsRequired && requiredMemberNames.Count > 0)
         {
            var allRequiredSatisfied = true;
            foreach (var reqName in requiredMemberNames)
            {
               if (!propIndexExact.TryGetValue(reqName, out var reqIdx)
                  || !IsSetterAccessibleInsideContainingType(rawProps[reqIdx], typeSymbol))
               {
                  allRequiredSatisfied = false;
                  break;
               }

               if (matchedSet.Contains(reqIdx))
               {
                  alsoInit.Add(reqIdx);
               }
            }

            if (!allRequiredSatisfied)
            {
               continue;
            }
         }

         if (ctor.Parameters.Length > bestMatchedCount)
         {
            bestMatchedCount = ctor.Parameters.Length;
            bestCtor = ctor;
            bestArgs = args;
            bestAlsoInit = alsoInit;
         }
      }

      if (bestCtor is null || bestArgs is null)
      {
         diag.Add(
            DiagUnconstructibleCodecType,
            location,
            typeSymbol.Name,
            "Ensure the type has an accessible parameterless or matching parameterized constructor and writable/init setters for remaining and required properties.");
         return false;
      }

      for (var i = 0; i < bestArgs.Count; i++)
      {
         var idx = bestArgs[i].MemberIndex;
         var alsoInInit = bestAlsoInit is not null && bestAlsoInit.Contains(idx);
         memberSpecs[idx] = memberSpecs[idx] with
         {
            SetViaConstructor = true,
            AlsoSetInInitializer = alsoInInit
         };
      }

      resolvedArgs = new SequenceArray<CodecCtorArgSpec>(bestArgs.ToArray());
      return true;
   }

   private static bool IsSetterAccessibleInsideContainingType(IPropertySymbol prop, INamedTypeSymbol targetType)
   {
      var setMethod = prop.SetMethod;
      if (setMethod is null)
      {
         return false;
      }

      if (setMethod.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal)
      {
         return true;
      }

      if (setMethod.DeclaredAccessibility is Accessibility.Protected or Accessibility.ProtectedAndInternal)
      {
         return true;
      }

      return SymbolEqualityComparer.Default.Equals(prop.ContainingType, targetType);
   }

   private static HashSet<string> CollectRequiredMemberNames(INamedTypeSymbol typeSymbol)
   {
      var result = new HashSet<string>(StringComparer.Ordinal);
      var current = typeSymbol;

      while (current is not null && current.SpecialType != SpecialType.System_Object && current.SpecialType != SpecialType.System_ValueType)
      {
         var members = current.GetMembers();
         for (var i = 0; i < members.Length; i++)
         {
            if (members[i] is IPropertySymbol { IsRequired: true } reqProp)
            {
               result.Add(reqProp.Name);
            }
            else if (members[i] is IFieldSymbol { IsRequired: true } reqField)
            {
               result.Add(reqField.Name);
            }
         }

         current = current.BaseType;
      }

      return result;
   }
}
