using System;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Rendering.SceneModules;
using Object = UnityEngine.Object;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class SkyLightTests
    {
        private const string ViewContractShaderPath = "Packages/com.infinity.render-pipeline/Tests/Editor/Shaders/ViewUniformContract.compute";

        [Test]
        public void ResolveActive_OrdersByPriorityThenSmallestEntityId_RegardlessOfEnableOrder()
        {
            var module = new SkyLightModule();
            var objects = new GameObject[3];
            try
            {
                var components = new SkyLight[3];
                for (int i = 0; i < 3; ++i)
                {
                    objects[i] = new GameObject("SkyLight_" + i);
                    components[i] = objects[i].AddComponent<SkyLight>();
                    components[i].priority = 0;
                }

                // Force reverse registry re-enable so tie breaking cannot depend on registration order.
                for (int i = 2; i >= 0; --i)
                {
                    components[i].enabled = false;
                    components[i].enabled = true;
                }

                module.Prepare();
                module.Commit();

                Assert.IsTrue(module.ResolveActive(out SkyLight equalPriorityWinner));
                ulong smallestId = ulong.MaxValue;
                SkyLight expectedById = null;
                for (int i = 0; i < components.Length; ++i)
                {
                    ulong id = UnityEntityId.ToUInt64(components[i]);
                    if (id < smallestId)
                    {
                        smallestId = id;
                        expectedById = components[i];
                    }
                }
                Assert.AreSame(expectedById, equalPriorityWinner);

                components[2].priority = 10;
                Assert.IsTrue(module.ResolveActive(out SkyLight highPriorityWinner));
                Assert.AreSame(components[2], highPriorityWinner);

                components[2].enabled = false;
                Assert.IsTrue(module.ResolveActive(out SkyLight fallbackWinner));
                Assert.AreNotSame(components[2], fallbackWinner);
            }
            finally
            {
                for (int i = 0; i < objects.Length; ++i)
                {
                    if (objects[i] != null)
                    {
                        Object.DestroyImmediate(objects[i]);
                    }
                }
            }
        }

        [Test]
        public void CustomSkyIBLKey_IgnoresTintIntensityRotationAndCompositionFlags()
        {
            var cubeA = new Cubemap(16, TextureFormat.RGBAHalf, false);
            var cubeB = new Cubemap(16, TextureFormat.RGBAHalf, false);
            var go = new GameObject("SkyLight_KeyTest");
            try
            {
                var skyLight = go.AddComponent<SkyLight>();
                skyLight.sourceMode = ESkyLightSource.Cubemap;
                skyLight.cubemap = cubeA;
                skyLight.rotation = 0.0f;
                skyLight.tint = Color.white;
                skyLight.diffuseIntensity = 1.0f;
                skyLight.specularIntensity = 1.0f;
                skyLight.overrideSkyBackground = false;
                skyLight.enableAerialPerspective = true;

                CustomSkyIBLKey keyBase = CustomSkyIBLKey.Create(64, SkyLightState.FromComponent(skyLight));

                skyLight.rotation = 135.0f;
                skyLight.tint = new Color(0.25f, 0.5f, 0.9f, 1.0f);
                skyLight.diffuseIntensity = 2.4f;
                skyLight.specularIntensity = 0.3f;
                skyLight.overrideSkyBackground = true;
                skyLight.backgroundIntensity = 1.8f;
                skyLight.enableAerialPerspective = false;

                CustomSkyIBLKey keyAfterViewParams = CustomSkyIBLKey.Create(64, SkyLightState.FromComponent(skyLight));
                Assert.AreEqual(keyBase, keyAfterViewParams);

                skyLight.cubemap = cubeB;
                CustomSkyIBLKey keyAfterCubeChange = CustomSkyIBLKey.Create(64, SkyLightState.FromComponent(skyLight));
                Assert.AreNotEqual(keyBase, keyAfterCubeChange);

                CustomSkyIBLKey keyAfterSizeChange = CustomSkyIBLKey.Create(128, SkyLightState.FromComponent(skyLight));
                Assert.AreNotEqual(keyAfterCubeChange, keyAfterSizeChange);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(cubeA);
                Object.DestroyImmediate(cubeB);
            }
        }

        [Test]
        public void CubemapMode_WithMissingOrNonCubeTexture_ProducesBlackWithoutAtmosphereFallback()
        {
            var tex2D = new Texture2D(16, 16);
            var go = new GameObject("SkyLight_MissingCube");
            try
            {
                var skyLight = go.AddComponent<SkyLight>();
                skyLight.sourceMode = ESkyLightSource.Cubemap;
                skyLight.diffuseIntensity = 2.0f;
                skyLight.specularIntensity = 3.0f;
                skyLight.overrideSkyBackground = true;
                skyLight.backgroundIntensity = 4.0f;
                skyLight.cubemap = null;

                SkyLightState nullState = SkyLightState.FromComponent(skyLight);
                Assert.IsFalse(nullState.hasValidCubemap);
                Assert.AreEqual(Color.black, nullState.ResolveDiffuseScale());
                Assert.AreEqual(Color.black, nullState.ResolveSpecularScale());
                Assert.AreEqual(Color.black, nullState.ResolveBackgroundScale());

                skyLight.cubemap = tex2D;
                SkyLightState nonCubeState = SkyLightState.FromComponent(skyLight);
                Assert.IsFalse(nonCubeState.hasValidCubemap);
                Assert.AreEqual(Color.black, nonCubeState.ResolveDiffuseScale());
                Assert.AreEqual(Color.black, nonCubeState.ResolveSpecularScale());
                Assert.AreEqual(Color.black, nonCubeState.ResolveBackgroundScale());
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(tex2D);
            }
        }

        [Test]
        public void ViewUniform_SkyLightRotationAndScale_ApplyInShader()
        {
            if (!SystemInfo.supportsComputeShaders || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Compute shaders are required.");

            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(ViewContractShaderPath));
            var cube = new Cubemap(16, TextureFormat.RGBAHalf, false);
            var go = new GameObject("SkyLight_GpuContract");
            try
            {
                var skyLight = go.AddComponent<SkyLight>();
                skyLight.sourceMode = ESkyLightSource.Atmosphere;
                skyLight.rotation = 90.0f;
                Assert.AreEqual(0.0f, SkyLightState.FromComponent(skyLight).rotationRadians, 1e-6f);

                skyLight.sourceMode = ESkyLightSource.Cubemap;
                skyLight.cubemap = cube;
                skyLight.rotation = 90.0f;
                skyLight.tint = Color.white;
                skyLight.diffuseIntensity = 2.25f;
                skyLight.specularIntensity = 0.5f;

                SkyLightState state = SkyLightState.FromComponent(skyLight);
                Color diff = state.ResolveDiffuseScale();
                Color spec = state.ResolveSpecularScale();
                float s = Mathf.Sin(state.rotationRadians);
                float c = Mathf.Cos(state.rotationRadians);

                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    view_SkyLightDiffuse = new Vector4(diff.r - 1.0f, diff.g - 1.0f, diff.b - 1.0f, s),
                    view_SkyLightSpecular = new Vector4(spec.r - 1.0f, spec.g - 1.0f, spec.b - 1.0f, c - 1.0f)
                });
                using var results = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 7, 16);
                results.SetData(new Vector4[7]);
                int kernel = shader.FindKernel("ReadView");
                shader.SetBuffer(kernel, "ContractResults", results);
                shader.Dispatch(kernel, 1, 1, 1);

                var values = new Vector4[7];
                results.GetData(values);

                // +X world rotated into unrotated sky space by +90 deg yaw becomes +Z.
                Assert.That(values[5].x, Is.EqualTo(0.0f).Within(1e-4f));
                Assert.That(values[5].y, Is.EqualTo(0.0f).Within(1e-4f));
                Assert.That(values[5].z, Is.EqualTo(1.0f).Within(1e-4f));
                Assert.That(values[6].x, Is.EqualTo(2.25f).Within(1e-4f));
                Assert.That(values[6].w, Is.EqualTo(0.5f).Within(1e-4f));
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(cube);
                Object.DestroyImmediate(shader);
            }
        }
    }
}
