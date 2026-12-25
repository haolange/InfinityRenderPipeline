using System;
using System.IO;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using InfinityTech.Rendering.Pipeline;
using InfinityTech.Rendering.Volume;
using static InfinityTech.Rendering.Pipeline.Tests.VolumeTestUtility;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class ScreenSpaceDenoiseTests
    {
        [Test]
        public void IsActive_GatesGTAORequest()
        {
            ScreenSpaceAmbientOcclusion ssao = ScriptableObject.CreateInstance<ScreenSpaceAmbientOcclusion>();
            try
            {
                ssao.active = true;
                Assert.IsFalse(VolumeComponentActive(ssao));
                Assert.IsFalse(ScreenSpaceModeUtility.ShouldRequestGTAO(ssao));

                ssao.enable.value = true;
                Assert.IsTrue(VolumeComponentActive(ssao));
                Assert.IsTrue(ScreenSpaceModeUtility.ShouldRequestGTAO(ssao));

                ssao.active = false;
                Assert.IsFalse(ScreenSpaceModeUtility.ShouldRequestGTAO(ssao));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(ssao);
            }
        }

        [Test]
        public void ScreenSpaceReflection_ResolveReusesAtLeastTwoRaysByDefault()
        {
            ScreenSpaceReflection ssr = ScriptableObject.CreateInstance<ScreenSpaceReflection>();
            try
            {
                Assert.GreaterOrEqual(ssr.ResolveSamples.value, 2);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(ssr);
            }
        }

        // SSR and SSGI sample already-lit color. Every surface-shading pass composes its indirect terms through
        // ScreenSpaceLighting.hlsl: the material and screen occlusion apply once, then the screen-space signal replaces the
        // occluded term by its confidence; nothing occludes the replacement.
        [Test]
        public void IndirectComposition_OccludesOnceBeforeScreenSpaceReplacement()
        {
            string source = ReadPackageFile("Shaders/Library/Lighting/ScreenSpaceLighting.hlsl");
            AssertOccludedOnceBefore(source, "diffuseColor * irradiance * materialOcclusion * screenSpace.occlusion;",
                "indirect * (1 - saturate(screenSpace.indirectDiffuse.a))");
            AssertOccludedOnceBefore(source, "radiance *= SpecularOcclusion(screenSpace.occlusion, perceptualRoughness, NoV);",
                "radiance * (1 - reflectionWeight) + screenSpace.reflection;");
            int lastReplacement = source.IndexOf("radiance * (1 - reflectionWeight) + screenSpace.reflection;", StringComparison.Ordinal);
            Assert.AreEqual(-1, source.IndexOf("occlusion", lastReplacement, StringComparison.OrdinalIgnoreCase), "Nothing after the replacement applies occlusion again.");

            // Deferred shading keeps the geometry draw's indirect diffuse through the blend factor: the same occlusion and
            // SSGI confidence, applied once.
            string deferred = ReadPackageFile("Shaders/Pass/Lighting/DeferredShading.shader");
            StringAssert.Contains("float alpha = screenSpace.occlusion * (1.0 - saturate(screenSpace.indirectDiffuse.a));", deferred);
            StringAssert.Contains("EvaluateEnvironmentSpecular(shading,", deferred);
            string forward = ReadPackageFile("Shaders/Library/Pass/ForwardShading.hlsl");
            StringAssert.Contains("EvaluateEnvironmentDiffuse(shading, baked, screenSpace)", forward);
            StringAssert.Contains("EvaluateEnvironmentSpecular(shading,", forward);
        }

        [Test]
        public void SurfaceLighting_ReadsOptionalInputsOnlyWhenTheirFeaturesRecord()
        {
            string source = ReadPackageFile("Runtime/Pipeline/Pass/Lighting/SurfaceLightingInputs.cs");
            // The feature set decides whether an optional input exists; QueryTexture then fails loudly if the producer did not register it.
            StringAssert.Contains("hasOcclusion = opaque && (context.features.ShouldRecord(EFrameFeature.GTAO) || context.features.ShouldRecord(EFrameFeature.RTAO)),", source);
            StringAssert.Contains("hasIndirectDiffuse = opaque && context.features.ShouldRecord(EFrameFeature.SSGI),", source);
            StringAssert.Contains("hasReflection = opaque && context.features.ShouldRecord(EFrameFeature.SSR),", source);
            StringAssert.Contains("hasContactSun = contact && context.lights.SunHasContactShadow,", source);
            StringAssert.Contains("hasContactMask = contact && context.lights.ContactLightCount > 0,", source);
            AssertGatedQuery(source, "hasOcclusion", "occlusionHandle", "OcclusionBuffer");
            AssertGatedQuery(source, "hasIndirectDiffuse", "ssgiTextureHandle", "SSGIBuffer");
            AssertGatedQuery(source, "hasReflection", "ssrTextureHandle", "SSRBuffer");
            AssertGatedQuery(source, "hasContactSun", "contactShadowSunHandle", "ContactShadowBuffer");
            AssertGatedQuery(source, "hasContactMask", "contactShadowMaskHandle", "ContactShadowMaskBuffer");
            StringAssert.DoesNotContain("TryQueryTexture(", source);
        }

        private static string ReadPackageFile(string path)
        {
            string fullPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../Packages/com.infinity.render-pipeline", path));
            Assert.IsTrue(File.Exists(fullPath), fullPath);
            return File.ReadAllText(fullPath);
        }

        private static void AssertOccludedOnceBefore(string source, string occlusionProduct, string replacement)
        {
            int product = source.IndexOf(occlusionProduct, StringComparison.Ordinal);
            int replaced = source.IndexOf(replacement, StringComparison.Ordinal);
            Assert.GreaterOrEqual(product, 0, occlusionProduct);
            Assert.AreEqual(-1, source.IndexOf(occlusionProduct, product + 1, StringComparison.Ordinal), occlusionProduct + " appears once.");
            Assert.Greater(replaced, product, replacement + " follows " + occlusionProduct);
        }

        // The only query of the buffer sits inside the feature's branch.
        private static void AssertGatedQuery(string source, string flag, string handle, string buffer)
        {
            string query = "graph.scoper.QueryTexture(InfinityShaderIDs." + buffer + ");";
            string pattern = @"if \(inputs\." + flag + @"\)\s*\{\s*inputs\." + handle + @" = " + Regex.Escape(query);
            Assert.IsTrue(Regex.IsMatch(source, pattern), flag + " gates the query of " + buffer);
            Assert.AreEqual(1, Regex.Matches(source, Regex.Escape("QueryTexture(InfinityShaderIDs." + buffer + ")")).Count, buffer + " is queried once.");
        }
    }
}
