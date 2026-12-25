using System;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using InfinityTech.Rendering.Editor;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class MaterialRouteTests
    {
        [Test]
        public void RayTracingSampler_UsesActualBackendAndRejectsUnknownBackend()
        {
            Assert.AreEqual(CustomSamplerId.ComputeRayTracedOcclusion,
                InfinityRayTracingEnvironment.OcclusionSampler(UnityEngine.Rendering.UnifiedRayTracing.RayTracingBackend.Compute));
            Assert.AreEqual(CustomSamplerId.RayTracingOcclusion,
                InfinityRayTracingEnvironment.OcclusionSampler(UnityEngine.Rendering.UnifiedRayTracing.RayTracingBackend.Hardware));
            Assert.Throws<ArgumentOutOfRangeException>(() => InfinityRayTracingEnvironment.OcclusionSampler(
                (UnityEngine.Rendering.UnifiedRayTracing.RayTracingBackend)255));
            using (var env = new InfinityRayTracingEnvironment())
                Assert.Throws<InvalidOperationException>(() => { var backend = env.Backend; });
        }

        [Test]
        public void ExplicitComponentMaterialNotificationRefreshesSharedRouteState()
        {
            MaterialRouteUtility.ReadMeshRoute(m_Material, out _, out _, out int previousQueue, out Shader previousShader);
            Assert.AreSame(m_Material.shader, previousShader);
            m_Material.renderQueue = previousQueue + 1;
            MaterialRouteUtility.ReadMeshRoute(m_Material, out _, out _, out int unnotifiedQueue, out _);
            Assert.AreEqual(previousQueue, unnotifiedQueue, "Shared route state changes only through an explicit notification.");
            InfinityTech.Component.MeshComponent.NotifyMaterialRoutingChanged(m_Material);
            MaterialRouteUtility.ReadMeshRoute(m_Material, out _, out _, out int queue, out _);
            Assert.AreEqual(previousQueue + 1, queue);

            Shader hair = Shader.Find("InfinityPipeline/Hair");
            Assert.NotNull(hair);
            // Hair offers the forward route only; the material takes it before the swap is validated.
            m_Material.SetFloat("_SurfaceRoute", 1);
            m_Material.SetFloat("_TranslucentStage", 0);
            m_Material.shader = hair;
            InfinityTech.Component.MeshComponent.NotifyMaterialRoutingChanged(m_Material);
            MaterialRouteUtility.ReadMeshRoute(m_Material, out _, out _, out _, out Shader shader);
            Assert.AreSame(hair, shader, "A shader swap is part of the shared route state.");
        }

        [Test]
        public void RoutingChanged_FollowsAMaterialThatStopsAndStartsReading()
        {
            m_Material.EnableKeyword("_WIND");
            m_Material.SetFloat("_WindMaxDisplacement", -1.0f);
            Assert.Throws<InvalidOperationException>(() => MaterialRouteUtility.ReadMeshRoute(m_Material, out _, out _, out _, out Shader _),
                "a negative bound is refused where the frame first reads it");
            int raised = 0;
            Action<Material> count = changed =>
            {
                if (changed == m_Material) ++raised;
            };
            MaterialRouteUtility.routingChanged += count;
            try
            {
                m_Material.SetFloat("_WindMaxDisplacement", 1.0f);
                MaterialRouteUtility.ApplyPassState(m_Material);
                Assert.AreEqual(1, raised, "the first successful read is a change for the components that refused the material");
                MaterialRouteUtility.NotifyRoutingChanged(m_Material);
                Assert.AreEqual(1, raised, "an unchanged material raises nothing");

                // A drawn material that stops reading drops its cached route: its components read it again and refuse it.
                m_Material.SetFloat("_WindMaxDisplacement", float.NaN);
                Assert.Throws<InvalidOperationException>(() => MaterialRouteUtility.ApplyPassState(m_Material));
                Assert.AreEqual(2, raised, "the components that drew the material are told");
                Assert.Throws<InvalidOperationException>(() => MaterialRouteUtility.ReadMeshRoute(m_Material, out _, out _, out _, out Shader _),
                    "the last valid route is not kept");
                m_Material.SetFloat("_WindMaxDisplacement", 2.0f);
                MaterialRouteUtility.ApplyPassState(m_Material);
                Assert.AreEqual(3, raised);
                Assert.AreEqual(2.0f, MaterialRouteUtility.ReadMeshDisplacement(m_Material));
            }
            finally
            {
                MaterialRouteUtility.routingChanged -= count;
            }
        }

        private Material m_Material;

        [SetUp]
        public void SetUp()
        {
            Shader shader = Shader.Find("InfinityPipeline/Surface");
            Assert.NotNull(shader);
            m_Material = new Material(shader);
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(m_Material);

        [TestCase(0, 0)]
        [TestCase(1, 0)]
        [TestCase(0, 1)]
        [TestCase(0, 2)]
        [TestCase(0, 3)]
        [TestCase(1, 1)]
        [TestCase(1, 2)]
        [TestCase(1, 3)]
        public void ExplicitUpdate_SelectsShadingRouteAndOpaqueSurfacePrepass_AndIsIdempotent(int route, int stage)
        {
            m_Material.SetFloat("_SurfaceRoute", route);
            m_Material.SetFloat("_TranslucentStage", stage);
            MaterialRouteUtility.ApplyPassState(m_Material);
            string expected = stage == 0 ? (route == 0 ? "RasterGBufferPass" : "RasterForwardPass") : $"RasterTranslucentT{stage - 1}Pass";
            int enabled = 0;
            foreach (string pass in new[] { "RasterGBufferPass", "RasterForwardPass", "RasterTranslucentT0Pass", "RasterTranslucentT1Pass", "RasterTranslucentT2Pass" })
            {
                Assert.GreaterOrEqual(m_Material.FindPass(pass), 0);
                Assert.AreEqual(pass == expected || (stage == 0 && pass == "RasterGBufferPass"), m_Material.GetShaderPassEnabled(pass), pass);
                if (m_Material.GetShaderPassEnabled(pass)) ++enabled;
            }
            Assert.AreEqual(stage == 0 && route == 1 ? 2 : 1, enabled);
            Assert.AreEqual(stage == 0 && route == 0 && m_Material.GetColor("_EmissionColor").maxColorComponent > 0f,
                m_Material.GetShaderPassEnabled(MaterialRouteUtility.EmissivePassName));
            Assert.AreEqual(stage == 0, m_Material.GetShaderPassEnabled("RasterDepthPass"));
            Assert.AreEqual(stage == 0, m_Material.GetShaderPassEnabled("MotionVectors"));
            Assert.AreEqual(stage != 0, m_Material.GetShaderPassEnabled("RasterTranslucentDepthPass"));
            // Only a deferred surface carries the stencil bit that admits it to deferred shading.
            Assert.AreEqual(route == 0 ? 2.0f : 0.0f, m_Material.GetFloat("_StencilRefGBuffer"));
            string before = EditorJsonUtility.ToJson(m_Material);
            MaterialRouteUtility.ApplyPassState(m_Material);
            Assert.AreEqual(before, EditorJsonUtility.ToJson(m_Material));
        }

        [Test]
        public void EmissionPass_EnablesOnlyDeferredOpaqueWithANonzeroColor()
        {
            m_Material.SetFloat("_SurfaceRoute", 0);
            m_Material.SetFloat("_TranslucentStage", 0);
            m_Material.SetColor("_EmissionColor", new Color(0.2f, 0, 0, 1));
            MaterialRouteUtility.ApplyPassState(m_Material);
            Assert.IsTrue(m_Material.GetShaderPassEnabled(MaterialRouteUtility.EmissivePassName));
            Assert.IsTrue(MaterialRouteUtility.EmissionEnables(m_Material));

            m_Material.SetFloat("_SurfaceRoute", 1);
            MaterialRouteUtility.ApplyPassState(m_Material);
            Assert.IsFalse(m_Material.GetShaderPassEnabled(MaterialRouteUtility.EmissivePassName));
            Assert.IsFalse(MaterialRouteUtility.EmissionEnables(m_Material));

            m_Material.SetFloat("_SurfaceRoute", 0);
            m_Material.SetColor("_EmissionColor", Color.black);
            MaterialRouteUtility.ApplyPassState(m_Material);
            Assert.IsFalse(m_Material.GetShaderPassEnabled(MaterialRouteUtility.EmissivePassName));
            string before = EditorJsonUtility.ToJson(m_Material);
            MaterialRouteUtility.ApplyPassState(m_Material);
            Assert.AreEqual(before, EditorJsonUtility.ToJson(m_Material));
        }

        [TestCase("_SurfaceRoute", -1f)]
        [TestCase("_SurfaceRoute", 0.5f)]
        [TestCase("_SurfaceRoute", 2f)]
        [TestCase("_TranslucentStage", 4f)]
        [TestCase("_TranslucentStage", float.NaN)]
        [TestCase("_TranslucentStage", float.PositiveInfinity)]
        public void InvalidRoute_IsRejectedBeforePassMutation(string property, float value)
        {
            m_Material.SetFloat(property, value);
            string before = EditorJsonUtility.ToJson(m_Material);
            Assert.Throws<InvalidOperationException>(() => MaterialRouteUtility.ApplyPassState(m_Material));
            Assert.AreEqual(before, EditorJsonUtility.ToJson(m_Material));
        }

        [Test]
        public void ForwardKeyword_TakesTheForwardRoute_AndScatteringSetsTheSubsurfaceStencil()
        {
            Material skin = CreateSkinMaterial();
            try
            {
                skin.SetFloat("_SurfaceRoute", 0);
                MaterialRouteUtility.ApplyPassState(skin);
                Assert.AreEqual(1.0f, skin.GetFloat("_SurfaceRoute"), "A forward-only feature decides the route.");
                Assert.IsTrue(skin.GetShaderPassEnabled("RasterGBufferPass"));
                Assert.IsTrue(skin.GetShaderPassEnabled("RasterForwardPass"));
                Assert.IsTrue(skin.GetShaderPassEnabled("RasterDepthPass"));
                Assert.IsTrue(skin.GetShaderPassEnabled("MotionVectors"));
                Assert.AreEqual((float)StencilBits.Subsurface, skin.GetFloat("_StencilRefGBuffer"));
                string before = EditorJsonUtility.ToJson(skin);
                MaterialRouteUtility.ApplyPassState(skin);
                Assert.AreEqual(before, EditorJsonUtility.ToJson(skin));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(skin);
            }
        }

        [Test]
        public void ForwardKeyword_ValidationRejectsTheDeferredRoute_WithoutWriting()
        {
            Material skin = CreateSkinMaterial();
            try
            {
                skin.SetFloat("_SurfaceRoute", 0);
                string before = EditorJsonUtility.ToJson(skin);
                Assert.Throws<InvalidOperationException>(() => MaterialRouteUtility.Read(skin, out _, out _));
                Assert.AreEqual(before, EditorJsonUtility.ToJson(skin));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(skin);
            }
        }

        // Screen-space scattering reads the sideband after forward shading of opaque pixels. The rejection comes before any
        // write, including the forward route the scattering keyword would otherwise force.
        [Test]
        public void Scattering_RejectsATranslucentStage_WithoutWriting()
        {
            Material skin = CreateSkinMaterial();
            try
            {
                skin.SetFloat("_SurfaceRoute", 0);
                skin.SetFloat("_TranslucentStage", 1);
                string before = EditorJsonUtility.ToJson(skin);
                Assert.Throws<InvalidOperationException>(() => MaterialRouteUtility.ApplyPassState(skin));
                Assert.AreEqual(before, EditorJsonUtility.ToJson(skin));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(skin);
            }
        }

        // The Skin preset of InfinityPipeline/Surface: screen-space scattering and the second specular lobe.
        private static Material CreateSkinMaterial()
        {
            Shader surface = Shader.Find("InfinityPipeline/Surface");
            Assert.NotNull(surface);
            var skin = new Material(surface);
            skin.SetKeyword(new UnityEngine.Rendering.LocalKeyword(surface, "_SUBSURFACE_SCREENSPACE"), true);
            skin.SetKeyword(new UnityEngine.Rendering.LocalKeyword(surface, "_MULTILOBE"), true);
            return skin;
        }

        [Test]
        public void EditorValidation_DoesNotRewriteSerializedMaterialState()
        {
            m_Material.SetFloat("_SurfaceRoute", 1);
            m_Material.SetShaderPassEnabled("RasterGBufferPass", true);
            m_Material.SetShaderPassEnabled("RasterForwardPass", false);
            string before = EditorJsonUtility.ToJson(m_Material);
            new InfinityMaterialGUI().ValidateMaterial(m_Material);
            Assert.AreEqual(before, EditorJsonUtility.ToJson(m_Material));
        }
    }
}
