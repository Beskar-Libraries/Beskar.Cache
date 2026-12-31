using Beskar.Cache.Tests.Support.Generator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class CacheGeneratorIncrementalTests
{
   [Test]
   public async Task IncrementalPipelineCachesUnchangedTargetsAndContainsNoForbiddenRoslynTypes()
   {
      const string source0 = """
         using System;
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec(Version = 1)]
         public sealed partial record AccountRecord(Guid Id, string Name, decimal Balance);

         [CacheKey("acc:{TenantId}:{AccountId}", typeof(AccountRecord), HashTag = nameof(TenantId), TtlSeconds = 60)]
         public readonly partial record struct AccountKey(long TenantId, Guid AccountId);

         [CacheKey("cnt:{TenantId}", typeof(long), HashTag = nameof(TenantId))]
         public readonly partial record struct CounterKey(long TenantId);
         """;

      const string unrelatedV1 = """
         namespace Sample;

         public sealed class UnrelatedService
         {
            public int Compute() => 1;
         }
         """;

      const string unrelatedV2 = """
         namespace Sample;

         public sealed class UnrelatedService
         {
            public int Compute() => 42;
            public string Describe() => "changed";
         }

         public sealed class AnotherUnrelatedType
         {
            public int Value { get; set; }
         }
         """;

      var compilation1 = GeneratorTestHelpers.CreateCompilation(source0, unrelatedV1);
      var driver = GeneratorTestHelpers.CreateTrackedDriver();

      driver = driver.RunGeneratorsAndUpdateCompilation(compilation1, out var outComp1, out _);
      var run1 = driver.GetRunResult();
      await Assert.That(run1.Diagnostics.IsEmpty).IsTrue();
      await Assert.That(run1.GeneratedTrees.Length).IsEqualTo(3);

      var compErrors1 = outComp1.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
      await Assert.That(compErrors1.Length).IsEqualTo(0);

      string[] trackedStepNames =
      [
         "CacheCodecTransform",
         "CacheCodecModel",
         "CacheCodecDiagnostics",
         "CacheKeyTransform",
         "CacheKeyModel",
         "CacheKeyDiagnostics"
      ];

      GeneratorTestHelpers.AssertNoForbiddenTypesInTrackedSteps(run1.Results[0], trackedStepNames);

      var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
      var oldTree = compilation1.SyntaxTrees[1];
      var newTree = CSharpSyntaxTree.ParseText(unrelatedV2, parseOptions, path: oldTree.FilePath);
      var compilation2 = compilation1.ReplaceSyntaxTree(oldTree, newTree);

      driver = driver.RunGeneratorsAndUpdateCompilation(compilation2, out _, out _);
      var run2 = driver.GetRunResult();
      var genResult2 = run2.Results[0];

      string[] cachedStepNames = ["CacheCodecTransform", "CacheCodecModel", "CacheKeyTransform", "CacheKeyModel"];
      for (var i = 0; i < cachedStepNames.Length; i++)
      {
         var stepName = cachedStepNames[i];
         await Assert.That(genResult2.TrackedSteps.ContainsKey(stepName)).IsTrue();
         var steps = genResult2.TrackedSteps[stepName];
         await Assert.That(steps.Length).IsGreaterThan(0);

         for (var s = 0; s < steps.Length; s++)
         {
            for (var o = 0; o < steps[s].Outputs.Length; o++)
            {
               var reason = steps[s].Outputs[o].Reason;
               await Assert.That(reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged).IsTrue();
            }
         }
      }

      foreach (var outputStep in genResult2.TrackedOutputSteps.Values)
      {
         for (var s = 0; s < outputStep.Length; s++)
         {
            for (var o = 0; o < outputStep[s].Outputs.Length; o++)
            {
               var reason = outputStep[s].Outputs[o].Reason;
               await Assert.That(reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged).IsTrue();
            }
         }
      }

      GeneratorTestHelpers.AssertNoForbiddenTypesInTrackedSteps(genResult2, trackedStepNames);
   }

   [Test]
   public async Task EmitsBcg0001WhenTypeIsNotPartial()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("k:{Id}", typeof(string))]
         public readonly record struct NonPartialKey(int Id);

         [CacheCodec]
         public sealed record NonPartialCodec(int Id);
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0001").ToArray();
      await Assert.That(matches.Length).IsEqualTo(2);
   }

   [Test]
   public async Task EmitsBcg0002ForUnsupportedTypeKinds()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("k:{Id}", typeof(string))]
         public abstract partial class AbstractKey
         {
            public int Id { get; set; }
         }

         [CacheCodec]
         public sealed partial class GenericCodec<T>
         {
            public int Id { get; set; }
         }
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0002").ToArray();
      await Assert.That(matches.Length).IsEqualTo(2);
   }

   [Test]
   public async Task EmitsBcg0003ForFileLocalTypes()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("k:{Id}", typeof(string))]
         file readonly partial record struct FileLocalKey(int Id);

         [CacheCodec]
         file sealed partial record FileLocalCodec(int Id);
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0003").ToArray();
      await Assert.That(matches.Length).IsEqualTo(2);
   }

   [Test]
   public async Task EmitsBcg0004ForMalformedTemplates()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("", typeof(string))]
         public readonly partial record struct EmptyTemplateKey;

         [CacheKey("bad:{Id", typeof(string))]
         public readonly partial record struct UnclosedBraceKey(int Id);

         [CacheKey("bad:Id}", typeof(string))]
         public readonly partial record struct UnmatchedCloseKey(int Id);
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0004").ToArray();
      await Assert.That(matches.Length).IsEqualTo(3);
   }

   [Test]
   public async Task EmitsBcg0005ForMissingOrUnsupportedPlaceholder()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         public sealed class CustomObject;

         [CacheKey("k:{DoesNotExist}", typeof(string))]
         public readonly partial record struct MissingMemberKey(int Id);

         [CacheKey("k:{Obj}", typeof(string))]
         public readonly partial record struct UnsupportedPlaceholderKey(CustomObject Obj);
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0005").ToArray();
      await Assert.That(matches.Length).IsEqualTo(2);
   }

   [Test]
   public async Task EmitsBcg0006ForInvalidExpirationSettings()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("k:a", typeof(string), TtlSeconds = -5)]
         public readonly partial record struct NegativeTtlKey;

         [CacheKey("k:b", typeof(string), TtlSeconds = 10, TtlMilliseconds = 5000)]
         public readonly partial record struct BothTtlKey;

         [CacheKey("k:c", typeof(string), SlidingSeconds = 10, SlidingMilliseconds = 5000)]
         public readonly partial record struct BothSlidingKey;
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0006").ToArray();
      await Assert.That(matches.Length).IsEqualTo(3);
   }

   [Test]
   public async Task EmitsBcg0007WhenHashTagDoesNotMatchPlaceholder()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("k:{Id}", typeof(string), HashTag = "Other")]
         public readonly partial record struct BadHashTagKey(int Id);
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0007").ToArray();
      await Assert.That(matches.Length).IsEqualTo(1);
   }

   [Test]
   public async Task EmitsBcg0008WhenComplexValueHasNoCodecOrJsonContext()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         public sealed record PlainDto(int Id);

         [CacheKey("k:{Id}", typeof(PlainDto))]
         public readonly partial record struct MissingSerializerKey(int Id);
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0008").ToArray();
      await Assert.That(matches.Length).IsEqualTo(1);
   }

   [Test]
   public async Task EmitsBcg0009ForInvalidJsonContext()
   {
      const string source = """
         using System.Text.Json.Serialization;
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         public sealed record PlainDto(int Id);
         public sealed record OtherDto(int Id);

         [JsonSerializable(typeof(OtherDto))]
         internal sealed partial class WrongJsonContext : JsonSerializerContext;

         [CacheKey("k:{Id}", typeof(PlainDto), JsonContext = typeof(WrongJsonContext))]
         public readonly partial record struct BadJsonContextKey(int Id);
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0009").ToArray();
      await Assert.That(matches.Length).IsEqualTo(1);
   }

   [Test]
   public async Task EmitsBcg0010ForInvalidCustomCodec()
   {
      const string source = """
         using System;
         using System.Buffers;
         using Beskar.Cache.Contracts.Attributes;
         using Beskar.Cache.Contracts.Enums;
         using Beskar.Cache.Contracts.Interfaces;

         namespace Sample;

         public sealed record PlainDto(int Id);

         public sealed class NoCtorCodec : ICacheCodec<PlainDto>
         {
            public NoCtorCodec(int arg) { }
            public CacheValueKind ValueKind => CacheValueKind.RawBytes;
            public void Encode(in PlainDto value, IBufferWriter<byte> writer) { }
            public bool TryDecode(ReadOnlySpan<byte> payload, out PlainDto value) { value = new PlainDto(0); return true; }
         }

         [CacheKey("k:{Id}", typeof(PlainDto), Codec = typeof(NoCtorCodec))]
         public readonly partial record struct BadCodecKey(int Id);
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0010").ToArray();
      await Assert.That(matches.Length).IsEqualTo(1);
   }

   [Test]
   public async Task EmitsBcg0011ForUnsupportedCodecMemberOrZeroVersion()
   {
      const string source = """
         using System.Collections.Generic;
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec(Version = 0)]
         public sealed partial record ZeroVersionModel(int Id);

         [CacheCodec]
         public sealed partial record BadMemberModel(Dictionary<string, int> Map);
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0011").ToArray();
      await Assert.That(matches.Length).IsEqualTo(2);
   }

   [Test]
   public async Task EmitsBcg0012ForUnconstructibleCodecType()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec]
         public sealed partial class PrivateCtorModel
         {
            private PrivateCtorModel() { }
            public int Id { get; set; }
         }
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0012").ToArray();
      await Assert.That(matches.Length).IsEqualTo(1);
   }

   [Test]
   public async Task EmitsBcg0013ForCyclicCodecGraph()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec]
         public sealed partial class NodeA
         {
            public NodeB? Next { get; set; }
         }

         [CacheCodec]
         public sealed partial class NodeB
         {
            public NodeA? Back { get; set; }
         }
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0013").ToArray();
      await Assert.That(matches.Length).IsEqualTo(2);
   }

   [Test]
   public async Task EmitsBcg0014WarningForUnusedKeyMember()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheKey("k:{Id}", typeof(string))]
         public readonly partial record struct UnusedMemberKey(int Id, int Forgotten);
         """;

      var (_, runResult, _) = GeneratorTestHelpers.RunOnce(source);
      var matches = runResult.Diagnostics.Where(d => d.Id == "BCG0014").ToArray();
      await Assert.That(matches.Length).IsEqualTo(1);
      await Assert.That(matches[0].Severity).IsEqualTo(DiagnosticSeverity.Warning);
   }
}
