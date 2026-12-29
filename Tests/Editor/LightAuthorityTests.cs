using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // InfinityAdditionalLightData is the light's authority; the native Light is the mirror ApplyToNative writes.
    [TestFixture]
    public class LightAuthorityTests
    {
        // Every public setter and SetShape, each with a value that differs from the previous native value and that a
        // native Light stores exactly (inside its own clamped ranges).
        private static (string name, System.Action edit)[] Edits(InfinityAdditionalLightData lightData, Texture cookie)
        {
            LightSourceShape cone = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Cone);
            cone.sourceRadius = 0.1f;
            LightSourceShape rect = LightSourceShape.DefaultLocal(ELocalLightEmitter.Rectangle, ELocalLightDistribution.Hemisphere);
            rect.sourceWidth = 2.0f;
            rect.sourceHeight = 0.5f;
            LightSourceShape sun = LightSourceShape.DefaultDirectional();
            sun.sourceAngle = 1.5f;
            return new (string name, System.Action edit)[]
            {
                ("SetShape(Cone)", () => lightData.SetShape(cone)),
                ("color", () => lightData.color = new Color(0.8f, 0.4f, 0.2f, 1.0f)),
                ("colorTemperature", () => lightData.colorTemperature = 4500.0f),
                ("useColorTemperature", () => lightData.useColorTemperature = true),
                ("intensity", () => lightData.intensity = 42.0f),
                ("lightUnit", () => lightData.lightUnit = LightUnit.Lumen),
                ("luxAtDistance", () => lightData.luxAtDistance = 2.5f),
                ("range", () => lightData.range = 17.0f),
                ("spotAngle", () => lightData.spotAngle = 70.0f),
                ("innerSpotAngle", () => lightData.innerSpotAngle = 25.0f),
                ("castShadows", () => lightData.castShadows = true),
                ("shadowStrength", () => lightData.shadowStrength = 0.6f),
                ("shadowBias", () => lightData.shadowBias = 0.3f),
                ("shadowNormalBias", () => lightData.shadowNormalBias = 1.2f),
                ("shadowNearPlane", () => lightData.shadowNearPlane = 0.5f),
                ("cookie", () => lightData.cookie = cookie),
                ("cookieSize", () => lightData.cookieSize = new Vector2(4.0f, 6.0f)),
                ("shadowLayer", () => lightData.shadowLayer = ERenderingLayer.LightLayer2),
                ("SetShape(Rect)", () => lightData.SetShape(rect)),
                ("SetShape(Directional)", () => lightData.SetShape(sun)),
                ("castShadows off", () => lightData.castShadows = false),
            };
        }

        private static void AssertMirrored(Light light, InfinityAdditionalLightData lightData, string edit)
        {
            Assert.AreEqual(LightShapeUtility.NativeType(lightData.shape), light.type, edit + ": type");
            Assert.IsFalse(LightShapeUtility.ApplyToUnityLight(light, lightData.shape), edit + ": shape radius, area size and sun angle");
            Assert.AreEqual(lightData.color, light.color, edit + ": color");
            Assert.AreEqual(lightData.colorTemperature, light.colorTemperature, edit + ": colorTemperature");
            Assert.AreEqual(lightData.useColorTemperature, light.useColorTemperature, edit + ": useColorTemperature");
            Assert.AreEqual(lightData.intensity, light.intensity, edit + ": intensity");
            Assert.AreEqual(lightData.lightUnit, light.lightUnit, edit + ": lightUnit");
            Assert.AreEqual(lightData.luxAtDistance, light.luxAtDistance, edit + ": luxAtDistance");
            Assert.AreEqual(lightData.range, light.range, edit + ": range");
            Assert.AreEqual(lightData.spotAngle, light.spotAngle, edit + ": spotAngle");
            Assert.AreEqual(lightData.innerSpotAngle, light.innerSpotAngle, edit + ": innerSpotAngle");
            Assert.AreEqual(lightData.castShadows, light.shadows != LightShadows.None, edit + ": shadows");
            Assert.AreEqual(lightData.shadowStrength, light.shadowStrength, edit + ": shadowStrength");
            Assert.AreEqual(lightData.shadowBias, light.shadowBias, edit + ": shadowBias");
            Assert.AreEqual(lightData.shadowNormalBias, light.shadowNormalBias, edit + ": shadowNormalBias");
            Assert.AreEqual(lightData.shadowNearPlane, light.shadowNearPlane, edit + ": shadowNearPlane");
            Assert.AreSame(lightData.cookie, light.cookie, edit + ": cookie");
            Assert.AreEqual(lightData.cookieSize, light.cookieSize2D, edit + ": cookieSize2D");
            Assert.AreEqual((int)lightData.shadowLayer, light.renderingLayerMask, edit + ": renderingLayerMask");
        }

        [Test]
        public void EverySetterAndSetShape_MirrorsEveryFieldIntoTheNativeLight()
        {
            var go = new GameObject("LightAuthority.Mirror");
            var cookie = new Texture2D(4, 4);
            try
            {
                Light light = go.AddComponent<Light>();
                var lightData = go.AddComponent<InfinityAdditionalLightData>();
                foreach (var (name, edit) in Edits(lightData, cookie))
                {
                    edit();
                    AssertMirrored(light, lightData, name);
                }
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(cookie);
            }
        }

        // Spot, Rectangle and Directional cover the shape-derived native fields: shape radius, area size and sun angle.
        [TestCase(LightType.Spot, EResolvedLightShape.SpotCone)]
        [TestCase(LightType.Rectangle, EResolvedLightShape.Rect)]
        [TestCase(LightType.Directional, EResolvedLightShape.Directional)]
        public void AdoptNativeLight_CopiesEveryMirroredField_AndTheMirrorThenChangesNothing(LightType type, EResolvedLightShape expectedShape)
        {
            var go = new GameObject("LightAuthority.Adopt");
            var cookie = new Texture2D(4, 4);
            try
            {
                Light light = go.AddComponent<Light>();
                var lightData = go.AddComponent<InfinityAdditionalLightData>();
                // Configured after the component exists, so only the explicit adoption can carry these values.
                light.type = type;
                light.shapeRadius = 0.15f;
                light.areaSize = new Vector2(2.5f, 0.75f);
                light.shadowAngle = 1.5f;
                light.color = new Color(0.3f, 0.6f, 0.9f, 1.0f);
                light.colorTemperature = 3200.0f;
                light.useColorTemperature = true;
                light.intensity = 42.0f;
                light.lightUnit = LightUnit.Lumen;
                light.luxAtDistance = 3.0f;
                light.range = 17.0f;
                light.spotAngle = 70.0f;
                light.innerSpotAngle = 25.0f;
                light.shadows = LightShadows.Soft;
                light.shadowStrength = 0.4f;
                light.shadowBias = 0.2f;
                light.shadowNormalBias = 0.9f;
                light.shadowNearPlane = 0.6f;
                light.cookie = cookie;
                light.cookieSize2D = new Vector2(4.0f, 6.0f);
                light.renderingLayerMask = (int)(ERenderingLayer.LightLayer1 | ERenderingLayer.LightLayer2);

                lightData.AdoptNativeLight();

                string native = EditorJsonUtility.ToJson(light);
                lightData.ApplyToNative();
                Assert.AreEqual(native, EditorJsonUtility.ToJson(light), "An adopted light is in sync: the mirror changes no native value.");

                LightSourceShape shape = lightData.shape;
                Assert.AreEqual(expectedShape, LightShapeUtility.Resolve(shape));
                switch (expectedShape)
                {
                    case EResolvedLightShape.SpotCone:
                        Assert.AreEqual(0.15f, shape.sourceRadius, 1e-6f);
                        break;
                    case EResolvedLightShape.Rect:
                        Assert.AreEqual(2.5f, shape.sourceWidth, 1e-6f);
                        Assert.AreEqual(0.75f, shape.sourceHeight, 1e-6f);
                        break;
                    case EResolvedLightShape.Directional:
                        Assert.AreEqual(1.5f, shape.sourceAngle, 1e-6f);
                        break;
                }
                Assert.AreEqual(new Color(0.3f, 0.6f, 0.9f, 1.0f), lightData.color);
                Assert.AreEqual(3200.0f, lightData.colorTemperature);
                Assert.IsTrue(lightData.useColorTemperature);
                Assert.AreEqual(42.0f, lightData.intensity);
                Assert.AreEqual(LightUnit.Lumen, lightData.lightUnit);
                Assert.AreEqual(3.0f, lightData.luxAtDistance);
                Assert.AreEqual(17.0f, lightData.range);
                Assert.AreEqual(70.0f, lightData.spotAngle);
                Assert.AreEqual(25.0f, lightData.innerSpotAngle);
                Assert.IsTrue(lightData.castShadows);
                Assert.AreEqual(0.4f, lightData.shadowStrength);
                Assert.AreEqual(0.2f, lightData.shadowBias);
                Assert.AreEqual(0.9f, lightData.shadowNormalBias);
                Assert.AreEqual(0.6f, lightData.shadowNearPlane);
                Assert.AreSame(cookie, lightData.cookie);
                Assert.AreEqual(new Vector2(4.0f, 6.0f), lightData.cookieSize);
                Assert.AreEqual(ERenderingLayer.LightLayer1 | ERenderingLayer.LightLayer2, lightData.shadowLayer);
                AssertMirrored(light, lightData, "AdoptNativeLight");
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(cookie);
            }
        }

        [Test]
        public void ApplyToNative_KeepsAnExistingHardShadowChoice()
        {
            var go = new GameObject("LightAuthority.HardShadows");
            try
            {
                Light light = go.AddComponent<Light>();
                var lightData = go.AddComponent<InfinityAdditionalLightData>();
                light.shadows = LightShadows.Hard;
                lightData.AdoptNativeLight();
                Assert.IsTrue(lightData.castShadows);

                lightData.ApplyToNative();
                Assert.AreEqual(LightShadows.Hard, light.shadows, "An in-sync light keeps its native hard shadows.");
                lightData.castShadows = true;
                Assert.AreEqual(LightShadows.Hard, light.shadows, "Setting the value the light already has writes nothing.");
                lightData.castShadows = false;
                Assert.AreEqual(LightShadows.None, light.shadows);
                lightData.castShadows = true;
                Assert.AreEqual(LightShadows.Soft, light.shadows, "Turning shadows on writes the native soft choice.");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ResolveRadiance_IsLinearColorTimesTemperatureTimesIntensity(bool useTemperature)
        {
            var go = new GameObject("LightAuthority.Radiance");
            try
            {
                go.AddComponent<Light>();
                var lightData = go.AddComponent<InfinityAdditionalLightData>();
                var color = new Color(0.8f, 0.4f, 0.2f, 0.5f);
                lightData.color = color;
                lightData.colorTemperature = 3000.0f;
                lightData.useColorTemperature = useTemperature;
                lightData.intensity = 5.0f;

                Color tint = useTemperature ? Mathf.CorrelatedColorTemperatureToRGB(3000.0f) : Color.white;
                Color linear = color.linear;
                Color radiance = lightData.ResolveRadiance();
                Assert.AreEqual(linear.r * tint.r * 5.0f, radiance.r, 1e-5f);
                Assert.AreEqual(linear.g * tint.g * 5.0f, radiance.g, 1e-5f);
                Assert.AreEqual(linear.b * tint.b * 5.0f, radiance.b, 1e-5f);
                Assert.AreEqual(1.0f, radiance.a, "Alpha is 1 whatever the color's alpha.");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void EverySetter_AdvancesTheEditRevision()
        {
            var go = new GameObject("LightAuthority.Revision");
            var cookie = new Texture2D(4, 4);
            try
            {
                go.AddComponent<Light>();
                var lightData = go.AddComponent<InfinityAdditionalLightData>();
                foreach (var (name, edit) in Edits(lightData, cookie))
                {
                    int before = InfinityAdditionalLightData.s_Revision;
                    edit();
                    Assert.Greater(InfinityAdditionalLightData.s_Revision, before, name);
                }
                int beforeDistance = InfinityAdditionalLightData.s_Revision;
                lightData.shadowDistance = 25.0f;
                Assert.Greater(InfinityAdditionalLightData.s_Revision, beforeDistance, "shadowDistance");
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(cookie);
            }
        }

        [Test]
        public void EnableCycle_DoesNotWriteTheNativeLight()
        {
            var go = new GameObject("LightAuthority.EnableCycle");
            try
            {
                Light light = go.AddComponent<Light>();
                var lightData = go.AddComponent<InfinityAdditionalLightData>();
                ulong lightId = lightData.lightId;
                float componentIntensity = lightData.intensity;
                float componentRange = lightData.range;
                float nativeIntensity = componentIntensity + 5.0f;
                float nativeRange = componentRange + 3.0f;
                light.intensity = nativeIntensity;
                light.range = nativeRange;

                lightData.enabled = false;
                Assert.IsFalse(InfinityAdditionalLightData.s_Registry.Contains(lightId));
                lightData.enabled = true;
                Assert.IsTrue(InfinityAdditionalLightData.s_Registry.Contains(lightId), "Re-enabling registers the light again.");

                Assert.AreEqual(nativeIntensity, light.intensity, "Enabling, as on load, never writes the native Light.");
                Assert.AreEqual(nativeRange, light.range, "Enabling, as on load, never writes the native Light.");
                Assert.AreEqual(componentIntensity, lightData.intensity, "A native write does not reach the component.");
                Assert.AreEqual(componentRange, lightData.range, "A native write does not reach the component.");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void LightWithoutData_BakesNothing()
        {
            var go = new GameObject("LightAuthority.WithoutData");
            try
            {
                Light light = go.AddComponent<Light>();
                light.lightmapBakeType = LightmapBakeType.Baked;
                using var output = new Unity.Collections.NativeArray<UnityEngine.Experimental.GlobalIllumination.LightDataGI>(1, Unity.Collections.Allocator.Temp);
                InfinityLightmapperDelegate.Delegate(new[] { light }, output);
                Assert.AreEqual(UnityEngine.Experimental.GlobalIllumination.LightMode.Unknown, output[0].mode,
                    "A Light without Infinity Light Data is not an InfinityRP light.");
                Assert.AreEqual(light.GetEntityId(), output[0].entityId);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
