using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using InfinityTech.Rendering.Pipeline;
using Object = UnityEngine.Object;

namespace InfinityTech.Rendering.MeshPipeline.Tests
{
    public class MeshCullingContextTests
    {
        [Test]
        public void Create_RejectsMorePlanesThanSlots_AndAnInvalidLODProjection()
        {
            var seven = new Plane[MeshCullingContext.MaxPlanes + 1];
            Assert.Throws<ArgumentOutOfRangeException>(() => MeshCullingContext.Create(seven, ~0, ulong.MaxValue, 0xFF, false, MeshTestUtility.Lod));
            var flat = MeshTestUtility.Lod;
            flat.scale = 0;
            Assert.Throws<ArgumentOutOfRangeException>(() => MeshCullingContext.Create(MeshTestUtility.BoxPlanes(), ~0, ulong.MaxValue, 0xFF, false, flat));
            var lost = MeshTestUtility.Lod;
            lost.origin = new float3(float.NaN, 0, 0);
            Assert.Throws<ArgumentException>(() => MeshCullingContext.Create(MeshTestUtility.BoxPlanes(), ~0, ulong.MaxValue, 0xFF, false, lost));
        }

        [Test]
        public void CPUVisibility_AppliesFlagsMasksAndFrustum_AndTheListFiltersIt()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                var ids = new MeshEntityId[7];
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    ids[0] = MeshTestUtility.CreateEntity(update, new float3(3, 0, 0));
                    ids[1] = MeshTestUtility.CreateEntity(update, new float3(0, 0, 0), EMeshEntityFlags.None);
                    ids[2] = MeshTestUtility.CreateEntity(update, new float3(0, 0, 0), layerMask: 2);
                    ids[3] = MeshTestUtility.CreateEntity(update, new float3(0, 0, 0), sceneCullingMask: 1ul << 63);
                    ids[4] = MeshTestUtility.CreateEntity(update, new float3(0, 0, 0), renderingLayerMask: 2);
                    ids[5] = MeshTestUtility.CreateEntity(update, new float3(40, 0, 0));
                    ids[6] = MeshTestUtility.CreateEntity(update, new float3(10.4f, 0, 0));
                    for (int i = 0; i < ids.Length; ++i)
                        MeshTestUtility.SetSingleElement(update, ids[i], 1, 0, 0, MeshTestUtility.Unrouted);
                    update.Commit();
                }

                MeshCullingContext camera = MeshCullingContext.Create(MeshTestUtility.BoxPlanes(), 1, 1, (uint)ERenderingLayer.Everything, false, MeshTestUtility.Lod);
                // Visible flag, layer and scene masks apply; a camera context ignores rendering layers; bounds touching a plane stay.
                uint[] cameraVisibility = MeshTestUtility.CullOnCPU(world, camera);
                CollectionAssert.AreEqual(new uint[] { 1, 0, 0, 0, 1, 0, 1 }, MeshProducerRun.Visible(cameraVisibility));

