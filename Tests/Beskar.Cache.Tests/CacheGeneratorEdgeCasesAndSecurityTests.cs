using Beskar.Cache.Tests.Support.Generator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class CacheGeneratorEdgeCasesAndSecurityTests
{
   [Test]
   [Arguments("bool", false, false)]
   [Arguments("char", false, false)]
   [Arguments("byte", true, false)]
   [Arguments("sbyte", true, true)]
   [Arguments("short", true, true)]
   [Arguments("ushort", true, false)]
   [Arguments("int", true, true)]
   [Arguments("uint", true, false)]
   [Arguments("long", true, true)]
   [Arguments("ulong", true, false)]
   [Arguments("System.Int128", true, true)]
   [Arguments("System.UInt128", true, false)]
   [Arguments("System.Half", true, true)]
   [Arguments("float", true, true)]
   [Arguments("double", true, true)]
   [Arguments("decimal", true, true)]
   [Arguments("System.Guid", false, false)]
   [Arguments("System.DateTime", false, false)]
   [Arguments("System.DateTimeOffset", false, false)]
   [Arguments("System.DateOnly", false, false)]
   [Arguments("System.TimeOnly", false, false)]
   [Arguments("System.TimeSpan", false, false)]
   public async Task CacheKeyEmitsExactAddAndSubtractExtensionsForEveryPrimitiveValueType(
      string valueType,
      bool expectAdd,
      bool expectSubtract)
   {
      var source = $$"""
         using System;
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("p:{Id}", typeof({{valueType}}))]
         public readonly partial record struct PrimKey(int Id);
         """;

      var (_, runResult, outComp) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.IsEmpty).IsTrue();
      await Assert.That(runResult.GeneratedTrees.Length).IsEqualTo(1);

      var errors = outComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
      await Assert.That(errors.Length).IsEqualTo(0);

      var generated = runResult.GeneratedTrees[0].ToString();
      await Assert.That(generated.Contains(" AddAsync(", StringComparison.Ordinal)).IsEqualTo(expectAdd);
      await Assert.That(generated.Contains(" SubtractAsync(", StringComparison.Ordinal)).IsEqualTo(expectSubtract);
   }

   [Test]
   [Arguments("string")]
   [Arguments("string?")]
   [Arguments("bool")]
   [Arguments("bool?")]
   [Arguments("char")]
   [Arguments("byte")]
   [Arguments("sbyte")]
   [Arguments("short")]
   [Arguments("ushort")]
   [Arguments("int")]
   [Arguments("int?")]
   [Arguments("uint")]
   [Arguments("long")]
   [Arguments("ulong")]
   [Arguments("System.Int128")]
   [Arguments("System.UInt128")]
   [Arguments("System.Half")]
   [Arguments("float")]
   [Arguments("double")]
   [Arguments("decimal")]
   [Arguments("System.Guid")]
   [Arguments("System.Guid?")]
   [Arguments("System.DateTime")]
   [Arguments("System.DateTimeOffset")]
   [Arguments("System.DateOnly")]
   [Arguments("System.TimeOnly")]
   [Arguments("System.TimeSpan")]
   public async Task CacheKeyCompilesCleanlyForEverySupportedPlaceholderType(string placeholderType)
   {
      var source = $$"""
         using System;
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("ph:{Val}", typeof(string))]
         public readonly partial record struct PlaceholderKey({{placeholderType}} Val);
         """;

      var (_, runResult, outComp) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.IsEmpty).IsTrue();
      var errors = outComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
      await Assert.That(errors.Length).IsEqualTo(0);
   }

   [Test]
   [Arguments("public sealed partial class")]
   [Arguments("public partial struct")]
   [Arguments("public readonly partial struct")]
   [Arguments("public sealed partial record")]
   [Arguments("public partial record struct")]
   [Arguments("public readonly partial record struct")]
   public async Task CacheKeyCompilesForAllSixPartialTypeDeclarations(string declarationPrefix)
   {
      var isPositionalRecord = declarationPrefix.Contains("record", StringComparison.Ordinal);
      var body = isPositionalRecord
         ? "(int Id);"
         : "{ public int Id { get; init; } }";
      var source = $$"""
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("decl:{Id}", typeof(string))]
         {{declarationPrefix}} DeclKey {{body}}
         """;

      var (_, runResult, outComp) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.IsEmpty).IsTrue();
      var errors = outComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
      await Assert.That(errors.Length).IsEqualTo(0);
   }

   [Test]
   [Arguments("public sealed partial class")]
   [Arguments("public partial struct")]
   [Arguments("public readonly partial struct")]
   [Arguments("public sealed partial record")]
   [Arguments("public partial record struct")]
   [Arguments("public readonly partial record struct")]
   public async Task CacheCodecCompilesForAllSixPartialTypeDeclarations(string declarationPrefix)
   {
      var isPositionalRecord = declarationPrefix.Contains("record", StringComparison.Ordinal);
      var body = isPositionalRecord
         ? "(int Id, string Name);"
         : "{ public int Id { get; init; } public string Name { get; init; } }";
      var source = $$"""
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec(Version = 1)]
         {{declarationPrefix}} DeclModel {{body}}
         """;

      var (_, runResult, outComp) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.IsEmpty).IsTrue();
      var errors = outComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
      await Assert.That(errors.Length).IsEqualTo(0);
   }

   [Test]
   [Arguments("")]
   [Arguments("   ")]
   [Arguments("{")]
   [Arguments("}")]
   [Arguments("{}")]
   [Arguments("{{Id}}")]
   [Arguments("{Id{Other}}")]
   [Arguments("prefix:{Id")]
   [Arguments("prefix:Id}")]
   [Arguments("{Id}:{Id")]
   public async Task CacheKeyEmitsBcg0004ForEveryMalformedTemplatePattern(string badTemplate)
   {
      var source = $$"""
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("{{badTemplate}}", typeof(string))]
         public readonly partial record struct BadTplKey(int Id);
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.Any(d => d.Id == "BCG0004")).IsTrue();
   }

   [Test]
   [Arguments("TtlSeconds = -1")]
   [Arguments("TtlMilliseconds = -1")]
   [Arguments("SlidingSeconds = -1")]
   [Arguments("SlidingMilliseconds = -1")]
   [Arguments("TtlSeconds = 5, TtlMilliseconds = 5000")]
   [Arguments("SlidingSeconds = 5, SlidingMilliseconds = 5000")]
   [Arguments("TtlMilliseconds = long.MaxValue")]
   [Arguments("SlidingMilliseconds = long.MaxValue")]
   public async Task CacheKeyEmitsBcg0006ForEveryInvalidExpirationConfiguration(string expiryArgs)
   {
      var source = $$"""
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("exp:k", typeof(string), {{expiryArgs}})]
         public readonly partial record struct BadExpKey;
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.Any(d => d.Id == "BCG0006")).IsTrue();
   }

   [Test]
   [Arguments("public static partial class StaticKey { }")]
   [Arguments("public ref partial struct RefKey { public int Id { get; set; } }")]
   [Arguments("public abstract partial class AbsKey { public int Id { get; set; } }")]
   [Arguments("public partial interface IFaceKey { int Id { get; } }")]
   [Arguments("public sealed partial class GenKey<T> { public int Id { get; set; } }")]
   public async Task CacheKeyEmitsBcg0002ForEveryUnsupportedTypeKind(string typeDecl)
   {
      var source = $$"""
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("k:static", typeof(string))]
         {{typeDecl}}
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.Any(d => d.Id == "BCG0002")).IsTrue();
   }

   [Test]
   [Arguments("public static partial class StaticCodec { }")]
   [Arguments("public ref partial struct RefCodec { public int Id { get; set; } }")]
   [Arguments("public abstract partial class AbsCodec { public int Id { get; set; } }")]
   [Arguments("public partial interface IFaceCodec { int Id { get; } }")]
   [Arguments("public sealed partial class GenCodec<T> { public int Id { get; set; } }")]
   public async Task CacheCodecEmitsBcg0002ForEveryUnsupportedTypeKind(string typeDecl)
   {
      var source = $$"""
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec]
         {{typeDecl}}
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.Any(d => d.Id == "BCG0002")).IsTrue();
   }

   [Test]
   [Arguments("object")]
   [Arguments("System.Collections.Generic.Dictionary<string, int>")]
   [Arguments("System.Collections.Generic.HashSet<int>")]
   [Arguments("int[,]")]
   [Arguments("System.Collections.Generic.List<System.Collections.Generic.List<int>>")]
   [Arguments("System.Collections.Generic.Queue<int>")]
   [Arguments("System.Tuple<int, int>")]
   [Arguments("System.Action")]
   public async Task CacheCodecEmitsBcg0011ForEveryUnsupportedMemberType(string memberType)
   {
      var source = $$"""
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec]
         public sealed partial class BadMemberCodec
         {
            public {{memberType}}? BadProp { get; set; }
         }
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.Any(d => d.Id == "BCG0011")).IsTrue();
   }

   [Test]
   [Arguments("public SelfNode? Next { get; set; }")]
   [Arguments("public System.Collections.Generic.List<SelfNode>? Children { get; set; }")]
   [Arguments("public SelfNode[]? Items { get; set; }")]
   [Arguments("public System.Collections.Generic.IReadOnlyList<SelfNode>? ReadOnlyItems { get; set; }")]
   public async Task CacheCodecEmitsBcg0013ForDirectAndCollectionSelfCycles(string memberDecl)
   {
      var source = $$"""
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec]
         public sealed partial class SelfNode
         {
            {{memberDecl}}
         }
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.Any(d => d.Id == "BCG0013")).IsTrue();
   }

   [Test]
   public async Task CacheCodecEmitsBcg0013ForThreeNodeTransitiveCycle()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec]
         public sealed partial class A { public B? Next { get; set; } }

         [CacheCodec]
         public sealed partial class B { public C? Next { get; set; } }

         [CacheCodec]
         public sealed partial class C { public A? Next { get; set; } }
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0013").ToArray();
      await Assert.That(matches.Length).IsEqualTo(3);
   }

   [Test]
   public async Task GeneratorHandlesNestedTypesGlobalNamespaceKeywordsInheritanceAndTypeSafeIds()
   {
      const string source = """
         using System;
         using System.Collections.Generic;
         using System.Diagnostics.CodeAnalysis;
         using Beskar.Cache.Contracts.Attributes;

         namespace Beskar.Memory.Code.TypeIdGenerator.Interfaces
         {
            public interface ITypeSafeIdentifier<TUnderlying>
               where TUnderlying : unmanaged
            {
               TUnderlying Value { get; }
            }
         }

         namespace GlobalTests
         {
            public readonly record struct AccountId(long Value) : Beskar.Memory.Code.TypeIdGenerator.Interfaces.ITypeSafeIdentifier<long>;

            [CacheKey("ts:{Id}:@event:{event}", typeof(string), HashTag = nameof(Id))]
            public readonly partial record struct KeywordAndTypeSafeKey(AccountId Id, int @event)
            {
               [CacheIgnore]
               public int IgnoredExtra => @event + 1;
            }

            public partial class OuterContainer
            {
               [CacheCodec(Version = 255)]
               public partial class BaseEntity
               {
                  public int BaseId { get; init; }
               }

               [CacheCodec(Version = 1)]
               public sealed partial class DerivedEntity : BaseEntity
               {
                  public required string Label { get; init; }
                  public AccountId Owner { get; init; }
                  public AccountId? SecondaryOwner { get; init; }
                  public int?[]? NullableIntArray { get; init; }
                  public List<AccountId>? OwnerList { get; init; }
               }

               [CacheKey("nested:{Id}", typeof(DerivedEntity), TtlSeconds = 60, SlidingSeconds = 10)]
               public readonly partial record struct NestedKey(AccountId Id);
            }

            [CacheCodec]
            public sealed partial class MixedCtorAndInitModel
            {
               public MixedCtorAndInitModel(int id)
               {
                  Id = id;
               }

               public int Id { get; }
               public string Tag { get; init; } = string.Empty;
            }
         }

         [CacheKey("global:key:{Id}", typeof(byte[]))]
         public readonly partial record struct GlobalNamespaceKey(int Id);
         """;

      var (_, runResult, outComp) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.IsEmpty).IsTrue();
      await Assert.That(runResult.GeneratedTrees.Length).IsEqualTo(6);
      await Assert.That(runResult.GeneratedTrees.Any(t => t.GetText().ToString().Contains("this.@event", StringComparison.Ordinal))).IsTrue();

      var errors = outComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
      await Assert.That(errors.Length).IsEqualTo(0);
   }

   [Test]
   public async Task GeneratorValidatesCustomCodecRequiredMembersAndJsonContextCustomPropertyName()
   {
      const string validSource = """
         using System;
         using System.Buffers;
         using System.Diagnostics.CodeAnalysis;
         using System.Text.Json.Serialization;
         using Beskar.Cache.Contracts.Attributes;
         using Beskar.Cache.Contracts.Enums;
         using Beskar.Cache.Contracts.Interfaces;

         namespace Sample;

         public sealed record CustomDto(int Id);

         [JsonSerializable(typeof(CustomDto), TypeInfoPropertyName = "MyCustomDtoInfo")]
         [JsonSerializable(typeof(CustomDto[]))]
         internal sealed partial class CustomJsonCtx : JsonSerializerContext;

         public sealed class FieldInstanceCodec : ICacheCodec<CustomDto>
         {
            public static readonly FieldInstanceCodec Instance = new();
            public CacheValueKind ValueKind => CacheValueKind.RawBytes;
            public void Encode(in CustomDto value, IBufferWriter<byte> writer) { }
            public bool TryDecode(ReadOnlySpan<byte> payload, out CustomDto value) { value = new CustomDto(0); return true; }
         }

         public sealed class RequiredCtorCodec : ICacheCodec<CustomDto>
         {
            public required int Tag { get; init; }

            [SetsRequiredMembers]
            public RequiredCtorCodec() { Tag = 1; }

            public CacheValueKind ValueKind => CacheValueKind.RawBytes;
            public void Encode(in CustomDto value, IBufferWriter<byte> writer) { }
            public bool TryDecode(ReadOnlySpan<byte> payload, out CustomDto value) { value = new CustomDto(0); return true; }
         }

         [CacheKey("j1:{Id}", typeof(CustomDto), JsonContext = typeof(CustomJsonCtx))]
         internal readonly partial record struct JsonCustomPropKey(int Id);

         [CacheKey("j2:{Id}", typeof(CustomDto[]), JsonContext = typeof(CustomJsonCtx))]
         internal readonly partial record struct JsonArrayKey(int Id);

         [CacheKey("c1:{Id}", typeof(CustomDto), Codec = typeof(FieldInstanceCodec))]
         public readonly partial record struct FieldCodecKey(int Id);

         [CacheKey("c2:{Id}", typeof(CustomDto), Codec = typeof(RequiredCtorCodec))]
         public readonly partial record struct SetsRequiredCodecKey(int Id);
         """;

      var (_, validResult, _) = GeneratorTestHelpers.RunOnce(validSource);
      await Assert.That(validResult.Diagnostics.IsEmpty).IsTrue();
      await Assert.That(validResult.GeneratedTrees.Length).IsEqualTo(4);
      var customPropTree = validResult.GeneratedTrees.First(t => t.FilePath.Contains("JsonCustomPropKey", StringComparison.Ordinal)).ToString();
      await Assert.That(customPropTree.Contains(".Default.MyCustomDtoInfo", StringComparison.Ordinal)).IsTrue();

      const string badRequiredCodecSource = """
         using System;
         using System.Buffers;
         using Beskar.Cache.Contracts.Attributes;
         using Beskar.Cache.Contracts.Enums;
         using Beskar.Cache.Contracts.Interfaces;

         namespace Sample;

         public sealed record CustomDto(int Id);

         public sealed class UnsatisfiedRequiredCodec : ICacheCodec<CustomDto>
         {
            public required int Tag { get; init; }
            public CacheValueKind ValueKind => CacheValueKind.RawBytes;
            public void Encode(in CustomDto value, IBufferWriter<byte> writer) { }
            public bool TryDecode(ReadOnlySpan<byte> payload, out CustomDto value) { value = new CustomDto(0); return true; }
         }

         [CacheKey("bad:{Id}", typeof(CustomDto), Codec = typeof(UnsatisfiedRequiredCodec))]
         public readonly partial record struct BadRequiredKey(int Id);
         """;

      var (_, badResult, _) = GeneratorTestHelpers.RunOnce(badRequiredCodecSource);
      await Assert.That(badResult.Diagnostics.Any(d => d.Id == "BCG0010")).IsTrue();
   }

   [Test]
   public async Task GeneratorEmitsBcg0001WhenEnclosingContainerIsNotPartial()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         public sealed class NonPartialOuter
         {
            [CacheKey("k:{Id}", typeof(string))]
            public readonly partial record struct InnerKey(int Id);
         }
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.Any(d => d.Id == "BCG0001")).IsTrue();
   }

   [Test]
   public async Task GeneratorEmitsBcg0002WhenNestedInsideGenericContainer()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         public sealed partial class GenericOuter<T>
         {
            [CacheCodec]
            public sealed partial record InnerCodec(int Id);
         }
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.Any(d => d.Id == "BCG0002")).IsTrue();
   }

   [Test]
   public async Task IncrementalPipelineIsolatesEditsBetweenIndependentKeysAndCodecs()
   {
      const string keyA1 = """
         using Beskar.Cache.Contracts.Attributes;
         namespace Sample;
         [CacheKey("a:{Id}", typeof(string), TtlSeconds = 10)]
         public readonly partial record struct KeyA(int Id);
         """;

      const string keyA2 = """
         using Beskar.Cache.Contracts.Attributes;
         namespace Sample;
         [CacheKey("a:{Id}", typeof(string), TtlSeconds = 20)]
         public readonly partial record struct KeyA(int Id);
         """;

      const string keyB = """
         using Beskar.Cache.Contracts.Attributes;
         namespace Sample;
         [CacheKey("b:{Id}", typeof(long))]
         public readonly partial record struct KeyB(int Id);
         """;

      const string codecC = """
         using Beskar.Cache.Contracts.Attributes;
         namespace Sample;
         [CacheCodec]
         public sealed partial record CodecC(int Id, string Name);
         """;

      var comp1 = GeneratorTestHelpers.CreateCompilation(keyA1, keyB, codecC);
      var driver = GeneratorTestHelpers.CreateTrackedDriver();
      driver = driver.RunGeneratorsAndUpdateCompilation(comp1, out _, out _);

      var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
      var oldTree = comp1.SyntaxTrees[0];
      var newTree = CSharpSyntaxTree.ParseText(keyA2, parseOptions, path: oldTree.FilePath);
      var comp2 = comp1.ReplaceSyntaxTree(oldTree, newTree);

      driver = driver.RunGeneratorsAndUpdateCompilation(comp2, out _, out _);
      var run2 = driver.GetRunResult().Results[0];

      var codecSteps = run2.TrackedSteps["CacheCodecModel"];
      for (var s = 0; s < codecSteps.Length; s++)
      {
         for (var o = 0; o < codecSteps[s].Outputs.Length; o++)
         {
            var reason = codecSteps[s].Outputs[o].Reason;
            await Assert.That(reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged).IsTrue();
         }
      }

      var keyModels = run2.TrackedSteps["CacheKeyModel"];
      var cachedOrUnchangedCount = 0;
      var modifiedCount = 0;
      for (var s = 0; s < keyModels.Length; s++)
      {
         for (var o = 0; o < keyModels[s].Outputs.Length; o++)
         {
            var reason = keyModels[s].Outputs[o].Reason;
            if (reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged)
            {
               cachedOrUnchangedCount++;
            }
            else if (reason == IncrementalStepRunReason.Modified)
            {
               modifiedCount++;
            }
         }
      }

      await Assert.That(cachedOrUnchangedCount).IsEqualTo(1);
      await Assert.That(modifiedCount).IsEqualTo(1);
   }
}
