using Beskar.Cache.Generator.Helpers.Diagnostics;
using Beskar.Cache.Generator.Helpers.Memory;
using Beskar.Cache.Generator.Models;
using Beskar.Cache.Generator.Rendering;
using Microsoft.CodeAnalysis;

namespace Beskar.Cache.Generator;

public sealed partial class CacheGenerator
{
   private static void RenderDiagnostics(
      SourceProductionContext context,
      SequenceArray<DiagnosticSpec> diagnostics)
   {
      context.DispatchDiagnostics(DescriptorLookup, diagnostics);
   }

   private static void RenderCacheKey(
      SourceProductionContext context,
      in CacheKeySpec spec)
   {
      var renderer = new CacheKeyRenderer(context)
      {
         Spec = spec
      };

      renderer.Render(spec.HintName);
   }

   private static void RenderCacheCodec(
      SourceProductionContext context,
      in CacheCodecSpec spec)
   {
      var renderer = new CacheCodecRenderer(context)
      {
         Spec = spec
      };

      renderer.Render(spec.HintName);
   }
}
