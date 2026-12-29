using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class LightRecordTests
    {
        // The world record's radiance.a carries the native Light's indirect multiplier; the camera's distance fade scales
        // only rgb.
        [Test]
        public void WorldRecord_CarriesTheIndirectMultiplierInAlpha()
        {
            var go = new GameObject("BounceLight");
            try
            {
                Light light = go.AddComponent<Light>();
                light.bounceIntensity = 2.5f;
                InfinityAdditionalLightData data = InfinityAdditionalLightData.GetOrCreate(light, false);
                data.SetShape(LightSourceShape.DefaultLocal());
                data.maxDrawDistance = 10.0f;
                data.maxDrawDistanceFade = 4.0f;
                Assert.IsTrue(LightRecordPack.PackWorld(data, go.transform.localToWorldMatrix, out LightRecord world));
                Assert.AreEqual(2.5f, world.radiance.w);
                Assert.AreEqual(-1, world.visibleLightIndex, "A world record has no visible index.");
                LightRecord view = world;
                Assert.IsTrue(LightRecordPack.ApplyView(ref view, data, 3, new Vector3(0, 0, 8)));
                Assert.AreEqual(world.radiance.x * 0.5f, view.radiance.x, 1e-5f, "8 m into a 10 m maximum with a 4 m fade keeps half.");
                Assert.AreEqual(2.5f, view.radiance.w, "The fade leaves the indirect multiplier.");
                Assert.AreEqual(3, view.visibleLightIndex);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void PackFromLightData_UsesLinearColorTimesIntensityOnce()
        {
            GameObject go = new GameObject("LightRecordTest");
            try
            {
                Light light = go.AddComponent<Light>();
                InfinityAdditionalLightData data = go.AddComponent<InfinityAdditionalLightData>();
                data.SetShape(LightSourceShape.DefaultDirectional());
                data.color = new Color(0.5f, 0.25f, 0.1f, 1.0f);
                data.useColorTemperature = false;
                data.intensity = 4.0f;
                data.shadowStrength = 0.35f;

                Assert.IsTrue(VisibleLightTestUtility.Pack(VisibleLightTestUtility.FromLight(light), data, 0, Vector3.zero, out LightRecord record));
                Assert.AreEqual(data.color.linear.r * data.intensity, record.radiance.x, 1e-4f);
                Assert.AreEqual(light.bounceIntensity, record.radiance.w, "Alpha carries the indirect multiplier.");
                Assert.IsTrue(record.IsDirectional);
                Assert.AreEqual(0.35f, record.misc.x, 1e-5f);
                Assert.AreEqual(1.0f, record.misc.y, "Only the shadow allocator fades a light's shadow.");
                Assert.AreEqual(-1, record.cookieIndex);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        // The native Light is a mirror: a write past the component reaches the culling snapshot but never the record.
        [Test]
        public void NativeLightWrites_AreNotSeenByThePack()
        {
            GameObject go = new GameObject("LightRecordAuthority");
            try
            {
                Light light = go.AddComponent<Light>();
                InfinityAdditionalLightData data = go.AddComponent<InfinityAdditionalLightData>();
                data.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Cone));
                data.color = new Color(0.5f, 0.25f, 0.1f, 1.0f);
                data.intensity = 8.0f;
                data.range = 12.0f;
                data.spotAngle = 50.0f;
                data.innerSpotAngle = 20.0f;
                data.shadowStrength = 0.7f;
                data.maxDrawDistance = 0.0f;
                Assert.IsTrue(VisibleLightTestUtility.Pack(VisibleLightTestUtility.FromLight(light), data, 0, Vector3.zero, out LightRecord expected));

                light.color = Color.blue;
                light.intensity = 100.0f;
                light.useColorTemperature = true;
                light.range = 3.0f;
                light.spotAngle = 120.0f;
                light.innerSpotAngle = 100.0f;
                light.shadowStrength = 0.1f;
                Assert.IsTrue(VisibleLightTestUtility.Pack(VisibleLightTestUtility.FromLight(light), data, 0, Vector3.zero, out LightRecord actual));

                Assert.AreEqual(expected.radiance, actual.radiance, "Radiance comes from the component.");
                Assert.AreEqual(expected.positionRange, actual.positionRange, "Range comes from the component.");
                Assert.AreEqual(expected.forward, actual.forward, "The outer angle comes from the component.");
                Assert.AreEqual(expected.right, actual.right, "The inner angle comes from the component.");
                Assert.AreEqual(expected.misc, actual.misc, "Shadow strength comes from the component.");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RealtimeRadiance_MatchesUnityLightmapperExtraction(bool useTemperature)
        {
            var go = new GameObject("LightRadianceOracle");
            bool previousLinear = GraphicsSettings.lightsUseLinearIntensity;
            bool previousTemperature = GraphicsSettings.lightsUseColorTemperature;
            try
            {
                GraphicsSettings.lightsUseLinearIntensity = true;
                GraphicsSettings.lightsUseColorTemperature = true;
                Light light = go.AddComponent<Light>();
                InfinityAdditionalLightData data = go.AddComponent<InfinityAdditionalLightData>();
                data.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional));
                data.intensity = 4;
                data.useColorTemperature = useTemperature;
                data.colorTemperature = 3500;
                foreach (Color color in new[] { Color.white, new Color(0.5f, 0.5f, 0.5f), new Color(0.2f, 0.5f, 0.8f) })
                {
                    data.color = color;
                    // The lightmapper reads the native mirror; the realtime record reads the component.
                    var extracted = new UnityEngine.Experimental.GlobalIllumination.PointLight();
                    UnityEngine.Experimental.GlobalIllumination.LightmapperUtils.Extract(light, ref extracted);
                    var expected = extracted.color;
                    Assert.IsTrue(VisibleLightTestUtility.Pack(VisibleLightTestUtility.FromLight(light), data, 0, Vector3.zero, out LightRecord record));
                    Assert.AreEqual(expected.red * expected.intensity, record.radiance.x, 1e-5f, "Red: " + color);
                    Assert.AreEqual(expected.green * expected.intensity, record.radiance.y, 1e-5f, "Green: " + color);
                    Assert.AreEqual(expected.blue * expected.intensity, record.radiance.z, 1e-5f, "Blue: " + color);
                }
            }
            finally
            {
                GraphicsSettings.lightsUseLinearIntensity = previousLinear;
                GraphicsSettings.lightsUseColorTemperature = previousTemperature;
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ShadowSliceCounts_Point6_SingleTileShapes1_Directional0()
        {
            Assert.AreEqual(6, LightRecordPack.LocalShadowSliceCount(new LightRecord()));
            Assert.AreEqual(1, LightRecordPack.LocalShadowSliceCount(new LightRecord { flags = LightRecordFlags.SpotCone }));
            Assert.AreEqual(1, LightRecordPack.LocalShadowSliceCount(new LightRecord { flags = LightRecordFlags.SpotPyramid }));
            Assert.AreEqual(1, LightRecordPack.LocalShadowSliceCount(new LightRecord { flags = LightRecordFlags.SpotBox }));
            Assert.AreEqual(1, LightRecordPack.LocalShadowSliceCount(new LightRecord { flags = LightRecordFlags.Planar }));
            Assert.AreEqual(0, LightRecordPack.LocalShadowSliceCount(new LightRecord { flags = LightRecordFlags.Directional }));
        }

        [Test]
        public void DistanceFade_FadesOverFadeLengthBeforeMaximum()
        {
            Assert.AreEqual(1.0f, LightRecordPack.DistanceFade(10, 128, 1), 1e-6f);
            Assert.AreEqual(0.5f, LightRecordPack.DistanceFade(127.5f, 128, 1), 1e-6f);
            Assert.AreEqual(0.0f, LightRecordPack.DistanceFade(129, 128, 1), 1e-6f);
            Assert.AreEqual(1.0f, LightRecordPack.DistanceFade(1000, 0, 1), 1e-6f, "Maximum 0 disables distance culling.");
        }

        [Test]
        public void LocalLight_BeyondMaximumDistance_IsNotPacked()
        {
            GameObject go = new GameObject("LightFadeTest");
            try
            {
                Light light = go.AddComponent<Light>();
                InfinityAdditionalLightData data = go.AddComponent<InfinityAdditionalLightData>();
                data.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional));
                data.maxDrawDistance = 10;
                data.maxDrawDistanceFade = 2;
                Assert.IsFalse(VisibleLightTestUtility.Pack(VisibleLightTestUtility.FromLight(light), data, 0, new Vector3(0, 0, 20), out _));
                Assert.IsTrue(VisibleLightTestUtility.Pack(VisibleLightTestUtility.FromLight(light), data, 0, new Vector3(0, 0, 9), out LightRecord record));
                Assert.AreEqual(data.ResolveRadiance().r * 0.5f, record.radiance.x, 1e-4f);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        // A beginCameraRendering callback runs after the world light set was packed: the camera's record has the light as it is then.
        [Test]
        public void ApplyView_TakesTheRadianceOfTheCamera_NotOfTheFrameStart()
        {
            GameObject go = new GameObject("PerCameraLight");
            try
            {
                Light light = go.AddComponent<Light>();
                InfinityAdditionalLightData data = go.AddComponent<InfinityAdditionalLightData>();
                data.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional));
                data.maxDrawDistance = 0;
                Assert.IsTrue(LightRecordPack.PackWorld(data, go.transform.localToWorldMatrix, out LightRecord world));
                // The world set stores a light that is off at the frame's start with no radiance.
                world.radiance = new Vector4(0, 0, 0, world.radiance.w);
                data.intensity *= 2.0f;
                Assert.IsTrue(LightRecordPack.ApplyView(ref world, data, 0, Vector3.zero));
                Color expected = data.ResolveRadiance();
                Assert.Greater(expected.r, 0.0f);
                Assert.AreEqual(expected.r, world.radiance.x, 1e-4f);
                Assert.AreEqual(expected.g, world.radiance.y, 1e-4f);
                Assert.AreEqual(expected.b, world.radiance.z, 1e-4f);
                Assert.AreEqual(light.bounceIntensity, world.radiance.w, 1e-6f, "The indirect multiplier stays.");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void HasLocalLightList_TrueWhenLocalCountPositive()
        {
            Assert.IsFalse(LightContext.HasLocalLightList(0));
            Assert.IsTrue(LightContext.HasLocalLightList(1));
            Assert.IsTrue(LightContext.HasLocalLightList(3));
        }

        // The component stores the physical light it owns; the members of the replaced design stay deleted.
        [Test]
        public void InfinityAdditionalLightData_StoresThePhysicalLight()
        {
            Assert.IsNotNull(typeof(InfinityAdditionalLightData).GetField("m_Color", BindingFlags.Instance | BindingFlags.NonPublic));
            Assert.IsNotNull(typeof(InfinityAdditionalLightData).GetField("m_Intensity", BindingFlags.Instance | BindingFlags.NonPublic));
            Assert.IsNotNull(typeof(InfinityAdditionalLightData).GetField("m_Shape", BindingFlags.Instance | BindingFlags.NonPublic));
            Assert.IsNull(typeof(InfinityAdditionalLightData).GetField("m_ShapeAuthored", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
            Assert.IsNull(typeof(InfinityAdditionalLightData).GetField("lightType", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
            Assert.IsNull(typeof(InfinityAdditionalLightData).GetMethod("OnGUIChange", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
            Assert.IsNull(typeof(InfinityAdditionalLightData).GetMethod("GetLightElement", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic));
            Assert.IsNull(typeof(InfinityAdditionalLightData).GetField("enableShadow", BindingFlags.Instance | BindingFlags.Public));
            Assert.IsNotNull(typeof(InfinityAdditionalLightData).GetField("diffuse", BindingFlags.Instance | BindingFlags.Public));
        }
    }
}
