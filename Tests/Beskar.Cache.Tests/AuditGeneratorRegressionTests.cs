using Beskar.Cache.Tests.Support.Generator;
using Microsoft.CodeAnalysis;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Beskar.Cache.Tests;

public sealed class AuditGeneratorRegressionTests
{
   [Test]
   public async Task CacheKeyWithPublicKeyAndInternalValueTypeCompilesWithoutAccessibilityErrors()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec]
         internal sealed partial record InternalValueDto(int Id, string Label);

         [CacheKey("pub:{Id}", typeof(InternalValueDto))]
         public readonly partial record struct PublicKeyWithInternalValue(int Id);
         """;

      var (_, runResult, outComp) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.IsEmpty).IsTrue();

      var errors = outComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
      await Assert.That(errors.Length).IsEqualTo(0);
   }

   [Test]
   public async Task CacheKeyNestedPrivateTypeEmitsBcg0003InsteadOfCs0122()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         public sealed partial class OuterHost
         {
            [CacheKey("priv:{Id}", typeof(string))]
            private readonly partial record struct PrivateNestedKey(int Id);
         }
         """;

      var (_, runResult, outComp) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.Any(d => d.Id == "BCG0003")).IsTrue();

      var errors = outComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
      await Assert.That(errors.Length).IsEqualTo(0);
   }

   [Test]
   public async Task CacheKeyWithFastEnumInDifferentNamespaceCompilesCleanly()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;
         using Beskar.Memory.Code.EnumGenerator.Attributes;

         namespace DomainEnums
         {
            [FastEnum]
            public enum CrossNsRole : byte
            {
               Guest = 0,
               Admin = 1
            }

            public static class CrossNsRoleExtensions
            {
               public static string ToFastString(this CrossNsRole value) => value.ToString();
            }
         }

         namespace CacheKeys
         {
            [CacheKey("role:{Role}:id:{Id}", typeof(string))]
            public readonly partial record struct CrossNsRoleKey(DomainEnums.CrossNsRole Role, int Id);
         }
         """;

      var (_, runResult, outComp) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.IsEmpty).IsTrue();

      var errors = outComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
      await Assert.That(errors.Length).IsEqualTo(0);
   }

   [Test]
   public async Task CacheKeyWithNullableTypeSafeIdDoesNotCollideNullWithZeroAndSupportsClassIds()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Beskar.Memory.Code.TypeIdGenerator.Interfaces
         {
            public interface ITypeSafeIdentifier<TUnderlying>
            {
               TUnderlying Value { get; }
            }
         }

         namespace Sample
         {
            public readonly record struct StructOrderId(int Value) : Beskar.Memory.Code.TypeIdGenerator.Interfaces.ITypeSafeIdentifier<int>;

            public sealed record ClassTenantId(string Value) : Beskar.Memory.Code.TypeIdGenerator.Interfaces.ITypeSafeIdentifier<string>;

            [CacheKey("ord:{OrderId}", typeof(string))]
            public readonly partial record struct NullableStructIdKey(StructOrderId? OrderId);

            [CacheKey("ten:{TenantId}", typeof(string))]
            public readonly partial record struct NullableClassIdKey(ClassTenantId? TenantId);
         }
         """;

      var (_, runResult, outComp) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.IsEmpty).IsTrue();

      var errors = outComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
      await Assert.That(errors.Length).IsEqualTo(0);

      var structKeyGenerated = runResult.GeneratedTrees
         .First(t => t.FilePath.Contains("NullableStructIdKey", StringComparison.Ordinal))
         .ToString();
      await Assert.That(structKeyGenerated.Contains(": default", StringComparison.Ordinal)).IsFalse();
   }

   [Test]
   public async Task CacheCodecHandlesRequiredMembersWithoutSetsRequiredMembersIgnoredRequiredAndRefCtorParams()
   {
      const string source1 = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec]
         public sealed partial class RequiredWithCtorNoAttr
         {
            public required int Id { get; init; }
            public RequiredWithCtorNoAttr(int id) { Id = id; }
         }
         """;

      var (_, res1, comp1) = GeneratorTestHelpers.RunOnce(source1);
      var err1 = comp1.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
      await Assert.That(res1.Diagnostics.Any(d => d.Id == "BCG0012") || err1.Length == 0).IsTrue();
      await Assert.That(err1.Length).IsEqualTo(0);

      const string source2 = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec]
         public sealed partial class IgnoredRequiredModel
         {
            public int Id { get; init; }

            [CacheIgnore]
            public required string Secret { get; init; }
         }
         """;

      var (_, res2, comp2) = GeneratorTestHelpers.RunOnce(source2);
      await Assert.That(res2.Diagnostics.Any(d => d.Id == "BCG0012")).IsTrue();
      await Assert.That(comp2.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Count()).IsEqualTo(0);

      const string source3 = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Sample;

         [CacheCodec]
         public sealed partial class RefParamCtorModel
         {
            public int Id { get; init; }
            public RefParamCtorModel(ref int id) { Id = id; }
         }
         """;

      var (_, res3, comp3) = GeneratorTestHelpers.RunOnce(source3);
      await Assert.That(res3.Diagnostics.Any(d => d.Id == "BCG0012")).IsTrue();
      await Assert.That(comp3.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Count()).IsEqualTo(0);
   }

   [Test]
   public async Task CacheCodecHandlesPropertyHidingWithNewAndNullableReferenceTypeSafeId()
   {
      const string source = """
         using Beskar.Cache.Contracts.Attributes;

         namespace Beskar.Memory.Code.TypeIdGenerator.Interfaces
         {
            public interface ITypeSafeIdentifier<TUnderlying>
            {
               TUnderlying Value { get; }
            }
         }

         namespace Sample
         {
            public sealed record ClassCodeId(int Value) : Beskar.Memory.Code.TypeIdGenerator.Interfaces.ITypeSafeIdentifier<int>;

            public partial class BaseRecordModel
            {
               public int Code { get; set; }
            }

            [CacheCodec]
            public sealed partial class DerivedHidingModel : BaseRecordModel
            {
               public new string Code { get; set; } = string.Empty;
               public ClassCodeId? ExternalId { get; set; }
            }
         }
         """;

      var (_, runResult, outComp) = GeneratorTestHelpers.RunOnce(source);
      await Assert.That(runResult.Diagnostics.IsEmpty).IsTrue();

      var errors = outComp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
      await Assert.That(errors.Length).IsEqualTo(0);

      var generated = runResult.GeneratedTrees[0].ToString();
      await Assert.That(generated.Contains("if (__opt1 is null)", StringComparison.Ordinal)).IsTrue();
   }

   [Test]
   public async Task CacheCodecRejectsInvalidUtf8OversizedGuidListAmplificationAndRoundTripsEmptyStructArray()
   {
      var model = new TestAuditCodecModel
      {
         Ids = [Guid.NewGuid()],
         Markers = new TestEmptyStruct[20],
         Name = "valid"
      };

      var writer = new System.Buffers.ArrayBufferWriter<byte>(128);
      TestAuditCodecModel.CacheCodec.Encode(in model, writer);
      var encoded = writer.WrittenSpan.ToArray();

      var roundTripped = TestAuditCodecModel.CacheCodec.TryDecode(encoded, out var decoded);
      await Assert.That(roundTripped).IsTrue();
      await Assert.That(decoded is not null && decoded.Markers.Length == 20).IsTrue();

      var invalidUtf8Payload = encoded.ToArray();
      invalidUtf8Payload[^2] = 0xFF;
      invalidUtf8Payload[^1] = 0xFE;
      await Assert.That(TestAuditCodecModel.CacheCodec.TryDecode(invalidUtf8Payload, out _)).IsFalse();

      var ampPayload = new byte[1 + 4 + 10000];
      ampPayload[0] = 1;
      System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(ampPayload.AsSpan(1, 4), 10000);

      _ = TestAuditCodecModel.CacheCodec.TryDecode(ampPayload, out _);

      var before = GC.GetAllocatedBytesForCurrentThread();
      var ampOk = TestAuditCodecModel.CacheCodec.TryDecode(ampPayload, out _);
      var after = GC.GetAllocatedBytesForCurrentThread();

      await Assert.That(ampOk).IsFalse();
      await Assert.That(after - before).IsLessThan(4096L);
   }
}
