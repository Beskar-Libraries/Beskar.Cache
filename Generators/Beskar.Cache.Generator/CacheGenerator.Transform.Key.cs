using System.Text;
using Beskar.Cache.Generator.Helpers.Diagnostics;
using Beskar.Cache.Generator.Helpers.Memory;
using Beskar.Cache.Generator.Models;
using Microsoft.CodeAnalysis;

namespace Beskar.Cache.Generator;

public sealed partial class CacheGenerator
{
   private static MaybeSpec<CacheKeySpec> TransformCacheKey(
      GeneratorAttributeSyntaxContext context,
      CancellationToken ct)
   {
      ct.ThrowIfCancellationRequested();

      if (context.TargetSymbol is not INamedTypeSymbol typeSymbol)
      {
         return DiagnosticBuilder<CacheKeySpec>.CreateEmpty();
      }

      var typeLocation = context.TargetNode.GetLocation();

      if (HasFileLocalOrErrorContainer(typeSymbol) || !IsAccessibleToSiblingInternal(typeSymbol))
      {
         return DiagnosticBuilder<CacheKeySpec>.CreateSingle(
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
         return DiagnosticBuilder<CacheKeySpec>.CreateSingle(
            DiagUnsupportedTypeKind,
            typeLocation,
            typeSymbol.Name,
            "[CacheKey]");
      }

      if (!IsAllDeclarationsPartial(typeSymbol, ct))
      {
         return DiagnosticBuilder<CacheKeySpec>.CreateSingle(
            DiagNotPartial,
            typeLocation,
            typeSymbol.Name,
            "[CacheKey]");
      }

      if (context.Attributes.Length == 0)
      {
         return DiagnosticBuilder<CacheKeySpec>.CreateEmpty();
      }

      var attr = context.Attributes[0];
      var attrLocation = attr.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation() ?? typeLocation;

      if (attr.ConstructorArguments.Length < 2
         || attr.ConstructorArguments[0].Value is not string template
         || attr.ConstructorArguments[1].Value is not ITypeSymbol valueTypeSymbol)
      {
         return DiagnosticBuilder<CacheKeySpec>.CreateSingle(
            DiagInvalidTemplate,
            attrLocation,
            typeSymbol.Name,
            "Template string and value Type arguments are required.");
      }

      if (HasErrorType(valueTypeSymbol) || !IsAccessibleToSiblingInternal(valueTypeSymbol))
      {
         return DiagnosticBuilder<CacheKeySpec>.CreateSingle(
            DiagInaccessibleOrErrorType,
            attrLocation,
            valueTypeSymbol.Name);
      }

      using var diag = DiagnosticBuilder<CacheKeySpec>.Create(4);
      var hasError = false;

      if (string.IsNullOrWhiteSpace(template))
      {
         diag.Add(DiagInvalidTemplate, attrLocation, typeSymbol.Name, "Template cannot be empty or whitespace.");
         return diag.Build();
      }

      string? hashTag = null;
      var ttlSeconds = 0;
      long ttlMilliseconds = 0;
      var slidingSeconds = 0;
      long slidingMilliseconds = 0;
      ITypeSymbol? jsonContextType = null;
      ITypeSymbol? codecType = null;

      for (var i = 0; i < attr.NamedArguments.Length; i++)
      {
         var named = attr.NamedArguments[i];
         switch (named.Key)
         {
            case "HashTag":
               hashTag = named.Value.Value as string;
               break;
            case "TtlSeconds":
               ttlSeconds = named.Value.Value is int ts ? ts : 0;
               break;
            case "TtlMilliseconds":
               ttlMilliseconds = named.Value.Value is long tms ? tms : 0;
               break;
            case "SlidingSeconds":
               slidingSeconds = named.Value.Value is int ss ? ss : 0;
               break;
            case "SlidingMilliseconds":
               slidingMilliseconds = named.Value.Value is long sms ? sms : 0;
               break;
            case "JsonContext":
               jsonContextType = named.Value.Value as ITypeSymbol;
               break;
            case "Codec":
               codecType = named.Value.Value as ITypeSymbol;
               break;
         }
      }

      if (!TryComputeExpirationTicks(
         typeSymbol.Name,
         attrLocation,
         ttlSeconds,
         ttlMilliseconds,
         slidingSeconds,
         slidingMilliseconds,
         diag,
         out var ttlTicks,
         out var slidingTicks))
      {
         hasError = true;
      }

      if (!TryParseTemplateSegments(
         typeSymbol,
         template,
         hashTag,
         attrLocation,
         diag,
         ct,
         out var segments,
         out var extraNamespaces,
         out var hasPlaceholders))
      {
         hasError = true;
      }

      if (!TryResolveKeyValueStrategy(
         typeSymbol,
         valueTypeSymbol,
         jsonContextType,
         codecType,
         attrLocation,
         diag,
         ct,
         out var valueStrategy,
         out var isAtomicNumber,
         out var isSignedAtomicNumber,
         out var codecOrContextExpr))
      {
         hasError = true;
      }

      if (hasError)
      {
         return diag.Build();
      }

      var spec = new CacheKeySpec(
         Namespace: GetNamespaceName(typeSymbol),
         Accessibility: GetAccessibilityText(typeSymbol.DeclaredAccessibility),
         TypeKind: GetTypeKindSpec(typeSymbol),
         IsReadOnly: typeSymbol.IsReadOnly,
         TypeName: typeSymbol.Name,
         FullTypeName: GetFullTypeName(typeSymbol),
         HintName: BuildHintName(typeSymbol, "CacheKey"),
         ExtensionClassName: BuildSanitizedId(typeSymbol) + "CacheClientExtensions",
         IsPubliclyAccessible: IsTypePubliclyAccessible(typeSymbol) && IsTypePubliclyAccessible(valueTypeSymbol),
         ContainingTypes: ExtractContainingTypes(typeSymbol),
         Segments: segments,
         ExtraNamespaces: extraNamespaces,
         HasPlaceholders: hasPlaceholders,
         ValueFullTypeName: GetFullTypeName(valueTypeSymbol),
         ValueStrategy: valueStrategy,
         IsAtomicNumber: isAtomicNumber,
         IsSignedAtomicNumber: isSignedAtomicNumber,
         CodecOrContextExpression: codecOrContextExpr,
         TtlTicks: ttlTicks,
         SlidingTicks: slidingTicks);

      return diag.Build(spec);
   }

   private static bool TryComputeExpirationTicks(
      string typeName,
      Location location,
      int ttlSeconds,
      long ttlMilliseconds,
      int slidingSeconds,
      long slidingMilliseconds,
      DiagnosticBuilder<CacheKeySpec> diag,
      out long ttlTicks,
      out long slidingTicks)
   {
      ttlTicks = 0;
      slidingTicks = 0;

      if (ttlSeconds < 0 || ttlMilliseconds < 0 || slidingSeconds < 0 || slidingMilliseconds < 0)
      {
         diag.Add(DiagInvalidExpiration, location, typeName, "TTL and sliding durations cannot be negative.");
         return false;
      }

      if (ttlSeconds > 0 && ttlMilliseconds > 0)
      {
         diag.Add(DiagInvalidExpiration, location, typeName, "Specify either TtlSeconds or TtlMilliseconds, not both.");
         return false;
      }

      if (slidingSeconds > 0 && slidingMilliseconds > 0)
      {
         diag.Add(DiagInvalidExpiration, location, typeName, "Specify either SlidingSeconds or SlidingMilliseconds, not both.");
         return false;
      }

      try
      {
         ttlTicks = ttlSeconds > 0
            ? checked((long)ttlSeconds * TimeSpan.TicksPerSecond)
            : ttlMilliseconds > 0
               ? checked(ttlMilliseconds * TimeSpan.TicksPerMillisecond)
               : 0L;

         slidingTicks = slidingSeconds > 0
            ? checked((long)slidingSeconds * TimeSpan.TicksPerSecond)
            : slidingMilliseconds > 0
               ? checked(slidingMilliseconds * TimeSpan.TicksPerMillisecond)
               : 0L;
      }
      catch (OverflowException)
      {
         diag.Add(DiagInvalidExpiration, location, typeName, "Configured expiration overflows TimeSpan range.");
         return false;
      }

      return true;
   }

   private static bool TryParseTemplateSegments(
      INamedTypeSymbol typeSymbol,
      string template,
      string? hashTag,
      Location attrLocation,
      DiagnosticBuilder<CacheKeySpec> diag,
      CancellationToken ct,
      out SequenceArray<KeySegmentSpec> resultSegments,
      out SequenceArray<string> extraNamespaces,
      out bool hasPlaceholders)
   {
      resultSegments = new SequenceArray<KeySegmentSpec>([]);
      extraNamespaces = new SequenceArray<string>([]);
      hasPlaceholders = false;

      var members = CollectKeyMembers(typeSymbol, ct);
      var parsed = new List<KeySegmentSpec>(8);
      var usedMembers = new HashSet<string>(StringComparer.Ordinal);
      var extraNsSet = new HashSet<string>(StringComparer.Ordinal);
      var ownerNamespace = GetNamespaceName(typeSymbol);
      var hashTagMatched = string.IsNullOrEmpty(hashTag);
      var literal = new StringBuilder();
      var i = 0;

      while (i < template.Length)
      {
         var ch = template[i];
         if (ch == '{')
         {
            var closeIdx = template.IndexOf('}', i + 1);
            if (closeIdx < 0)
            {
               diag.Add(DiagInvalidTemplate, attrLocation, typeSymbol.Name, "Unclosed '{' placeholder brace.");
               return false;
            }

            var placeholderName = template.Substring(i + 1, closeIdx - i - 1);
            if (placeholderName.Length == 0 || placeholderName.IndexOf('{') >= 0)
            {
               diag.Add(DiagInvalidTemplate, attrLocation, typeSymbol.Name, "Empty or nested '{' inside placeholder.");
               return false;
            }

            if (literal.Length > 0)
            {
               parsed.Add(new KeySegmentSpec(false, literal.ToString(), default, false, false));
               literal.Clear();
            }

            if (!members.TryGetValue(placeholderName, out var memberInfo))
            {
               diag.Add(
                  DiagInvalidPlaceholder,
                  attrLocation,
                  typeSymbol.Name,
                  placeholderName,
                  "No accessible instance property or field with this name exists.");
               return false;
            }

            if (!TryClassifyKeyMemberType(memberInfo.Type, out var placeholderKind, out var isNullable, out var extraNamespace))
            {
               diag.Add(
                  DiagInvalidPlaceholder,
                  attrLocation,
                  typeSymbol.Name,
                  placeholderName,
                  $"Type '{memberInfo.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is not supported for key formatting.");
               return false;
            }

            if (extraNamespace.Length > 0 && !string.Equals(extraNamespace, ownerNamespace, StringComparison.Ordinal))
            {
               extraNsSet.Add(extraNamespace);
            }

            var isHashTag = !string.IsNullOrEmpty(hashTag) && string.Equals(placeholderName, hashTag, StringComparison.Ordinal);
            if (isHashTag)
            {
               hashTagMatched = true;
            }

            parsed.Add(new KeySegmentSpec(true, memberInfo.Name, placeholderKind, isHashTag, isNullable));
            usedMembers.Add(memberInfo.Name);
            hasPlaceholders = true;
            i = closeIdx + 1;
            continue;
         }

         if (ch == '}')
         {
            diag.Add(DiagInvalidTemplate, attrLocation, typeSymbol.Name, "Unexpected closing '}' brace without matching '{'.");
            return false;
         }

         literal.Append(ch);
         i++;
      }

      if (literal.Length > 0)
      {
         parsed.Add(new KeySegmentSpec(false, literal.ToString(), default, false, false));
      }

      if (!hashTagMatched && hashTag is not null)
      {
         diag.Add(DiagInvalidHashTag, attrLocation, typeSymbol.Name, hashTag);
         return false;
      }

      foreach (var kv in members)
      {
         if (!usedMembers.Contains(kv.Key))
         {
            diag.Add(DiagUnusedKeyMember, kv.Value.Location, typeSymbol.Name, kv.Key);
         }
      }

      resultSegments = new SequenceArray<KeySegmentSpec>(parsed.ToArray());
      if (extraNsSet.Count > 0)
      {
         var nsArray = new string[extraNsSet.Count];
         extraNsSet.CopyTo(nsArray);
         Array.Sort(nsArray, StringComparer.Ordinal);
         extraNamespaces = new SequenceArray<string>(nsArray);
      }

      return true;
   }

   private static Dictionary<string, (string Name, ITypeSymbol Type, Location? Location)> CollectKeyMembers(
      INamedTypeSymbol typeSymbol,
      CancellationToken ct)
   {
      var map = new Dictionary<string, (string, ITypeSymbol, Location?)>(StringComparer.Ordinal);
      var current = typeSymbol;

      while (current is not null && current.SpecialType != SpecialType.System_Object && current.SpecialType != SpecialType.System_ValueType)
      {
         ct.ThrowIfCancellationRequested();
         var members = current.GetMembers();

         for (var i = 0; i < members.Length; i++)
         {
            var m = members[i];
            if (m.IsStatic || m.IsImplicitlyDeclared)
            {
               continue;
            }

            if (m is IPropertySymbol prop)
            {
               if (prop.IsIndexer
                  || prop.GetMethod is null
                  || prop.GetMethod.DeclaredAccessibility == Accessibility.Private
                  || string.Equals(prop.Name, "EqualityContract", StringComparison.Ordinal)
                  || HasAttribute(prop, CacheIgnoreAttributeMetadata))
               {
                  continue;
               }

               if (!map.ContainsKey(prop.Name))
               {
                  map[prop.Name] = (prop.Name, prop.Type, prop.Locations.Length > 0 ? prop.Locations[0] : null);
               }
            }
            else if (m is IFieldSymbol field)
            {
               if (field.IsConst
                  || field.AssociatedSymbol is not null
                  || field.DeclaredAccessibility == Accessibility.Private
                  || HasAttribute(field, CacheIgnoreAttributeMetadata))
               {
                  continue;
               }

               if (!map.ContainsKey(field.Name))
               {
                  map[field.Name] = (field.Name, field.Type, field.Locations.Length > 0 ? field.Locations[0] : null);
               }
            }
         }

         current = current.BaseType;
      }

      return map;
   }

   private static bool TryClassifyKeyMemberType(
      ITypeSymbol type,
      out KeyPlaceholderKindSpec kind,
      out bool isNullable,
      out string extraNamespace)
   {
      isNullable = false;
      extraNamespace = string.Empty;
      var target = type;

      if (target is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableType)
      {
         isNullable = true;
         target = nullableType.TypeArguments[0];
      }
      else if (target.IsReferenceType && target.NullableAnnotation == NullableAnnotation.Annotated)
      {
         isNullable = true;
      }

      if (target.SpecialType == SpecialType.System_String)
      {
         kind = KeyPlaceholderKindSpec.String;
         return true;
      }

      if (target.TypeKind == TypeKind.Enum)
      {
         if (HasAttribute(target, FastEnumAttributeMetadata))
         {
            kind = KeyPlaceholderKindSpec.FastEnum;
            if (target is INamedTypeSymbol enumNamed)
            {
               extraNamespace = GetNamespaceName(enumNamed);
            }
         }
         else
         {
            kind = KeyPlaceholderKindSpec.Enum;
         }

         return true;
      }

      if (TryGetTypeSafeIdUnderlyingType(target, out var idUnderlying))
      {
         if (idUnderlying.SpecialType == SpecialType.System_String)
         {
            kind = KeyPlaceholderKindSpec.TypeSafeIdString;
            return true;
         }

         if (IsUtf8SpanFormattableKeyType(idUnderlying))
         {
            kind = KeyPlaceholderKindSpec.TypeSafeIdUtf8Formattable;
            return true;
         }

         kind = default;
         return false;
      }

      if (IsUtf8SpanFormattableKeyType(target))
      {
         kind = KeyPlaceholderKindSpec.Utf8Formattable;
         return true;
      }

      kind = default;
      return false;
   }

   private static bool IsUtf8SpanFormattableKeyType(ITypeSymbol type)
   {
      if (type.SpecialType is SpecialType.System_Boolean
         or SpecialType.System_Byte
         or SpecialType.System_SByte
         or SpecialType.System_Int16
         or SpecialType.System_UInt16
         or SpecialType.System_Int32
         or SpecialType.System_UInt32
         or SpecialType.System_Int64
         or SpecialType.System_UInt64
         or SpecialType.System_Single
         or SpecialType.System_Double
         or SpecialType.System_Decimal
         or SpecialType.System_Char
         or SpecialType.System_DateTime)
      {
         return true;
      }

      if (type is INamedTypeSymbol named)
      {
         var fullName = GetMetadataFullName(named);
         return fullName is "System.Guid"
            or "System.Int128"
            or "System.UInt128"
            or "System.Half"
            or "System.DateTimeOffset"
            or "System.DateOnly"
            or "System.TimeOnly"
            or "System.TimeSpan";
      }

      return false;
   }

   private static bool TryResolveKeyValueStrategy(
      INamedTypeSymbol keyType,
      ITypeSymbol valueType,
      ITypeSymbol? jsonContextType,
      ITypeSymbol? codecType,
      Location attrLocation,
      DiagnosticBuilder<CacheKeySpec> diag,
      CancellationToken ct,
      out KeyValueStrategySpec strategy,
      out bool isAtomicNumber,
      out bool isSignedAtomicNumber,
      out string codecOrContextExpr)
   {
      strategy = default;
      isAtomicNumber = false;
      isSignedAtomicNumber = false;
      codecOrContextExpr = string.Empty;

      if (codecType is not null)
      {
         if (codecType is not INamedTypeSymbol codecNamed
            || HasErrorType(codecNamed)
            || !IsAccessibleToSiblingInternal(codecNamed)
            || codecNamed.IsAbstract
            || codecNamed.IsGenericType
            || !ImplementsGenericInterface(codecNamed, CacheCodecInterfaceMetadata, valueType))
         {
            diag.Add(
               DiagInvalidCodecType,
               attrLocation,
               keyType.Name,
               codecType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
               valueType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
            return false;
         }

         if (TryFindStaticCodecInstance(codecNamed, valueType, out var instanceMemberName))
         {
            strategy = KeyValueStrategySpec.CustomCodecInstance;
            codecOrContextExpr = GetFullTypeName(codecNamed) + "." + EscapeIdentifier(instanceMemberName);
            return true;
         }

         if (HasAccessibleParameterlessCtorWithoutRequired(codecNamed))
         {
            strategy = KeyValueStrategySpec.CustomCodecNew;
            codecOrContextExpr = GetFullTypeName(codecNamed);
            return true;
         }

         diag.Add(
            DiagInvalidCodecType,
            attrLocation,
            keyType.Name,
            codecType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
            valueType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
         return false;
      }

      if (jsonContextType is not null)
      {
         if (jsonContextType is not INamedTypeSymbol ctxNamed
            || HasErrorType(ctxNamed)
            || !IsAccessibleToSiblingInternal(ctxNamed)
            || !DerivesFromMetadata(ctxNamed, JsonSerializerContextMetadata)
            || !TryFindJsonTypeInfoProperty(ctxNamed, valueType, ct, out var jsonPropName))
         {
            diag.Add(
               DiagInvalidJsonContext,
               attrLocation,
               keyType.Name,
               jsonContextType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
               valueType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
            return false;
         }

         strategy = KeyValueStrategySpec.JsonContext;
         codecOrContextExpr = GetFullTypeName(ctxNamed) + ".Default." + EscapeIdentifier(jsonPropName);
         return true;
      }

      if (valueType is INamedTypeSymbol namedValue && HasAttribute(namedValue, CacheCodecAttributeMetadata))
      {
         strategy = KeyValueStrategySpec.GeneratedCacheCodec;
         codecOrContextExpr = GetFullTypeName(namedValue) + ".CacheCodec";
         return true;
      }

      if (valueType is IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_Byte })
      {
         strategy = KeyValueStrategySpec.RawBytesArray;
         return true;
      }

      if (valueType is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } memNamed
         && memNamed.TypeArguments[0].SpecialType == SpecialType.System_Byte
         && string.Equals(GetMetadataFullName(memNamed.OriginalDefinition), "System.ReadOnlyMemory`1", StringComparison.Ordinal))
      {
         strategy = KeyValueStrategySpec.RawBytesMemory;
         return true;
      }

      if (valueType.SpecialType == SpecialType.System_String)
      {
         strategy = KeyValueStrategySpec.Utf8String;
         return true;
      }

      if (IsInlinePrimitiveValueType(valueType, out isAtomicNumber, out isSignedAtomicNumber))
      {
         strategy = KeyValueStrategySpec.InlinePrimitive;
         return true;
      }

      diag.Add(
         DiagMissingSerializer,
         attrLocation,
         keyType.Name,
         valueType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
      return false;
   }

   private static bool IsInlinePrimitiveValueType(
      ITypeSymbol type,
      out bool isAtomicNumber,
      out bool isSignedAtomicNumber)
   {
      isAtomicNumber = false;
      isSignedAtomicNumber = false;

      switch (type.SpecialType)
      {
         case SpecialType.System_Boolean:
         case SpecialType.System_Char:
         case SpecialType.System_DateTime:
            return true;

         case SpecialType.System_Byte:
         case SpecialType.System_UInt16:
         case SpecialType.System_UInt32:
         case SpecialType.System_UInt64:
            isAtomicNumber = true;
            return true;

         case SpecialType.System_SByte:
         case SpecialType.System_Int16:
         case SpecialType.System_Int32:
         case SpecialType.System_Int64:
         case SpecialType.System_Single:
         case SpecialType.System_Double:
         case SpecialType.System_Decimal:
            isAtomicNumber = true;
            isSignedAtomicNumber = true;
            return true;
      }

      if (type is INamedTypeSymbol named)
      {
         var fullName = GetMetadataFullName(named);
         switch (fullName)
         {
            case "System.UInt128":
               isAtomicNumber = true;
               return true;

            case "System.Int128":
            case "System.Half":
               isAtomicNumber = true;
               isSignedAtomicNumber = true;
               return true;

            case "System.DateTimeOffset":
            case "System.DateOnly":
            case "System.TimeOnly":
            case "System.TimeSpan":
            case "System.Guid":
               return true;
         }
      }

      return false;
   }

   private static bool TryFindStaticCodecInstance(
      INamedTypeSymbol codecType,
      ITypeSymbol valueType,
      out string memberName)
   {
      var members = codecType.GetMembers("Instance");
      for (var i = 0; i < members.Length; i++)
      {
         if (members[i] is IPropertySymbol { IsStatic: true, GetMethod: not null } prop
            && prop.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
            && IsCompatibleCodecMemberType(prop.Type, valueType))
         {
            memberName = prop.Name;
            return true;
         }

         if (members[i] is IFieldSymbol { IsStatic: true } field
            && field.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
            && IsCompatibleCodecMemberType(field.Type, valueType))
         {
            memberName = field.Name;
            return true;
         }
      }

      memberName = string.Empty;
      return false;
   }

   private static bool IsCompatibleCodecMemberType(ITypeSymbol memberType, ITypeSymbol valueType)
   {
      if (memberType is not INamedTypeSymbol named)
      {
         return false;
      }

      if (named.IsGenericType
         && named.TypeArguments.Length == 1
         && string.Equals(GetMetadataFullName(named.OriginalDefinition), CacheCodecInterfaceMetadata, StringComparison.Ordinal)
         && SymbolEqualityComparer.Default.Equals(
            named.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.None),
            valueType.WithNullableAnnotation(NullableAnnotation.None)))
      {
         return true;
      }

      return ImplementsGenericInterface(named, CacheCodecInterfaceMetadata, valueType);
   }

   private static bool HasAccessibleParameterlessCtorWithoutRequired(INamedTypeSymbol type)
   {
      var hasRequired = HasRequiredMembers(type);

      for (var i = 0; i < type.InstanceConstructors.Length; i++)
      {
         var ctor = type.InstanceConstructors[i];
         if (ctor.Parameters.Length == 0
            && ctor.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal)
         {
            if (!hasRequired || HasAttribute(ctor, SetsRequiredMembersAttributeMetadata))
            {
               return true;
            }
         }
      }

      return false;
   }

   private static bool TryFindJsonTypeInfoProperty(
      INamedTypeSymbol contextType,
      ITypeSymbol valueType,
      CancellationToken ct,
      out string propertyName)
   {
      var targetNoNull = valueType.WithNullableAnnotation(NullableAnnotation.None);

      var hasDefault = false;
      var defaultMembers = contextType.GetMembers("Default");
      for (var i = 0; i < defaultMembers.Length; i++)
      {
         if (defaultMembers[i] is IPropertySymbol { IsStatic: true, GetMethod: not null } dp
            && dp.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal)
         {
            hasDefault = true;
            break;
         }
      }

      if (hasDefault)
      {
         var members = contextType.GetMembers();
         for (var i = 0; i < members.Length; i++)
         {
            if (members[i] is IPropertySymbol { IsStatic: false, GetMethod: not null } prop
               && prop.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
               && prop.Type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } propType
               && string.Equals(GetMetadataFullName(propType.OriginalDefinition), JsonTypeInfoMetadata, StringComparison.Ordinal)
               && SymbolEqualityComparer.Default.Equals(
                  propType.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.None),
                  targetNoNull))
            {
               propertyName = prop.Name;
               return true;
            }
         }
      }

      if (IsAllDeclarationsPartial(contextType, ct))
      {
         var attrs = contextType.GetAttributes();
         for (var i = 0; i < attrs.Length; i++)
         {
            var attr = attrs[i];
            if (!IsAttributeClass(attr.AttributeClass, JsonSerializableAttributeMetadata))
            {
               continue;
            }

            if (attr.ConstructorArguments.Length == 0 || attr.ConstructorArguments[0].Value is not ITypeSymbol serializableType)
            {
               continue;
            }

            if (!SymbolEqualityComparer.Default.Equals(
               serializableType.WithNullableAnnotation(NullableAnnotation.None),
               targetNoNull))
            {
               continue;
            }

            for (var n = 0; n < attr.NamedArguments.Length; n++)
            {
               if (string.Equals(attr.NamedArguments[n].Key, "TypeInfoPropertyName", StringComparison.Ordinal)
                  && attr.NamedArguments[n].Value.Value is string customName
                  && customName.Length > 0)
               {
                  propertyName = customName;
                  return true;
               }
            }

            if (TryComputeDefaultJsonTypeInfoPropertyName(targetNoNull, out propertyName))
            {
               return true;
            }
         }
      }

      propertyName = string.Empty;
      return false;
   }

   private static bool TryComputeDefaultJsonTypeInfoPropertyName(ITypeSymbol type, out string propertyName)
   {
      if (type is INamedTypeSymbol { IsGenericType: false } named)
      {
         propertyName = named.Name;
         return true;
      }

      if (type is IArrayTypeSymbol { Rank: 1, ElementType: INamedTypeSymbol { IsGenericType: false } elem })
      {
         propertyName = elem.Name + "Array";
         return true;
      }

      propertyName = string.Empty;
      return false;
   }
}
