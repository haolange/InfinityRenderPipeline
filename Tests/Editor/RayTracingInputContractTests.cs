using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.UnifiedRayTracing;
using UnityEngine.TestTools;
using InfinityTech.Core;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.MeshPipeline.Tests;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.SceneModules;
using Unity.Mathematics;
using Object = UnityEngine.Object;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class RayTracingInputContractTests
    {
        [Test]
        public void NativeAndCustomInstancesSharingMeshRemainDistinct()
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            var a = new GameObject("NativeA"); var b = new GameObject("NativeB");
            var env = new InfinityRayTracingEnvironment();
            var natives = new NativeRendererTable();
            try
            {
                using (var fixture = new MeshWorldFixture())
                {
                    MeshWorld world = fixture.world;
                    a.AddComponent<MeshFilter>().sharedMesh = mesh; var rendererA = a.AddComponent<MeshRenderer>();
                    b.AddComponent<MeshFilter>().sharedMesh = mesh; b.AddComponent<MeshRenderer>();
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        for (int i = 0; i < 2; ++i)
                        {
                            MeshEntityId entity = MeshTestUtility.CreateEntity(update, new float3(i, 0, 0));
                            MeshTestUtility.SetSingleElement(update, entity, UnityEntityId.ToUInt64(mesh), 0, 0, default);
                        }
                        update.Commit();
                    }
                    natives.Sync();
                    env.CollectGeometry(world, natives);
                    Assert.AreEqual(2, env.Geometry.Count(x => x.mesh == mesh && x.native));
                    Assert.AreEqual(2, env.Geometry.Count(x => x.mesh == mesh && !x.native));
                    Assert.AreEqual(0, env.ClearCount);

                    rendererA.enabled = false;
                    natives.Sync();
                    env.CollectGeometry(world, natives);
                    Assert.AreEqual(1, env.Geometry.Count(x => x.mesh == mesh && x.native));
                    Assert.AreEqual(1, env.IncrementalRemoveCount);
                    Assert.AreEqual(0, env.ClearCount);

                    rendererA.enabled = true; rendererA.forceRenderingOff = true;
                    natives.Sync();
                    env.CollectGeometry(world, natives);
                    Assert.AreEqual(1, env.Geometry.Count(x => x.mesh == mesh && x.native));

                    b.SetActive(false);
                    natives.Sync();
                    env.CollectGeometry(world, natives);
                    Assert.AreEqual(0, env.Geometry.Count(x => x.mesh == mesh && x.native));
                    Assert.AreEqual(2, env.Geometry.Count(x => x.mesh == mesh && !x.native), "Custom entities do not follow native renderer state.");

                    b.SetActive(true);
                    natives.Sync();
                    env.CollectGeometry(world, natives);
                    Assert.AreEqual(1, env.Geometry.Count(x => x.mesh == mesh && x.native));
                    Assert.AreEqual(1, env.IncrementalAddCount);
                    Assert.AreEqual(0, env.ClearCount);
                }
            }
            finally { env.Dispose(); natives.Dispose(); Object.DestroyImmediate(a); Object.DestroyImmediate(b); Object.DestroyImmediate(mesh); }
        }

        [Test]
        public void NativeTransformChangesDoNotNeedCustomSceneRevision()
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };
            var go = new GameObject("MovingNative"); var env = new InfinityRayTracingEnvironment(); var natives = new NativeRendererTable();
            try
            {
                using (var fixture = new MeshWorldFixture())
                {
                    go.AddComponent<MeshFilter>().sharedMesh = mesh; go.AddComponent<MeshRenderer>();
                    natives.Sync();
                    env.CollectGeometry(fixture.world, natives);
                    var previous = env.Geometry.Single(x => x.mesh == mesh).matrix;
                    go.transform.position = new Vector3(3, 2, 1);
                    natives.Sync();
                    env.CollectGeometry(fixture.world, natives);
                    Assert.AreNotEqual(previous, env.Geometry.Single(x => x.mesh == mesh).matrix);
                    Assert.AreEqual(0, env.IncrementalAddCount);
                    Assert.AreEqual(0, env.IncrementalRemoveCount);
                    Assert.AreEqual(1, env.IncrementalUpdateCount);
                    Assert.AreEqual(0, env.ClearCount);

                    // Idle sync triggers zero acceleration-structure mutations or builds.
                    natives.Sync();
                    env.CollectGeometry(fixture.world, natives);
                    Assert.AreEqual(0, env.IncrementalAddCount);
                    Assert.AreEqual(0, env.IncrementalRemoveCount);
                    Assert.AreEqual(0, env.IncrementalUpdateCount);
                }
            }
            finally { env.Dispose(); natives.Dispose(); Object.DestroyImmediate(go); Object.DestroyImmediate(mesh); }
        }

        // The compute backend XORs every instance handle with a random value drawn from UnityEngine.Random when the
        // acceleration structure is created, so roughly half of all seeds produce negative handles. Each seed below
        // creates its own structure; the tracked instances and the structure's own instances must agree after every sync.
        private static readonly int[] s_HandleSeeds = { 1, 2, 3, 4, 5, 6, 7, 8 };

        private static int AccelInstanceCount(InfinityRayTracingEnvironment env, out bool anyNegativeHandle)
        {
            IDictionary instances = AccelDictionary(env, "m_RadeonInstances");
            anyNegativeHandle = false;
            foreach (object key in instances.Keys)
            {
                anyNegativeHandle |= (int)key < 0;
            }
            return instances.Count;
        }

        private static IDictionary AccelDictionary(InfinityRayTracingEnvironment env, string fieldName)
        {
            FieldInfo field = env.Accel.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "CoreRP ComputeRayTracingAccelStruct no longer has " + fieldName + ".");
            return (IDictionary)field.GetValue(env.Accel);
        }

        private static List<object> AccelInstanceValues(InfinityRayTracingEnvironment env, string instanceFieldName)
        {
            var values = new List<object>();
            foreach (object instance in AccelDictionary(env, "m_RadeonInstances").Values)
            {
                FieldInfo field = instance.GetType().GetField(instanceFieldName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Assert.IsNotNull(field, "CoreRP RadeonRaysInstance no longer has " + instanceFieldName + ".");
                values.Add(field.GetValue(instance));
            }
            return values;
        }

        private static void AssertAccelMatchesTracking(InfinityRayTracingEnvironment env, ref bool sawNegativeHandle, string step)
        {
            Assert.AreEqual(env.InstanceCount, AccelInstanceCount(env, out bool anyNegative), step);
            sawNegativeHandle |= anyNegative;
        }

        private static InfinityRayTracingEnvironment CreateComputeEnvironment(int seed)
        {
            UnityEngine.Random.State previous = UnityEngine.Random.state;
            UnityEngine.Random.InitState(seed);
            var env = new InfinityRayTracingEnvironment();
            try { env.TryInitialize(RayTracingBackend.Compute); }
            finally { UnityEngine.Random.state = previous; }
            if (!env.IsReady)
            {
                string reason = env.BlockReason;
                env.Dispose();
                Assert.Ignore("The UnifiedRayTracing compute backend is unavailable: " + reason);
            }
            return env;
        }

        private static Mesh CreateTriangle(string name) => new Mesh { name = name, vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };

        private static GameObject CreateNative(string name, Mesh mesh)
        {
            var go = new GameObject(name);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>();
            return go;
        }

        [Test]
        public void ComputeBackendRemovesNativeInstancesWhoseMeshWasDestroyed()
        {
            bool sawNegativeHandle = false;
            foreach (int seed in s_HandleSeeds)
            {
                Mesh destroyedMesh = CreateTriangle("DestroyedNativeMesh");
                Mesh replacementMesh = CreateTriangle("ReplacementNativeMesh");
                GameObject first = CreateNative("NativeWithDestroyedMesh", destroyedMesh);
                GameObject second = null;
                InfinityRayTracingEnvironment env = null;
                NativeRendererTable natives = null;
                try
                {
                    env = CreateComputeEnvironment(seed);
                    natives = new NativeRendererTable();
                    using (var fixture = new MeshWorldFixture())
                    {
                        natives.Sync();
                        env.CollectGeometry(fixture.world, natives);
                        Assert.AreEqual(1, env.Geometry.Count(x => x.mesh == destroyedMesh));
                        AssertAccelMatchesTracking(env, ref sawNegativeHandle, "Initial native registration, seed " + seed);

                        Object.DestroyImmediate(destroyedMesh);
                        second = CreateNative("NativeAfterDestroyedMesh", replacementMesh);
                        natives.Sync();
                        env.CollectGeometry(fixture.world, natives);
                        Assert.AreEqual(1, env.Geometry.Count(x => x.mesh == replacementMesh));
                        Assert.IsFalse(env.Geometry.Any(x => x.native && x.owner == UnityEntityId.ToUInt64(first.GetComponent<MeshRenderer>())));
                        AssertAccelMatchesTracking(env, ref sawNegativeHandle, "Destroyed mesh left the structure, seed " + seed);

                        List<object> transformsBeforeMove = AccelInstanceValues(env, "localToWorldTransform");
                        second.transform.position = new Vector3(2, 0, 0);
                        natives.Sync();
                        env.CollectGeometry(fixture.world, natives);
                        List<object> transformsAfterMove = AccelInstanceValues(env, "localToWorldTransform");
                        Assert.IsTrue(transformsAfterMove.Any(after => !transformsBeforeMove.Any(before => before.Equals(after))),
                            "A moved native instance updates its transform in the structure, seed " + seed);
                    }
                }
                finally
                {
                    env?.Dispose();
                    natives?.Dispose();
                    Object.DestroyImmediate(first);
                    if (second != null) Object.DestroyImmediate(second);
                    if (destroyedMesh != null) Object.DestroyImmediate(destroyedMesh);
                    Object.DestroyImmediate(replacementMesh);
                }
            }
            Assert.IsTrue(sawNegativeHandle, "No seed produced a negative compute handle; the test did not cover the obfuscated range.");
        }

        [Test]
        public void ComputeBackendRemovesNativeInstancesOfADestroyedSharedMeshWhileAddingACustomInstance()
        {
            bool sawNegativeHandle = false;
            foreach (int seed in s_HandleSeeds)
            {
                Mesh sharedMesh = CreateTriangle("SharedNativeMesh");
                Mesh customMesh = CreateTriangle("CustomMesh");
                GameObject a = CreateNative("SharedNativeA", sharedMesh);
                GameObject b = CreateNative("SharedNativeB", sharedMesh);
                InfinityRayTracingEnvironment env = null;
                NativeRendererTable natives = null;
                try
                {
                    env = CreateComputeEnvironment(seed);
                    natives = new NativeRendererTable();
                    using (var fixture = new MeshWorldFixture())
                    {
                        MeshWorld world = fixture.world;
                        natives.Sync();
                        env.CollectGeometry(world, natives);
                        Assert.AreEqual(2, env.Geometry.Count(x => x.mesh == sharedMesh));
                        AssertAccelMatchesTracking(env, ref sawNegativeHandle, "Shared native registration, seed " + seed);

                        Object.DestroyImmediate(sharedMesh);
                        using (MeshWorldUpdate update = world.BeginUpdate())
                        {
                            MeshEntityId entity = MeshTestUtility.CreateEntity(update, float3.zero);
                            MeshTestUtility.SetSingleElement(update, entity, UnityEntityId.ToUInt64(customMesh), 0, 0, default);
                            update.Commit();
                        }
                        natives.Sync();
                        env.CollectGeometry(world, natives);
                        Assert.AreEqual(1, env.Geometry.Count(x => x.mesh == customMesh && !x.native));
                        AssertAccelMatchesTracking(env, ref sawNegativeHandle, "Shared mesh left the structure, seed " + seed);
                    }
                }
                finally
                {
                    env?.Dispose();
                    natives?.Dispose();
                    Object.DestroyImmediate(a);
                    Object.DestroyImmediate(b);
                    if (sharedMesh != null) Object.DestroyImmediate(sharedMesh);
                    Object.DestroyImmediate(customMesh);
                }
            }
            Assert.IsTrue(sawNegativeHandle, "No seed produced a negative compute handle; the test did not cover the obfuscated range.");
        }

        [Test]
        public void HardwareBackendReplacesDestroyedNativeMeshWhileAddingNativeAndCustomInstances()
        {
            Mesh destroyedMesh = CreateTriangle("DestroyedHardwareMesh");
            Mesh replacementMesh = CreateTriangle("ReplacementHardwareMesh");
            Mesh customMesh = CreateTriangle("CustomHardwareMesh");
            GameObject first = CreateNative("HardwareNativeA", destroyedMesh);
            GameObject second = CreateNative("HardwareNativeB", destroyedMesh);
            GameObject replacement = null;
            var env = new InfinityRayTracingEnvironment();
            var natives = new NativeRendererTable();
            try
            {
                env.TryInitialize(RayTracingBackend.Hardware);
                if (!env.IsReady)
                    Assert.Ignore("The UnifiedRayTracing hardware backend is unavailable: " + env.BlockReason);
                using (var fixture = new MeshWorldFixture())
                {
                    MeshWorld world = fixture.world;
                    natives.Sync();
                    env.CollectGeometry(world, natives);
                    Assert.AreEqual(2, env.Geometry.Count(x => x.mesh == destroyedMesh));

                    Object.DestroyImmediate(destroyedMesh);
                    replacement = CreateNative("HardwareNativeReplacement", replacementMesh);
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        MeshEntityId entity = MeshTestUtility.CreateEntity(update, float3.zero);
                        MeshTestUtility.SetSingleElement(update, entity, UnityEntityId.ToUInt64(customMesh), 0, 0, default);
                        update.Commit();
                    }

                    natives.Sync();
                    env.CollectGeometry(world, natives);
                    Assert.AreEqual(1, env.Geometry.Count(x => x.mesh == replacementMesh && x.native));
                    Assert.AreEqual(1, env.Geometry.Count(x => x.mesh == customMesh && !x.native));
                    Assert.AreEqual(env.InstanceCount, AccelDictionary(env, "m_Meshes").Count);
                }
            }
            finally
            {
                env.Dispose();
                natives.Dispose();
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
                if (replacement != null) Object.DestroyImmediate(replacement);
                if (destroyedMesh != null) Object.DestroyImmediate(destroyedMesh);
                Object.DestroyImmediate(replacementMesh);
                Object.DestroyImmediate(customMesh);
            }
        }

        [Test]
        public void MobilityChangeOfAnUnmovedEntity_UpdatesItsInstanceInPlace()
        {
            Mesh mesh = CreateTriangle("MobilityMesh");
            var owner = new GameObject("MobilityOwner");
            var env = new InfinityRayTracingEnvironment();
            var natives = new NativeRendererTable();
            try
            {
                using (var fixture = new MeshWorldFixture())
                {
                    MeshWorld world = fixture.world;
                    MeshEntityId entity;
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        entity = MeshTestUtility.CreateEntity(update, float3.zero,
                            EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow | EMeshEntityFlags.AffectIndirect);
                        MeshTestUtility.SetSingleElement(update, entity, UnityEntityId.ToUInt64(mesh), 0, 0, default);
                        update.Commit();
                    }
                    natives.Sync();
                    env.CollectGeometry(world, natives);
                    uint staticMask = env.Geometry.Single(x => x.mesh == mesh).mask;

                    foreach (Transform dynamicTransform in new[] { owner.transform, null })
                    {
                        using (MeshWorldUpdate update = world.BeginUpdate())
                        {
                            update.SetEntityMobility(entity, dynamicTransform, new MeshEntityBounds(MeshTestUtility.Bound(float3.zero), 0.0f));
                            update.Commit();
                        }
                        env.CollectGeometry(world, natives);
                        uint expected = RayTracingInstanceRecord.InstanceMask(world.entities[(int)entity.Index].desc.flags, dynamicTransform != null);
                        Assert.AreEqual(expected, env.Geometry.Single(x => x.mesh == mesh).mask);
                        Assert.AreEqual(dynamicTransform == null, expected == staticMask, "The mask tells a static entity from a dynamic one.");
                        Assert.AreEqual(0, env.IncrementalAddCount);
                        Assert.AreEqual(0, env.IncrementalRemoveCount);
                    }
                }
            }
            finally
            {
                env.Dispose();
                natives.Dispose();
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void MeshImportReregistersEveryInstance()
        {
            Mesh mesh = CreateTriangle("ImportedMesh");
            GameObject go = CreateNative("NativeWithImportedMesh", mesh);
            InfinityRayTracingEnvironment env = null;
            NativeRendererTable natives = null;
            try
            {
                env = CreateComputeEnvironment(s_HandleSeeds[0]);
                natives = new NativeRendererTable();
                using (var fixture = new MeshWorldFixture())
                {
                    MeshWorld world = fixture.world;
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        MeshEntityId entity = MeshTestUtility.CreateEntity(update, float3.zero);
                        MeshTestUtility.SetSingleElement(update, entity, UnityEntityId.ToUInt64(mesh), 0, 0, default);
                        update.Commit();
                    }
                    natives.Sync();
                    env.CollectGeometry(world, natives);
                    int registered = env.InstanceCount;
                    Assert.AreEqual(0, env.ClearCount);


                    natives.Sync();

                    env.CollectGeometry(world, natives);
                    Assert.AreEqual(0, env.IncrementalAddCount, "An idle sync registers nothing again.");

                    var blasBeforeImport = new List<object>();
                    foreach (object blas in AccelDictionary(env, "m_MeshBlases").Values) blasBeforeImport.Add(blas);

                    InfinityRayTracingEnvironment.NotifyMeshesImported();
                    natives.Sync();
                    env.CollectGeometry(world, natives);
                    foreach (object blas in AccelDictionary(env, "m_MeshBlases").Values)
                        Assert.IsFalse(blasBeforeImport.Any(before => ReferenceEquals(before, blas)), "Every BLAS is rebuilt from the imported mesh.");
                    Assert.AreEqual(1, env.ClearCount, "An import releases every instance once.");
                    Assert.AreEqual(registered, env.IncrementalAddCount, "Every instance is registered again from the imported mesh.");
                    Assert.AreEqual(registered, env.InstanceCount);
                    Assert.AreEqual(1, env.Geometry.Count(x => x.mesh == mesh && x.native));
                    Assert.AreEqual(1, env.Geometry.Count(x => x.mesh == mesh && !x.native));
                    bool unused = false;
                    AssertAccelMatchesTracking(env, ref unused, "Reregistered after import");


                    natives.Sync();

                    env.CollectGeometry(world, natives);
                    Assert.AreEqual(1, env.ClearCount, "One import releases once.");
                    Assert.AreEqual(0, env.IncrementalAddCount);
                }
            }
            finally
            {
                env?.Dispose();
                natives?.Dispose();
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void FailedQueueKeepsAccelerationBuildPending()
        {
            var env = new InfinityRayTracingEnvironment();
            try
            {
                ((IRGPassQueueObserver)env).OnQueueFailed();
                Assert.IsTrue(env.NeedsBuild);
                Assert.IsTrue(env.NeedsBuild, "Reading build state must not accept production.");
                ((IRGPassQueueObserver)env).OnQueued();
                Assert.IsFalse(env.NeedsBuild, "A second camera shares the queued build.");
                env.CompleteFrame(false);
                Assert.IsTrue(env.NeedsBuild, "Failed submission cannot accept the queued build.");
                ((IRGPassQueueObserver)env).OnQueued();
                env.CompleteFrame(true);
                Assert.IsFalse(env.NeedsBuild);
            }
            finally { env.Dispose(); }
        }

        private struct RTAOBlueNoisePassData
        {
            public IRayTracingShader shader;
            public IRayTracingAccelStruct accel;
            public GraphicsBuffer buildScratch;
            public GraphicsBuffer traceScratch;
            public Matrix4x4 invViewProj;
            public Texture2D rankingTile;
            public Texture2D scramblingTile;
            public Texture2D owenScrambledSobol;
            public RGTextureHandle depthHandle;
            public RGTextureHandle normalHandle;
            public RGTextureHandle occlusionHandle;
            public RGTextureHandle hitDistanceHandle;
        }

        private static void RecordBlueNoiseRTAOPass(
            RGBuilder graph,
            InfinityRayTracingEnvironment env,
            in Matrix4x4 invViewProj,
            Texture2D blueNoise,
            RGTextureHandle depthHandle,
            RGTextureHandle normalHandle,
            RGTextureHandle occlusionHandle,
            RGTextureHandle hitDistanceHandle)
        {
            RGRayTracingPassHandle<RTAOBlueNoisePassData> passHandle = graph.AddRayTracingPass<RTAOBlueNoisePassData>(new ProfilingSampler("RTAOBlueNoiseContract"));
            ref RTAOBlueNoisePassData passData = ref passHandle.GetPassData();
            passData.shader = env.Shader;
            passData.accel = env.Accel;
            passData.buildScratch = env.PrepareBuildScratch();
            passData.traceScratch = env.PrepareTraceScratch(4u, 4u);
            passData.invViewProj = invViewProj;
            passData.rankingTile = blueNoise;
            passData.scramblingTile = blueNoise;
            passData.owenScrambledSobol = blueNoise;
            passData.depthHandle = passHandle.ReadTexture(depthHandle);
            passData.normalHandle = passHandle.ReadTexture(normalHandle);
            passData.occlusionHandle = passHandle.WriteTexture(occlusionHandle);
            passData.hitDistanceHandle = passHandle.WriteTexture(hitDistanceHandle);
            passHandle.SetQueueObserver(env);
            passHandle.EnablePassCulling(false);
            passHandle.SetExecuteFunc((in RTAOBlueNoisePassData data, in RGRaytracingEncoder cmdEncoder) =>
            {
                cmdEncoder.BuildUnifiedAccel(data.accel, data.buildScratch);
                cmdEncoder.SetUnifiedAccelerationStructure(data.shader, string.Empty, data.accel);
                cmdEncoder.SetUnifiedInt(data.shader, RTAOPassUtilityData.NumRaysID, 2);
                cmdEncoder.SetUnifiedFloat(data.shader, RTAOPassUtilityData.RadiusID, 5.0f);
                cmdEncoder.SetUnifiedInt(data.shader, RTAOPassUtilityData.HalfResID, 0);
                cmdEncoder.SetUnifiedInt(data.shader, RTAOPassUtilityData.FrameIndexID, 0);
                cmdEncoder.SetUnifiedFloat(data.shader, RTAOPassUtilityData.FarDepthID, SystemInfo.usesReversedZBuffer ? 0.0f : 1.0f);
                cmdEncoder.SetUnifiedVector(data.shader, RTAOPassUtilityData.ResolutionID, new Vector4(4, 4, 0.25f, 0.25f));
                cmdEncoder.SetUnifiedVector(data.shader, RTAOPassUtilityData.FullResolutionID, new Vector4(4, 4, 0.25f, 0.25f));
                cmdEncoder.SetUnifiedMatrix(data.shader, RTAOPassUtilityData.InvViewFlipYJitterProjID, data.invViewProj);
                cmdEncoder.SetUnifiedTexture(data.shader, RTAOPassUtilityData.RankingTileID, data.rankingTile, TextureView.Whole(data.rankingTile));
                cmdEncoder.SetUnifiedTexture(data.shader, RTAOPassUtilityData.ScramblingTileID, data.scramblingTile, TextureView.Whole(data.scramblingTile));
                cmdEncoder.SetUnifiedTexture(data.shader, RTAOPassUtilityData.OwenScrambledSobolID, data.owenScrambledSobol, TextureView.Whole(data.owenScrambledSobol));
                cmdEncoder.SetUnifiedTexture(data.shader, PassShaderIDs.SRV_DepthTexture, data.depthHandle);
                cmdEncoder.SetUnifiedTexture(data.shader, PassShaderIDs.SRV_NormalTexture, data.normalHandle);
                // The fixture's normal texture has a constant alpha of one (fully rough proxy).
                cmdEncoder.SetUnifiedTexture(data.shader, PassShaderIDs.SRV_GBufferA, data.normalHandle);
                cmdEncoder.SetUnifiedTexture(data.shader, PassShaderIDs.UAV_OcclusionTexture, data.occlusionHandle);
                cmdEncoder.SetUnifiedTexture(data.shader, PassShaderIDs.UAV_HitDistance, data.hitDistanceHandle);
                cmdEncoder.DispatchUnified(data.shader, data.traceScratch, 4u, 4u, 1u);
            });
        }

        [UnityTest]
        public IEnumerator UnifiedRayTracingPass_BindsBlueNoiseTextureViewsAndDispatchesWithoutError()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Compute shaders and GPU readback are required.");

            // Two-sided canopy well above reconstructed view-frustum points blocks upward hemisphere rays.
            var canopyMesh = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(-20f, 2.0f, -20f),
                    new Vector3(20f, 2.0f, -20f),
                    new Vector3(20f, 2.0f, 20f),
                    new Vector3(-20f, 2.0f, 20f)
                },
                triangles = new[] { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 }
            };
            var blocker = new GameObject("RTAOBlocker");
            blocker.AddComponent<MeshFilter>().sharedMesh = canopyMesh;
            blocker.AddComponent<MeshRenderer>();

            var blueNoise = new Texture2D(128, 128, TextureFormat.R8, false, true);
            var noisePixels = new byte[128 * 128];
            Array.Fill(noisePixels, (byte)64);
            blueNoise.LoadRawTextureData(noisePixels);
            blueNoise.Apply(false, false);

            var depthRt = new RenderTexture(4, 4, 0, GraphicsFormat.R32_SFloat) { enableRandomWrite = false };
            var normalRt = new RenderTexture(4, 4, 0, GraphicsFormat.R8G8B8A8_UNorm) { enableRandomWrite = false };
            var occlusionRt = new RenderTexture(4, 4, 0, GraphicsFormat.R8G8_UNorm) { enableRandomWrite = true };
            var hitDistanceRt = new RenderTexture(4, 4, 0, GraphicsFormat.R8_UNorm) { enableRandomWrite = true };
            Assert.IsTrue(depthRt.Create());
            Assert.IsTrue(normalRt.Create());
            Assert.IsTrue(occlusionRt.Create());
            Assert.IsTrue(hitDistanceRt.Create());

            Matrix4x4 viewMatrix = Matrix4x4.Scale(new Vector3(1, 1, -1)) * Matrix4x4.LookAt(new Vector3(0, 1, -3), Vector3.zero, Vector3.up).inverse;
            Matrix4x4 projMatrix = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60f, 1f, 0.1f, 100f), false);
            Matrix4x4 viewProj = projMatrix * viewMatrix;
            Vector4 clipOrigin = viewProj * new Vector4(0, 0, 0, 1);
            float rawDepth = clipOrigin.z / clipOrigin.w;

            using (var clear = new CommandBuffer())
            {
                clear.SetRenderTarget(depthRt);
                clear.ClearRenderTarget(false, true, new Color(rawDepth, 0, 0, 0));
                clear.SetRenderTarget(normalRt);
                clear.ClearRenderTarget(false, true, new Color(0.5f, 1.0f, 0.0f, 1.0f));
                clear.SetRenderTarget(occlusionRt);
                clear.ClearRenderTarget(false, true, Color.white);
                clear.SetRenderTarget(hitDistanceRt);
                clear.ClearRenderTarget(false, true, Color.white);
                Graphics.ExecuteCommandBuffer(clear);
            }

            RTHandle depthRTHandle = RTHandles.Alloc(depthRt);
            RTHandle normalRTHandle = RTHandles.Alloc(normalRt);
            RTHandle occlusionRTHandle = RTHandles.Alloc(occlusionRt);
            RTHandle hitDistanceRTHandle = RTHandles.Alloc(hitDistanceRt);

            var pool = new ResourcePool();
            var env = new InfinityRayTracingEnvironment(pool);
            var natives = new NativeRendererTable();
            env.TryInitialize();
            if (!env.IsReady)
            {
                RTHandles.Release(depthRTHandle);
                RTHandles.Release(normalRTHandle);
                RTHandles.Release(occlusionRTHandle);
                RTHandles.Release(hitDistanceRTHandle);
                env.Dispose();
                natives.Dispose();
                pool.Dispose();
                Object.DestroyImmediate(depthRt);
                Object.DestroyImmediate(normalRt);
                Object.DestroyImmediate(occlusionRt);
                Object.DestroyImmediate(hitDistanceRt);
                Object.DestroyImmediate(blueNoise);
                Object.DestroyImmediate(blocker);
                Object.DestroyImmediate(canopyMesh);
                Assert.Ignore("UnifiedRayTracing is unavailable: " + env.BlockReason);
            }
            natives.Sync();
            env.SyncGeometry(null, natives);
            Assert.Greater(env.InstanceCount, 0);

            var graph = new RGBuilder("RTAOBlueNoiseContract", pool);
            RecordBlueNoiseRTAOPass(
                graph,
                env,
                viewProj.inverse,
                blueNoise,
                graph.ImportTexture(depthRTHandle),
                graph.ImportTexture(normalRTHandle),
                graph.ImportTexture(occlusionRTHandle),
                graph.ImportTexture(hitDistanceRTHandle));

            bool executed = false;
            Exception failure = null;
            Action<ScriptableRenderContext, List<Camera>> render = (context, cameras) =>
            {
                if (executed) return;
                executed = true;
                try
                {
                    using var commands = new CommandBuffer();
                    graph.Execute(context, commands);
                    context.Submit();
                    env.CompleteFrame(true);
                }
                catch (Exception error)
                {
                    env.CompleteFrame(false);
                    failure = error;
                }
            };

            EditorWindow gameView = null;
            foreach (var window in Resources.FindObjectsOfTypeAll<EditorWindow>())
                if (window.GetType().FullName == "UnityEditor.GameView") { gameView = window; break; }
            gameView?.Focus();
            RenderPipelineManager.beginContextRendering += render;
            try
            {
                double deadline = EditorApplication.timeSinceStartup + 15;
                while (!executed && EditorApplication.timeSinceStartup < deadline)
                {
                    gameView?.Repaint();
                    SceneView.RepaintAll();
                    EditorApplication.QueuePlayerLoopUpdate();
                    yield return null;
                }
                Assert.IsTrue(executed, "No render callback executed the RTAO graph.");
                if (failure != null) throw failure;

                AsyncGPUReadbackRequest readback = AsyncGPUReadback.Request(occlusionRt);
                while (!readback.done) yield return null;
                Assert.IsFalse(readback.hasError);
                var data = readback.GetData<byte>();
                Assert.AreEqual(4 * 4 * 2, data.Length);
                // Center pixel ((2,2) near uv=(0.625,0.625)) sits under the overhead canopy -> occluded (< 255).
                int center = 2 * 4 + 2;
                Assert.Less(data[2 * center], (byte)255, "Canopy must reduce diffuse visibility.");
                Assert.AreEqual(data[2 * center], data[2 * center + 1], "Fully rough SO matches AO.");

                AsyncGPUReadbackRequest hitReadback = AsyncGPUReadback.Request(hitDistanceRt, 0, TextureFormat.R8);
                while (!hitReadback.done) yield return null;
                Assert.IsFalse(hitReadback.hasError);
                var hitData = hitReadback.GetData<byte>();
                float centerHitDist = hitData[center] / 255.0f;
                Assert.That(centerHitDist, Is.InRange(0.1f, 0.99f), "ClosestHit HitDistance must record the normalized canopy intersection distance in R8_UNorm.");
            }
            finally
            {
                RenderPipelineManager.beginContextRendering -= render;
                graph.Dispose();
                RTHandles.Release(depthRTHandle);
                RTHandles.Release(normalRTHandle);
                RTHandles.Release(occlusionRTHandle);
                RTHandles.Release(hitDistanceRTHandle);
                env.Dispose();
                natives.Dispose();
                pool.Dispose();
                Object.DestroyImmediate(depthRt);
                Object.DestroyImmediate(normalRt);
                Object.DestroyImmediate(occlusionRt);
                Object.DestroyImmediate(hitDistanceRt);
                Object.DestroyImmediate(blueNoise);
                Object.DestroyImmediate(blocker);
                Object.DestroyImmediate(canopyMesh);
            }
        }
    }
}