                MeshCullingContext light = MeshCullingContext.Create(MeshTestUtility.BoxPlanes(), 1, ulong.MaxValue, 1u, true, MeshTestUtility.Lod);
                uint[] lightVisibility = MeshTestUtility.CullOnCPU(world, light);
                CollectionAssert.AreEqual(new uint[] { 1, 0, 0, 1, 0, 0, 1 }, MeshProducerRun.Visible(lightVisibility),
                    "A light context applies the light's rendering layers.");
            }
        }

        [Test]
        public void EmptyEntityWithoutElementSet_IsSkippedBeforeLodEvaluation()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.Visible);
                    MeshEntityId populated = MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.Visible);
                    MeshTestUtility.SetSingleElement(update, populated, 1, 0, 0, MeshTestUtility.Unrouted);
                    update.Commit();
                }
                MeshTestUtility.CullBatchOnCPU(world, new[] { MeshTestUtility.CameraContext() }, out uint[] masks, out _, out int lodEvals, out _);
                Assert.AreEqual(1, lodEvals, "Empty entities skip LOD evaluation.");
                CollectionAssert.AreEqual(new uint[] { 0u, 1u }, masks);
            }
        }

        [Test]
        public void MultiViewBatch_MatchesSingleViewEvaluation_AndGpuListAgrees()
        {
            MeshTestUtility.RequireComputeReadback();
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                MeshTestUtility.RequireGPUIndirect(world);
                Mesh mesh = fixture.Mesh(1);
                Material mat = fixture.Material(0, 0);
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    var seeded = new[]
                    {
                        MeshTestUtility.CreateEntity(update, new float3(3, 0, 0)),
                        MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.None),
                        MeshTestUtility.CreateEntity(update, float3.zero, layerMask: 2),
                        MeshTestUtility.CreateEntity(update, float3.zero, sceneCullingMask: 1ul << 63),
                        MeshTestUtility.CreateEntity(update, float3.zero, sceneCullingMask: 1ul),
                        MeshTestUtility.CreateEntity(update, float3.zero, renderingLayerMask: 2),
                        MeshTestUtility.CreateEntity(update, new float3(40, 0, 0)),
                        MeshTestUtility.CreateEntity(update, new float3(10.4f, 0, -10.4f))
                    };
                    foreach (MeshEntityId e in seeded)
                        MeshTestUtility.SetSingleElement(update, e, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(mat), MeshTestUtility.StateOf(mat));
                    update.Commit();
                }
                world.UpdateResidency();
                int count = world.entityHighWater;
                ComputeShader shader = Object.Instantiate(fixture.shader);
                var run = MeshProducerRun.ForWorld(shader, world, InfinityMeshPasses.GBuffer);
                try
                {
                    var orthographic = new MeshLODProjection { origin = new float3(4, 0, 0), scale = 0.5f, bias = 2f, orthographic = true };
                    foreach (ulong scene in new[] { ulong.MaxValue, 1ul, 1ul << 63, 0ul })
                    {
                        var perspectiveContexts = new[]
                        {
                            MeshCullingContext.Create(MeshTestUtility.BoxPlanes(), ~0, scene, (uint)ERenderingLayer.Everything, false, MeshTestUtility.Lod),
                            MeshCullingContext.Create(MeshTestUtility.BoxPlanes(), ~0, scene, 1u, true, MeshTestUtility.Lod)
                        };
                        MeshTestUtility.CullBatchOnCPU(world, perspectiveContexts, out uint[] viewMask, out uint[] lodSelection, out int lodEvals, out _);
                        run.SetBatchVisibility(viewMask, lodSelection);
                        int eligibleEntities = 0;
                        for (int e = 0; e < count; ++e)
                        {
                            MeshEntityDesc desc = world.entities[e].desc;
                            if ((desc.flags & EMeshEntityFlags.Visible) != 0 && (desc.sceneCullingMask & scene) != 0)
                                eligibleEntities++;
                        }
                        Assert.LessOrEqual(lodEvals, eligibleEntities, $"Cell culling evaluates LOD at most once per eligible entity, scene mask {scene:X}");

                        for (int v = 0; v < perspectiveContexts.Length; ++v)
                        {
                            uint[] single = MeshTestUtility.CullOnCPU(world, perspectiveContexts[v]);
                            uint[] unpacked = MeshTestUtility.UnpackVisibility(viewMask, lodSelection, v);
                            CollectionAssert.AreEqual(single, unpacked, $"batch view {v}, scene mask {scene:X}");

                            List<MeshDrawnInstance> expected = MeshTestUtility.BuildCPUInstances(world, InfinityMeshPasses.GBuffer, viewMask, lodSelection, 1u << v, perspectiveContexts[v].lodOrigin);
                            List<MeshDrawnInstance> actual = run.BuildList(dither: false, remainder: false, viewBitMask: 1u << v);
                            CollectionAssert.AreEqual(MeshProducerRun.Visible(unpacked), MeshTestUtility.DrawnEntities(expected, count));
                            CollectionAssert.AreEqual(expected, actual, $"CPU vs GPU list, batch view {v}, scene mask {scene:X}");
                        }

                        MeshCullingContext orthoContext = MeshCullingContext.Create(MeshTestUtility.BoxPlanes(), 1, scene, 2u, true, orthographic);
                        uint[] orthoVis = MeshTestUtility.CullOnCPU(world, orthoContext);
                        run.SetVisibility(orthoVis);
                        CollectionAssert.AreEqual(
                            MeshTestUtility.BuildCPUInstances(world, InfinityMeshPasses.GBuffer, orthoContext),
                            run.BuildList(), $"ortho list, scene mask {scene:X}");
                    }
                }
                finally
                {
                    run.Dispose();
                    Object.DestroyImmediate(shader);
                }
            }
        }

        [Test]
        public void MultiViewBatch_SplitsBeyond32Views_AndAcrossDistinctProjections()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    MeshTestUtility.SetSingleElement(update, MeshTestUtility.CreateEntity(update, new float3(0, 0, 0)), 1, 0, 0, MeshTestUtility.Unrouted);
                    MeshTestUtility.SetSingleElement(update, MeshTestUtility.CreateEntity(update, new float3(15, 0, 0)), 1, 0, 0, MeshTestUtility.Unrouted);
                    MeshTestUtility.SetSingleElement(update, MeshTestUtility.CreateEntity(update, new float3(0, 0, 0), EMeshEntityFlags.None), 1, 0, 0, MeshTestUtility.Unrouted);
                    update.Commit();
                }

                var graph = new InfinityTech.Rendering.RenderGraph.RGBuilder("MultiBatchViews", fixture.pool);
                graph.SetMeshWorld(world);
                try
                {
                    const int TotalViews = 36; // 32 perspective + 3 perspective (chunk 2) + 1 ortho (projection split)
                    var descs = new InfinityTech.Rendering.MeshPipeline.MeshViewDesc[TotalViews];
                    var viewsHandle = new InfinityTech.Rendering.MeshPipeline.RGMeshViewHandle[TotalViews];
                    var ortho = new MeshLODProjection { origin = new float3(4, 0, 0), scale = 0.5f, bias = 1f, orthographic = true };
                    for (int i = 0; i < TotalViews; ++i)
                    {
                        Plane[] planes = MeshTestUtility.BoxPlanes();
                        if (i == 33) planes[1] = new Plane(Vector3.left, 20f); // Sees entity at x = 15 too
                        MeshLODProjection lod = i == TotalViews - 1 ? ortho : MeshTestUtility.Lod;
                        descs[i] = new InfinityTech.Rendering.MeshPipeline.MeshViewDesc(
                            MeshCullingContext.Create(planes, ~0, ulong.MaxValue, 1u, true, lod), default);
                    }

                    graph.CullMeshViews(descs, viewsHandle);
                    MeshViewRegistry registry = MeshGraphExtension.Of(graph).registry;
                    Assert.AreEqual(3, registry.batchCount, "35 same-projection views split into 32 + 3, and 1 distinct projection starts batch 3.");

                    // Compare CPU single-view evaluation against batch unpacking.
                    MeshTestUtility.CullBatchOnCPU(world, new[] { descs[0].cullingContext, descs[33].cullingContext },
                        out uint[] masks, out uint[] lods, out int lodEvals, out _);
                    Assert.AreEqual(2, lodEvals, "2 visible eligible entities -> 2 LOD evaluations total.");
                    CollectionAssert.AreEqual(MeshTestUtility.CullOnCPU(world, descs[0].cullingContext), MeshTestUtility.UnpackVisibility(masks, lods, 0));
                    CollectionAssert.AreEqual(MeshTestUtility.CullOnCPU(world, descs[33].cullingContext), MeshTestUtility.UnpackVisibility(masks, lods, 1));
                }
                finally
                {
                    MeshTestUtility.Release(graph);
                }
            }
        }

        [Test]
        public void CellGridCulling_MatchesBruteForceExactly_AcrossStaticDynamicOversizedAndNegativeCoords()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh mesh = fixture.Mesh(1);
                Material mat = fixture.Material(0, 0);
                var dynGo = new GameObject("DynamicProbe");
                try
                {
                    dynGo.transform.position = new Vector3(-24f, 3f, 8f);
                    var ids = new List<MeshEntityId>();
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        var positions = new float3[]
                        {
                            new float3(0, 0, 0),
                            new float3(-20, -4, -18),
                            new float3(-16.1f, 0, 15.9f),
                            new float3(10.49f, 0, 0),
                            new float3(10.51f, 0, 0),
                            new float3(64, 12, -32),
                            new float3(400, 0, 400),
                            new float3(-500, -20, -500)
                        };
                        foreach (float3 p in positions)
                        {
                            MeshEntityId e = MeshTestUtility.CreateEntity(update, p, EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow, renderingLayerMask: 1u);
                            MeshTestUtility.SetSingleElement(update, e, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(mat), MeshTestUtility.StateOf(mat));
                            ids.Add(e);
                        }
                        // Oversized entity (extent > CellSize) at center (0,0,0) and edge negative coordinates
                        MeshEntityId oversized = update.CreateEntity(float4x4.TRS(new float3(-8, 0, 8), quaternion.identity, new float3(1)),
                            new InfinityTech.Core.Geometry.BoundingBox(new float3(-8, 0, 8), new float3(24, 24, 24)),
                            MeshTestUtility.Desc(EMeshEntityFlags.Visible, renderingLayerMask: 2u));
                        MeshTestUtility.SetSingleElement(update, oversized, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(mat), MeshTestUtility.StateOf(mat));
                        // Dynamic entity moving between cells
                        MeshEntityId dyn = MeshTestUtility.CreateEntity(update, (float3)dynGo.transform.position, EMeshEntityFlags.Visible, renderingLayerMask: 1u);
                        MeshTestUtility.SetSingleElement(update, dyn, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(mat), MeshTestUtility.StateOf(mat));
                        update.SetEntityMobility(dyn, dynGo.transform, new MeshEntityBounds(new InfinityTech.Core.Geometry.BoundingBox(float3.zero, new float3(0.5f)), 0.0f));
                        // Empty & invisible entities
                        MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.Visible);
                        MeshEntityId hidden = MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.None);
                        MeshTestUtility.SetSingleElement(update, hidden, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(mat), MeshTestUtility.StateOf(mat));
                        update.Commit();
                    }

                    // Move dynamic entity into the inside box near origin
                    dynGo.transform.position = new Vector3(1, 0, -1);
                    world.UpdateDynamicPoses();

                    var boxAtNegative = new Plane[]
                    {
                        new Plane(Vector3.right, 30f),
                        new Plane(Vector3.left, -12f),
                        new Plane(Vector3.up, 30f),
                        new Plane(Vector3.down, 30f),
                        new Plane(Vector3.forward, 30f),
                        new Plane(Vector3.back, 30f)
                    };
                    var contexts = new[]
                    {
                        MeshCullingContext.Create(MeshTestUtility.BoxPlanes(), ~0, ulong.MaxValue, (uint)ERenderingLayer.Everything, false, MeshTestUtility.Lod),
                        MeshCullingContext.Create(MeshTestUtility.BoxPlanes(), ~0, ulong.MaxValue, 1u, true, MeshTestUtility.Lod),
                        MeshCullingContext.Create(boxAtNegative, ~0, ulong.MaxValue, 3u, true, MeshTestUtility.Lod)
                    };
                    MeshTestUtility.CullBatchOnCPU(world, contexts, out uint[] masks, out uint[] lods, out _, out _);

                    for (int v = 0; v < contexts.Length; ++v)
                    {
                        uint[] actual = MeshTestUtility.UnpackVisibility(masks, lods, v);
                        for (int e = 0; e < world.entityHighWater; ++e)
                        {
                            MeshEntity record = world.entities[e];
                            MeshLODChain chain = record.elementSetIndex >= 0 ? world.elementSets[record.elementSetIndex].lod : default;
                            uint expected = MeshCulling.Evaluate(record, chain, world.entityBounds[e], contexts[v], contexts[v].ReadLODProjection());
                            Assert.AreEqual(expected, actual[e], $"view {v}, entity {e} parity");
                        }
                    }

                    // Verify coarse cell culling drops plane tests dramatically for a localized light far from distant cells
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        for (int i = 0; i < 64; ++i)
                        {
                            MeshEntityId farEntity = MeshTestUtility.CreateEntity(update, new float3(300 + (i % 4) * 2f, 0, 300 + (i / 4) * 2f));
                            MeshTestUtility.SetSingleElement(update, farEntity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(mat), MeshTestUtility.StateOf(mat));
                        }
                        update.Commit();
                    }
                    MeshCullingContext localLight = MeshCullingContext.Create(MeshTestUtility.BoxPlanes(), ~0, ulong.MaxValue, 1u, true, MeshTestUtility.Lod);
                    MeshTestUtility.CullBatchOnCPU(world, new[] { localLight }, out _, out _, out _, out int localPlaneTests);
                    Assert.Less(localPlaneTests, world.entityHighWater, "Cell grid culling avoids per-entity plane tests on distant culled cells.");
                }
                finally
                {
                    Object.DestroyImmediate(dynGo);
                }
            }
        }

        [Test]
        public void CellGrid_StaticRebuildSkipped_WhenOnlyDynamicEntitiesMove()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh mesh = fixture.Mesh(1);
                Material mat = fixture.Material(0, 0);
                var dynGo = new GameObject("MovingDynamic");
                try
                {
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        MeshEntityId s = MeshTestUtility.CreateEntity(update, new float3(1, 0, 0));
                        MeshTestUtility.SetSingleElement(update, s, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(mat), MeshTestUtility.StateOf(mat));
                        MeshEntityId d = MeshTestUtility.CreateEntity(update, new float3(2, 0, 0));
                        MeshTestUtility.SetSingleElement(update, d, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(mat), MeshTestUtility.StateOf(mat));
                        update.SetEntityMobility(d, dynGo.transform, new MeshEntityBounds(new InfinityTech.Core.Geometry.BoundingBox(float3.zero, new float3(0.5f)), 0.0f));
                        update.Commit();
                    }

                    MeshTestUtility.CullOnCPU(world, MeshTestUtility.CameraContext());
                    int staticBuilds0 = world.grid.staticBuildCount;
                    int dynamicBuilds0 = world.grid.dynamicBuildCount;

                    dynGo.transform.position = new Vector3(4f, 0f, -2f);
                    world.UpdateDynamicPoses();
                    MeshTestUtility.CullOnCPU(world, MeshTestUtility.CameraContext());

                    Assert.AreEqual(staticBuilds0, world.grid.staticBuildCount, "Static grid rebuild is skipped when only dynamic transforms move.");
                    Assert.AreEqual(dynamicBuilds0 + 1, world.grid.dynamicBuildCount, "Dynamic grid rebuilds when dynamic transforms move.");
                }
                finally
                {
                    Object.DestroyImmediate(dynGo);
                }
            }
        }

        [Test]
        public void CellGrid_RebuildsOnlyWhenAGridFactChanges_AndMatchesBruteForce()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh mesh = fixture.Mesh(1);
                Material matA = fixture.Material(0, 0);
                Material matB = fixture.Material(1, 0);
                var dynGo = new GameObject("GridFactDynamic");
                try
                {
                    MeshEntityId staticEntity;
                    MeshEntityId dynamicEntity;
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        staticEntity = MeshTestUtility.CreateEntity(update, new float3(1, 0, 0));
                        MeshTestUtility.SetSingleElement(update, staticEntity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(matA), MeshTestUtility.StateOf(matA));
                        dynamicEntity = MeshTestUtility.CreateEntity(update, new float3(2, 0, 0));
                        MeshTestUtility.SetSingleElement(update, dynamicEntity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(matA), MeshTestUtility.StateOf(matA));
                        update.SetEntityMobility(dynamicEntity, dynGo.transform, new MeshEntityBounds(MeshTestUtility.Bound(float3.zero), 0.0f));
                        update.Commit();
                    }

                    MeshCullingContext context = MeshTestUtility.CameraContext();
                    AssertGridMatchesBruteForce(world, context);
                    int static0 = world.grid.staticBuildCount;
                    int dynamic0 = world.grid.dynamicBuildCount;

                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        update.SetMaterialState(MeshTestUtility.Id(matA), MeshTestUtility.StateOf(matA, matA.renderQueue + 1));
                        update.Commit();
                    }
                    AssertGridMatchesBruteForce(world, context);
                    Assert.AreEqual(static0, world.grid.staticBuildCount, "SetMaterialState leaves the static grid.");

                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        MeshTestUtility.SetSingleElement(update, staticEntity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(matB), MeshTestUtility.StateOf(matB));
                        update.Commit();
                    }
                    AssertGridMatchesBruteForce(world, context);
                    Assert.AreEqual(static0, world.grid.staticBuildCount, "A set-to-set change leaves the static grid.");

                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        update.SetEntityPriority(staticEntity, 7);
                        update.Commit();
                    }
                    AssertGridMatchesBruteForce(world, context);
                    Assert.AreEqual(static0, world.grid.staticBuildCount, "SetEntityPriority leaves the static grid.");

                    dynGo.transform.position = new Vector3(6f, 0f, 1f);
                    world.UpdateDynamicPoses();
                    AssertGridMatchesBruteForce(world, context);
                    Assert.AreEqual(static0, world.grid.staticBuildCount, "Dynamic motion leaves the static grid.");
                    Assert.AreEqual(dynamic0 + 1, world.grid.dynamicBuildCount, "Dynamic motion rebuilds the dynamic grid.");
                    int dynamic1 = world.grid.dynamicBuildCount;

                    world.WriteEntityPose(staticEntity, float4x4.Translate(new float3(3, 0, 0)), MeshTestUtility.Bound(new float3(3, 0, 0)));
                    AssertGridMatchesBruteForce(world, context);
                    Assert.AreEqual(static0 + 1, world.grid.staticBuildCount, "A static pose write rebuilds the static grid.");
                    Assert.AreEqual(dynamic1, world.grid.dynamicBuildCount, "A static pose write leaves the dynamic grid.");
                    int static1 = world.grid.staticBuildCount;

                    // A pose write addresses a dynamic entity too: its bounds leave the view while its cell would still be inside.
                    world.WriteEntityPose(dynamicEntity, float4x4.Translate(new float3(6, 0, 1)), MeshTestUtility.Bound(new float3(60, 0, 1)));
                    AssertGridMatchesBruteForce(world, context);
                    Assert.AreEqual(static1, world.grid.staticBuildCount, "A dynamic pose write leaves the static grid.");
                    Assert.AreEqual(dynamic1 + 1, world.grid.dynamicBuildCount, "A dynamic pose write rebuilds the dynamic grid.");

                    MeshEntityId created;
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        created = MeshTestUtility.CreateEntity(update, new float3(-4, 0, 2), EMeshEntityFlags.Visible, layerMask: 1);
                        MeshTestUtility.SetSingleElement(update, created, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(matA), MeshTestUtility.StateOf(matA));
                        update.Commit();
                    }
                    AssertGridMatchesBruteForce(world, context);
                    Assert.Greater(world.grid.staticBuildCount, static1, "Create rebuilds the static grid.");
                    int static2 = world.grid.staticBuildCount;

                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        update.SetEntityDesc(created, MeshTestUtility.Desc(EMeshEntityFlags.Visible, layerMask: 2));
                        update.Commit();
                    }
                    AssertGridMatchesBruteForce(world, context);
                    Assert.Greater(world.grid.staticBuildCount, static2, "A layer-mask change rebuilds the occupied half.");
                    int static3 = world.grid.staticBuildCount;

                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        update.SetEntityDesc(created, MeshTestUtility.Desc(EMeshEntityFlags.None, layerMask: 2));
                        update.Commit();
                    }
                    AssertGridMatchesBruteForce(world, context);
                    Assert.Greater(world.grid.staticBuildCount, static3, "Clearing Visible rebuilds the occupied half.");
                    int static4 = world.grid.staticBuildCount;

                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        update.RemoveEntity(created);
                        update.Commit();
                    }
                    AssertGridMatchesBruteForce(world, context);
                    Assert.Greater(world.grid.staticBuildCount, static4, "Delete rebuilds the occupied half.");

                    var mover = new GameObject("Mobility");
                    try
                    {
                        int staticBefore = world.grid.staticBuildCount;
                        int dynamicBefore = world.grid.dynamicBuildCount;
                        using (MeshWorldUpdate update = world.BeginUpdate())
                        {
                            update.SetEntityMobility(staticEntity, mover.transform, new MeshEntityBounds(MeshTestUtility.Bound(float3.zero), 0.0f));
                            update.Commit();
                        }
                        AssertGridMatchesBruteForce(world, context);
                        Assert.Greater(world.grid.staticBuildCount, staticBefore, "Mobility rebuilds the static grid.");
                        Assert.Greater(world.grid.dynamicBuildCount, dynamicBefore, "Mobility rebuilds the dynamic grid.");
                    }
                    finally
                    {
                        Object.DestroyImmediate(mover);
                    }
                }
                finally
                {
                    Object.DestroyImmediate(dynGo);
                }
            }
        }

        [Test]
        public void GridBuild_WithoutAReader_CompletesBeforeTheNextWorldWrite()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh mesh = fixture.Mesh(1);
                Material material = fixture.Material(0, 0);
                var dynGo = new GameObject("GridBuildDynamic");
                try
                {
                    MeshEntityId staticEntity;
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        staticEntity = MeshTestUtility.CreateEntity(update, new float3(1, 0, 0));
                        MeshTestUtility.SetSingleElement(update, staticEntity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(material), MeshTestUtility.StateOf(material));
                        MeshEntityId dynamicEntity = MeshTestUtility.CreateEntity(update, new float3(2, 0, 0));
                        MeshTestUtility.SetSingleElement(update, dynamicEntity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(material), MeshTestUtility.StateOf(material));
                        update.SetEntityMobility(dynamicEntity, dynGo.transform, new MeshEntityBounds(MeshTestUtility.Bound(float3.zero), 0.0f));
                        update.Commit();
                    }

                    // No culling job and no caster query reads these builds, so nothing but the world completes them.
                    // A world write beside an unfinished build throws from the job safety system.
                    world.ScheduleGridBuild();
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        MeshEntityId created = MeshTestUtility.CreateEntity(update, new float3(-3, 0, 2));
                        MeshTestUtility.SetSingleElement(update, created, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(material), MeshTestUtility.StateOf(material));
                        update.Commit();
                    }

                    world.ScheduleGridBuild();
                    world.WriteEntityPose(staticEntity, float4x4.Translate(new float3(3, 0, 0)), MeshTestUtility.Bound(new float3(3, 0, 0)));

                    world.ScheduleGridBuild();
                    dynGo.transform.position = new Vector3(5f, 0f, -1f);
                    world.UpdateDynamicPoses();

                    world.ScheduleGridBuild();
                    AssertGridMatchesBruteForce(world, MeshTestUtility.CameraContext());
                }
                finally
                {
                    Object.DestroyImmediate(dynGo);
                }
            }
        }

        private static void AssertGridMatchesBruteForce(MeshWorld world, in MeshCullingContext context)
        {
            uint[] actual = MeshTestUtility.CullOnCPU(world, context);
            for (int e = 0; e < world.entityHighWater; ++e)
            {
                uint expected = 0u;
                if ((world.entityGenerations[e] & 1u) != 0u)
                {
                    MeshEntity record = world.entities[e];
                    MeshLODChain chain = record.elementSetIndex >= 0 ? world.elementSets[record.elementSetIndex].lod : default;
                    expected = MeshCulling.Evaluate(record, chain, world.entityBounds[e], context, context.ReadLODProjection());
                }
                Assert.AreEqual(expected, actual[e], $"entity {e} parity");
            }
        }
    }
}
