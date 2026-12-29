using System.Collections.Generic;
using InfinityTech.Rendering.Editor.Build;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class ShaderStrippingTests
    {
        [Test]
        public void LitAndTerrain_DeclareClusteredDecals()
        {
            foreach (string shaderName in new[] { "InfinityPipeline/Surface", "InfinityPipeline/TerrainLit" })
            {
                Shader shader = Shader.Find(shaderName);
                Assert.IsNotNull(shader, shaderName);
                LocalKeyword keyword = shader.keywordSpace.FindKeyword("_CLUSTERED_DECALS");
                Assert.IsTrue(keyword.isValid, shaderName);
                Assert.IsTrue(keyword.isOverridable, shaderName);
            }
        }

        [TestCase("InfinityPipeline/Surface")]
        [TestCase("InfinityPipeline/TerrainLit")]
        public void ProbeVolumeShaders_DeclareGlobalBands(string shaderName)
        {
            Shader shader = Shader.Find(shaderName);
            Assert.IsNotNull(shader, shaderName);
            foreach (string name in new[] { "PROBE_VOLUMES_L1", "PROBE_VOLUMES_L2", "GLOBAL_ILLUMINATION_L1" })
            {
                LocalKeyword keyword = shader.keywordSpace.FindKeyword(name);
                Assert.IsTrue(keyword.isValid, shaderName + ": " + name);
                Assert.IsTrue(keyword.isOverridable, "Pipeline global keywords must control " + shaderName + ": " + name);
            }
        }

        private static Shader LoadFixture(string lightMode, bool infinityTagged)
        {
            string file = (infinityTagged ? "Infinity" : "Untagged") + (lightMode.Length == 0 ? "Empty" : lightMode);
            string path = "Packages/com.infinity.render-pipeline/Tests/Editor/Fixtures/ShaderStripping/" + file + ".shader";
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            Assert.IsNotNull(shader, path);
            Assert.AreEqual(path, AssetDatabase.GetAssetPath(shader));
            Assert.IsFalse(ShaderUtil.ShaderHasError(shader));
            Assert.AreEqual(1, shader.subshaderCount);
            Assert.AreEqual(1, shader.passCount);
            Assert.AreEqual(infinityTagged ? new ShaderTagId("InfinityRenderPipeline") : ShaderTagId.none,
                shader.FindSubshaderTagValue(0, new ShaderTagId("RenderPipeline")));
            Assert.AreEqual(new ShaderTagId(lightMode), shader.FindPassTagValue(0, 0, new ShaderTagId("LightMode")));
            return shader;
        }

        [Test]
        public void ActualShaderCallback_StripsUnusedLightModeInInfinitySubShader()
        {
            Assert.IsTrue(InfinityShaderStripper.IsInfinityActive);
            Shader used = LoadFixture("RasterGBufferPass", true);
            Shader unused = LoadFixture("ForwardBase", true);
            var usedVariants = new List<UnityEditor.Rendering.ShaderCompilerData> { default, default };
            new InfinityShaderStripper().OnProcessShader(used, default, usedVariants);
            Assert.AreEqual(2, usedVariants.Count, "GBufferPass is drawn by the pipeline and must be kept.");
            var unusedVariants = new List<UnityEditor.Rendering.ShaderCompilerData> { default, default };
            new InfinityShaderStripper().OnProcessShader(unused, default, unusedVariants);
            Assert.AreEqual(0, unusedVariants.Count, "ForwardBase is never drawn by InfinityRP and must be stripped.");
        }

        [TestCase("", true)]
        [TestCase("ShadowCaster", true)]
        [TestCase("MotionVectors", true)]
        [TestCase("SRPDefaultUnlit", true)]
        [TestCase("Meta", true)]
        [TestCase("RasterTerrainAdd", false)]
        [TestCase("SystemLUT", false)]
        public void ActualShaderCallback_PreservesNativeAndSystemPasses(string pass, bool infinityTagged)
        {
            Assert.IsTrue(InfinityShaderStripper.IsInfinityActive, "This integration fixture requires the Infinity Editor project.");
            Shader shader = LoadFixture(pass, infinityTagged);
            var variants = new List<UnityEditor.Rendering.ShaderCompilerData> { default, default };
            // A single real pass gives default ShaderSnippetData the correct public 0/0 identity.
            new InfinityShaderStripper().OnProcessShader(shader, default, variants);
            Assert.AreEqual(2, variants.Count);
        }

        [TestCase("ForwardBase")]
        [TestCase("RasterTerrainAdd")]
        [TestCase("SystemLUT")]
        public void ActualShaderCallback_StripsUndrawnLightModesOnlyInInfinitySubShader(string pass)
        {
            Assert.IsTrue(InfinityShaderStripper.IsInfinityActive);
            Shader shader = LoadFixture(pass, true);
            var variants = new List<UnityEditor.Rendering.ShaderCompilerData> { default, default };
            new InfinityShaderStripper().OnProcessShader(shader, default, variants);
            Assert.AreEqual(0, variants.Count);
        }

        [Test]
        public void ActualShaderCallback_PreservesRealUnlitPassIdentity()
        {
            Assert.IsTrue(InfinityShaderStripper.IsInfinityActive);
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.infinity.render-pipeline/Shaders/Surface/Unlit.infinityshader");
            Assert.IsNotNull(shader);
            Assert.AreEqual(new ShaderTagId("SRPDefaultUnlit"), shader.FindPassTagValue(0, 0, new ShaderTagId("LightMode")));
            var variants = new List<UnityEditor.Rendering.ShaderCompilerData> { default, default };
            new InfinityShaderStripper().OnProcessShader(shader, default, variants);
            Assert.AreEqual(2, variants.Count);
        }

        [Test]
        public void ActualShaderCallback_StripsOnlyExclusivelyForeignSubShaders()
        {
            Assert.IsTrue(InfinityShaderStripper.IsInfinityActive);
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.infinity.render-pipeline/Tests/Editor/Fixtures/ForeignPipeline.shader");
            Assert.IsNotNull(shader);
            var variants = new List<UnityEditor.Rendering.ShaderCompilerData> { default, default };
            new InfinityShaderStripper().OnProcessShader(shader, default, variants);
            Assert.AreEqual(0, variants.Count);
        }

        [Test]
        public void ActualComputeCallback_KeepsReferencedKernelAndPreflightChecksResources()
        {
            Assert.IsTrue(InfinityShaderStripper.IsInfinityActive);
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/com.infinity.render-pipeline/Shaders/Mesh/Compute_MeshDrawPipeline.compute");
            Assert.IsNotNull(shader);
            var variants = new List<UnityEditor.Rendering.ShaderCompilerData> { default };
            new InfinityComputeShaderStripper().OnProcessComputeShader(shader, "MeshDrawPipeline", variants);
            Assert.AreEqual(1, variants.Count);
            Assert.DoesNotThrow(() => new InfinityBuildPreprocessor().OnPreprocessBuild(null));
        }
    }
}
