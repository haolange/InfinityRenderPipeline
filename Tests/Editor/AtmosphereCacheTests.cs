using NUnit.Framework;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class AtmosphereCacheTests
    {
        private ResourcePool m_Pool;
        private AtmosphereSharedCache m_Shared;
        private AtmosphereViewCache m_View;

        [SetUp]
        public void SetUp()
        {
            RTHandles.Initialize(64, 64);
            m_Pool = new ResourcePool();
            m_Shared = new AtmosphereSharedCache(m_Pool);
            m_View = new AtmosphereViewCache(m_Pool);
        }

        [TearDown]
        public void TearDown()
        {
            m_Shared?.Dispose();
            m_View?.Dispose();
            m_Shared = null;
            m_View = null;
            m_Pool?.Dispose();
            m_Pool = null;
        }

        [Test]
        public void ProducedKeyReplacement_AbandoningSecondKeyCannotCommitFirstDataUnderSecondKey()
        {
            AtmosphereParameter a = ValidParameter();
            AtmosphereParameter b = a; b.brightness += 1;
            var trans = MakeLut(16, 8, "Trans");
            var multi = MakeLut(8, 8, "Multi");
            m_Shared.BeginFrame();
            m_Shared.ResolveShared(a, trans, multi, out var first, out _, out _);
            m_Shared.MarkSharedProduced();
            m_Shared.ResolveShared(b, trans, multi, out var second, out _, out bool hit);
            Assert.IsFalse(hit);
            Assert.AreNotSame(first.texture, second.texture);
            Assert.IsTrue(first.texture.rt.IsCreated());
            m_Shared.GraphFailed(false);
            m_Shared.CommitFrame();
            m_Shared.BeginFrame();
            m_Shared.ResolveShared(b, trans, multi, out _, out _, out hit);
            Assert.IsFalse(hit, "Abandoned new-key producer must not inherit earlier production state.");
        }

        [Test]
        public void ReplayKeepsCommittedHistoryAndRetriesPendingProduction()
        {
            bool ownsVolumes = !VolumeManager.instance.isInitialized;
            if (ownsVolumes) VolumeManager.instance.Initialize(null, null);
            try
            {
                using var state = new CameraFrameState(91, m_Pool);
                var states = new Dictionary<int, CameraFrameState> { { 91, state } };
                var shared = new IFrameTransaction[] { m_Shared };
                var descriptor = MakeLut(8, 8, "ReplayHistory");
                var key = ValidParameter();
                foreach (var outcome in new[] { EFrameOutcome.Replay, EFrameOutcome.Replay, EFrameOutcome.Committed })
                {
                    m_Shared.BeginFrame();
                    state.BeginFrame();
                    m_Shared.ResolveShared(key, descriptor, descriptor, out _, out _, out bool hit);
                    Assert.IsFalse(hit);
                    m_Shared.MarkSharedProduced();
                    state.historyCache.GetWriteTexture(123, descriptor);
                    state.historyCache.MarkProduced(123);
                    state.preparedThisRender = state.executeSucceeded = true;
                    InfinityRenderPipelineBase.CompleteFrameTransaction(shared, states, outcome);
                    Assert.IsFalse(state.requiresHistoryReset);
                    Assert.IsFalse(state.preparedThisRender);
                    Assert.AreEqual(outcome == EFrameOutcome.Committed ? 1 : 0, state.historyCache.TextureGeneration(123));
                }
            }
            finally
            {
                if (ownsVolumes) VolumeManager.instance.Deinitialize();
            }
        }

        [TestCase(true, false, true, true)]
        [TestCase(false, true, true, true)]
        [TestCase(false, false, true, true)]
        [TestCase(true, true, true, false)]
        [TestCase(true, false, false, true)]
        [TestCase(false, true, false, true)]
        [TestCase(true, true, false, true)]
        [TestCase(false, false, false, false)]
        public void FrameTransaction_UsesPerCameraSuccessAndActualSharedProducer(bool firstSuccess, bool secondSuccess,
            bool submitted, bool sharedProduced)
        {
            bool ownsVolumes = !VolumeManager.instance.isInitialized;
            if (ownsVolumes) VolumeManager.instance.Initialize(null, null);
            var states = new Dictionary<int, CameraFrameState>();
            try
            {
                var descriptor = MakeLut(8, 8, "CameraHistory");
                for (int i = 0; i < 2; i++)
                {
                    var state = new CameraFrameState(90 + i, m_Pool) { lastSeenFrame = 50, preparedThisRender = true, executeSucceeded = i == 0 ? firstSuccess : secondSuccess };
                    states.Add(i, state);
                    state.historyCache.GetTexture(123, descriptor);
                    state.historyCache.GetWriteTexture(123, descriptor);
                    state.historyCache.MarkProduced(123);
                }
                var key = ValidParameter();
                m_Shared.BeginFrame();
                m_Shared.ResolveShared(key, descriptor, descriptor, out _, out _, out _);
                if (sharedProduced) m_Shared.MarkSharedProduced();
                InfinityRenderPipelineBase.CompleteFrameTransaction(new IFrameTransaction[] { m_Shared }, states, submitted ? EFrameOutcome.Committed : EFrameOutcome.Failed);
                for (int i = 0; i < 2; i++)
                {
                    bool success = submitted && (i == 0 ? firstSuccess : secondSuccess);
                    Assert.AreEqual(success ? 1 : 0, states[i].historyCache.TextureGeneration(123));
                    Assert.AreEqual(!success, states[i].requiresHistoryReset);
                    Assert.IsFalse(states[i].executeSucceeded);
                }
                m_Shared.BeginFrame();
                m_Shared.ResolveShared(key, descriptor, descriptor, out _, out _, out bool hit);
                Assert.AreEqual(submitted && sharedProduced, hit, "Camera success cannot replace actual shared production.");
            }
            finally
            {
                foreach (CameraFrameState state in states.Values) state.Dispose();
                if (ownsVolumes) VolumeManager.instance.Deinitialize();
            }
        }

        [Test]
        public void FrameTransaction_DoesNotResetAnUnrenderedViewWithTheSameUnityFrame()
        {
            bool ownsVolumes = !VolumeManager.instance.isInitialized;
            if (ownsVolumes) VolumeManager.instance.Initialize(null, null);
            var inactive = new CameraFrameState(92, m_Pool) { lastSeenFrame = 50, preparedThisRender = false };
            try
            {
                var states = new Dictionary<int, CameraFrameState> { { 92, inactive } };
                InfinityRenderPipelineBase.CompleteFrameTransaction(new IFrameTransaction[] { m_Shared }, states, EFrameOutcome.Failed);
                Assert.IsFalse(inactive.requiresHistoryReset);
            }
            finally { inactive.Dispose(); if (ownsVolumes) VolumeManager.instance.Deinitialize(); }
        }

        [Test]
        public void SharedCache_SameKey_SecondResolveIsHit()
        {
            AtmosphereParameter key = ValidParameter();
            TextureDescriptor trans = MakeLut(16, 8, "Trans");
            TextureDescriptor multi = MakeLut(8, 8, "Multi");

            m_Shared.BeginFrame();
            m_Shared.ResolveShared(key, trans, multi, out _, out _, out bool firstHit);
            Assert.IsFalse(firstHit);
            m_Shared.MarkSharedProduced();

            m_Shared.ResolveShared(key, trans, multi, out _, out _, out bool sameFrameHit);
            Assert.IsTrue(sameFrameHit);

            m_Shared.CommitFrame();
            m_Shared.BeginFrame();
            m_Shared.ResolveShared(key, trans, multi, out _, out _, out bool committedHit);
            Assert.IsTrue(committedHit);
        }

        [Test]
        public void SharedCache_KeyChange_IsMiss()
        {
            AtmosphereParameter key = ValidParameter();
            TextureDescriptor trans = MakeLut(16, 8, "Trans");
            TextureDescriptor multi = MakeLut(8, 8, "Multi");

            m_Shared.BeginFrame();
            m_Shared.ResolveShared(key, trans, multi, out _, out _, out _);
            m_Shared.MarkSharedProduced();
            m_Shared.CommitFrame();

            key.brightness = 2.0f;
            m_Shared.BeginFrame();
            m_Shared.ResolveShared(key, trans, multi, out _, out _, out bool hit);
            Assert.IsFalse(hit);
        }

        [Test]
        public void SharedCache_ThicknessChange_IsMiss()
        {
            AtmosphereParameter key = ValidParameter();
            TextureDescriptor trans = MakeLut(16, 8, "Trans");
            TextureDescriptor multi = MakeLut(8, 8, "Multi");

            m_Shared.BeginFrame();
            m_Shared.ResolveShared(key, trans, multi, out _, out _, out _);
            m_Shared.MarkSharedProduced();
            m_Shared.CommitFrame();

            key.atmosphereHeight = 80000.0f;
            m_Shared.BeginFrame();
            m_Shared.ResolveShared(key, trans, multi, out _, out _, out bool hit);
            Assert.IsFalse(hit);
        }

        [Test]
        public void SharedCache_RayleighChange_IsMiss()
        {
            AtmosphereParameter key = ValidParameter();
            TextureDescriptor trans = MakeLut(16, 8, "Trans");
            TextureDescriptor multi = MakeLut(8, 8, "Multi");

            m_Shared.BeginFrame();
            m_Shared.ResolveShared(key, trans, multi, out _, out _, out _);
            m_Shared.MarkSharedProduced();
            m_Shared.CommitFrame();

            key.rayleighScattering = new Color(0.01f, 0.02f, 0.04f, 1.0f);
            m_Shared.BeginFrame();
            m_Shared.ResolveShared(key, trans, multi, out _, out _, out bool hit);
            Assert.IsFalse(hit);
        }

        [Test]
        public void ViewCache_SameQuantizedPose_IsHit()
        {
            AtmosphereParameter parameter = ValidParameter();
            AtmosphereViewKey keyA = AtmosphereViewKey.Create(parameter, Vector3.up, Vector3.one, new Vector3(1.2f, 2.4f, 3.6f), Matrix4x4.identity, Matrix4x4.identity);
            AtmosphereViewKey keyB = AtmosphereViewKey.Create(parameter, Vector3.up, Vector3.one, new Vector3(1.9f, 2.1f, 3.2f), Matrix4x4.identity, Matrix4x4.identity);
            TextureDescriptor sky = MakeLut(16, 8, "Sky");
            TextureDescriptor aerial = MakeAerial(8);
            BufferDescriptor sun = new BufferDescriptor(1, 16, GraphicsBuffer.Target.Structured);

            m_View.BeginFrame();
            m_View.Resolve(keyA, sky, aerial, aerial, sun, out _, out _, out _, out _, out bool firstHit);
            Assert.IsFalse(firstHit);
            m_View.MarkProduced();
            m_View.CommitFrame();

            m_View.BeginFrame();
            m_View.Resolve(keyB, sky, aerial, aerial, sun, out _, out _, out _, out _, out bool hit);
            Assert.IsTrue(hit);
            m_View.CommitFrame();

            // The aerial perspective volume follows the frustum: turning in place is a miss.
            AtmosphereViewKey turned = AtmosphereViewKey.Create(parameter, Vector3.up, Vector3.one, new Vector3(1.2f, 2.4f, 3.6f),
                Matrix4x4.Rotate(Quaternion.Euler(0, 90, 0)), Matrix4x4.identity);
            m_View.BeginFrame();
            m_View.Resolve(turned, sky, aerial, aerial, sun, out _, out _, out _, out _, out bool turnedHit);
            Assert.IsFalse(turnedHit);
        }

        [Test]
        public void ViewCache_ThicknessOrRayleighChange_IsMiss()
        {
            AtmosphereParameter parameter = ValidParameter();
            Vector3 sun = Vector3.up;
            Vector3 camera = new Vector3(1.2f, 2.4f, 3.6f);
            AtmosphereViewKey key = AtmosphereViewKey.Create(parameter, sun, Vector3.one, camera, Matrix4x4.identity, Matrix4x4.identity);
            TextureDescriptor sky = MakeLut(16, 8, "Sky");
            TextureDescriptor aerial = MakeAerial(8);
            BufferDescriptor sunBuffer = new BufferDescriptor(1, 16, GraphicsBuffer.Target.Structured);

            m_View.BeginFrame();
            m_View.Resolve(key, sky, aerial, aerial, sunBuffer, out _, out _, out _, out _, out _);
            m_View.MarkProduced();
            m_View.CommitFrame();

            parameter.atmosphereHeight = 80000.0f;
            AtmosphereViewKey thicknessKey = AtmosphereViewKey.Create(parameter, sun, Vector3.one, camera, Matrix4x4.identity, Matrix4x4.identity);
            m_View.BeginFrame();
            m_View.Resolve(thicknessKey, sky, aerial, aerial, sunBuffer, out _, out _, out _, out _, out bool thicknessHit);
            Assert.IsFalse(thicknessHit);
            m_View.MarkProduced();
            m_View.CommitFrame();

            parameter.rayleighScattering = new Color(0.01f, 0.02f, 0.04f, 1.0f);
            AtmosphereViewKey rayleighKey = AtmosphereViewKey.Create(parameter, sun, Vector3.one, camera, Matrix4x4.identity, Matrix4x4.identity);
            m_View.BeginFrame();
            m_View.Resolve(rayleighKey, sky, aerial, aerial, sunBuffer, out _, out _, out _, out _, out bool rayleighHit);
            Assert.IsFalse(rayleighHit);
        }

        [Test]
        public void IBLCache_ThicknessOrRayleighChange_IsMiss()
        {
            AtmosphereParameter parameter = ValidParameter();
            AtmosphereIBLKey key = AtmosphereIBLKey.Create(parameter, Vector3.up, Vector3.one);
            TextureDescriptor cubemap = MakeCubemap(16, "Cube", false);
            TextureDescriptor prefilter = MakeCubemap(16, "Prefilter", true);
            BufferDescriptor sh = new BufferDescriptor(9, 16, GraphicsBuffer.Target.Structured);

            m_Shared.BeginFrame();
            m_Shared.ResolveIBL(key, cubemap, prefilter, sh, out _, out _, out _, out bool firstHit);
            Assert.IsFalse(firstHit);
            m_Shared.MarkIBLProduced();
            m_Shared.CommitFrame();

            parameter.atmosphereHeight = 80000.0f;
            AtmosphereIBLKey thicknessKey = AtmosphereIBLKey.Create(parameter, Vector3.up, Vector3.one);
            m_Shared.BeginFrame();
            m_Shared.ResolveIBL(thicknessKey, cubemap, prefilter, sh, out _, out _, out _, out bool thicknessHit);
            Assert.IsFalse(thicknessHit);
            m_Shared.MarkIBLProduced();
            m_Shared.CommitFrame();

            parameter.rayleighScattering = new Color(0.01f, 0.02f, 0.04f, 1.0f);
            AtmosphereIBLKey rayleighKey = AtmosphereIBLKey.Create(parameter, Vector3.up, Vector3.one);
            m_Shared.BeginFrame();
            m_Shared.ResolveIBL(rayleighKey, cubemap, prefilter, sh, out _, out _, out _, out bool rayleighHit);
            Assert.IsFalse(rayleighHit);
        }

        private static AtmosphereParameter ValidParameter()
        {
            return new AtmosphereParameter
            {
                planetRadius = 6360000.0f,
                atmosphereHeight = 60000.0f,
                rayleighScattering = new Color(0.00580f, 0.01356f, 0.03310f, 1.0f),
                rayleighHeight = 8000.0f,
                mieScattering = 0.003996f,
                mieAbsorption = 0.000444f,
                mieHeight = 1200.0f,
                mieAnisotropy = 0.8f,
                ozoneAbsorption = new Color(0.000650f, 0.001881f, 0.000085f, 1.0f),
                ozoneLayerCenter = 25000.0f,
                ozoneLayerWidth = 15000.0f,
                groundAlbedo = new Color(0.3f, 0.3f, 0.3f, 1.0f),
                brightness = 1.0f,
                multiScatterStrength = 1.0f,
                sunAngle = 0.5f / 180.0f * Mathf.PI,
                transmittanceLUTWidth = 16,
                transmittanceLUTHeight = 8,
                multiScatteringLUTSize = 8,
                skyViewLUTWidth = 16,
                skyViewLUTHeight = 8,
                aerialPerspectiveSize = 8,
                aerialPerspectiveDistance = 32000.0f,
                cubemapSize = 16
            };
        }

        // The frame-scope graph reads the sky SH before any camera: only a committed result, never this frame's pending one.
        [Test]
        public void CommittedSkySH_IsTheLastCommittedResultNeverThePending()
        {
            AtmosphereParameter parameter = ValidParameter();
            AtmosphereIBLKey key = AtmosphereIBLKey.Create(parameter, Vector3.up, Vector3.one);
            TextureDescriptor cubemap = MakeCubemap(16, "Cube", false);
            TextureDescriptor prefilter = MakeCubemap(16, "Prefilter", true);
            BufferDescriptor sh = new BufferDescriptor(9, 16, GraphicsBuffer.Target.Structured);

            Assert.IsFalse(m_Shared.TryGetCommittedSkySH(false, out _), "Nothing has committed yet.");
            m_Shared.BeginFrame();
            m_Shared.ResolveIBL(key, cubemap, prefilter, sh, out _, out _, out BufferHandle pendingHandle, out _);
            m_Shared.MarkIBLProduced();
            Assert.IsFalse(m_Shared.TryGetCommittedSkySH(false, out _), "A pending production is not readable before its commit.");
            m_Shared.CommitFrame();
            Assert.IsTrue(m_Shared.TryGetCommittedSkySH(false, out BufferHandle committedHandle));
            Assert.AreSame(pendingHandle.buffer, committedHandle.buffer, "The commit publishes the produced buffer.");
            Assert.IsFalse(m_Shared.TryGetCommittedSkySH(true, out _), "The custom sky source has not committed.");

            AtmosphereParameter brighter = parameter; brighter.brightness += 1;
            m_Shared.BeginFrame();
            m_Shared.ResolveIBL(AtmosphereIBLKey.Create(brighter, Vector3.up, Vector3.one), cubemap, prefilter, sh, out _, out _, out BufferHandle nextHandle, out _);
            m_Shared.MarkIBLProduced();
            Assert.IsTrue(m_Shared.TryGetCommittedSkySH(false, out BufferHandle stillCommittedHandle));
            Assert.AreSame(committedHandle.buffer, stillCommittedHandle.buffer, "This frame's production stays pending until it commits.");
            Assert.AreNotSame(nextHandle.buffer, stillCommittedHandle.buffer);
            m_Shared.RollbackPending();
            Assert.IsTrue(m_Shared.TryGetCommittedSkySH(false, out BufferHandle afterRollbackHandle));
            Assert.AreSame(committedHandle.buffer, afterRollbackHandle.buffer, "A rolled-back production leaves the committed result.");
        }

        private static TextureDescriptor MakeLut(int width, int height, string name)
        {
            return new TextureDescriptor(width, height)
            {
                name = name,
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R16G16B16A16_SFloat,
                depthStencilFormat = GraphicsFormat.None,
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
        }

        private static TextureDescriptor MakeAerial(int size)
        {
            return new TextureDescriptor(size, size, size)
            {
                name = "Aerial",
                dimension = TextureDimension.Tex3D,
                colorFormat = GraphicsFormat.R16G16B16A16_SFloat,
                depthStencilFormat = GraphicsFormat.None,
                enableRandomWrite = true,
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp
            };
        }

        private static TextureDescriptor MakeCubemap(int size, string name, bool useMips)
        {
            return new TextureDescriptor(size, size, 6)
            {
                name = name,
                dimension = TextureDimension.Tex2DArray,
                colorFormat = GraphicsFormat.R16G16B16A16_SFloat,
                depthStencilFormat = GraphicsFormat.None,
                enableRandomWrite = true,
                useMipMap = useMips,
                autoGenerateMips = false,
                filterMode = useMips ? FilterMode.Trilinear : FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
        }
    }
}
