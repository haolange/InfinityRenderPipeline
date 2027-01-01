using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.MeshPipeline.Tests;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.RenderGraph.Tests
{
    public class MeshDrawListLifetimeTests
    {
        private struct EmptyRasterData { }
        private struct DrawPassData { public RGMeshDrawListHandle meshDrawListHandle; }

        private static void Compile(RGBuilder graph)
            => typeof(RGBuilder).GetMethod("CompilePass", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(graph, null);

        private static int IndexOfPass(RGBuilder graph, string name)
        {
            for (int i = 0; i < graph.passCount; ++i)
            {
                if (graph.GetPass(i).name == name)
                {
                    return i;
                }
            }
            Assert.Fail("Missing pass " + name);
            return -1;
        }

        private static int CountPasses(RGBuilder graph, string samplerName, bool liveOnly)
        {
            int count = 0;
            for (int i = 0; i < graph.passCount; ++i)
            {
                ProfilingSampler sampler = graph.GetPass(i).customSampler;
                if (sampler == null || sampler.name != samplerName) continue;
                if (!liveOnly || !graph.IsCulled(i)) count++;
            }
            return count;
        }

        // The compiled passes of one sampler as (reads, writes) columns of DescribeCompiledGraph.
        private static System.Collections.Generic.List<(string reads, string writes)> CompiledPasses(RGBuilder graph, string samplerName)
        {
            var passes = new System.Collections.Generic.List<(string, string)>();
            string[] lines = graph.DescribeCompiledGraph().Split('\n');
            for (int i = 1; i < lines.Length; ++i)
            {
                string[] fields = lines[i].Split('|');
                if (fields.Length > 8 && fields[1] == samplerName) passes.Add((fields[7], fields[8]));
            }
            return passes;
        }

        // List producers and view occlusion producers.
        private static System.Collections.Generic.List<(string reads, string writes)> CompiledProducers(RGBuilder graph) => CompiledPasses(graph, "ComputeMeshDrawList");
        private static System.Collections.Generic.List<(string reads, string writes)> CompiledViewProducers(RGBuilder graph) => CompiledPasses(graph, "ComputeMeshView");

        // The compiled position of the first pass of one sampler whose (reads, writes) columns match, or -1.
        private static int CompiledIndexOf(RGBuilder graph, string samplerName, System.Predicate<(string reads, string writes)> match)
        {
            string[] lines = graph.DescribeCompiledGraph().Split('\n');
            for (int i = 1; i < lines.Length; ++i)
            {
                string[] fields = lines[i].Split('|');
                if (fields.Length > 8 && fields[1] == samplerName && match((fields[7], fields[8]))) return i - 1;
            }
            return -1;
        }

        private static RGBufferHandle OccludedMask(RGBuilder graph, in RGMeshViewHandle viewHandle) => Registry(graph).GetViewCopy(viewHandle.index).occludedMaskHandle;
        private static RGBufferHandle BatchViewMask(RGBuilder graph, in RGMeshViewHandle viewHandle) => Registry(graph).GetBatchCopy(Registry(graph).GetViewCopy(viewHandle.index).batchIndex).viewMaskHandle;

        private static string Column(RGTextureHandle textureHandle) => "Texture:" + textureHandle.handle.index + ",";
        private static string Column(RGBufferHandle bufferHandle) => "Buffer:" + bufferHandle.handle.index + ",";

        private static RGTextureHandle Target(RGBuilder graph)
            => graph.CreateTexture(new TextureDescriptor(1, 1) { colorFormat = GraphicsFormat.R8G8B8A8_UNorm, dimension = TextureDimension.Tex2D });

        // An occluder pyramid stand-in that a compute pass writes. A raster writer would join the consumer's native group,
        // and the producer would then read an attachment written inside that group.
        private static RGTextureHandle WrittenTarget(RGBuilder graph)
        {
            RGTextureHandle textureHandle = Target(graph);
            {
                RGComputePassHandle<EmptyRasterData> passHandle = graph.AddComputePass<EmptyRasterData>(new ProfilingSampler("WriteOccluder"));
                passHandle.WriteTexture(textureHandle);
                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in EmptyRasterData data, in RGComputeEncoder encoder) => { });
            }
            return textureHandle;
        }

        private static MeshOccluder Occluder(RGTextureHandle furthestHandle, bool history)
            => new MeshOccluder(furthestHandle, Matrix4x4.identity, new int2(2, 2), 1, history);

        private static void AddConsumer(RGBuilder graph, RGTextureHandle targetHandle, CustomSamplerId sampler, RGMeshDrawListHandle drawsHandle, bool keep)
        {
            {
                RGRasterPassHandle<DrawPassData> passHandle = graph.AddRasterPass<DrawPassData>(PipelineProfiles.Get(sampler));
                passHandle.SetColorAttachment(targetHandle, 0, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                if (keep) passHandle.EnablePassCulling(false);
                ref DrawPassData data = ref passHandle.GetPassData();
                data.meshDrawListHandle = passHandle.UseMeshDrawList(drawsHandle);
                passHandle.SetExecuteFunc((in DrawPassData passData, in RGRasterEncoder encoder) => encoder.SubmitMeshDrawList(passData.meshDrawListHandle));
            }
        }

        private static MeshEntityId AddMember(MeshWorldFixture fixture)
        {
            Mesh mesh = fixture.Mesh(1);
            Material material = fixture.Material(0, 0);
            MeshEntityId entity;
            using (MeshWorldUpdate update = fixture.world.BeginUpdate())
            {
                entity = MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow);
                MeshTestUtility.SetSingleElement(update, entity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(material), MeshTestUtility.StateOf(material));
                update.Commit();
            }
            return entity;
        }

        private static EMeshDrawBackendPolicy s_RequestedBackend;

        private static RGBuilder CreateGraph(MeshWorldFixture fixture, string name, EMeshDrawBackendPolicy backend)
        {
            if (backend == EMeshDrawBackendPolicy.GPUIndirect) MeshTestUtility.RequireGPUIndirect(fixture.world);
            s_RequestedBackend = backend;
            fixture.world.UpdateResidency();
            var graph = new RGBuilder(name, fixture.pool);
            graph.SetMeshWorld(fixture.world);
            return graph;
        }

        private static MeshViewRegistry Registry(RGBuilder graph) => MeshGraphExtension.Of(graph).registry;

        // A frustum base view via CullMeshViews.
        private static RGMeshViewHandle View(RGBuilder graph, in MeshCullingContext context, in MeshMotionBinding motion = default)
            => View(graph, context, motion, s_RequestedBackend);

        private static RGMeshViewHandle View(RGBuilder graph, in MeshCullingContext context, in MeshMotionBinding motion, EMeshDrawBackendPolicy backend)
        {
            var descs = new[] { new MeshViewDesc(context, motion, backend) };
            var handles = new RGMeshViewHandle[1];
            graph.CullMeshViews(descs, handles);
            return handles[0];
        }

        private static RGMeshViewHandle[] ViewBatch(RGBuilder graph, params MeshCullingContext[] contexts)
        {
            var descs = new MeshViewDesc[contexts.Length];
            for (int i = 0; i < contexts.Length; ++i) descs[i] = new MeshViewDesc(contexts[i], default, s_RequestedBackend);
            var handles = new RGMeshViewHandle[contexts.Length];
            graph.CullMeshViews(descs, handles);
            return handles;
        }

        // A light-like context that filters rendering layers; index moves its far plane so contexts stay distinct.
        private static MeshCullingContext LightContext(int index)
        {
            Plane[] planes = MeshTestUtility.BoxPlanes();
            planes[5] = new Plane(Vector3.back, 10f + index);
            return MeshCullingContext.Create(planes, ~0, ulong.MaxValue, (uint)ERenderingLayer.Everything, true, MeshTestUtility.Lod);
        }

        [Test]
        public void GlobalIlluminationShadow_ProducesCurrentTransformsBeforeRaster()
        {
            using (var fixture = new MeshWorldFixture())
            {
                Mesh mesh = fixture.Mesh(1);
                Material material = fixture.Material(0, 0);
                using (MeshWorldUpdate update = fixture.world.BeginUpdate())
                {
                    MeshEntityId entity = MeshTestUtility.CreateEntity(update, float3.zero,
                        EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow | EMeshEntityFlags.AffectIndirect);
                    MeshTestUtility.SetSingleElement(update, entity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(material), MeshTestUtility.StateOf(material));
                    update.Commit();
                }

                RGBuilder graph = CreateGraph(fixture, "GlobalIlluminationShadowTransform", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    RGMeshViewHandle viewHandle = View(graph, LightContext(0));
                    var pass = GlobalIlluminationPass.AddShadowRasterPass(graph, new[] { viewHandle }, InfinityMeshPasses.GlobalIlluminationOccluder);
                    pass.SetColorAttachment(Target(graph), 0, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                    pass.EnablePassCulling(false);
                    pass.SetExecuteFunc((in GlobalIlluminationPass.GlobalIlluminationShadowPassData data, in RGRasterEncoder encoder)
                        => encoder.SubmitMeshDrawList(data.meshDrawListsHandle[0]));

                    Compile(graph);
                    int upload = CompiledIndexOf(graph, "UploadMeshTransformChanges", _ => true);
                    int build = CompiledIndexOf(graph, "ComputeMeshTransformVersion", _ => true);
                    int shadow = CompiledIndexOf(graph, PipelineProfiles.Get(CustomSamplerId.RasterGlobalIlluminationShadow).name, _ => true);
                    Assert.That(upload, Is.GreaterThanOrEqualTo(0));
                    Assert.That(build, Is.GreaterThan(upload));
                    Assert.That(shadow, Is.GreaterThan(build), "The frame's GI shadow must read the produced transform version.");
                    Assert.IsFalse(graph.IsCulled(upload), "The transform upload must run.");
                    Assert.IsFalse(graph.IsCulled(build), "The transform version must be produced.");
                    Assert.IsFalse(graph.IsCulled(shadow), "The GI shadow raster must run.");
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [Test]
        public void ViewsAndLists_BelongToTheirBuilder()
        {
            using (var fixture = new MeshWorldFixture())
            {
                RGBuilder owner = CreateGraph(fixture, "DrawListOwner", EMeshDrawBackendPolicy.CPUDirect);
                var foreign = new RGBuilder("DrawListForeign", fixture.pool);
                try
                {
                    foreign.SetMeshWorld(fixture.world);
                    RGMeshViewHandle viewHandle = View(owner, MeshTestUtility.CameraContext());
                    Assert.Throws<System.InvalidOperationException>(() => foreign.CreateMeshDrawList(viewHandle, InfinityMeshPasses.GBuffer),
                        "Two builders recording one world keep their own views.");
                    Assert.AreEqual(0, Registry(foreign).listCount);
                    RGMeshDrawListHandle drawsHandle = owner.CreateMeshDrawList(viewHandle, InfinityMeshPasses.GBuffer);
                    {
                        RGRasterPassHandle<EmptyRasterData> passHandle = foreign.AddRasterPass<EmptyRasterData>(new ProfilingSampler("Foreign"));
                        Assert.Throws<System.InvalidOperationException>(() => passHandle.UseMeshDrawList(drawsHandle), "A foreign handle fails at record.");
                        Assert.AreEqual(0, passHandle.pass.extensionUses.Count);
                        passHandle.SetExecuteFunc((in EmptyRasterData data, in RGRasterEncoder encoder) => { });
                    }
                    {
                        RGRasterPassHandle<EmptyRasterData> passHandle = owner.AddRasterPass<EmptyRasterData>(new ProfilingSampler("Owner"));
                        Assert.IsTrue(passHandle.UseMeshDrawList(drawsHandle).IsValid);
                        CollectionAssert.AreEqual(new[] { drawsHandle.index }, passHandle.pass.extensionUses);
                        passHandle.SetExecuteFunc((in EmptyRasterData data, in RGRasterEncoder encoder) => { });
                    }
                }
                finally
                {
                    MeshTestUtility.Release(foreign);
                    MeshTestUtility.Release(owner);
                }
            }
        }

        [Test]
        public void CreateMeshDrawList_RejectsAPassOutsideTheTable_AndASecondListOfOneViewAndPass()
        {
            using (var fixture = new MeshWorldFixture())
            {
                RGBuilder graph = CreateGraph(fixture, "OneListPerViewAndPass", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    RGMeshViewHandle viewHandle = View(graph, MeshTestUtility.CameraContext());
                    Assert.Throws<System.ArgumentOutOfRangeException>(() => graph.CreateMeshDrawList(viewHandle, new MeshPassId(InfinityMeshPasses.all.Length)));
                    RGMeshDrawListHandle drawsHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.GBuffer);
                    Assert.Throws<System.InvalidOperationException>(() => graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.GBuffer),
                        "A view holds one list per pass; a second one throws instead of silently drawing nothing.");
                    Assert.AreEqual(1, Registry(graph).listCount);
                    Assert.IsTrue(Registry(graph).IsLive(drawsHandle));
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [Test]
        public void TranslucentStages_RecordBackToFrontOnCpu_AndRequireTheViewsMeshMotion()
        {
            using (var fixture = new MeshWorldFixture())
            {
                Mesh mesh = fixture.Mesh(1);
                Material material = fixture.Material(0, 1);
                using (MeshWorldUpdate update = fixture.world.BeginUpdate())
                {
                    MeshEntityId entity = MeshTestUtility.CreateEntity(update, float3.zero);
                    MeshTestUtility.SetSingleElement(update, entity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(material), MeshTestUtility.StateOf(material));
                    update.Commit();
                }
                Assert.AreEqual(1, fixture.world.GetPassCache(InfinityMeshPasses.TranslucentT0).memberEntityCount, "A stage-1 material belongs to T0.");
                Assert.AreEqual(1, fixture.world.GetPassCache(InfinityMeshPasses.TranslucentDepth).memberEntityCount, "Translucent surfaces write translucent depth.");
                Assert.AreEqual(0, fixture.world.GetPassCache(InfinityMeshPasses.GBuffer).memberEntityCount, "Translucent surfaces never enter opaque passes.");

                RGBuilder graph = CreateGraph(fixture, "TranslucentDrawLists", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    // Even a GPU request records blended stages on the CPU backend, which sorts back to front.
                    MeshCullingContext context = MeshTestUtility.CameraContext();
                    RGMeshViewHandle stillViewHandle = View(graph, context, default, EMeshDrawBackendPolicy.GPUIndirect);
                    Assert.Throws<System.InvalidOperationException>(() => graph.CreateMeshDrawList(stillViewHandle, InfinityMeshPasses.TranslucentT0),
                        "A stage that writes motion fails at record when its view has no mesh motion.");
                    RGMeshViewHandle viewHandle = View(graph, context, new MeshMotionBinding(fixture.world.transformVersions.current, null), EMeshDrawBackendPolicy.GPUIndirect);
                    RGMeshDrawListHandle drawsHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.TranslucentT0);
                    Assert.AreEqual(EMeshDrawBackendPolicy.CPUDirect, Registry(graph).GetListCopy(drawsHandle.index).backend);

                    AddConsumer(graph, Target(graph), CustomSamplerId.RasterTranslucentT0, drawsHandle, keep: true);
                    Compile(graph);
                    Assert.AreEqual(EMeshDrawListState.Scheduled, Registry(graph).GetListCopy(drawsHandle.index).state);
                    Assert.AreEqual(1, CountPasses(graph, "UploadMeshData", liveOnly: true));
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshDrawList", liveOnly: false));
                }
                finally
                {
                    MeshTestUtility.Release(graph);
                }
            }
        }

        [Test]
        public void ReleaseAll_RejectsTheOldHandles_AndReleasesVersionReferences()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "DrawListRelease", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    MeshCullingContext context = MeshTestUtility.CameraContext();
                    RGMeshViewHandle staleViewHandle = View(graph, context);
                    RGMeshDrawListHandle staleHandle = graph.CreateMeshDrawList(staleViewHandle, InfinityMeshPasses.GBuffer);
                    AddConsumer(graph, Target(graph), CustomSamplerId.RasterGBuffer, staleHandle, true);
                    MeshViewRegistry registry = Registry(graph);
                    Assert.AreEqual(2, fixture.world.transformVersions.current.references, "A recorded list retains its frozen transform version.");
                    Compile(graph);
                    Assert.AreEqual(EMeshDrawListState.Scheduled, registry.GetListCopy(staleHandle.index).state);
                    Assert.IsTrue(registry.GetListCopy(staleHandle.index).build.isCreated);
                    int generation = registry.graphGeneration;

                    graph.ClearRecordedGraph();
                    Assert.AreEqual(0, registry.listCount);
                    Assert.AreEqual(0, registry.viewCount);
                    Assert.AreNotEqual(generation, registry.graphGeneration);
                    Assert.IsFalse(registry.IsLive(staleHandle));
                    Assert.IsFalse(registry.IsLive(staleViewHandle));
                    Assert.AreEqual(1, fixture.world.transformVersions.current.references);
                    Assert.Throws<System.InvalidOperationException>(() => graph.CreateMeshDrawList(staleViewHandle, InfinityMeshPasses.GBuffer),
                        "A view of an earlier graph fails at create.");

                    RGMeshViewHandle freshViewHandle = View(graph, context);
                    Assert.AreEqual(staleViewHandle.index, freshViewHandle.index);
                    Assert.IsFalse(registry.IsLive(staleViewHandle), "The graph generation rejects a view whose index was reused.");
                    RGMeshDrawListHandle freshHandle = graph.CreateMeshDrawList(freshViewHandle, InfinityMeshPasses.GBuffer);
                    Assert.AreEqual(staleHandle.index, freshHandle.index);
                    Assert.IsTrue(registry.IsLive(freshHandle));
                    Assert.IsFalse(registry.IsLive(staleHandle), "The graph generation rejects a handle whose index was reused.");
                    {
                        RGRasterPassHandle<EmptyRasterData> passHandle = graph.AddRasterPass<EmptyRasterData>(new ProfilingSampler("StaleConsumer"));
                        Assert.Throws<System.InvalidOperationException>(() => passHandle.UseMeshDrawList(staleHandle), "A stale handle fails at record.");
                        Assert.AreEqual(0, passHandle.pass.extensionUses.Count);
                        passHandle.SetExecuteFunc((in EmptyRasterData data, in RGRasterEncoder encoder) => { });
                    }
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [TestCase(EMeshDrawBackendPolicy.CPUDirect)]
        [TestCase(EMeshDrawBackendPolicy.GPUIndirect)]
        public void UnusedDrawList_SchedulesNothing(EMeshDrawBackendPolicy backend)
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "DrawListUnused", backend);
                try
                {
                    RGMeshDrawListHandle drawsHandle = graph.CreateMeshDrawList(View(graph, MeshTestUtility.CameraContext()), InfinityMeshPasses.Depth);
                    AddConsumer(graph, Target(graph), CustomSamplerId.RasterDepth, drawsHandle, false);
                    Compile(graph);

                    MeshDrawListRecord record = Registry(graph).GetListCopy(drawsHandle.index);
                    Assert.AreEqual(EMeshDrawListState.Released, record.state);
                    Assert.IsFalse(record.build.isCreated, "A released CPU list never schedules its build.");
                    int rootView = Registry(graph).RootBaseView(Registry(graph).ViewOfList(drawsHandle.index));
                    Assert.IsFalse(Registry(graph).GetBatchCopy(Registry(graph).GetViewCopy(rootView).batchIndex).cullingScheduled,
                        "A batch without a live list schedules no culling job.");
                    bool gpu = backend == EMeshDrawBackendPolicy.GPUIndirect;
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshView", false), "Frustum base views run no GPU occlusion compute pass.");
                    Assert.AreEqual(gpu ? 1 : 0, CountPasses(graph, "UploadMeshView", false), "A nonempty GPU list declares its batch upload.");
                    Assert.AreEqual(gpu ? 1 : 0, CountPasses(graph, "ComputeMeshDrawList", false));
                    Assert.AreEqual(gpu ? 0 : 1, CountPasses(graph, "UploadMeshData", false));
                    Assert.AreEqual(0, CountPasses(graph, "UploadMeshData", true), "The producer is culled with its consumer.");
                    Assert.AreEqual(0, CountPasses(graph, "UploadMeshView", true), "A batch upload without a live GPU list is culled.");
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshDrawList", true));
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [TestCase(EMeshDrawBackendPolicy.CPUDirect)]
        [TestCase(EMeshDrawBackendPolicy.GPUIndirect)]
        public void EmptyList_SkipsPreparation_AndRejectsCacheChanges(EMeshDrawBackendPolicy backend)
        {
            using (var fixture = new MeshWorldFixture())
            {
                RGBuilder graph = CreateGraph(fixture, "EmptyList", backend);
                MeshEntityId entity;
                try
                {
                    RGMeshDrawListHandle drawsHandle = graph.CreateMeshDrawList(View(graph, MeshTestUtility.CameraContext()), InfinityMeshPasses.GBuffer);
                    AddConsumer(graph, Target(graph), CustomSamplerId.RasterGBuffer, drawsHandle, true);
                    Compile(graph);
                    MeshViewRegistry registry = Registry(graph);
                    MeshDrawListRecord record = registry.GetListCopy(drawsHandle.index);
                    Assert.AreEqual(EMeshDrawListState.Empty, record.state);
                    Assert.IsFalse(record.build.isCreated);
                    Assert.IsNull(record.payload);
                    Assert.AreEqual(0, CountPasses(graph, "UploadMeshData", false));
                    Assert.AreEqual(0, CountPasses(graph, "UploadMeshView", false));
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshDrawList", false));
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshView", false));
                    MeshViewRecord emptyView = registry.GetViewCopy(registry.ViewOfList(drawsHandle.index));
                    Assert.IsNull(registry.GetBatchCopy(emptyView.batchIndex).gpuPayload);
                    Assert.IsFalse(registry.GetBatchCopy(emptyView.batchIndex).cullingScheduled,
                        "A batch whose only list is empty evaluates no CPU culling.");
                    using (var commands = new CommandBuffer())
                    {
                        Assert.DoesNotThrow(() => registry.SubmitMeshDrawList(commands, graph.profiles, drawsHandle));
                        entity = AddMember(fixture);
                        Assert.Throws<System.InvalidOperationException>(() => registry.SubmitMeshDrawList(commands, graph.profiles, drawsHandle));
                    }
                }
                finally { MeshTestUtility.Release(graph); }

                graph = CreateGraph(fixture, "NonemptyList", backend);
                try
                {
                    RGMeshDrawListHandle drawsHandle = graph.CreateMeshDrawList(View(graph, MeshTestUtility.CameraContext()), InfinityMeshPasses.GBuffer);
                    AddConsumer(graph, Target(graph), CustomSamplerId.RasterGBuffer, drawsHandle, true);
                    Compile(graph);
                    Assert.AreEqual(EMeshDrawListState.Scheduled, Registry(graph).GetListCopy(drawsHandle.index).state);
                    Assert.AreEqual(1, CountPasses(graph, backend == EMeshDrawBackendPolicy.GPUIndirect ? "ComputeMeshDrawList" : "UploadMeshData", true));
                    Assert.AreEqual(backend == EMeshDrawBackendPolicy.GPUIndirect ? 1 : 0, CountPasses(graph, "UploadMeshView", true));
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshView", false));
                }
                finally { MeshTestUtility.Release(graph); }

                using (MeshWorldUpdate update = fixture.world.BeginUpdate())
                {
                    update.RemoveEntity(entity);
                    update.Commit();
                }
                graph = CreateGraph(fixture, "EmptyAgain", backend);
                try
                {
                    RGMeshDrawListHandle drawsHandle = graph.CreateMeshDrawList(View(graph, MeshTestUtility.CameraContext()), InfinityMeshPasses.GBuffer);
                    AddConsumer(graph, Target(graph), CustomSamplerId.RasterGBuffer, drawsHandle, true);
                    Compile(graph);
                    Assert.AreEqual(EMeshDrawListState.Empty, Registry(graph).GetListCopy(drawsHandle.index).state);
                    Assert.AreEqual(0, CountPasses(graph, "UploadMeshData", false));
                    Assert.AreEqual(0, CountPasses(graph, "UploadMeshView", false));
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshDrawList", false));
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshView", false));
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [TestCase(EMeshDrawBackendPolicy.CPUDirect)]
        [TestCase(EMeshDrawBackendPolicy.GPUIndirect)]
        public void EmptyCascades_KeepRasterConsumersWithoutMeshPreparation(EMeshDrawBackendPolicy backend)
        {
            using (var fixture = new MeshWorldFixture())
            {
                RGBuilder graph = CreateGraph(fixture, "EmptyCascades", backend);
                try
                {
                    RGTextureHandle targetHandle = Target(graph);
                    RGMeshViewHandle[] cascadeViewsHandle = ViewBatch(graph, LightContext(0), LightContext(1), LightContext(2), LightContext(3));
                    for (int i = 0; i < 4; ++i)
                    {
                        RGMeshDrawListHandle drawsHandle = graph.CreateMeshDrawList(cascadeViewsHandle[i], InfinityMeshPasses.Shadow);
                        AddConsumer(graph, targetHandle, CustomSamplerId.RasterCascadeShadow, drawsHandle, true);
                    }
                    Compile(graph);
                    MeshViewRegistry registry = Registry(graph);
                    Assert.AreEqual(4, registry.viewCount, "Each cascade is its own view.");
                    Assert.AreEqual(1, registry.batchCount, "All 4 cascades belong to one batch.");
                    for (int i = 0; i < 4; ++i)
                        Assert.AreEqual(EMeshDrawListState.Empty, registry.GetListCopy(i).state);
                    Assert.AreEqual(4, CountPasses(graph, PipelineProfiles.Get(CustomSamplerId.RasterCascadeShadow).name, true));
                    Assert.AreEqual(0, CountPasses(graph, "UploadMeshData", false));
                    Assert.AreEqual(0, CountPasses(graph, "UploadMeshView", false));
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshDrawList", false));
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshView", false));
                    Assert.IsNull(registry.GetBatchCopy(0).gpuPayload, "An empty cascade batch rents no GPU buffers.");
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [Test]
        public void LiveCpuLists_EachScheduleTheirOwnBuild()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "DrawListCpuLists", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    RGMeshViewHandle viewHandle = View(graph, MeshTestUtility.CameraContext());
                    RGTextureHandle targetHandle = Target(graph);
                    RGMeshDrawListHandle depthHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.Depth);
                    RGMeshDrawListHandle gbufferHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.GBuffer);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepth, depthHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, gbufferHandle, true);
                    int jobs = fixture.world.stats.viewCullingJobs;
                    Compile(graph);

                    MeshViewRegistry registry = Registry(graph);
                    Assert.IsTrue(registry.GetListCopy(depthHandle.index).build.isCreated);
                    Assert.IsTrue(registry.GetListCopy(gbufferHandle.index).build.isCreated);
                    Assert.AreEqual(jobs + 1, fixture.world.stats.viewCullingJobs, "Both lists filter their view's one culling job.");
                    Assert.AreEqual(2, CountPasses(graph, "UploadMeshData", true), "One upload producer per live list.");
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshDrawList", false));
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshView", false), "A view drawn only on the CPU declares no GPU producer.");
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        // Two spot lights with the same pose are two views. Equal culling contexts do not collapse them, and each list
        // draws the caster.
        [Test]
        public void CoincidentLightViews_EachDrawTheSameCasters()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "CoincidentLights", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    MeshCullingContext light = LightContext(0);
                    RGMeshViewHandle[] lightViewsHandle = ViewBatch(graph, light, light);
                    RGMeshViewHandle firstViewHandle = lightViewsHandle[0];
                    RGMeshViewHandle secondViewHandle = lightViewsHandle[1];
                    RGTextureHandle targetHandle = Target(graph);
                    RGMeshDrawListHandle firstHandle = graph.CreateMeshDrawList(firstViewHandle, InfinityMeshPasses.Shadow);
                    RGMeshDrawListHandle secondHandle = graph.CreateMeshDrawList(secondViewHandle, InfinityMeshPasses.Shadow);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterCascadeShadow, firstHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterLocalShadow, secondHandle, true);
                    int jobs = fixture.world.stats.viewCullingJobs;
                    Compile(graph);

                    MeshViewRegistry registry = Registry(graph);
                    Assert.AreEqual(jobs + 1, fixture.world.stats.viewCullingJobs, "Coincident views in one batch evaluate together in one CPU job.");
                    Assert.AreNotEqual(registry.GetViewCopy(firstViewHandle.index).localViewIndex, registry.GetViewCopy(secondViewHandle.index).localViewIndex,
                        "Each view keeps its own bit in the batch mask.");
                    MeshDrawListBuild firstBuild = registry.GetListCopy(firstHandle.index).build;
                    MeshDrawListBuild secondBuild = registry.GetListCopy(secondHandle.index).build;
                    firstBuild.job.Complete();
                    secondBuild.job.Complete();
                    Assert.Greater(firstBuild.instanceCount, 0, "The first light's list draws the caster.");
                    Assert.AreEqual(firstBuild.instanceCount, secondBuild.instanceCount, "The second light, with the same frustum, draws the same instances.");
                    Assert.AreNotEqual(firstViewHandle.index, secondViewHandle.index);
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        // A view's visibility is one fact: every CPU list of the view filters one evaluation of it, whatever their number.
        [Test]
        public void OneView_SchedulesItsCPUVisibilityOnce_ForEveryCPUListOfIt()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "CpuViewVisibility", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    RGMeshViewHandle viewHandle = View(graph, MeshTestUtility.CameraContext());
                    RGMeshViewHandle lightViewHandle = View(graph, LightContext(0));
                    RGTextureHandle targetHandle = Target(graph);
                    RGMeshDrawListHandle[] listsHandle =
                    {
                        graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.Depth),
                        graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.GBuffer),
                        graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.Shadow),
                        graph.CreateMeshDrawList(lightViewHandle, InfinityMeshPasses.Shadow)
                    };
                    foreach (RGMeshDrawListHandle drawsHandle in listsHandle)
                        AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, drawsHandle, true);
                    int jobs = fixture.world.stats.viewCullingJobs;
                    Compile(graph);

                    MeshViewRegistry registry = Registry(graph);
                    Assert.AreEqual(jobs + 2, fixture.world.stats.viewCullingJobs, "One job for the camera view's three lists, one for the light view's list.");
                    MeshViewRecord view = registry.GetViewCopy(viewHandle.index);
                    MeshViewBatch batch = registry.GetBatchCopy(view.batchIndex);
                    MeshViewBatch lightBatch = registry.GetBatchCopy(registry.GetViewCopy(lightViewHandle.index).batchIndex);
                    Assert.IsTrue(batch.cullingScheduled && batch.cpuViewMask.IsCreated);
                    Assert.IsTrue(lightBatch.cullingScheduled && lightBatch.cpuViewMask.IsCreated);
                    Assert.AreEqual(fixture.world.entityHighWater, batch.cpuViewMask.Length, "The words cover every entity slot of the world.");
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshView", false), "A view drawn only on the CPU declares no GPU producer.");
                    foreach (RGMeshDrawListHandle drawsHandle in listsHandle)
                    {
                        MeshDrawListBuild build = registry.GetListCopy(drawsHandle.index).build;
                        Assert.IsTrue(build.isCreated);
                        build.job.Complete();
                        Assert.AreEqual(1, build.instanceCount, "Each list draws the member from its view's one evaluation.");
                    }
                    batch.cullingJob.Complete();
                    Assert.AreEqual(1u, batch.cpuViewMask[0] & (1u << view.localViewIndex), "The camera view sees the member.");
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        // The CPU side evaluates a view only for a live, nonempty CPU list: an empty list, a culled list and a CPU remainder
        // list (empty, because the CPU tests no occluder) leave their view unevaluated.
        [Test]
        public void ViewWithoutALiveCPUList_SchedulesNoCPUVisibility()
        {
            using (var fixture = new MeshWorldFixture())
            {
                int jobs = fixture.world.stats.viewCullingJobs;
                RGBuilder graph = CreateGraph(fixture, "CpuEmptyList", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    RGMeshViewHandle viewHandle = View(graph, MeshTestUtility.CameraContext());
                    AddConsumer(graph, Target(graph), CustomSamplerId.RasterGBuffer, graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.GBuffer), true);
                    Compile(graph);
                    Assert.AreEqual(jobs, fixture.world.stats.viewCullingJobs, "A view whose only CPU list is empty evaluates nothing.");
                    Assert.IsFalse(Registry(graph).GetBatchCopy(Registry(graph).GetViewCopy(viewHandle.index).batchIndex).cullingScheduled);
                }
                finally { MeshTestUtility.Release(graph); }

                AddMember(fixture);
                graph = CreateGraph(fixture, "CpuCulledList", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    RGMeshViewHandle viewHandle = View(graph, MeshTestUtility.CameraContext());
                    AddConsumer(graph, Target(graph), CustomSamplerId.RasterDepth, graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.Depth), false);
                    Compile(graph);
                    Assert.AreEqual(jobs, fixture.world.stats.viewCullingJobs, "A view whose CPU lists have no live consumer evaluates nothing.");
                    Assert.IsFalse(Registry(graph).GetBatchCopy(Registry(graph).GetViewCopy(viewHandle.index).batchIndex).cullingScheduled);
                }
                finally { MeshTestUtility.Release(graph); }

                graph = CreateGraph(fixture, "CpuRemainderView", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    MeshTransformVersion version = fixture.world.transformVersions.current;
                    var motion = new MeshMotionBinding(version, version);
                    MeshCullingContext main = MeshTestUtility.CameraContext();
                    RGMeshViewHandle baseViewHandle = View(graph, main, motion);
                    RGMeshViewHandle historyViewHandle = graph.CullMeshViewOccluded(baseViewHandle, Occluder(WrittenTarget(graph), true));
                    RGMeshDrawListHandle historyHandle = graph.CreateMeshDrawList(historyViewHandle, InfinityMeshPasses.Depth);
                    RGMeshViewHandle currentViewHandle = graph.CullMeshViewOccluded(baseViewHandle, Occluder(WrittenTarget(graph), false));
                    RGMeshViewHandle remainderViewHandle = graph.CullMeshViewRemainder(historyViewHandle, currentViewHandle);
                    RGMeshDrawListHandle remainderHandle = graph.CreateMeshDrawList(remainderViewHandle, InfinityMeshPasses.Depth);
                    RGTextureHandle targetHandle = Target(graph);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepth, historyHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepthRecovery, remainderHandle, true);
                    Compile(graph);
                    MeshViewRegistry registry = Registry(graph);
                    Assert.AreEqual(jobs + 1, fixture.world.stats.viewCullingJobs, "Only one CPU culling job runs for the shared base batch.");
                    Assert.IsTrue(registry.GetBatchCopy(registry.GetViewCopy(baseViewHandle.index).batchIndex).cullingScheduled);
                    Assert.AreEqual(EMeshDrawListState.Empty, registry.GetListCopy(remainderHandle.index).state, "The CPU remainder list is empty.");
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        // Single CPU culling authority evaluates each batch once; both GPU and CPU lists on that batch share that CPU result,
        // uploaded once via UploadMeshView for GPU lists while occluded refinement stays off for plain frustum views.
        [Test]
        public void ViewWithGPUAndCPULists_EvaluatesOncePerBatch_AndSharesCPUAuthority()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                Mesh mesh = fixture.Mesh(1);
                Material translucent = fixture.Material(0, 1);
                using (MeshWorldUpdate update = fixture.world.BeginUpdate())
                {
                    MeshEntityId entity = MeshTestUtility.CreateEntity(update, new float3(1, 0, 0));
                    MeshTestUtility.SetSingleElement(update, entity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(translucent), MeshTestUtility.StateOf(translucent));
                    update.Commit();
                }
                RGBuilder graph = CreateGraph(fixture, "SharedCPUAuthority", EMeshDrawBackendPolicy.GPUIndirect);
                try
                {
                    RGMeshViewHandle viewHandle = View(graph, MeshTestUtility.CameraContext(),
                        new MeshMotionBinding(fixture.world.transformVersions.current, null));
                    RGMeshViewHandle lightViewHandle = View(graph, LightContext(0));
                    RGTextureHandle targetHandle = Target(graph);
                    RGMeshDrawListHandle depthHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.Depth);
                    RGMeshDrawListHandle gbufferHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.GBuffer);
                    RGMeshDrawListHandle translucentHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.TranslucentT0);
                    RGMeshDrawListHandle shadowHandle = graph.CreateMeshDrawList(lightViewHandle, InfinityMeshPasses.Shadow);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepth, depthHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, gbufferHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterTranslucentT0, translucentHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterCascadeShadow, shadowHandle, true);
                    int jobs = fixture.world.stats.viewCullingJobs;
                    Compile(graph);

                    MeshViewRegistry registry = Registry(graph);
                    Assert.AreEqual(EMeshDrawBackendPolicy.GPUIndirect, registry.GetListCopy(depthHandle.index).backend);
                    Assert.AreEqual(EMeshDrawBackendPolicy.CPUDirect, registry.GetListCopy(translucentHandle.index).backend);
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshView", false), "Frustum views need no GPU ComputeMeshView occlusion pass.");
                    Assert.AreEqual(2, CountPasses(graph, "UploadMeshView", true), "One UploadMeshView per batch with GPU lists.");
                    Assert.AreEqual(jobs + 2, fixture.world.stats.viewCullingJobs, "Single CPU culling job per batch shared by GPU and CPU lists.");
                    MeshViewBatch cameraBatch = registry.GetBatchCopy(registry.GetViewCopy(viewHandle.index).batchIndex);
                    MeshViewBatch lightBatch = registry.GetBatchCopy(registry.GetViewCopy(lightViewHandle.index).batchIndex);
                    Assert.IsTrue(cameraBatch.viewMaskHandle.IsValid() && cameraBatch.cpuViewMask.IsCreated);
                    Assert.AreEqual(cameraBatch.gpuEntityCount, cameraBatch.cpuViewMask.Length);
                    Assert.IsTrue(lightBatch.viewMaskHandle.IsValid() && lightBatch.cpuViewMask.IsCreated);
                    MeshDrawListBuild build = registry.GetListCopy(translucentHandle.index).build;
                    build.job.Complete();
                    Assert.AreEqual(1, build.instanceCount, "The CPU list draws the translucent member from the shared CPU evaluation.");
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        // The batch buffers return to the registry by count when the graph is dropped, and the next graph takes them back.
        [Test]
        public void CPUVisibility_ReturnsWithTheGraph_AndTheNextGraphReusesIt()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "CPUVisibilityReuse", EMeshDrawBackendPolicy.CPUDirect);
                FieldInfo pool = typeof(MeshViewRegistry).GetField("m_BatchViewMasks", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(pool, "MeshViewRegistry.m_BatchViewMasks");
                try
                {
                    Unity.Collections.NativeArray<uint> previous = default;
                    for (int frame = 0; frame < 2; ++frame)
                    {
                        RGMeshViewHandle viewHandle = View(graph, MeshTestUtility.CameraContext());
                        RGMeshDrawListHandle drawsHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.Depth);
                        AddConsumer(graph, Target(graph), CustomSamplerId.RasterDepth, drawsHandle, true);
                        Compile(graph);
                        MeshViewRegistry registry = Registry(graph);
                        MeshDrawListBuild build = registry.GetListCopy(drawsHandle.index).build;
                        build.job.Complete();
                        Assert.AreEqual(1, build.instanceCount, $"Graph {frame} draws the member.");
                        Unity.Collections.NativeArray<uint> words = registry.GetBatchCopy(registry.GetViewCopy(viewHandle.index).batchIndex).cpuViewMask;
                        Assert.AreEqual(1, ((System.Collections.ICollection)pool.GetValue(registry)).Count, $"Graph {frame} holds one pooled list.");
                        if (frame == 1)
                            Assert.IsTrue(words.Equals(previous), "The second graph's batch takes back the first graph's mask array.");
                        previous = words;
                        graph.ClearRecordedGraph();
                    }
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        // A commit between two lists of one view gives the later list a newer snapshot and entity slots past the earlier list's
        // entity count. The view's words cover the world when it is evaluated, so the later list still reads its entity slots.
        [Test]
        public void CPUVisibility_CoversListsRecordedAfterACommit()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "CPUVisibilityAfterCommit", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    RGMeshViewHandle viewHandle = View(graph, MeshTestUtility.CameraContext());
                    RGMeshDrawListHandle depthHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.Depth);
                    int depthEntities = Registry(graph).GetListCopy(depthHandle.index).tables.entityCount;
                    Mesh mesh = fixture.Mesh(1);
                    Material translucent = fixture.Material(0, 1);
                    using (MeshWorldUpdate update = fixture.world.BeginUpdate())
                    {
                        MeshEntityId entity = MeshTestUtility.CreateEntity(update, new float3(1, 0, 0));
                        MeshTestUtility.SetSingleElement(update, entity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(translucent), MeshTestUtility.StateOf(translucent));
                        update.Commit();
                    }
                    RGMeshDrawListHandle translucentHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.TranslucentDepth);
                    Assert.Greater(Registry(graph).GetListCopy(translucentHandle.index).tables.entityCount, depthEntities, "The later list holds a newer snapshot.");
                    RGTextureHandle targetHandle = Target(graph);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepth, depthHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterTranslucentDepth, translucentHandle, true);
                    Compile(graph);

                    MeshViewRegistry registry = Registry(graph);
                    Assert.AreEqual(fixture.world.entityHighWater, registry.GetBatchCopy(registry.GetViewCopy(viewHandle.index).batchIndex).cpuViewMask.Length,
                        "The batch mask covers every entity slot of the world, not the first list's snapshot.");
                    foreach (RGMeshDrawListHandle drawsHandle in new[] { depthHandle, translucentHandle })
                    {
                        MeshDrawListBuild build = registry.GetListCopy(drawsHandle.index).build;
                        build.job.Complete();
                        Assert.AreEqual(1, build.instanceCount, "Each list draws its member.");
                    }
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        // A remainder view is derived from its history view and its current view: it declares no producer, and its list reads
        // both views' visibility, so compile orders that list after both view producers.
        [Test]
        public void RemainderView_DrawsOnlyWhatTheHistoryViewsListOfItsPassLeft()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "HistoryRemainder", EMeshDrawBackendPolicy.GPUIndirect);
                try
                {
                    MeshTransformVersion version = fixture.world.transformVersions.current;
                    var motion = new MeshMotionBinding(version, version);
                    MeshCullingContext main = MeshTestUtility.CameraContext();
                    RGTextureHandle targetHandle = Target(graph);
                    RGMeshViewHandle baseViewHandle = View(graph, main, motion);
                    RGMeshViewHandle historyViewHandle = graph.CullMeshViewOccluded(baseViewHandle, Occluder(WrittenTarget(graph), true));
                    RGMeshDrawListHandle firstHandle = graph.CreateMeshDrawList(historyViewHandle, InfinityMeshPasses.Depth);
                    RGMeshDrawListHandle cascadeHandle = graph.CreateMeshDrawList(View(graph, LightContext(0)), InfinityMeshPasses.Shadow);
                    RGTextureHandle earlyHandle = WrittenTarget(graph);
                    RGMeshViewHandle currentViewHandle = graph.CullMeshViewOccluded(baseViewHandle, Occluder(earlyHandle, false));
                    Assert.Throws<System.InvalidOperationException>(() => graph.CullMeshViewOccluded(historyViewHandle, Occluder(earlyHandle, false)),
                        "Only a frustum base view can be refined against an occluder.");
                    Assert.Throws<System.InvalidOperationException>(() => graph.CullMeshViewRemainder(historyViewHandle, historyViewHandle),
                        "The current view of a remainder needs a newer occluder than the previous frame's pyramid.");
                    Assert.Throws<System.InvalidOperationException>(() => graph.CullMeshViewRemainder(historyViewHandle, View(graph, main)),
                        "A frustum view tests no newer occluder.");
                    RGMeshViewHandle otherContextHandle = graph.CullMeshViewOccluded(View(graph, MeshTestUtility.CameraContext(new float3(1, 0, 0)), motion), Occluder(earlyHandle, false));
                    Assert.Throws<System.InvalidOperationException>(() => graph.CullMeshViewRemainder(historyViewHandle, otherContextHandle),
                        "A remainder derives from two views of the same culling context.");
                    RGMeshViewHandle otherMotionHandle = graph.CullMeshViewOccluded(View(graph, main, new MeshMotionBinding(version, null)), Occluder(earlyHandle, false));
                    Assert.Throws<System.InvalidOperationException>(() => graph.CullMeshViewRemainder(historyViewHandle, otherMotionHandle),
                        "A remainder derives from two views of the same motion.");
                    Assert.AreEqual(-1, Registry(graph).GetViewCopy(historyViewHandle.index).remainderView, "A rejected remainder leaves the history view without one.");
                    RGMeshViewHandle remainderViewHandle = graph.CullMeshViewRemainder(historyViewHandle, currentViewHandle);
                    Assert.Throws<System.InvalidOperationException>(() => graph.CullMeshViewRemainder(historyViewHandle, currentViewHandle),
                        "A history view has one remainder view, so an instance draws at most once per view and pass.");
                    Assert.Throws<System.InvalidOperationException>(() => graph.CullMeshViewRemainder(remainderViewHandle, currentViewHandle),
                        "A remainder view has no history occluder, so it has no remainder.");
                    RGMeshViewHandle secondHistoryViewHandle = graph.CullMeshViewOccluded(View(graph, main, motion), Occluder(WrittenTarget(graph), true));
                    Assert.Throws<System.InvalidOperationException>(() => graph.CullMeshViewRemainder(secondHistoryViewHandle, remainderViewHandle),
                        "A remainder view is derived; it is no current view.");
                    Assert.Throws<System.InvalidOperationException>(() => graph.CreateMeshDrawList(remainderViewHandle, InfinityMeshPasses.GBuffer),
                        "A remainder list draws what the list of the same pass on the history view left; GBuffer has no list there.");
                    RGMeshDrawListHandle remainderHandle = graph.CreateMeshDrawList(remainderViewHandle, InfinityMeshPasses.Depth);
                    MeshViewRegistry registry = Registry(graph);
                    MeshViewRecord remainderView = registry.GetViewCopy(remainderViewHandle.index);
                    Assert.AreEqual(historyViewHandle.index, remainderView.drawnView);
                    Assert.AreEqual(currentViewHandle.index, remainderView.currentView);
                    Assert.IsFalse(remainderView.occlusionRecorded, "A remainder view declares no ComputeMeshView occlusion pass.");
                    Assert.IsFalse(remainderView.occludedMaskHandle.IsValid());
                    Assert.IsTrue(registry.GetViewCopy(currentViewHandle.index).occlusionRecorded, "The remainder list declared its current view's occlusion pass.");
                    RGMeshDrawListHandle gbufferHandle = graph.CreateMeshDrawList(currentViewHandle, InfinityMeshPasses.GBuffer);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepth, firstHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterCascadeShadow, cascadeHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepthRecovery, remainderHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, gbufferHandle, true);
                    Compile(graph);

                    Assert.AreEqual(EMeshDrawListState.Scheduled, registry.GetListCopy(remainderHandle.index).state);
                    RGBufferHandle historyHandle = OccludedMask(graph, historyViewHandle);
                    RGBufferHandle currentHandle = OccludedMask(graph, currentViewHandle);
                    Assert.IsTrue(historyHandle.IsValid() && currentHandle.IsValid());
                    Assert.IsFalse(OccludedMask(graph, remainderViewHandle).IsValid());
                    var views = CompiledViewProducers(graph);
                    Assert.AreEqual(2, views.Count, "ComputeMeshView runs ONLY for occluded views (history and current), not cascade.");
                    Assert.AreEqual(2, CountPasses(graph, "UploadMeshView", true), "One UploadMeshView per batch (main + cascade).");
                    Assert.AreEqual(1, views.FindAll(p => p.writes.Contains(Column(historyHandle))).Count);
                    Assert.AreEqual(1, views.FindAll(p => p.writes.Contains(Column(currentHandle))).Count);
                    Assert.AreEqual(1, views.FindAll(p => p.reads.Contains(Column(earlyHandle))).Count, "Only the current view tests the newer occluder.");
                    Assert.IsTrue(views.Find(p => p.reads.Contains(Column(earlyHandle))).writes.Contains(Column(currentHandle)));
                    var lists = CompiledProducers(graph);
                    Assert.AreEqual(4, lists.Count);
                    Assert.AreEqual(0, lists.FindAll(p => p.reads.Contains(Column(earlyHandle))).Count, "A list tests no occluder; its view did.");
                    var remainderList = lists.Find(p => p.writes.Contains(Column(registry.GetListCopy(remainderHandle.index).reads.producerOutputsHandle[1])));
                    Assert.IsNotNull(remainderList.reads, "The remainder list has its own producer.");
                    StringAssert.Contains(Column(currentHandle), remainderList.reads);
                    StringAssert.Contains(Column(historyHandle), remainderList.reads);
                    Assert.AreEqual(2, lists.FindAll(p => p.reads.Contains(Column(historyHandle))).Count);
                    Assert.AreEqual(2, lists.FindAll(p => p.reads.Contains(Column(currentHandle))).Count);
                    RGBufferHandle remainderArgsHandle = registry.GetListCopy(remainderHandle.index).reads.producerOutputsHandle[1];
                    int historyView = CompiledIndexOf(graph, "ComputeMeshView", p => p.writes.Contains(Column(historyHandle)));
                    int currentView = CompiledIndexOf(graph, "ComputeMeshView", p => p.writes.Contains(Column(currentHandle)));
                    int remainderProducer = CompiledIndexOf(graph, "ComputeMeshDrawList", p => p.writes.Contains(Column(remainderArgsHandle)));
                    int recovery = IndexOfPass(graph, PipelineProfiles.Get(CustomSamplerId.RasterDepthRecovery).name);
                    Assert.GreaterOrEqual(historyView, 0);
                    Assert.GreaterOrEqual(currentView, 0);
                    Assert.Less(historyView, remainderProducer);
                    Assert.Less(currentView, remainderProducer);
                    Assert.Less(remainderProducer, recovery);
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        // The two visibilities a remainder list reads cover the same entity slots; a commit between the history view's first
        // list and the remainder list that declares the current view's producer would make them differ.
        [Test]
        public void RemainderList_RejectsViewsOfDifferentEntityCounts()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "RemainderEntityCount", EMeshDrawBackendPolicy.GPUIndirect);
                try
                {
                    MeshTransformVersion version = fixture.world.transformVersions.current;
                    var motion = new MeshMotionBinding(version, version);
                    MeshCullingContext main = MeshTestUtility.CameraContext();
                    RGMeshViewHandle baseViewHandle = View(graph, main, motion);
                    RGMeshViewHandle historyViewHandle = graph.CullMeshViewOccluded(baseViewHandle, Occluder(WrittenTarget(graph), true));
                    graph.CreateMeshDrawList(historyViewHandle, InfinityMeshPasses.Depth);
                    RGMeshViewHandle currentViewHandle = graph.CullMeshViewOccluded(baseViewHandle, Occluder(WrittenTarget(graph), false));
                    RGMeshViewHandle remainderViewHandle = graph.CullMeshViewRemainder(historyViewHandle, currentViewHandle);
                    using (MeshWorldUpdate update = fixture.world.BeginUpdate())
                    {
                        MeshTestUtility.CreateEntity(update, new float3(1, 0, 0));
                        update.Commit();
                    }
                    MeshViewRegistry registry = Registry(graph);
                    int listCount = registry.listCount;
                    Assert.Throws<System.InvalidOperationException>(() => graph.CreateMeshDrawList(remainderViewHandle, InfinityMeshPasses.Depth),
                        "The current view would cover more entity slots than the history view whose words the list reads.");
                    Assert.IsFalse(registry.GetViewCopy(currentViewHandle.index).occlusionRecorded, "The failed list declared no current view occlusion pass.");
                    Assert.AreEqual(listCount + 1, registry.listCount, "The list joined the registry before the check, so ReleaseAll retires it.");
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [Test]
        public void RemainderList_OnTheCpu_IsEmpty()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "CpuRemainder", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    MeshTransformVersion version = fixture.world.transformVersions.current;
                    var motion = new MeshMotionBinding(version, version);
                    MeshCullingContext main = MeshTestUtility.CameraContext();
                    RGMeshViewHandle baseViewHandle = View(graph, main, motion);
                    RGMeshViewHandle historyViewHandle = graph.CullMeshViewOccluded(baseViewHandle, Occluder(WrittenTarget(graph), true));
                    RGMeshDrawListHandle firstHandle = graph.CreateMeshDrawList(historyViewHandle, InfinityMeshPasses.Depth);
                    RGMeshViewHandle currentViewHandle = graph.CullMeshViewOccluded(baseViewHandle, Occluder(WrittenTarget(graph), false));
                    RGMeshViewHandle remainderViewHandle = graph.CullMeshViewRemainder(historyViewHandle, currentViewHandle);
                    RGMeshDrawListHandle remainderHandle = graph.CreateMeshDrawList(remainderViewHandle, InfinityMeshPasses.Depth);
                    RGTextureHandle targetHandle = Target(graph);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepth, firstHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepthRecovery, remainderHandle, true);
                    Compile(graph);
                    MeshViewRegistry registry = Registry(graph);
                    Assert.AreEqual(EMeshDrawListState.Scheduled, registry.GetListCopy(firstHandle.index).state, "The CPU tests no occluder and draws every visible member.");
                    Assert.AreEqual(EMeshDrawListState.Empty, registry.GetListCopy(remainderHandle.index).state, "So nothing is left for the remainder.");
                    Assert.AreEqual(1, CountPasses(graph, "UploadMeshData", true));
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [Test]
        public void CurrentOccluder_AndFrustum_LeaveNoRemainder()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "CurrentOccluder", EMeshDrawBackendPolicy.GPUIndirect);
                try
                {
                    MeshCullingContext main = MeshTestUtility.CameraContext();
                    RGTextureHandle targetHandle = Target(graph);
                    RGMeshViewHandle frustumViewHandle = View(graph, main);
                    RGMeshViewHandle occludedViewHandle = graph.CullMeshViewOccluded(frustumViewHandle, Occluder(WrittenTarget(graph), false));
                    RGMeshDrawListHandle depthHandle = graph.CreateMeshDrawList(frustumViewHandle, InfinityMeshPasses.Depth);
                    RGMeshDrawListHandle gbufferHandle = graph.CreateMeshDrawList(occludedViewHandle, InfinityMeshPasses.GBuffer);
                    Assert.Throws<System.InvalidOperationException>(() => graph.CullMeshViewRemainder(frustumViewHandle, occludedViewHandle),
                        "A frustum view draws every visible member; a newer occluder reveals nothing it left.");
                    Assert.Throws<System.InvalidOperationException>(() => graph.CullMeshViewRemainder(occludedViewHandle, occludedViewHandle),
                        "This frame's depth leaves nothing for a later view.");
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepth, depthHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, gbufferHandle, true);
                    Compile(graph);

                    MeshViewRegistry registry = Registry(graph);
                    Assert.AreEqual(EMeshDrawListState.Scheduled, registry.GetListCopy(depthHandle.index).state);
                    Assert.AreEqual(EMeshDrawListState.Scheduled, registry.GetListCopy(gbufferHandle.index).state);
                    Assert.AreEqual(2, CountPasses(graph, "ComputeMeshDrawList", true));
                    Assert.AreEqual(1, CountPasses(graph, "UploadMeshView", true));
                    var views = CompiledViewProducers(graph);
                    Assert.AreEqual(1, views.Count, "Only the occluded view runs ComputeMeshView.");
                    RGBufferHandle occludedHandle = OccludedMask(graph, occludedViewHandle);
                    Assert.IsTrue(occludedHandle.IsValid());
                    StringAssert.Contains(Column(occludedHandle), views[0].writes);
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [Test]
        public void HistoryOccluder_RequiresTheAcceptedTransformVersion()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "HistoryOccluder", EMeshDrawBackendPolicy.GPUIndirect);
                try
                {
                    MeshCullingContext context = MeshTestUtility.CameraContext();
                    MeshOccluder occluder = Occluder(Target(graph), true);
                    var current = new MeshMotionBinding(fixture.world.transformVersions.current, null);
                    RGMeshViewHandle currentBaseHandle = View(graph, context, current);
                    RGMeshViewHandle stillBaseHandle = View(graph, context);
                    Assert.Throws<System.InvalidOperationException>(() => graph.CullMeshViewOccluded(currentBaseHandle, occluder));
                    Assert.Throws<System.InvalidOperationException>(() => graph.CullMeshViewOccluded(stillBaseHandle, occluder));
                    Assert.AreEqual(2, Registry(graph).viewCount);
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [Test]
        public void EmptyAndNonemptyLists_OfAnOccludedView_RecordOnlyTheNeededProducer()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "OccludedEmptyList", EMeshDrawBackendPolicy.GPUIndirect);
                try
                {
                    RGMeshViewHandle viewHandle = graph.CullMeshViewOccluded(View(graph, MeshTestUtility.CameraContext()), Occluder(WrittenTarget(graph), false));
                    RGTextureHandle targetHandle = Target(graph);
                    RGMeshDrawListHandle liveHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.GBuffer);
                    RGMeshDrawListHandle emptyHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.Forward);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, liveHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterForward, emptyHandle, true);
                    Compile(graph);
                    MeshViewRegistry registry = Registry(graph);
                    Assert.AreEqual(EMeshDrawListState.Scheduled, registry.GetListCopy(liveHandle.index).state);
                    Assert.AreEqual(EMeshDrawListState.Empty, registry.GetListCopy(emptyHandle.index).state);
                    Assert.IsNull(registry.GetListCopy(emptyHandle.index).payload);
                    Assert.AreEqual(1, CountPasses(graph, "ComputeMeshDrawList", false));
                    Assert.AreEqual(1, CountPasses(graph, "UploadMeshView", false));
                    Assert.AreEqual(1, CountPasses(graph, "ComputeMeshView", false), "The nonempty list declared the occluded view's producer.");
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [Test]
        public void GpuLists_EachRecordTheirOwnProducer_BeforeTheirConsumer()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "DrawListGpuProducers", EMeshDrawBackendPolicy.GPUIndirect);
                try
                {
                    RGMeshViewHandle mainViewHandle = View(graph, MeshTestUtility.CameraContext());
                    RGTextureHandle targetHandle = Target(graph);
                    RGMeshDrawListHandle depthHandle = graph.CreateMeshDrawList(mainViewHandle, InfinityMeshPasses.Depth);
                    RGMeshDrawListHandle gbufferHandle = graph.CreateMeshDrawList(mainViewHandle, InfinityMeshPasses.GBuffer);
                    RGMeshViewHandle[] lightViewsHandle = ViewBatch(graph, LightContext(0), LightContext(1));
                    RGMeshDrawListHandle cascadeShadowHandle = graph.CreateMeshDrawList(lightViewsHandle[0], InfinityMeshPasses.Shadow);
                    RGMeshDrawListHandle localShadowHandle = graph.CreateMeshDrawList(lightViewsHandle[1], InfinityMeshPasses.Shadow);
                    RGTextureHandle shadowTargetHandle = graph.CreateTexture(new TextureDescriptor(2, 2) { colorFormat = GraphicsFormat.R8G8B8A8_UNorm, dimension = TextureDimension.Tex2D });
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepth, depthHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, gbufferHandle, true);
                    AddConsumer(graph, shadowTargetHandle, CustomSamplerId.RasterCascadeShadow, cascadeShadowHandle, true);
                    AddConsumer(graph, shadowTargetHandle, CustomSamplerId.RasterLocalShadow, localShadowHandle, true);
                    Compile(graph);
                    Assert.AreEqual(4, CountPasses(graph, "ComputeMeshDrawList", true), "One producer per GPU list.");
                    Assert.AreEqual(2, CountPasses(graph, "UploadMeshView", true), "One UploadMeshView per batch: main batch + batched light views.");
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshView", false), "Frustum base views skip ComputeMeshView.");
                    Assert.AreEqual(0, CountPasses(graph, "UploadMeshData", false));
                    int depth = IndexOfPass(graph, PipelineProfiles.Get(CustomSamplerId.RasterDepth).name);
                    int gbuffer = IndexOfPass(graph, PipelineProfiles.Get(CustomSamplerId.RasterGBuffer).name);
                    int cascade = IndexOfPass(graph, PipelineProfiles.Get(CustomSamplerId.RasterCascadeShadow).name);
                    int local = IndexOfPass(graph, PipelineProfiles.Get(CustomSamplerId.RasterLocalShadow).name);
                    Assert.AreEqual(graph.CompiledPass(depth).mergeGroup, graph.CompiledPass(gbuffer).mergeGroup);
                    Assert.GreaterOrEqual(graph.CompiledPass(depth).mergeGroup, 0);
                    Assert.AreNotEqual(graph.CompiledPass(depth).mergeGroup, graph.CompiledPass(cascade).mergeGroup);
                    int geometryProducers = 0, shadowProducers = 0;
                    for (int i = 0; i < graph.passCount; ++i)
                    {
                        if (graph.GetPass(i).name != "ComputeMeshDrawList" || graph.IsCulled(i))
                        {
                            continue;
                        }
                        Assert.IsFalse(graph.CompiledPass(i).enableAsyncCompute, "A mesh producer stays on the graphics queue.");
                        if (i < depth)
                        {
                            geometryProducers++;
                        }
                        else if (i > gbuffer && i < cascade)
                        {
                            shadowProducers++;
                        }
                    }
                    Assert.AreEqual(2, geometryProducers, "Depth and GBuffer producers sit before their shared native group.");
                    Assert.AreEqual(2, shadowProducers, "Shadow producers sit before the shadow group and after geometry.");
                    Assert.Less(cascade, local);
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        // View independence: an occluder belongs to the view culled with it. A frustum view in the same
        // graph reads no other view's occluder. Light views are batch-culled as frustum descriptors; that is guaranteed at their call
        // sites (CascadeShadowPass, LocalShadowPass) and checked by static_check meshpasses.
        [Test]
        public void Views_AreIndependent_AFrustumViewReadsNoOtherViewsOccluder()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "ViewIndependence", EMeshDrawBackendPolicy.GPUIndirect);
                try
                {
                    RGTextureHandle earlyHandle = WrittenTarget(graph);
                    RGMeshViewHandle mainViewHandle = graph.CullMeshViewOccluded(View(graph, MeshTestUtility.CameraContext()), Occluder(earlyHandle, false));
                    RGMeshDrawListHandle mainHandle = graph.CreateMeshDrawList(mainViewHandle, InfinityMeshPasses.GBuffer);
                    RGMeshViewHandle lightViewHandle = View(graph, LightContext(0));
                    RGMeshDrawListHandle lightHandle = graph.CreateMeshDrawList(lightViewHandle, InfinityMeshPasses.Shadow);
                    AddConsumer(graph, Target(graph), CustomSamplerId.RasterGBuffer, mainHandle, true);
                    AddConsumer(graph, Target(graph), CustomSamplerId.RasterCascadeShadow, lightHandle, true);
                    Compile(graph);

                    Assert.AreEqual(EMeshDrawListState.Scheduled, Registry(graph).GetListCopy(lightHandle.index).state);
                    var views = CompiledViewProducers(graph);
                    Assert.AreEqual(1, views.Count, "Only the occluded main view runs ComputeMeshView.");
                    Assert.AreEqual(1, views.FindAll(p => p.reads.Contains(Column(earlyHandle))).Count);
                    Assert.IsTrue(views[0].writes.Contains(Column(OccludedMask(graph, mainViewHandle))));
                    var lists = CompiledProducers(graph);
                    Assert.AreEqual(2, lists.Count);
                    Assert.AreEqual(0, lists.FindAll(p => p.reads.Contains(Column(earlyHandle))).Count, "A list reads its view's mask, never an occluder.");
                    Assert.AreEqual(1, lists.FindAll(p => p.reads.Contains(Column(BatchViewMask(graph, lightViewHandle)))).Count);
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        // R18: a list means what its view and pass say, whatever was created before it.
        [Test]
        public void OneView_MeansTheSameInEveryListOfIt_AndInAnyOrder()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "ViewMeaning", EMeshDrawBackendPolicy.GPUIndirect);
                try
                {
                    MeshTransformVersion version = fixture.world.transformVersions.current;
                    RGTextureHandle occluderHandle = WrittenTarget(graph);
                    MeshOccluder occluder = Occluder(occluderHandle, true);
                    MeshViewDesc[] motionDescs =
                    {
                        new MeshViewDesc(MeshTestUtility.CameraContext(), new MeshMotionBinding(version, version)),
                        new MeshViewDesc(MeshTestUtility.CameraContext(), new MeshMotionBinding(version, version))
                    };
                    var motionBasesHandle = new RGMeshViewHandle[2];
                    graph.CullMeshViews(motionDescs, motionBasesHandle);
                    RGMeshViewHandle firstViewHandle = graph.CullMeshViewOccluded(motionBasesHandle[0], occluder);
                    RGMeshDrawListHandle firstDepthHandle = graph.CreateMeshDrawList(firstViewHandle, InfinityMeshPasses.Depth);
                    RGMeshDrawListHandle firstGBufferHandle = graph.CreateMeshDrawList(firstViewHandle, InfinityMeshPasses.GBuffer);
                    RGMeshViewHandle secondViewHandle = graph.CullMeshViewOccluded(motionBasesHandle[1], occluder);
                    RGMeshDrawListHandle secondGBufferHandle = graph.CreateMeshDrawList(secondViewHandle, InfinityMeshPasses.GBuffer);
                    RGMeshDrawListHandle secondDepthHandle = graph.CreateMeshDrawList(secondViewHandle, InfinityMeshPasses.Depth);
                    RGTextureHandle targetHandle = Target(graph);
                    RGMeshDrawListHandle[] listsHandle = { firstDepthHandle, firstGBufferHandle, secondGBufferHandle, secondDepthHandle };
                    foreach (RGMeshDrawListHandle drawsHandle in listsHandle)
                        AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, drawsHandle, true);
                    Compile(graph);

                    MeshViewRegistry registry = Registry(graph);
                    Assert.AreNotEqual(firstViewHandle.index, secondViewHandle.index);
                    Assert.AreEqual(registry.ViewOfList(firstDepthHandle.index), registry.ViewOfList(firstGBufferHandle.index));
                    Assert.AreEqual(registry.ViewOfList(secondDepthHandle.index), registry.ViewOfList(secondGBufferHandle.index));
                    Assert.AreEqual(-1, registry.GetViewCopy(firstViewHandle.index).drawnView);
                    Assert.AreEqual(-1, registry.GetViewCopy(secondViewHandle.index).drawnView);
                    RGBufferHandle firstHandle = OccludedMask(graph, firstViewHandle), secondHandle = OccludedMask(graph, secondViewHandle);
                    Assert.AreNotEqual(firstHandle.handle.index, secondHandle.handle.index, "Two occluded views write two separate masks.");
                    var views = CompiledViewProducers(graph);
                    Assert.AreEqual(2, views.Count);
                    Assert.AreEqual(1, CountPasses(graph, "UploadMeshView", true), "Both occluded views share their batch's single UploadMeshView.");
                    foreach ((string reads, string writes) view in views)
                    {
                        StringAssert.Contains(Column(occluderHandle), view.reads);
                        Assert.IsFalse(view.reads.Contains(Column(firstHandle)) || view.reads.Contains(Column(secondHandle)));
                    }
                    var producers = CompiledProducers(graph);
                    Assert.AreEqual(4, producers.Count);
                    foreach (RGMeshDrawListHandle drawsHandle in listsHandle)
                    {
                        MeshDrawListRecord record = registry.GetListCopy(drawsHandle.index);
                        Assert.AreEqual(EMeshDrawListState.Scheduled, record.state);
                        bool first = registry.ViewOfList(drawsHandle.index) == firstViewHandle.index;
                        RGBufferHandle ownHandle = first ? firstHandle : secondHandle, otherHandle = first ? secondHandle : firstHandle;
                        var producer = producers.Find(p => p.writes.Contains(Column(record.reads.producerOutputsHandle[1])));
                        Assert.IsNotNull(producer.reads);
                        StringAssert.Contains(Column(ownHandle), producer.reads);
                        Assert.IsFalse(producer.reads.Contains(Column(otherHandle)));
                        Assert.IsFalse(producer.reads.Contains(Column(occluderHandle)), "A list tests no occluder; its view did once.");
                    }
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [Test]
        public void OneView_ProducesItsVisibilityOnce_ForEveryListOfIt()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "ViewProducer", EMeshDrawBackendPolicy.GPUIndirect);
                try
                {
                    RGMeshViewHandle viewHandle = graph.CullMeshViewOccluded(View(graph, MeshTestUtility.CameraContext()), Occluder(WrittenTarget(graph), false));
                    RGTextureHandle targetHandle = Target(graph);
                    RGMeshDrawListHandle depthHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.Depth);
                    RGBufferHandle occludedHandle = OccludedMask(graph, viewHandle);
                    Assert.IsTrue(occludedHandle.IsValid(), "The view's first nonempty GPU list declares its occlusion pass.");
                    RGMeshDrawListHandle gbufferHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.GBuffer);
                    RGMeshDrawListHandle shadowHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.Shadow);
                    Assert.AreEqual(occludedHandle.handle.index, OccludedMask(graph, viewHandle).handle.index);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepth, depthHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, gbufferHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterCascadeShadow, shadowHandle, true);
                    Compile(graph);

                    MeshViewRecord view = Registry(graph).GetViewCopy(viewHandle.index);
                    Assert.IsTrue(view.occlusionRecorded);
                    Assert.AreEqual(math.max(1, fixture.world.entityHighWater), view.entityCount);
                    var views = CompiledViewProducers(graph);
                    Assert.AreEqual(1, views.Count);
                    StringAssert.Contains(Column(occludedHandle), views[0].writes);
                    var lists = CompiledProducers(graph);
                    Assert.AreEqual(3, lists.Count);
                    Assert.IsTrue(lists.TrueForAll(p => p.reads.Contains(Column(occludedHandle))));
                    int producer = CompiledIndexOf(graph, "ComputeMeshView", p => true);
                    Assert.Less(CompiledIndexOf(graph, "UploadMeshView", p => true), producer);
                    Assert.Less(producer, CompiledIndexOf(graph, "ComputeMeshDrawList", p => true));
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [TestCase(EMeshDrawBackendPolicy.Auto, true)]
        [TestCase(EMeshDrawBackendPolicy.CPUDirect, true)]
        [TestCase(EMeshDrawBackendPolicy.CPUDirect, false)]
        [TestCase(EMeshDrawBackendPolicy.GPUIndirect, true)]
        [TestCase(EMeshDrawBackendPolicy.GPUIndirect, false)]
        public void CompiledGraph_ProducesEachLiveListOnce_BeforeItsFirstConsumer(EMeshDrawBackendPolicy backend, bool live)
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "DrawListProduction", backend);
                try
                {
                    RGMeshViewHandle viewHandle = View(graph, MeshTestUtility.CameraContext());
                    RGMeshDrawListHandle drawsHandle = graph.CreateMeshDrawList(viewHandle, InfinityMeshPasses.GBuffer);
                    RGTextureHandle targetHandle = Target(graph);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, drawsHandle, live);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterDepth, drawsHandle, live);
                    Compile(graph);

                    MeshDrawListRecord record = Registry(graph).GetListCopy(drawsHandle.index);
                    bool gpu = record.backend == EMeshDrawBackendPolicy.GPUIndirect;
                    string producer = gpu ? "ComputeMeshDrawList" : "UploadMeshData";
                    Assert.AreEqual(live ? 1 : 0, CountPasses(graph, producer, true));
                    Assert.AreEqual(0, CountPasses(graph, gpu ? "UploadMeshData" : "ComputeMeshDrawList", false));
                    Assert.AreEqual(live && gpu ? 1 : 0, CountPasses(graph, "UploadMeshView", true), "A GPU frustum list's batch uploads once.");
                    Assert.AreEqual(0, CountPasses(graph, "ComputeMeshView", true), "Frustum base view needs no ComputeMeshView.");
                    MeshViewBatch batch = Registry(graph).GetBatchCopy(Registry(graph).GetViewCopy(viewHandle.index).batchIndex);
                    Assert.AreEqual(live, batch.cullingScheduled, "Every live list (CPU or GPU) uses the single CPU culling authority.");
                    if (!live) return;

                    string compiled = graph.DescribeCompiledGraph();
                    Assert.Less(compiled.IndexOf(producer, System.StringComparison.Ordinal), compiled.IndexOf("RasterGBuffer", System.StringComparison.Ordinal));
                    if (gpu)
                        Assert.Less(compiled.IndexOf("|UploadMeshView|", System.StringComparison.Ordinal), compiled.IndexOf("|ComputeMeshDrawList|", System.StringComparison.Ordinal));
                    if (gpu)
                    {
                        Assert.IsNotNull(record.payload);
                        Assert.GreaterOrEqual(record.payload.commandCapacity, record.cache.commandHighWater);
                        Assert.GreaterOrEqual(record.payload.instanceCapacity, record.cache.maxInstanceCount);
                        Assert.IsTrue(record.build.isCreated);
                    }
                    else
                    {
                        Assert.IsTrue(record.build.isCreated);
                        Assert.IsNull(record.payload);
                    }
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [Test]
        public void Payload_RetiredShellStaysOutOfThePoolUntilFlush()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshTestUtility.RequireGPUIndirect(fixture.world);
                MeshDrawGPUBackend backend = fixture.world.gpuBackend;
                var rented = new System.Collections.Generic.List<MeshGPUDrawPayload>();
                try
                {
                    MeshGPUDrawPayload payload = backend.RentPayload(1, 1, 0);
                    backend.RetirePayload(payload);
                    Assert.IsNotNull(payload.indirectArgsHandle.buffer, "Retire is logical; the buffers stay with the payload until flush.");
                    MeshGPUDrawPayload other = backend.RentPayload(1, 1, 0);
                    rented.Add(other);
                    Assert.AreNotSame(payload, other, "A retired payload is not handed out again before flush.");
                    backend.RetirePayload(other);
                    rented.Remove(other);
                    backend.FlushRetired(default);
                    Assert.IsNull(payload.indirectArgsHandle.buffer, "A pooled payload is an empty shell.");
                    Assert.AreEqual(0, payload.commandCapacity);

                    rented.Add(backend.RentPayload(1, 1, 0));
                    rented.Add(backend.RentPayload(1, 1, 0));
                    CollectionAssert.AreEquivalent(new[] { payload, other }, rented);
                    Assert.IsNotNull(rented[0].indirectArgsHandle.buffer);
                }
                finally
                {
                    foreach (MeshGPUDrawPayload payload in rented) backend.RetirePayload(payload);
                    backend.FlushRetired(default);
                }
            }
        }

        [Test]
        public void ViewPayload_RetiredShellStaysOutOfThePoolUntilFlush()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshTestUtility.RequireGPUIndirect(fixture.world);
                MeshDrawGPUBackend backend = fixture.world.gpuBackend;
                MeshGPUViewBatchPayload payload = backend.RentViewBatchPayload(64), other = null, again = null;
                bool payloadRetired = false, otherRetired = false;
                try
                {
                    backend.RetireViewBatchPayload(payload);
                    payloadRetired = true;
                    Assert.IsNotNull(payload.viewMaskHandle.buffer, "Retire is logical; the view buffers stay until flush.");
                    other = backend.RentViewBatchPayload(64);
                    Assert.AreNotSame(payload, other, "A retired view payload is not handed out again before flush.");
                    backend.RetireViewBatchPayload(other);
                    otherRetired = true;
                    backend.FlushRetired(default);
                    Assert.IsNull(payload.viewMaskHandle.buffer, "A pooled view payload is an empty shell.");
                    Assert.IsNull(other.viewMaskHandle.buffer);
                    again = backend.RentViewBatchPayload(64);
                    Assert.IsTrue(ReferenceEquals(again, payload) || ReferenceEquals(again, other));
                    Assert.IsNotNull(again.viewMaskHandle.buffer);
                }
                finally
                {
                    if (!payloadRetired) backend.RetireViewBatchPayload(payload);
                    if (!otherRetired && !ReferenceEquals(other, payload)) backend.RetireViewBatchPayload(other);
                    backend.RetireViewBatchPayload(again);
                    backend.FlushRetired(default);
                }
            }
        }

        [Test]
        public void GpuLists_TwoViews_CancelThenRetryKeepPayloadsSeparate()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "CancelAndRetryGpuLists", EMeshDrawBackendPolicy.GPUIndirect);
                try
                {
                    MeshCullingContext firstContext = MeshTestUtility.CameraContext();
                    MeshCullingContext secondContext = MeshTestUtility.CameraContext(new float3(1, 0, 0));
                    RGTextureHandle targetHandle = Target(graph);
                    RGMeshDrawListHandle firstHandle = graph.CreateMeshDrawList(View(graph, firstContext), InfinityMeshPasses.GBuffer);
                    RGMeshDrawListHandle secondHandle = graph.CreateMeshDrawList(View(graph, secondContext), InfinityMeshPasses.GBuffer);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, firstHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, secondHandle, true);
                    Compile(graph);
                    MeshViewRegistry registry = Registry(graph);
                    MeshGPUDrawPayload firstPayload = registry.GetListCopy(firstHandle.index).payload;
                    MeshGPUDrawPayload secondPayload = registry.GetListCopy(secondHandle.index).payload;
                    Assert.AreNotSame(firstPayload, secondPayload);
                    Assert.AreNotSame(firstPayload.indirectArgsHandle.buffer, secondPayload.indirectArgsHandle.buffer);
                    MeshGPUViewBatchPayload firstView = registry.GetBatchCopy(registry.GetViewCopy(registry.ViewOfList(firstHandle.index)).batchIndex).gpuPayload;
                    MeshGPUViewBatchPayload secondView = registry.GetBatchCopy(registry.GetViewCopy(registry.ViewOfList(secondHandle.index)).batchIndex).gpuPayload;
                    Assert.AreNotSame(firstView.viewMaskHandle.buffer, secondView.viewMaskHandle.buffer, "Each batch owns its view mask.");

                    graph.ClearRecordedGraph();
                    fixture.world.gpuBackend.FlushRetired(default);
                    Assert.IsNull(firstPayload.indirectArgsHandle.buffer);
                    Assert.IsNull(secondPayload.indirectArgsHandle.buffer);
                    Assert.IsNull(firstView.viewMaskHandle.buffer, "Clearing the graph retires its batch GPU buffers.");
                    Assert.IsNull(secondView.viewMaskHandle.buffer);

                    targetHandle = Target(graph);
                    firstHandle = graph.CreateMeshDrawList(View(graph, firstContext), InfinityMeshPasses.GBuffer);
                    secondHandle = graph.CreateMeshDrawList(View(graph, secondContext), InfinityMeshPasses.GBuffer);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, firstHandle, true);
                    AddConsumer(graph, targetHandle, CustomSamplerId.RasterGBuffer, secondHandle, true);
                    Compile(graph);
                    MeshGPUDrawPayload retriedFirst = registry.GetListCopy(firstHandle.index).payload;
                    MeshGPUDrawPayload retriedSecond = registry.GetListCopy(secondHandle.index).payload;
                    CollectionAssert.AreEquivalent(new[] { firstPayload, secondPayload }, new[] { retriedFirst, retriedSecond });
                    Assert.AreNotSame(retriedFirst.indirectArgsHandle.buffer, retriedSecond.indirectArgsHandle.buffer);
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [Test]
        public void MultipleViews_IsolateBackendPolicy_AndTruncateScopeKeepsEarlierScopeLive()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "MultiScopeIsolation", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    MeshViewRegistry registry = Registry(graph);
                    RGMeshViewHandle viewAHandle = View(graph, MeshTestUtility.CameraContext(), default, EMeshDrawBackendPolicy.CPUDirect);
                    RGMeshDrawListHandle listAHandle = graph.CreateMeshDrawList(viewAHandle, InfinityMeshPasses.GBuffer);
                    MeshScopeCheckpoint checkpoint = registry.CaptureScopeCheckpoint();

                    EMeshDrawBackendPolicy secondRequest = fixture.world.gpuBackend.isSupported
                        ? EMeshDrawBackendPolicy.GPUIndirect : EMeshDrawBackendPolicy.CPUDirect;
                    RGMeshViewHandle viewBHandle = View(graph, MeshTestUtility.CameraContext(new float3(2, 0, 0)), default, secondRequest);
                    RGMeshDrawListHandle listBHandle = graph.CreateMeshDrawList(viewBHandle, InfinityMeshPasses.GBuffer);

                    Assert.AreNotEqual(viewAHandle.index, viewBHandle.index);
                    Assert.AreNotEqual(registry.GetViewCopy(viewAHandle.index).batchIndex, registry.GetViewCopy(viewBHandle.index).batchIndex);
                    Assert.AreEqual(EMeshDrawBackendPolicy.CPUDirect, registry.GetListCopy(listAHandle.index).backend);
                    Assert.AreEqual(secondRequest, registry.GetListCopy(listBHandle.index).backend);

                    registry.TruncateScope(in checkpoint);
                    Assert.IsTrue(registry.IsLive(viewAHandle));
                    Assert.IsTrue(registry.IsLive(listAHandle));
                    Assert.IsFalse(registry.IsLive(viewBHandle));
                    Assert.IsFalse(registry.IsLive(listBHandle));
                    Assert.AreEqual(1, registry.batchCount);
                    Assert.AreEqual(1, registry.viewCount);
                    Assert.AreEqual(1, registry.listCount);
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }

        [Test]
        public void DiscardScope_ReconcilesScheduledVersionsAndPreservesEarlierScope()
        {
            using (var fixture = new MeshWorldFixture())
            {
                AddMember(fixture);
                RGBuilder graph = CreateGraph(fixture, "ScheduledVersionRollback", EMeshDrawBackendPolicy.CPUDirect);
                try
                {
                    MeshViewRegistry registry = Registry(graph);
                    MeshTransformVersion version1;
                    using (graph.BeginScope(new ProfilingSampler("Scope1")))
                    {
                        RGMeshViewHandle view1Handle = View(graph, MeshTestUtility.CameraContext());
                        graph.CreateMeshDrawList(view1Handle, InfinityMeshPasses.GBuffer);
                        version1 = fixture.world.transformVersions.current;
                        Assert.IsTrue(registry.scheduledVersions.Contains(version1));
                        Assert.AreEqual(1, registry.scheduledVersionOrder.Count);
                    }

                    using (MeshWorldUpdate update = fixture.world.BeginUpdate())
                    {
                        Mesh mesh = fixture.Mesh(1);
                        Material opaque = fixture.Material(0, 0);
                        MeshEntityId entity = MeshTestUtility.CreateEntity(update, new float3(3, 0, 0));
                        MeshTestUtility.SetSingleElement(update, entity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(opaque), MeshTestUtility.StateOf(opaque));
                        update.Commit();
                    }
                    fixture.world.UpdateResidency();
                    MeshTransformVersion version2 = fixture.world.transformVersions.current;
                    Assert.AreNotSame(version1, version2);

                    int scope2Id;
                    RGMeshViewHandle view2Handle;
                    RGMeshDrawListHandle list2Handle;
                    using (RGScopeHandle scope2 = graph.BeginScope(new ProfilingSampler("Scope2")))
                    {
                        scope2Id = scope2.id;
                        view2Handle = View(graph, MeshTestUtility.CameraContext(new float3(2, 0, 0)));
                        list2Handle = graph.CreateMeshDrawList(view2Handle, InfinityMeshPasses.GBuffer);
                        Assert.IsTrue(registry.scheduledVersions.Contains(version2));
                        Assert.AreEqual(2, registry.scheduledVersionOrder.Count);
                    }

                    graph.DiscardScope(scope2Id);
                    Assert.IsTrue(registry.scheduledVersions.Contains(version1), "Earlier scope's scheduled version must stay recorded.");
                    Assert.IsFalse(registry.scheduledVersions.Contains(version2), "Discarded scope's newly scheduled version must be removed.");
                    Assert.AreEqual(1, registry.scheduledVersionOrder.Count);

                    using (graph.BeginScope(new ProfilingSampler("Scope3")))
                    {
                        RGMeshViewHandle view3Handle = View(graph, MeshTestUtility.CameraContext(new float3(4, 0, 0)));
                        RGMeshDrawListHandle list3Handle = graph.CreateMeshDrawList(view3Handle, InfinityMeshPasses.GBuffer);
                        Assert.AreEqual(view2Handle.index, view3Handle.index, "Replacement view reuses the truncated slot.");
                        Assert.AreEqual(list2Handle.index, list3Handle.index, "Replacement draw list reuses the truncated slot.");
                        Assert.IsFalse(registry.IsLive(view2Handle), "Discarded view handle must stay stale after slot reuse.");
                        Assert.IsFalse(registry.IsLive(list2Handle), "Discarded draw-list handle must stay stale after slot reuse.");
                        Assert.IsTrue(registry.IsLive(view3Handle));
                        Assert.IsTrue(registry.IsLive(list3Handle));
                        Assert.IsTrue(registry.scheduledVersions.Contains(version2), "A later scope must be able to re-record the rolled-back version.");
                        Assert.AreEqual(2, registry.scheduledVersionOrder.Count);
                    }

                    graph.DiscardScope(RGScopeId.Root);
                    Assert.AreEqual(0, registry.scheduledVersions.Count);
                    Assert.AreEqual(0, registry.scheduledVersionOrder.Count);
                }
                finally { MeshTestUtility.Release(graph); }
            }
        }
    }
}
