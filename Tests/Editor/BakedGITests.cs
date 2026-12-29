using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.Pipeline.Editor;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class BakedGITests
    {
        [Test]
        public void Asset_ProbeVolumeInterface_FollowsLightProbeSystem()
        {
            var asset = ScriptableObject.CreateInstance<InfinityRenderPipelineAsset>();
            try
            {
                Assert.IsFalse(asset.supportProbeVolume, "Light Probe Groups by default");
                Assert.AreEqual(ProbeVolumeSHBands.SphericalHarmonicsL1, asset.maxSHBands);
                var serialized = new UnityEditor.SerializedObject(asset);
                serialized.FindProperty("lightProbeSystem").intValue = (int)ELightProbeSystem.ProbeVolumes;
                serialized.FindProperty("probeVolumeSHBands").intValue = (int)ProbeVolumeSHBands.SphericalHarmonicsL2;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.IsTrue(asset.supportProbeVolume);
                Assert.AreEqual(ProbeVolumeSHBands.SphericalHarmonicsL2, asset.maxSHBands);
            }
            finally
            {
                Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void Asset_GlobalIllumination_FollowsLightProbeSystem_AndExcludesProbeVolumes()
        {
            var asset = ScriptableObject.CreateInstance<InfinityRenderPipelineAsset>();
            try
            {
                Assert.IsFalse(asset.supportGlobalIllumination, "Light Probe Groups by default");
                var serialized = new UnityEditor.SerializedObject(asset);
                serialized.FindProperty("lightProbeSystem").intValue = (int)ELightProbeSystem.GlobalIllumination;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.IsTrue(asset.supportGlobalIllumination);
                Assert.IsFalse(asset.supportProbeVolume, "The light probe systems are exclusive.");
                InfinityRenderPipelineAsset.Settings settings = asset.ResolveSettings();
                Assert.IsTrue(settings.supportGlobalIllumination);
                Assert.IsFalse(settings.supportProbeVolume);
            }
            finally
            {
                Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void ProbeVolumeIntegration_DisabledWithoutProbeVolumes()
        {
            using (var integration = new ProbeVolumeIntegration(default))
            {
                Assert.IsFalse(integration.Enabled);
            }
        }

        [Test]
        public void IESIntensity_LumensSpreadOverTheEmissionSolidAngle()
        {
            var go = new GameObject("IESTest");
            try
            {
                go.AddComponent<Light>();
                var data = go.AddComponent<InfinityAdditionalLightData>();
                data.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional));
                Assert.AreEqual(1.0f, InfinityIESImporter.CandelaFromIES(data, "Lumens", 4.0f * Mathf.PI), 1e-4f);
                Assert.AreEqual(250.0f, InfinityIESImporter.CandelaFromIES(data, "Candelas", 250.0f), 1e-4f);
                data.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Cone));
                data.spotAngle = 60.0f;
                float solidAngle = 2.0f * Mathf.PI * (1.0f - Mathf.Cos(30.0f * Mathf.Deg2Rad));
                Assert.AreEqual(100.0f / solidAngle, InfinityIESImporter.CandelaFromIES(data, "Lumens", 100.0f), 1e-3f);

                Assert.AreEqual(LightUnit.Lux, InfinityIESImporter.ParseIESUnit("Lux"));
                Assert.AreEqual(LightUnit.Nits, InfinityIESImporter.ParseIESUnit(" Nits "));
                Assert.AreEqual(LightUnit.Candela, InfinityIESImporter.ParseIESUnit(null));
                Assert.AreEqual(LightUnit.Candela, InfinityIESImporter.ParseIESUnit(""));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        // The importer configures the native Light; applying the profile adds the component, which adopts that light and is
        // its authority from then on.
        [Test]
        public void ImportedIES_AdoptsTheNativeLightAndWritesTheComponent()
        {
            var go = new GameObject("IESImportTest");
            Texture2D dummyIes = new Texture2D(2, 2);
            try
            {
                Light light = go.AddComponent<Light>();
                light.type = LightType.Spot;
                light.spotAngle = 60.0f;

                InfinityIESImporter.ApplyImportedIES(light, dummyIes, true, "Lumens", 100.0f);
                Assert.IsTrue(light.TryGetComponent(out InfinityAdditionalLightData data), "Applying a profile adds the component.");
                Assert.AreEqual(EResolvedLightShape.SpotCone, LightShapeUtility.Resolve(data.shape));
                Assert.AreSame(dummyIes, data.iesProfile);
                Assert.AreEqual(60.0f, data.spotAngle, 1e-5f, "The component adopts the configured native Light.");
                Assert.AreEqual(60.0f, data.innerSpotAngle, 1e-5f);
                Assert.AreEqual(60.0f, light.innerSpotAngle, 1e-5f, "The native Light mirrors the component.");
                Assert.AreEqual(LightUnit.Lumen, data.lightUnit);
                Assert.AreEqual(100.0f, LightIntensityUtility.ToDisplayIntensity(data, data.shape, LightUnit.Lumen), 1e-2f);
                Assert.AreEqual(data.intensity, light.intensity);

                InfinityIESImporter.ApplyImportedIES(light, dummyIes, false, "Lumens", 500.0f);
                Assert.AreSame(data, go.GetComponent<InfinityAdditionalLightData>(), "A light keeps its one component.");
                Assert.AreEqual(1.0f, data.intensity, 1e-5f);
                Assert.AreEqual(1.0f, light.intensity, 1e-5f);
                Assert.AreEqual(LightUnit.Candela, data.lightUnit);

                InfinityIESImporter.ApplyImportedIES(light, dummyIes, true, "Nits", 250.0f);
                Assert.AreEqual(LightUnit.Candela, data.lightUnit, "Unsupported Spot unit falls back to canonical Candela.");
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(dummyIes);
            }
        }

        [TestCase("BaseMapShader", "Hidden/InfinityPipeline/TerrainLitBase")]
        [TestCase("BaseMapGenShader", "Hidden/InfinityPipeline/TerrainLitBasemapGen")]
        public void TerrainShader_ResolvesNativeBakingMaterialDependencies(string dependency, string expectedShader)
        {
            Shader terrain = Shader.Find("InfinityPipeline/TerrainLit");
            Assert.IsNotNull(terrain);
            Shader required = terrain.GetDependency(dependency);
            Assert.IsNotNull(required, "Unity's native terrain bake needs the basemap material chain.");
            Assert.AreSame(Shader.Find(expectedShader), required);
            var material = new Material(required);
            try
            {
                if (dependency == "BaseMapShader")
                {
                    Assert.GreaterOrEqual(material.FindPass("Meta"), 0);
                    Assert.GreaterOrEqual(material.FindPass("RasterGBufferPass"), 0);
                    Assert.GreaterOrEqual(material.FindPass("ShadowCaster"), 0);
                    Assert.GreaterOrEqual(material.FindPass("RasterDepthPass"), 0, "The terrain lays its depth down before the GBuffer pass.");
                }
                else
                {
                    // TerrainLitBase reads both basemaps: albedo and smoothness, metallic and occlusion.
                    Assert.AreEqual(2, material.passCount);
                    Assert.AreEqual("_MainTex", required.FindPassTagValue(0, new UnityEngine.Rendering.ShaderTagId("Name")).name);
                    Assert.AreEqual("_MetallicTex", required.FindPassTagValue(1, new UnityEngine.Rendering.ShaderTagId("Name")).name);
                }
            }
            finally { Object.DestroyImmediate(material); }
        }

        [TestCase("InfinityPipeline/Surface")]
        [TestCase("InfinityPipeline/TerrainLit")]
        public void SurfaceShaders_HaveMetaAndShadowCasterPasses(string shaderName)
        {
            Shader shader = Shader.Find(shaderName);
            Assert.IsNotNull(shader, shaderName);
            var material = new Material(shader);
            try
            {
                Assert.GreaterOrEqual(material.FindPass("Meta"), 0, "Meta (lightmapper)");
                Assert.GreaterOrEqual(material.FindPass("ShadowCaster"), 0, "ShadowCaster (shadow RendererList)");
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }
    }
}
