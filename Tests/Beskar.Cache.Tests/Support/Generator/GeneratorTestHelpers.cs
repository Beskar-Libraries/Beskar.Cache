using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json.Serialization;
using Beskar.Cache.Contracts.Attributes;
using Beskar.Cache.Generator;
using Beskar.Memory.Code.EnumGenerator.Attributes;
using Beskar.Memory.Results;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Beskar.Cache.Tests.Support.Generator;

internal static class GeneratorTestHelpers
{
   private static readonly MetadataReference[] BaseReferences = BuildReferences();

   public static CSharpCompilation CreateCompilation(params string[] sources)
   {
      var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
      var trees = new SyntaxTree[sources.Length];
      for (var i = 0; i < sources.Length; i++)
      {
         trees[i] = CSharpSyntaxTree.ParseText(sources[i], parseOptions, path: $"Source{i}.cs");
      }

      return CSharpCompilation.Create(
         assemblyName: "CacheGeneratorTestAssembly",
         syntaxTrees: trees,
         references: BaseReferences,
         options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithNullableContextOptions(NullableContextOptions.Enable));
   }

   public static GeneratorDriver CreateTrackedDriver()
   {
      var generator = new CacheGenerator().AsSourceGenerator();
      var options = new GeneratorDriverOptions(
         disabledOutputs: IncrementalGeneratorOutputKind.None,
         trackIncrementalGeneratorSteps: true);

      return CSharpGeneratorDriver.Create(
         generators: [generator],
         parseOptions: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview),
         driverOptions: options);
   }

   public static (GeneratorDriver Driver, GeneratorDriverRunResult RunResult, Compilation OutputCompilation) RunOnce(
      params string[] sources)
   {
      var compilation = CreateCompilation(sources);
      var driver = CreateTrackedDriver();
      driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out _);
      return (driver, driver.GetRunResult(), outputCompilation);
   }

   public static void AssertNoForbiddenTypesInTrackedSteps(GeneratorRunResult generatorResult, params string[] stepNames)
   {
      var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);

      for (var n = 0; n < stepNames.Length; n++)
      {
         var stepName = stepNames[n];
         if (!generatorResult.TrackedSteps.TryGetValue(stepName, out var steps))
         {
            continue;
         }

         for (var s = 0; s < steps.Length; s++)
         {
            var outputs = steps[s].Outputs;
            for (var o = 0; o < outputs.Length; o++)
            {
               InspectObjectGraph(outputs[o].Value, stepName, visited);
            }
         }
      }
   }

   private static void InspectObjectGraph(object? instance, string path, HashSet<object> visited)
   {
      if (instance is null)
      {
         return;
      }

      var type = instance.GetType();
      if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal))
      {
         return;
      }

      if (typeof(ISymbol).IsAssignableFrom(type)
         || typeof(SyntaxNode).IsAssignableFrom(type)
         || typeof(SemanticModel).IsAssignableFrom(type)
         || typeof(Location).IsAssignableFrom(type)
         || typeof(Compilation).IsAssignableFrom(type))
      {
         throw new InvalidOperationException($"Forbidden Roslyn type '{type.FullName}' found in pipeline step '{path}'.");
      }

      if (type.IsArray
         || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
         || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>)))
      {
         throw new InvalidOperationException($"Forbidden reference-compared collection '{type.FullName}' found in pipeline step '{path}'.");
      }

      if (!type.IsValueType && !visited.Add(instance))
      {
         return;
      }

      var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
      for (var i = 0; i < fields.Length; i++)
      {
         var field = fields[i];
         var fieldValue = field.GetValue(instance);

         if (type.IsGenericType && string.Equals(type.Name, "SequenceArray`1", StringComparison.Ordinal))
         {
            if (fieldValue is IEnumerable items)
            {
               foreach (var item in items)
               {
                  InspectObjectGraph(item, $"{path}.{field.Name}[]", visited);
               }
            }

            continue;
         }

         InspectObjectGraph(fieldValue, $"{path}.{field.Name}", visited);
      }
   }

   private static MetadataReference[] BuildReferences()
   {
      var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      var refs = new List<MetadataReference>(32);

      var trustedAssemblies = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
      if (!string.IsNullOrEmpty(trustedAssemblies))
      {
         var parts = trustedAssemblies.Split(Path.PathSeparator);
         for (var i = 0; i < parts.Length; i++)
         {
            var path = parts[i];
            if (File.Exists(path) && locations.Add(path))
            {
               refs.Add(MetadataReference.CreateFromFile(path));
            }
         }
      }

      Type[] extraTypes =
      [
         typeof(CacheKeyAttribute),
         typeof(Result<,>),
         typeof(FastEnumAttribute),
         typeof(JsonSerializerContext),
         typeof(ImmutableArray<>)
      ];

      for (var i = 0; i < extraTypes.Length; i++)
      {
         var loc = extraTypes[i].Assembly.Location;
         if (!string.IsNullOrEmpty(loc) && File.Exists(loc) && locations.Add(loc))
         {
            refs.Add(MetadataReference.CreateFromFile(loc));
         }
      }

      return [.. refs];
   }
}
