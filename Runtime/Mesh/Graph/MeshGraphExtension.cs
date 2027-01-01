using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>
    /// The mesh module's layer in one builder (P5: the render graph knows it only as an <see cref="IRGGraphExtension"/> and
    /// calls Contribute once per compile, Clear whenever the recorded graph is dropped and Dispose with the builder).
    /// </summary>
    internal sealed class MeshGraphExtension : IRGGraphExtension
    {
        private struct MeshBatchUploadData
        {
            public MeshViewRegistry registry;
            public int batchIndex;
        }

        private struct MeshViewOcclusionData
        {
            public MeshViewRegistry registry;
            public int view;
            public MeshCullInputs inputs;
            public RGBufferHandle occludedMaskHandle;
            public MeshOccluderInputs occluder;
        }

        private struct MeshDrawProducerData
        {
            public MeshViewRegistry registry;
            public int index;
            public RGBufferHandle viewMaskHandle;
            public RGBufferHandle viewLodHandle;
            public uint viewBitMask;
            public RGBufferHandle drawnHandle;
        }

        private struct MeshDrawUploadData
        {
            public MeshViewRegistry registry;
            public int index;
        }

        private static readonly RGTransferPassExecuteAction<MeshBatchUploadData> s_UploadBatch = static (in MeshBatchUploadData data, in RGTransferEncoder encoder)
            => data.registry.UploadBatch(data.batchIndex, encoder.m_Core.commands);
        private static readonly RGComputePassExecuteAction<MeshViewOcclusionData> s_ProduceOcclusion = static (in MeshViewOcclusionData data, in RGComputeEncoder encoder)
            => data.registry.ProduceOccludedView(data.view, encoder, data.inputs, data.occludedMaskHandle, data.occluder);
        private static readonly RGComputePassExecuteAction<MeshDrawProducerData> s_Produce = static (in MeshDrawProducerData data, in RGComputeEncoder encoder)
            => data.registry.ProduceDrawList(data.index, encoder, data.viewMaskHandle, data.viewLodHandle, data.viewBitMask, data.drawnHandle);
        private static readonly RGTransferPassExecuteAction<MeshDrawUploadData> s_Upload = static (in MeshDrawUploadData data, in RGTransferEncoder encoder)
            => data.registry.Upload(data.index, encoder);

        internal readonly MeshWorld world;
        internal readonly MeshViewRegistry registry;

        internal MeshGraphExtension(MeshWorld world)
        {
            this.world = world;
            registry = new MeshViewRegistry(world);
        }

        internal static MeshGraphExtension Of(RGBuilder builder)
            => builder.extension as MeshGraphExtension ?? throw new InvalidOperationException("This RGBuilder has no MeshWorld; call SetMeshWorld first.");

        public void Clear() => registry.ReleaseAll();

        public int CaptureScopeCheckpoint() => registry.CaptureExtensionCheckpoint();

        public void TruncateScope(int checkpoint) => registry.TruncateExtensionCheckpoint(checkpoint);

        public void Dispose() => registry.Dispose();

        public void Contribute(RGBuilder builder)
        {
            registry.ClearConsumers();
            for (int passIndex = 0; passIndex < builder.passCount; ++passIndex)
            {
                if (builder.IsCulled(passIndex))
                {
                    continue;
                }
                List<int> used = builder.GetPass(passIndex).extensionUses;
                for (int i = 0; i < used.Count; ++i)
                {
                    registry.MarkLiveConsumer(used[i], passIndex);
                }
            }
            registry.PrepareLive();
        }

        internal RGMeshDrawListHandle CreateDrawList(RGBuilder builder, in RGMeshViewHandle viewHandle, MeshPassId pass)
        {
            using (MeshCpuMarkers.s_DeclareList.Auto())
            {
                MeshViewRecord view = registry.RequireView(viewHandle);
                MeshPassCache cache = world.GetPassCache(pass);
                if (registry.FindList(viewHandle.index, pass) >= 0)
                {
                    throw new InvalidOperationException($"This mesh view already has a list for '{cache.desc.lightMode}'; a view holds one list per pass.");
                }
                if (cache.desc.requirePreviousTransforms && !view.motion.isValid)
                {
                    throw new InvalidOperationException($"Mesh pass '{cache.desc.lightMode}' requires its view's mesh motion.");
                }
                cache.EnsureShaderBindings();
                EMeshDrawBackendPolicy backend = world.SelectBackend(pass, view.requestedBackend);
                bool gpu = backend == EMeshDrawBackendPolicy.GPUIndirect;
                bool remainder = view.drawnView >= 0;
                if (remainder && registry.FindList(view.drawnView, pass) < 0)
                {
                    throw new InvalidOperationException($"The remainder list of '{cache.desc.lightMode}' needs a list of the same pass on the view whose rest it draws.");
                }
                bool empty = cache.memberEntityCount == 0 || (remainder && !gpu);
                RGMeshDrawListHandle drawsHandle = registry.CreateList(viewHandle.index, pass, cache, backend, empty);
                MeshDrawListRecord record = registry.GetListCopy(drawsHandle.index);
                var reads = new MeshDrawListReads
                {
                    matricesHandle = builder.ImportBuffer(record.tables.version.matricesHandle),
                    generationsHandle = builder.ImportBuffer(record.tables.version.generationsHandle),
                    layersHandle = builder.ImportBuffer(record.tables.renderingLayersHandle)
                };
                MeshTransformVersion previous = view.motion.previous;
                if (previous != null)
                {
                    reads.previousMatricesHandle = builder.ImportBuffer(previous.matricesHandle);
                    reads.previousGenerationsHandle = builder.ImportBuffer(previous.generationsHandle);
                    reads.hasPrevious = true;
                }
                registry.SetReads(drawsHandle.index, reads);

                if (!empty)
                {
                    record.tables.version.owner.Record(builder, record.tables.version, registry.scheduledVersions, registry.scheduledVersionOrder);
                    if (gpu)
                    {
                        int slotCount = ViewSlotCount(record.tables.entityCount);
                        if (remainder)
                        {
                            RGBufferHandle drawnHandle = RequireDrawnMask(view, slotCount);
                            int currentView = view.currentView;
                            RGBufferHandle currentMaskHandle = ViewOcclusionMask(builder, currentView, slotCount);
                            int currentBase = registry.GetViewCopy(currentView).baseView;
                            MeshViewBatch baseBatch = registry.GetBatchCopy(registry.GetViewCopy(currentBase).batchIndex);
                            RecordProducer(builder, drawsHandle.index, currentMaskHandle, baseBatch.lodSelectionHandle, 1u, drawnHandle);
                        }
                        else if (view.baseView >= 0)
                        {
                            RGBufferHandle occludedMaskHandle = ViewOcclusionMask(builder, viewHandle.index, slotCount);
                            MeshViewBatch baseBatch = registry.GetBatchCopy(registry.GetViewCopy(view.baseView).batchIndex);
                            RecordProducer(builder, drawsHandle.index, occludedMaskHandle, baseBatch.lodSelectionHandle, 1u, default);
                        }
                        else
                        {
                            EnsureBatchUploaded(builder, view.batchIndex, slotCount);
                            MeshViewBatch batch = registry.GetBatchCopy(view.batchIndex);
                            RecordProducer(builder, drawsHandle.index, batch.viewMaskHandle, batch.lodSelectionHandle, 1u << view.localViewIndex, default);
                        }
                    }
                    else
                    {
                        RecordUpload(builder, drawsHandle.index);
                    }
                }
                return drawsHandle;
            }
        }

        private MeshCullInputs CullInputs<TPassData>(RGBuilder builder, RGComputePassHandle<TPassData> passHandle) where TPassData : struct
        {
            MeshWorldGPU gpu = world.gpu;
            return new MeshCullInputs
            {
                boundsCenterHandle = passHandle.ReadBuffer(builder.ImportBuffer(gpu.boundsCenterHandle)),
                boundsExtentHandle = passHandle.ReadBuffer(builder.ImportBuffer(gpu.boundsExtentHandle))
            };
        }

        private static int ViewSlotCount(int entityHighWater) => math.max(1, entityHighWater);

        private MeshViewBatch EnsureBatchUploaded(RGBuilder builder, int batchIndex, int slotCount)
        {
            MeshViewBatch batch = registry.GetBatchCopy(batchIndex);
            if (batch.gpuPayload != null)
            {
                if (slotCount != batch.gpuEntityCount)
                {
                    throw new InvalidOperationException("A batch upload covers one entity high water; a commit fell between GPU lists of this batch.");
                }
                return batch;
            }
            using (MeshCpuMarkers.s_RecordViewUpload.Auto())
            {
                MeshGPUViewBatchPayload payload = world.gpuBackend.RentViewBatchPayload(slotCount);
                RGBufferHandle maskHandle = builder.ImportBuffer(payload.viewMaskHandle);
                RGBufferHandle lodHandle = builder.ImportBuffer(payload.lodSelectionHandle);
                registry.SetBatchUpload(batchIndex, payload, maskHandle, lodHandle, slotCount);
                {
                    RGTransferPassHandle<MeshBatchUploadData> passHandle = builder.DeclareTransferPass<MeshBatchUploadData>(MeshDrawProfiling.viewUpload);
                    passHandle.KeepImportedWritesLocal();
                    passHandle.WriteBuffer(maskHandle);
                    passHandle.WriteBuffer(lodHandle);
                    ref MeshBatchUploadData data = ref passHandle.GetPassData();
                    data.registry = registry;
                    data.batchIndex = batchIndex;
                    passHandle.SetExecuteFunc(s_UploadBatch);
                }
                return registry.GetBatchCopy(batchIndex);
            }
        }

        private RGBufferHandle ViewOcclusionMask(RGBuilder builder, int viewIndex, int slotCount)
        {
            MeshViewRecord view = registry.GetViewCopy(viewIndex);
            if (view.occlusionRecorded)
            {
                if (view.entityCount != slotCount)
                {
                    throw new InvalidOperationException("An occluded view covers one entity high water; a commit fell between GPU lists of this view.");
                }
                return view.occludedMaskHandle;
            }
            return RecordViewOcclusion(builder, viewIndex, view, slotCount);
        }

        private RGBufferHandle RequireDrawnMask(in MeshViewRecord view, int slotCount)
        {
            MeshViewRecord drawn = registry.GetViewCopy(view.drawnView);
            if (!drawn.occludedMaskHandle.IsValid())
            {
                throw new InvalidOperationException("A remainder list reads the visibility of its history view, which has no GPU producer.");
            }
            MeshViewRecord current = registry.GetViewCopy(view.currentView);
            int currentCount = current.occlusionRecorded ? current.entityCount : slotCount;
            if (currentCount != drawn.entityCount || slotCount != drawn.entityCount)
            {
                throw new InvalidOperationException("A remainder list reads a history view and a current view that cover different entity slots; a commit fell between their first lists.");
            }
            return drawn.occludedMaskHandle;
        }

        private RGBufferHandle RecordViewOcclusion(RGBuilder builder, int viewIndex, in MeshViewRecord view, int entityCount)
        {
            MeshViewRecord baseView = registry.GetViewCopy(view.baseView);
            MeshViewBatch batch = EnsureBatchUploaded(builder, baseView.batchIndex, entityCount);
            using (MeshCpuMarkers.s_RecordViewOcclusion.Auto())
            {
                MeshOccluder occluder = view.occluder;
                bool history = occluder.history;
                RGBufferHandle occludedMaskHandle = builder.CreateBuffer(new BufferDescriptor(entityCount, sizeof(uint)) { name = "MeshViewOccluded" });
                registry.SetViewOcclusion(viewIndex, occludedMaskHandle, entityCount);
                {
                    RGComputePassHandle<MeshViewOcclusionData> passHandle = builder.DeclareComputePass<MeshViewOcclusionData>(MeshDrawProfiling.viewProduction);
                    passHandle.KeepImportedWritesLocal();
                    ref MeshViewOcclusionData data = ref passHandle.GetPassData();
                    data = default;
                    data.registry = registry;
                    data.view = viewIndex;
                    data.inputs = CullInputs(builder, passHandle);
                    passHandle.ReadBuffer(batch.viewMaskHandle);
                    data.occludedMaskHandle = passHandle.WriteBuffer(occludedMaskHandle);
                    data.occluder = new MeshOccluderInputs
                    {
                        furthestHandle = passHandle.ReadTexture(occluder.furthestHandle),
                        viewProjection = occluder.viewProjection,
                        extent = new Vector4(occluder.extent.x, occluder.extent.y, 0, 0),
                        mipCount = occluder.mipCount,
                        history = history
                    };
                    if (history)
                    {
                        MeshTransformVersion current = view.motion.current, previous = view.motion.previous;
                        current.owner.Record(builder, current, registry.scheduledVersions, registry.scheduledVersionOrder);
                        data.occluder.currentCount = current.count;
                        data.occluder.previousCount = previous.count;
                        data.occluder.currentTransformsHandle = passHandle.ReadBuffer(builder.ImportBuffer(current.matricesHandle));
                        data.occluder.currentGenerationsHandle = passHandle.ReadBuffer(builder.ImportBuffer(current.generationsHandle));
                        data.occluder.previousTransformsHandle = passHandle.ReadBuffer(builder.ImportBuffer(previous.matricesHandle));
                        data.occluder.previousGenerationsHandle = passHandle.ReadBuffer(builder.ImportBuffer(previous.generationsHandle));
                    }
                    passHandle.SetExecuteFunc(s_ProduceOcclusion);
                }
                return occludedMaskHandle;
            }
        }

        private void RecordProducer(RGBuilder builder, int drawIndex, RGBufferHandle viewMaskHandle, RGBufferHandle viewLodHandle, uint viewBitMask, RGBufferHandle drawnHandle)
        {
            using (MeshCpuMarkers.s_RecordProducer.Auto())
            {
                MeshDrawListRecord record = registry.GetListCopy(drawIndex);
                MeshGPUDrawPayload payload = record.payload;
                RGBufferHandle instancesHandle = builder.ImportBuffer(payload.instanceToEntityHandle);
                RGBufferHandle argsHandle = builder.ImportBuffer(payload.indirectArgsHandle);
                RGBufferHandle slotInfoHandle = builder.ImportBuffer(payload.commandSlotInfoHandle);
                bool hasFadeBuffer = payload.instanceFadeHandle.buffer != null;
                RGBufferHandle fadesHandle = hasFadeBuffer ? builder.ImportBuffer(payload.instanceFadeHandle) : default;
                {
                    RGComputePassHandle<MeshDrawProducerData> passHandle = builder.DeclareComputePass<MeshDrawProducerData>(MeshDrawProfiling.production);
                    passHandle.KeepImportedWritesLocal();
                    ref MeshDrawProducerData data = ref passHandle.GetPassData();
                    data = default;
                    data.registry = registry;
                    data.index = drawIndex;
                    data.viewMaskHandle = passHandle.ReadBuffer(viewMaskHandle);
                    data.viewLodHandle = passHandle.ReadBuffer(viewLodHandle);
                    data.viewBitMask = viewBitMask;
                    if (drawnHandle.IsValid())
                    {
                        data.drawnHandle = passHandle.ReadBuffer(drawnHandle);
                    }
                    passHandle.ReadBuffer(builder.ImportBuffer(record.tables.entityElementSetHandle));
                    passHandle.ReadBuffer(builder.ImportBuffer(record.tables.elementSetLevelRangesHandle));
                    passHandle.ReadBuffer(builder.ImportBuffer(record.cache.elementToCommandBufferHandle));
                    passHandle.WriteBuffer(slotInfoHandle);
                    passHandle.WriteBuffer(instancesHandle);
                    if (hasFadeBuffer)
                    {
                        passHandle.WriteBuffer(fadesHandle);
                    }
                    passHandle.WriteBuffer(argsHandle);
                    passHandle.SetExecuteFunc(s_Produce);
                }
                RGBufferHandle[] outputsHandle = builder.GetRecordingArray<RGBufferHandle>(hasFadeBuffer ? 3 : 2);
                outputsHandle[0] = instancesHandle;
                outputsHandle[1] = argsHandle;
                if (hasFadeBuffer)
                {
                    outputsHandle[2] = fadesHandle;
                }
                registry.SetProducerOutputs(drawIndex, outputsHandle);
            }
        }

        private void RecordUpload(RGBuilder builder, int drawIndex)
        {
            using (MeshCpuMarkers.s_RecordProducer.Auto())
            {
                MeshDrawListRecord record = registry.GetListCopy(drawIndex);
                RGBufferHandle instancesHandle = builder.ImportBuffer(record.cpuInstancesHandle);
                bool hasFadeBuffer = record.cpuFadesHandle.buffer != null;
                RGBufferHandle fadesHandle = hasFadeBuffer ? builder.ImportBuffer(record.cpuFadesHandle) : default;
                {
                    RGTransferPassHandle<MeshDrawUploadData> passHandle = builder.DeclareTransferPass<MeshDrawUploadData>(MeshDrawProfiling.upload);
                    passHandle.KeepImportedWritesLocal();
                    passHandle.WriteBuffer(instancesHandle);
                    if (hasFadeBuffer)
                    {
                        passHandle.WriteBuffer(fadesHandle);
                    }
                    ref MeshDrawUploadData data = ref passHandle.GetPassData();
                    data.registry = registry;
                    data.index = drawIndex;
                    passHandle.SetExecuteFunc(s_Upload);
                }
                RGBufferHandle[] outputsHandle = builder.GetRecordingArray<RGBufferHandle>(hasFadeBuffer ? 2 : 1);
                outputsHandle[0] = instancesHandle;
                if (hasFadeBuffer)
                {
                    outputsHandle[1] = fadesHandle;
                }
                registry.SetProducerOutputs(drawIndex, outputsHandle);
            }
        }

        internal void UseDrawList(IRGPass pass, in RGMeshDrawListHandle drawsHandle)
        {
            pass.extensionUses.Add(drawsHandle.index);
            MeshDrawListReads reads = registry.GetListCopy(drawsHandle.index).reads;
            pass.AddResourceRead(reads.matricesHandle.handle);
            pass.AddResourceRead(reads.generationsHandle.handle);
            pass.AddResourceRead(reads.layersHandle.handle);
            if (reads.hasPrevious)
            {
                pass.AddResourceRead(reads.previousMatricesHandle.handle);
                pass.AddResourceRead(reads.previousGenerationsHandle.handle);
            }
            if (reads.producerOutputsHandle != null)
            {
                for (int i = 0; i < reads.producerOutputsHandle.Length; ++i)
                    pass.AddResourceRead(reads.producerOutputsHandle[i].handle);
            }
        }
    }

    /// <summary>
    /// Pass-facing mesh recording API, after Unity's <c>Cull</c> → <c>CullingResults</c> → <c>CreateRendererList</c> chain (R11):
    /// <see cref="CullMeshViews"/> records frustum/mask/LOD views evaluated once across entities per batch;
    /// <see cref="CullMeshViewOccluded"/> optionally refines a view against Hi-Z on GPU;
    /// <see cref="CreateMeshDrawList"/> records the list of one view and pass.
    /// </summary>
    public static class MeshGraphRecording
    {
        /// <summary>Binds the builder to its mesh world once; the extension and its view registry live as long as the builder.</summary>
        public static void SetMeshWorld(this RGBuilder builder, MeshWorld meshWorld)
        {
            if (meshWorld == null)
            {
                throw new ArgumentNullException(nameof(meshWorld));
            }
            if (builder.extension != null)
            {
                throw new InvalidOperationException("This RGBuilder already owns a graph extension.");
            }
            builder.extension = new MeshGraphExtension(meshWorld);
        }

        /// <summary>Records a batch of frustum/mask/LOD views evaluated once per entity batch by the single CPU authority.</summary>
        internal static void CullMeshViews(this RGBuilder builder, ReadOnlySpan<MeshViewDesc> views, Span<RGMeshViewHandle> results)
            => MeshGraphExtension.Of(builder).registry.CullViews(views, results);

        /// <summary>Records an occluded view that refines <paramref name="baseViewHandle"/> against <paramref name="occluder"/>.</summary>
        internal static RGMeshViewHandle CullMeshViewOccluded(this RGBuilder builder, in RGMeshViewHandle baseViewHandle, in MeshOccluder occluder)
            => MeshGraphExtension.Of(builder).registry.CullOccluded(baseViewHandle, occluder);

        /// <summary>
        /// Records the view that draws what the lists of <paramref name="drawnViewHandle"/> (a history occluded view) left:
        /// the entities it saw nothing of that <paramref name="currentViewHandle"/> sees.
        /// </summary>
        internal static RGMeshViewHandle CullMeshViewRemainder(this RGBuilder builder, in RGMeshViewHandle drawnViewHandle, in RGMeshViewHandle currentViewHandle)
            => MeshGraphExtension.Of(builder).registry.CullRemainder(drawnViewHandle, currentViewHandle);

        internal static RGMeshDrawListHandle CreateMeshDrawList(this RGBuilder builder, in RGMeshViewHandle viewHandle, MeshPassId pass)
            => MeshGraphExtension.Of(builder).CreateDrawList(builder, viewHandle, pass);

        public static RGMeshDrawListHandle UseMeshDrawList<TPassData>(this RGRasterPassHandle<TPassData> passHandle, in RGMeshDrawListHandle drawsHandle) where TPassData : struct
        {
            if (!(passHandle.extension is MeshGraphExtension owner))
            {
                throw new InvalidOperationException("This pass's builder has no MeshWorld.");
            }
            if (!owner.registry.IsLive(drawsHandle))
            {
                throw new InvalidOperationException("The draw list belongs to another builder or an earlier graph.");
            }
            owner.UseDrawList(passHandle.pass, drawsHandle);
            return drawsHandle;
        }

        public static void SubmitMeshDrawList(this in RGRasterEncoder encoder, in RGMeshDrawListHandle drawsHandle)
        {
            if (!(encoder.m_Extension is MeshGraphExtension owner))
            {
                throw new InvalidOperationException("This pass's builder has no MeshWorld.");
            }
            owner.registry.SubmitMeshDrawList(encoder.m_Core.commands, encoder.m_Core.profiles, drawsHandle);
        }
    }
}
