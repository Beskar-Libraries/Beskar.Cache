using System.Text;
using Beskar.Cache.Generator.Helpers.Memory;
using Beskar.Cache.Generator.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Beskar.Cache.Generator;

/// <summary>
/// Incremental Roslyn source generator emitting strongly-typed cache key formatters, slot routers,
/// C# 14 <c>ICacheClient</c> extensions, and zero-reflection binary <c>ICacheCodec&lt;T&gt;</c> implementations.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed partial class CacheGenerator : IIncrementalGenerator
{
   /// <summary>Name emitted in generated code headers.</summary>
   public const string GeneratorName = "Beskar.Cache.Generator";

   /// <summary>Version emitted in generated code headers.</summary>
   public const string GeneratorVersion = "11.0.0";

   private static readonly SymbolDisplayFormat FullyQualifiedFormat = SymbolDisplayFormat.FullyQualifiedFormat
      .WithMiscellaneousOptions(
         SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
         | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

   /// <inheritdoc />
   public void Initialize(IncrementalGeneratorInitializationContext context)
   {
      var codecCandidates = context.SyntaxProvider
         .ForAttributeWithMetadataName(
            fullyQualifiedMetadataName: CacheCodecAttributeMetadata,
            predicate: static (node, _) => node is TypeDeclarationSyntax,
            transform: static (ctx, ct) => TransformCacheCodec(ctx, ct))
         .WithTrackingName("CacheCodecTransform");

      var codecModels = codecCandidates
         .Where(static maybe => maybe.HasValue)
         .Select(static (maybe, _) => maybe.Value)
         .WithTrackingName("CacheCodecModel");

      var codecDiagnostics = codecCandidates
         .Where(static maybe => maybe.Diagnostics.Length > 0)
         .Select(static (maybe, _) => maybe.Diagnostics)
         .WithTrackingName("CacheCodecDiagnostics");

      context.RegisterSourceOutput(codecModels, static (spc, spec) => RenderCacheCodec(spc, in spec));
      context.RegisterSourceOutput(codecDiagnostics, static (spc, diagnostics) => RenderDiagnostics(spc, diagnostics));

      var keyCandidates = context.SyntaxProvider
         .ForAttributeWithMetadataName(
            fullyQualifiedMetadataName: CacheKeyAttributeMetadata,
            predicate: static (node, _) => node is TypeDeclarationSyntax,
            transform: static (ctx, ct) => TransformCacheKey(ctx, ct))
         .WithTrackingName("CacheKeyTransform");

      var keyModels = keyCandidates
         .Where(static maybe => maybe.HasValue)
         .Select(static (maybe, _) => maybe.Value)
         .WithTrackingName("CacheKeyModel");

      var keyDiagnostics = keyCandidates
         .Where(static maybe => maybe.Diagnostics.Length > 0)
         .Select(static (maybe, _) => maybe.Diagnostics)
         .WithTrackingName("CacheKeyDiagnostics");

      context.RegisterSourceOutput(keyModels, static (spc, spec) => RenderCacheKey(spc, in spec));
      context.RegisterSourceOutput(keyDiagnostics, static (spc, diagnostics) => RenderDiagnostics(spc, diagnostics));
   }

   internal static string GetPartialTypeKeyword(TypeKindSpec kind, bool isReadOnly)
   {
      return kind switch
      {
         TypeKindSpec.Class => "partial class",
         TypeKindSpec.Struct => isReadOnly ? "readonly partial struct" : "partial struct",
         TypeKindSpec.RecordClass => "partial record",
         TypeKindSpec.RecordStruct => isReadOnly ? "readonly partial record struct" : "partial record struct",
         _ => "partial class"
      };
   }

   internal static string EscapeIdentifier(string identifier)
   {
      if (string.IsNullOrEmpty(identifier))
      {
         return identifier;
      }

      return SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None
         ? "@" + identifier
         : identifier;
   }

   internal static string EscapeString(string value)
   {
      if (string.IsNullOrEmpty(value))
      {
         return value;
      }

      var needsEscape = false;
      for (var i = 0; i < value.Length; i++)
      {
         if (NeedsEscape(value[i]))
         {
            needsEscape = true;
            break;
         }
      }

      if (!needsEscape)
      {
         return value;
      }

      var sb = new StringBuilder(value.Length + 8);
      for (var i = 0; i < value.Length; i++)
      {
         var ch = value[i];
         switch (ch)
         {
            case '\\':
               sb.Append("\\\\");
               break;
            case '"':
               sb.Append("\\\"");
               break;
            case '\0':
               sb.Append("\\0");
               break;
            case '\r':
               sb.Append("\\r");
               break;
            case '\n':
               sb.Append("\\n");
               break;
            case '\t':
               sb.Append("\\t");
               break;
            case '\u0085':
               sb.Append("\\u0085");
               break;
            case '\u2028':
               sb.Append("\\u2028");
               break;
            case '\u2029':
               sb.Append("\\u2029");
               break;
            default:
               sb.Append(ch);
               break;
         }
      }

      return sb.ToString();
   }

   private static bool NeedsEscape(char ch)
      => ch is '\\' or '"' or '\0' or '\r' or '\n' or '\t' or '\u0085' or '\u2028' or '\u2029';

   private static string GetAccessibilityText(Accessibility accessibility)
   {
      return accessibility switch
      {
         Accessibility.Public => "public",
         Accessibility.Internal => "internal",
         Accessibility.Protected => "protected",
         Accessibility.ProtectedOrInternal => "protected internal",
         Accessibility.ProtectedAndInternal => "private protected",
         Accessibility.Private => "private",
         _ => "internal"
      };
   }

   private static TypeKindSpec GetTypeKindSpec(INamedTypeSymbol symbol)
   {
      if (symbol.IsRecord)
      {
         return symbol.IsValueType ? TypeKindSpec.RecordStruct : TypeKindSpec.RecordClass;
      }

      return symbol.IsValueType ? TypeKindSpec.Struct : TypeKindSpec.Class;
   }

   private static bool IsAllDeclarationsPartial(INamedTypeSymbol symbol, CancellationToken ct)
   {
      var current = symbol;
      while (current is not null)
      {
         ct.ThrowIfCancellationRequested();

         var refs = current.DeclaringSyntaxReferences;
         if (refs.Length == 0)
         {
            return false;
         }

         for (var i = 0; i < refs.Length; i++)
         {
            if (refs[i].GetSyntax(ct) is TypeDeclarationSyntax tds && !IsPartialDeclaration(tds))
            {
               return false;
            }
         }

         current = current.ContainingType;
      }

      return true;
   }

   private static bool IsPartialDeclaration(TypeDeclarationSyntax declaration)
   {
      for (var i = 0; i < declaration.Modifiers.Count; i++)
      {
         if (declaration.Modifiers[i].IsKind(SyntaxKind.PartialKeyword))
         {
            return true;
         }
      }

      return false;
   }

   private static bool HasFileLocalOrErrorContainer(INamedTypeSymbol symbol)
   {
      var current = symbol;
      while (current is not null)
      {
         if (current.IsFileLocal || HasErrorType(current))
         {
            return true;
         }

         current = current.ContainingType;
      }

      return false;
   }

   private static bool HasErrorType(ITypeSymbol type)
   {
      if (type.TypeKind == TypeKind.Error)
      {
         return true;
      }

      if (type is IArrayTypeSymbol arrayType)
      {
         return HasErrorType(arrayType.ElementType);
      }

      if (type is INamedTypeSymbol named)
      {
         if (named.ContainingType is not null && HasErrorType(named.ContainingType))
         {
            return true;
         }

         for (var i = 0; i < named.TypeArguments.Length; i++)
         {
            if (HasErrorType(named.TypeArguments[i]))
            {
               return true;
            }
         }
      }

      return false;
   }

   private static bool IsOpenOrGenericContainer(INamedTypeSymbol symbol)
   {
      var current = symbol;
      while (current is not null)
      {
         if (current.IsGenericType)
         {
            return true;
         }

         current = current.ContainingType;
      }

      return false;
   }

   private static bool IsTypePubliclyAccessible(ITypeSymbol type)
   {
      if (type is IArrayTypeSymbol arrayType)
      {
         return IsTypePubliclyAccessible(arrayType.ElementType);
      }

      if (type is INamedTypeSymbol named)
      {
         if (named.IsFileLocal || named.DeclaredAccessibility != Accessibility.Public)
         {
            return false;
         }

         if (named.ContainingType is not null && !IsTypePubliclyAccessible(named.ContainingType))
         {
            return false;
         }

         for (var i = 0; i < named.TypeArguments.Length; i++)
         {
            if (!IsTypePubliclyAccessible(named.TypeArguments[i]))
            {
               return false;
            }
         }
      }

      return true;
   }

   private static bool IsAccessibleToSiblingInternal(ITypeSymbol type)
   {
      if (type is IArrayTypeSymbol arrayType)
      {
         return IsAccessibleToSiblingInternal(arrayType.ElementType);
      }

      if (type is INamedTypeSymbol named)
      {
         if (named.IsFileLocal
            || named.DeclaredAccessibility is Accessibility.Private
               or Accessibility.Protected
               or Accessibility.ProtectedAndInternal)
         {
            return false;
         }

         if (named.ContainingType is not null && !IsAccessibleToSiblingInternal(named.ContainingType))
         {
            return false;
         }

         for (var i = 0; i < named.TypeArguments.Length; i++)
         {
            if (!IsAccessibleToSiblingInternal(named.TypeArguments[i]))
            {
               return false;
            }
         }
      }

      return true;
   }

   private static SequenceArray<ContainingTypeSpec> ExtractContainingTypes(INamedTypeSymbol symbol)
   {
      if (symbol.ContainingType is null)
      {
         return new SequenceArray<ContainingTypeSpec>([]);
      }

      var list = new List<ContainingTypeSpec>(2);
      var current = symbol.ContainingType;
      while (current is not null)
      {
         list.Add(new ContainingTypeSpec(
            GetAccessibilityText(current.DeclaredAccessibility),
            GetTypeKindSpec(current),
            current.Name,
            current.IsReadOnly));
         current = current.ContainingType;
      }

      list.Reverse();
      return new SequenceArray<ContainingTypeSpec>(list.ToArray());
   }

   private static string GetNamespaceName(INamedTypeSymbol symbol)
   {
      var ns = symbol.ContainingNamespace;
      if (ns is null || ns.IsGlobalNamespace)
      {
         return string.Empty;
      }

      return ns.ToDisplayString();
   }

   private static string BuildSanitizedId(INamedTypeSymbol symbol)
   {
      var raw = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
      var sb = new StringBuilder(raw.Length);

      for (var i = 0; i < raw.Length; i++)
      {
         var ch = raw[i];
         sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
      }

      return sb.ToString();
   }

   private static string BuildHintName(INamedTypeSymbol symbol, string suffix)
   {
      var raw = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
      var sb = new StringBuilder(raw.Length + suffix.Length + 6);

      for (var i = 0; i < raw.Length; i++)
      {
         var ch = raw[i];
         sb.Append(char.IsLetterOrDigit(ch) || ch is '.' or '_' ? ch : '_');
      }

      sb.Append('.');
      sb.Append(suffix);
      sb.Append(".g.cs");
      return sb.ToString();
   }

   private static string GetFullTypeName(ITypeSymbol symbol)
   {
      return symbol.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(FullyQualifiedFormat);
   }
}
