using Microsoft.CodeAnalysis;

namespace Beskar.Cache.Generator;

public sealed partial class CacheGenerator
{
   private const string DiagnosticCategory = "Beskar.Cache.Generator";

   internal const string DiagNotPartial = "BCG0001";
   internal const string DiagUnsupportedTypeKind = "BCG0002";
   internal const string DiagInaccessibleOrErrorType = "BCG0003";
   internal const string DiagInvalidTemplate = "BCG0004";
   internal const string DiagInvalidPlaceholder = "BCG0005";
   internal const string DiagInvalidExpiration = "BCG0006";
   internal const string DiagInvalidHashTag = "BCG0007";
   internal const string DiagMissingSerializer = "BCG0008";
   internal const string DiagInvalidJsonContext = "BCG0009";
   internal const string DiagInvalidCodecType = "BCG0010";
   internal const string DiagUnsupportedCodecMember = "BCG0011";
   internal const string DiagUnconstructibleCodecType = "BCG0012";
   internal const string DiagCyclicCodecGraph = "BCG0013";
   internal const string DiagUnusedKeyMember = "BCG0014";

   private static readonly Dictionary<string, DiagnosticDescriptor> DescriptorLookup = new(StringComparer.Ordinal)
   {
      [DiagNotPartial] = new DiagnosticDescriptor(
         DiagNotPartial,
         "Cache type must be partial",
         "Type '{0}' (and any enclosing types) decorated with {1} must be declared partial",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagUnsupportedTypeKind] = new DiagnosticDescriptor(
         DiagUnsupportedTypeKind,
         "Unsupported cache type kind",
         "Type '{0}' decorated with {1} cannot be static, ref struct, abstract, interface, enum, or generic",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagInaccessibleOrErrorType] = new DiagnosticDescriptor(
         DiagInaccessibleOrErrorType,
         "Inaccessible or unresolved cache type",
         "Type '{0}' (or its enclosing container) cannot be file-local or contain unresolved error types",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagInvalidTemplate] = new DiagnosticDescriptor(
         DiagInvalidTemplate,
         "Invalid cache key template",
         "Cache key template on '{0}' is invalid: {1}",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagInvalidPlaceholder] = new DiagnosticDescriptor(
         DiagInvalidPlaceholder,
         "Invalid cache key placeholder",
         "Placeholder '{{{1}}}' on '{0}' does not match a supported accessible instance property or field: {2}",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagInvalidExpiration] = new DiagnosticDescriptor(
         DiagInvalidExpiration,
         "Invalid cache key expiration configuration",
         "Expiration settings on '{0}' are invalid: {1}",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagInvalidHashTag] = new DiagnosticDescriptor(
         DiagInvalidHashTag,
         "Invalid cache key HashTag",
         "HashTag '{1}' on '{0}' must match a placeholder present in the key template",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagMissingSerializer] = new DiagnosticDescriptor(
         DiagMissingSerializer,
         "Cache key value type requires serializer",
         "Cache key '{0}' value type '{1}' is not a built-in primitive, string, or raw byte payload; annotate '{1}' with [CacheCodec], specify JsonContext, or specify Codec",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagInvalidJsonContext] = new DiagnosticDescriptor(
         DiagInvalidJsonContext,
         "Invalid NativeAOT JsonContext",
         "JsonContext '{1}' on '{0}' must inherit JsonSerializerContext and expose an accessible JsonTypeInfo<{2}> property on Default",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagInvalidCodecType] = new DiagnosticDescriptor(
         DiagInvalidCodecType,
         "Invalid custom ICacheCodec type",
         "Codec '{1}' on '{0}' must implement ICacheCodec<{2}> and expose an accessible static Instance or parameterless constructor without unsatisfied required members",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagUnsupportedCodecMember] = new DiagnosticDescriptor(
         DiagUnsupportedCodecMember,
         "Unsupported [CacheCodec] member or configuration",
         "Member or setting '{1}' on [CacheCodec] type '{0}' is not supported: {2}",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagUnconstructibleCodecType] = new DiagnosticDescriptor(
         DiagUnconstructibleCodecType,
         "[CacheCodec] type cannot be constructed",
         "[CacheCodec] type '{0}' must have an accessible constructor and setters capable of populating all non-ignored members: {1}",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagCyclicCodecGraph] = new DiagnosticDescriptor(
         DiagCyclicCodecGraph,
         "Cyclic [CacheCodec] object graph",
         "[CacheCodec] type '{0}' contains a cyclic reference through '{1}', which cannot be serialized into a finite binary frame",
         DiagnosticCategory,
         DiagnosticSeverity.Error,
         isEnabledByDefault: true),

      [DiagUnusedKeyMember] = new DiagnosticDescriptor(
         DiagUnusedKeyMember,
         "Unused cache key member",
         "Member '{1}' on [CacheKey] type '{0}' is not referenced in the key template and will not distinguish cache entries",
         DiagnosticCategory,
         DiagnosticSeverity.Warning,
         isEnabledByDefault: true)
   };
}
