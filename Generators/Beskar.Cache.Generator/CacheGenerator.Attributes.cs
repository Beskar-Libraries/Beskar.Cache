using Microsoft.CodeAnalysis;

namespace Beskar.Cache.Generator;

public sealed partial class CacheGenerator
{
   private const string CacheKeyAttributeMetadata = "Beskar.Cache.Contracts.Attributes.CacheKeyAttribute";
   private const string CacheCodecAttributeMetadata = "Beskar.Cache.Contracts.Attributes.CacheCodecAttribute";
   private const string CacheIgnoreAttributeMetadata = "Beskar.Cache.Contracts.Attributes.CacheIgnoreAttribute";
   private const string CacheCodecInterfaceMetadata = "Beskar.Cache.Contracts.Interfaces.ICacheCodec`1";
   private const string JsonSerializerContextMetadata = "System.Text.Json.Serialization.JsonSerializerContext";
   private const string JsonSerializableAttributeMetadata = "System.Text.Json.Serialization.JsonSerializableAttribute";
   private const string JsonTypeInfoMetadata = "System.Text.Json.Serialization.Metadata.JsonTypeInfo`1";
   private const string TypeSafeIdInterfaceMetadata = "Beskar.Memory.Interfaces.ITypeSafeIdentifier`1";
   private const string TypeSafeIdAttributeMetadata = "Beskar.Memory.Code.TypeIdGenerator.Attributes.TypeSafeIdAttribute";
   private const string TypeSafeIdGenericAttributeMetadata = "Beskar.Memory.Code.TypeIdGenerator.Attributes.TypeSafeIdAttribute`1";
   private const string FastEnumAttributeMetadata = "Beskar.Memory.Code.EnumGenerator.Attributes.FastEnumAttribute";
   private const string SetsRequiredMembersAttributeMetadata = "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute";

   private static bool HasAttribute(ISymbol symbol, string metadataName)
   {
      var attrs = symbol.GetAttributes();
      for (var i = 0; i < attrs.Length; i++)
      {
         if (IsAttributeClass(attrs[i].AttributeClass, metadataName))
         {
            return true;
         }
      }

      return false;
   }

   private static bool IsAttributeClass(INamedTypeSymbol? attrClass, string fullMetadataName)
   {
      if (attrClass is null)
      {
         return false;
      }

      return string.Equals(GetMetadataFullName(attrClass), fullMetadataName, StringComparison.Ordinal);
   }

   private static string GetMetadataFullName(INamedTypeSymbol type)
   {
      if (type.ContainingType is not null)
      {
         return GetMetadataFullName(type.ContainingType) + "+" + type.MetadataName;
      }

      var ns = type.ContainingNamespace;
      if (ns is null || ns.IsGlobalNamespace)
      {
         return type.MetadataName;
      }

      return ns.ToDisplayString() + "." + type.MetadataName;
   }

   private static bool TryGetTypeSafeIdUnderlyingType(ITypeSymbol type, out ITypeSymbol underlyingType)
   {
      if (type is INamedTypeSymbol named)
      {
         var interfaces = named.AllInterfaces;
         for (var i = 0; i < interfaces.Length; i++)
         {
            var iface = interfaces[i];
            if (iface.IsGenericType
               && iface.TypeArguments.Length == 1
               && string.Equals(GetMetadataFullName(iface.OriginalDefinition), TypeSafeIdInterfaceMetadata, StringComparison.Ordinal))
            {
               underlyingType = iface.TypeArguments[0];
               return true;
            }
         }

         var attrs = named.GetAttributes();
         for (var i = 0; i < attrs.Length; i++)
         {
            var attrClass = attrs[i].AttributeClass;
            if (attrClass is null)
            {
               continue;
            }

            if (attrClass.IsGenericType
               && attrClass.TypeArguments.Length == 1
               && string.Equals(GetMetadataFullName(attrClass.OriginalDefinition), TypeSafeIdGenericAttributeMetadata, StringComparison.Ordinal))
            {
               underlyingType = attrClass.TypeArguments[0];
               return true;
            }

            if (string.Equals(GetMetadataFullName(attrClass), TypeSafeIdAttributeMetadata, StringComparison.Ordinal)
               && attrs[i].ConstructorArguments.Length > 0
               && attrs[i].ConstructorArguments[0].Value is ITypeSymbol argType)
            {
               underlyingType = argType;
               return true;
            }
         }
      }

      underlyingType = null!;
      return false;
   }

   private static bool DerivesFromMetadata(INamedTypeSymbol type, string baseMetadataName)
   {
      var current = type.BaseType;
      while (current is not null)
      {
         if (string.Equals(GetMetadataFullName(current), baseMetadataName, StringComparison.Ordinal))
         {
            return true;
         }

         current = current.BaseType;
      }

      return false;
   }

   private static bool ImplementsGenericInterface(
      INamedTypeSymbol type,
      string interfaceMetadataName,
      ITypeSymbol expectedTypeArgument)
   {
      var interfaces = type.AllInterfaces;
      for (var i = 0; i < interfaces.Length; i++)
      {
         var iface = interfaces[i];
         if (iface.IsGenericType
            && iface.TypeArguments.Length == 1
            && string.Equals(GetMetadataFullName(iface.OriginalDefinition), interfaceMetadataName, StringComparison.Ordinal)
            && SymbolEqualityComparer.Default.Equals(
               iface.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.None),
               expectedTypeArgument.WithNullableAnnotation(NullableAnnotation.None)))
         {
            return true;
         }
      }

      return false;
   }

   private static bool HasRequiredMembers(INamedTypeSymbol type)
   {
      var current = type;
      while (current is not null)
      {
         var members = current.GetMembers();
         for (var i = 0; i < members.Length; i++)
         {
            if (members[i] is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
            {
               return true;
            }
         }

         current = current.BaseType;
      }

      return false;
   }
}
