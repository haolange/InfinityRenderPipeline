using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>Graph handles of the entity bounds columns read by GPU occlusion refinement.</summary>
    internal struct MeshCullInputs
    {
        public RGBufferHandle boundsCenterHandle, boundsExtentHandle;
    }

    /// <summary>
    /// The occluder a view producer tests against: a furthest-depth pyramid, the view-projection it was built with, and, for a
    /// history occluder, the current and previous transform versions that decide which entities did not move.
    /// </summary>
    internal struct MeshOccluderInputs
    {
        public RGTextureHandle furthestHandle;
        public Matrix4x4 viewProjection;
        public Vector4 extent;
        public int mipCount;
        public bool history;
        public RGBufferHandle currentTransformsHandle, currentGenerationsHandle, previousTransformsHandle, previousGenerationsHandle;
        public int currentCount, previousCount;
    }

    /// <summary>
    /// Per-batch GPU buffers uploaded from the single CPU culling authority: bitmask of visible views (up to 32) and packed
    /// LOD word per entity slot. The object is an empty shell between uses; buffers belong to the resource pool.
    /// </summary>
    internal sealed class MeshGPUViewBatchPayload
    {
        internal BufferHandle viewMaskHandle, lodSelectionHandle;
        internal ResourceReuseFence maskWait, lodWait;
        internal int entityCapacity;
    }

    /// <summary>
    /// Per-draw-list GPU buffers. The object is an empty CPU shell between uses; the buffers belong to the resource pool
    /// and are rented once, when the list is created, bounded by the pass's deduplicated worst-case occupancy.
    /// </summary>
    internal sealed class MeshGPUDrawPayload
    {
        internal BufferHandle indirectArgsHandle, commandSlotInfoHandle, instanceToEntityHandle, instanceFadeHandle;
        internal ResourceReuseFence argsWait, slotInfoWait, instancesWait, fadeWait;
        internal int commandCapacity, drawCapacity, instanceCapacity, fadeCapacity;

        internal void WaitForReuse(CommandBuffer commands)
        {
            argsWait.Wait(commands, false);
            slotInfoWait.Wait(commands, false);
            instancesWait.Wait(commands, false);
            if (instanceFadeHandle.buffer != null)
            {
                fadeWait.Wait(commands, false);
            }
        }
    }

    /// <summary>
    /// GPU indirect drawing: single CPU culling authority uploads view bitmasks and LOD words once per batch; CPU
    /// precomputes occupied draws and indirect argument records; GPU optionally refines occluded views against Hi-Z and
    /// appends instances per visible entity into occupied command slots.
    /// </summary>
    internal sealed class MeshDrawGPUBackend : IDisposable
    {
        private static readonly int ID_EntityBoundsCenter = Shader.PropertyToID("_EntityBoundsCenter");
        private static readonly int ID_EntityBoundsExtent = Shader.PropertyToID("_EntityBoundsExtent");
        private static readonly int ID_EntityElementSet = Shader.PropertyToID("_EntityElementSet");
        private static readonly int ID_ElementSetLevelRanges = Shader.PropertyToID("_ElementSetLevelRanges");
        private static readonly int ID_ElementToCommand = Shader.PropertyToID("_ElementToCommand");
        private static readonly int ID_CommandSlotInfo = Shader.PropertyToID("_CommandSlotInfo");
        private static readonly int ID_InstanceToEntity = Shader.PropertyToID("_InstanceToEntity");
        private static readonly int ID_IndirectArgs = Shader.PropertyToID("_IndirectArgs");
        private static readonly int ID_InstanceFade = Shader.PropertyToID("_InstanceFade");
        private static readonly int ID_InstanceFadeBase = Shader.PropertyToID("_InstanceFadeBase");
        private static readonly int ID_DitherLod = Shader.PropertyToID("_DitherLod");
        private static readonly int ID_EntityCount = Shader.PropertyToID("_EntityCount");
        private static readonly int ID_ViewBitMask = Shader.PropertyToID("_ViewBitMask");
        private static readonly int ID_RequireEntityFlags = Shader.PropertyToID("_RequireEntityFlags");
        private static readonly int ID_ViewMaskOutput = Shader.PropertyToID("UAV_MeshViewMask");
        private static readonly int ID_ViewMask = Shader.PropertyToID("SRV_MeshViewMask");
        private static readonly int ID_ViewLod = Shader.PropertyToID("SRV_MeshViewLod");
        private static readonly int ID_ViewDrawn = Shader.PropertyToID("SRV_MeshViewDrawn");
        private static readonly int ID_Furthest = Shader.PropertyToID("_MeshCullFurthest");
        private static readonly int ID_Projection = Shader.PropertyToID("_MeshCullProjection");
        private static readonly int ID_Extent = Shader.PropertyToID("_MeshCullFullExtent");
        private static readonly int ID_MipCount = Shader.PropertyToID("_MeshCullMipCount");
        private static readonly int ID_CurrentCount = Shader.PropertyToID("_MeshCullCurrentCount");
        private static readonly int ID_PreviousCount = Shader.PropertyToID("_MeshCullPreviousCount");
        private static readonly int ID_CurrentTransforms = Shader.PropertyToID("_MeshCullCurrentTransforms");
        private static readonly int ID_PreviousTransforms = Shader.PropertyToID("_MeshCullPreviousTransforms");
        private static readonly int ID_CurrentGenerations = Shader.PropertyToID("_MeshCullCurrentGenerations");
        private static readonly int ID_PreviousGenerations = Shader.PropertyToID("_MeshCullPreviousGenerations");
        private static readonly GlobalKeyword s_LodDither = GlobalKeyword.Create("INFINITY_LOD_DITHER");
        private const int k_ArgsStride = 5;

        private readonly ResourcePool m_Pool;
        private readonly ComputeShader m_Shader;
        private readonly ComputeKernel m_ViewOcclusionKernel, m_ViewOcclusionHistoryKernel;
        private readonly ComputeKernel m_WriteDrawListKernel, m_WriteDrawListRemainderKernel;
        private readonly LocalKeyword m_MeshFadingKeyword;
        private readonly MaterialPropertyBlock m_Properties = new MaterialPropertyBlock();
        private readonly Stack<MeshGPUViewBatchPayload> m_FreeViewPayloads = new Stack<MeshGPUViewBatchPayload>(8);
        private readonly List<MeshGPUViewBatchPayload> m_RetiredViews = new List<MeshGPUViewBatchPayload>(8);
        private readonly Stack<MeshGPUDrawPayload> m_FreePayloads = new Stack<MeshGPUDrawPayload>(8);
        private readonly List<MeshGPUDrawPayload> m_Retired = new List<MeshGPUDrawPayload>(8);

        /// <summary>Device capability; the compute shader and its kernels are required on every backend.</summary>
        public static bool DeviceSupportsIndirect => SystemInfo.supportsComputeShaders && SystemInfo.supportsInstancing;

        public bool isSupported
        {
            get;
        }
        internal ComputeShader shader => m_Shader;

        internal MeshDrawGPUBackend(ResourcePool pool, ComputeShader shader)
        {
            m_Pool = pool;
            m_Shader = shader;
            const string field = "GlobalSettings RuntimeShaders.meshDrawPipelineCS";
            m_ViewOcclusionKernel = ComputeKernel.Resolve(shader, field, "MeshViewOcclusion");
            m_ViewOcclusionHistoryKernel = ComputeKernel.Resolve(shader, field, "MeshViewOcclusionHistory");
            m_WriteDrawListKernel = ComputeKernel.Resolve(shader, field, "WriteDrawList");
            m_WriteDrawListRemainderKernel = ComputeKernel.Resolve(shader, field, "WriteDrawListRemainder");
            m_MeshFadingKeyword = ComputeKernel.ResolveKeyword(shader, "MESH_FADING");
            foreach (ComputeKernel kernel in new[] { m_ViewOcclusionKernel, m_ViewOcclusionHistoryKernel,
                m_WriteDrawListKernel, m_WriteDrawListRemainderKernel })
            {
                if (!kernel.isValid)
                {
                    throw new InvalidOperationException("Mesh drawing requires every Compute_MeshDrawPipeline kernel: " + kernel.missingReason);
                }
            }
            isSupported = DeviceSupportsIndirect;
        }

        private void RequireSupported()
        {
            if (!isSupported)
            {
                throw new InvalidOperationException("GPU indirect mesh drawing requires a device with compute shaders and instancing.");
            }
        }

        #region Views
        /// <summary>Rents GPU buffers holding a view batch's uploaded visibility bitmask and packed LOD words.</summary>
        internal MeshGPUViewBatchPayload RentViewBatchPayload(int entityCount)
        {
            RequireSupported();
            int capacity = math.ceilpow2(math.max(64, entityCount));
            MeshGPUViewBatchPayload payload = m_FreeViewPayloads.Count > 0 ? m_FreeViewPayloads.Pop() : new MeshGPUViewBatchPayload();
            try
            {
                payload.viewMaskHandle = m_Pool.GetBuffer(new BufferDescriptor(capacity, sizeof(uint)) { name = "MeshViewMask" }, true, false, out payload.maskWait);
                payload.lodSelectionHandle = m_Pool.GetBuffer(new BufferDescriptor(capacity, sizeof(uint)) { name = "MeshViewLod" }, true, false, out payload.lodWait);
                payload.entityCapacity = capacity;
            }
            catch
            {
                ReleaseViewBuffers(payload, default);
                m_FreeViewPayloads.Push(payload);
                throw;
            }
            return payload;
        }

        /// <summary>Uploads CPU multi-view culling results once per active GPU batch.</summary>
        internal void UploadViewBatch(CommandBuffer commands, MeshGPUViewBatchPayload payload, NativeArray<uint> viewMask,
            NativeArray<uint> lodSelection, int count, MeshWorldStats stats)
        {
            RequireSupported();
            if (count <= 0)
            {
                return;
            }
            payload.maskWait.Wait(commands, false);
            payload.lodWait.Wait(commands, false);
            commands.SetBufferData(payload.viewMaskHandle.buffer, viewMask, 0, 0, count);
            commands.SetBufferData(payload.lodSelectionHandle.buffer, lodSelection, 0, 0, count);
            stats.uploadedBytes += (long)count * sizeof(uint) * 2;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            stats.viewUploadPasses++;
#endif
        }

        /// <summary>Refines a base view's CPU visibility bit against its Hi-Z occluder into a per-view 0/1 mask buffer.</summary>
        internal void ProduceOccludedView(in RGComputeEncoder encoder, int entityCount, uint viewBitMask, RGBufferHandle batchViewMaskHandle,
            in MeshCullInputs inputs, RGBufferHandle occludedMaskHandle, in MeshOccluderInputs occluder, MeshWorldStats stats)
        {
            RequireSupported();
            ComputeKernel occlusion = occluder.history ? m_ViewOcclusionHistoryKernel : m_ViewOcclusionKernel;
            int kernel = occlusion.index;
            using (encoder.Profile(MeshDrawProfiling.viewOcclusion))
            {
                encoder.SetComputeIntParam(m_Shader, ID_EntityCount, entityCount);
                encoder.SetComputeIntParam(m_Shader, ID_ViewBitMask, unchecked((int)viewBitMask));
                encoder.SetComputeBufferParam(m_Shader, kernel, ID_ViewMask, batchViewMaskHandle);
                encoder.SetComputeBufferParam(m_Shader, kernel, ID_EntityBoundsCenter, inputs.boundsCenterHandle);
                encoder.SetComputeBufferParam(m_Shader, kernel, ID_EntityBoundsExtent, inputs.boundsExtentHandle);
                encoder.SetComputeBufferParam(m_Shader, kernel, ID_ViewMaskOutput, occludedMaskHandle);
                encoder.SetComputeTextureParam(m_Shader, kernel, ID_Furthest, occluder.furthestHandle);
                encoder.SetComputeMatrixParam(m_Shader, ID_Projection, occluder.viewProjection);
                encoder.SetComputeVectorParam(m_Shader, ID_Extent, occluder.extent);
                encoder.SetComputeIntParam(m_Shader, ID_MipCount, occluder.mipCount);
                if (occluder.history)
                {
                    encoder.SetComputeIntParam(m_Shader, ID_CurrentCount, occluder.currentCount);
                    encoder.SetComputeIntParam(m_Shader, ID_PreviousCount, occluder.previousCount);
                    encoder.SetComputeBufferParam(m_Shader, kernel, ID_CurrentTransforms, occluder.currentTransformsHandle);
                    encoder.SetComputeBufferParam(m_Shader, kernel, ID_CurrentGenerations, occluder.currentGenerationsHandle);
                    encoder.SetComputeBufferParam(m_Shader, kernel, ID_PreviousTransforms, occluder.previousTransformsHandle);
                    encoder.SetComputeBufferParam(m_Shader, kernel, ID_PreviousGenerations, occluder.previousGenerationsHandle);
                }
                encoder.DispatchCompute(m_Shader, kernel, math.max(1, occlusion.GroupsX(entityCount)), 1, 1);
            }
            stats.viewProductions++;
        }

        internal void RetireViewBatchPayload(MeshGPUViewBatchPayload payload)
        {
            if (payload != null)
            {
                m_RetiredViews.Add(payload);
            }
        }

        private void ReleaseViewBuffers(MeshGPUViewBatchPayload payload, ResourceReuseFence reuseFence)
        {
            if (payload.viewMaskHandle.buffer != null)
            {
                m_Pool.ReleaseBuffer(payload.viewMaskHandle, reuseFence);
            }
            if (payload.lodSelectionHandle.buffer != null)
            {
                m_Pool.ReleaseBuffer(payload.lodSelectionHandle, reuseFence);
            }
            payload.viewMaskHandle = payload.lodSelectionHandle = default;
            payload.maskWait = payload.lodWait = default;
            payload.entityCapacity = 0;
        }
        #endregion

        #region Draw lists
        /// <summary>Rents tight draw-list buffers bounded by active entity LOD counts; allocates fades only if any member can fade.</summary>
        internal MeshGPUDrawPayload RentPayload(int commandHighWater, int maxInstanceCount, int maxFadingInstanceCount)
        {
            RequireSupported();
            int commands = math.ceilpow2(math.max(64, commandHighWater));
            int draws = math.ceilpow2(math.max(64, commandHighWater * (maxFadingInstanceCount > 0 ? 2 : 1)));
            int instances = math.ceilpow2(math.max(256, maxInstanceCount));
            int fades = maxFadingInstanceCount > 0 ? math.ceilpow2(math.max(256, maxFadingInstanceCount)) : 0;
            MeshGPUDrawPayload payload = m_FreePayloads.Count > 0 ? m_FreePayloads.Pop() : new MeshGPUDrawPayload();
            try
            {
                payload.indirectArgsHandle = m_Pool.GetBuffer(new BufferDescriptor(draws * k_ArgsStride, sizeof(uint), GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Structured) { name = "MeshDrawIndirectArgs" }, true, false, out payload.argsWait);
                payload.commandSlotInfoHandle = m_Pool.GetBuffer(new BufferDescriptor(commands, Marshal.SizeOf<uint4>()) { name = "MeshCommandSlotInfo" }, true, false, out payload.slotInfoWait);
                payload.instanceToEntityHandle = m_Pool.GetBuffer(new BufferDescriptor(instances, sizeof(uint)) { name = "MeshInstanceToEntity" }, true, false, out payload.instancesWait);
                if (fades > 0)
                {
                    payload.instanceFadeHandle = m_Pool.GetBuffer(new BufferDescriptor(fades, sizeof(float)) { name = "MeshInstanceFade" }, true, false, out payload.fadeWait);
                }
            }
            catch
            {
                ReleaseBuffers(payload, default);
                m_FreePayloads.Push(payload);
                throw;
            }
            payload.commandCapacity = commands;
            payload.drawCapacity = draws;
            payload.instanceCapacity = instances;
            payload.fadeCapacity = fades;
            return payload;
        }

        /// <summary>
        /// Completes the CPU count/allocate job, uploads only occupied draw slots and args, and dispatches one entity thread
        /// per slot to write visible drawn-LOD instances directly into compacted ranges.
        /// </summary>
        internal void ProduceDrawList(in RGComputeEncoder encoder, MeshGPUDrawPayload payload, MeshPassCache cache, ref MeshDrawListBuild build,
            in MeshWorldGPUTables tables, RGBufferHandle viewMaskHandle, RGBufferHandle viewLodHandle, uint viewBitMask, RGBufferHandle drawnHandle, MeshWorldStats stats)
        {
            RequireSupported();
            using (cache.completeMarker.Auto())
            {
                build.job.Complete();
            }
            int drawCount = build.draws.Length;
            if (drawCount == 0)
            {
                return;
            }
            int cmdHW = cache.commandHighWater;
            if (cmdHW > payload.commandCapacity || drawCount > payload.drawCapacity || build.instanceCount > payload.instanceCapacity)
            {
                throw new InvalidOperationException("A GPU draw list outgrew its record-time capacity.");
            }
            bool hasFading = build.totalFading > 0;
            if (hasFading && (payload.instanceFadeHandle.buffer == null || build.totalFading > payload.fadeCapacity))
            {
                throw new InvalidOperationException("A GPU draw list outgrew its record-time fading capacity.");
            }

            payload.WaitForReuse(encoder.m_Core.commands);
            encoder.SetBufferData(payload.indirectArgsHandle.buffer, build.indirectArgs.AsArray(), 0, 0, drawCount * k_ArgsStride);
            if (cmdHW > 0)
            {
                encoder.SetBufferData(payload.commandSlotInfoHandle.buffer, build.commandSlotInfo, 0, 0, cmdHW);
            }
            stats.uploadedBytes += (long)drawCount * k_ArgsStride * sizeof(uint) + (long)cmdHW * Marshal.SizeOf<uint4>();

            bool remainder = drawnHandle.IsValid();
            ComputeKernel writeKernel = remainder ? m_WriteDrawListRemainderKernel : m_WriteDrawListKernel;
            int kernel = writeKernel.index;
            using (encoder.Profile(MeshDrawProfiling.writeDrawList))
            {
                encoder.SetKeyword(m_Shader, m_MeshFadingKeyword, hasFading);
                encoder.SetComputeIntParam(m_Shader, ID_EntityCount, tables.entityCount);
                encoder.SetComputeIntParam(m_Shader, ID_DitherLod, cache.desc.ditherLODTransitions ? 1 : 0);
                encoder.SetComputeIntParam(m_Shader, ID_ViewBitMask, unchecked((int)viewBitMask));
                encoder.SetComputeIntParam(m_Shader, ID_RequireEntityFlags, unchecked((int)cache.desc.requireEntityFlags));
                encoder.SetComputeIntParam(m_Shader, ID_InstanceFadeBase, hasFading ? build.totalStable : 0);
                encoder.SetComputeBufferParam(m_Shader, kernel, ID_ViewMask, viewMaskHandle);
                encoder.SetComputeBufferParam(m_Shader, kernel, ID_ViewLod, viewLodHandle);
                if (remainder)
                {
                    encoder.SetComputeBufferParam(m_Shader, kernel, ID_ViewDrawn, drawnHandle);
                }
                encoder.SetComputeBufferParam(m_Shader, kernel, ID_EntityElementSet, tables.entityElementSetHandle.buffer);
                encoder.SetComputeBufferParam(m_Shader, kernel, ID_ElementSetLevelRanges, tables.elementSetLevelRangesHandle.buffer);
                encoder.SetComputeBufferParam(m_Shader, kernel, ID_ElementToCommand, cache.elementToCommandBufferHandle.buffer);
                encoder.SetComputeBufferParam(m_Shader, kernel, ID_CommandSlotInfo, payload.commandSlotInfoHandle.buffer);
                encoder.SetComputeBufferParam(m_Shader, kernel, ID_IndirectArgs, payload.indirectArgsHandle.buffer);
                encoder.SetComputeBufferParam(m_Shader, kernel, ID_InstanceToEntity, payload.instanceToEntityHandle.buffer);
                if (hasFading)
                {
                    encoder.SetComputeBufferParam(m_Shader, kernel, ID_InstanceFade, payload.instanceFadeHandle.buffer);
                }
                encoder.DispatchCompute(m_Shader, kernel, math.max(1, writeKernel.GroupsX(tables.entityCount)), 1, 1);
            }
            stats.drawListKernelDispatches++;
            stats.drawListProductions++;
        }

        private static long BufferBytes(in BufferHandle handle) => handle.buffer != null ? (long)handle.buffer.count * handle.buffer.stride : 0L;

        internal void SubmitMeshDrawList(CommandBuffer commands, RGProfiles profiles, MeshGPUDrawPayload payload, MeshPassCache cache, in MeshDrawListBuild build,
            in MeshWorldGPUTables tables, in MeshMotionBinding motion, int viewIndex = 0, MeshWorldStats stats = null)
        {
            int drawCount = build.draws.Length;
            if (drawCount == 0)
            {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                stats?.RecordDrawList(cache.desc.token, "GPUIndirect", viewIndex, 0, 0,
                    BufferBytes(payload.indirectArgsHandle), BufferBytes(payload.instanceToEntityHandle), BufferBytes(payload.instanceFadeHandle));
#endif
                return;
            }
            ProfilingSampler marker = profiles.Stage(MeshDrawProfiling.DrawSampler(cache.desc, true));
            marker.Begin(commands);
            bool dithering = false;
            int drawCalls = 0;
            try
            {
                m_Properties.Clear();
                m_Properties.SetBuffer(MeshShaderIDs.InstanceToEntity, payload.instanceToEntityHandle.buffer);
                if (build.totalFading > 0)
                {
                    m_Properties.SetBuffer(MeshShaderIDs.InstanceFade, payload.instanceFadeHandle.buffer);
                    m_Properties.SetInt(MeshShaderIDs.InstanceFadeBase, build.totalStable);
                }
                m_Properties.SetBuffer(MeshShaderIDs.EntityTransforms, tables.version.matricesHandle.buffer);
                m_Properties.SetBuffer(MeshShaderIDs.EntityRenderingLayers, tables.renderingLayersHandle.buffer);
                (motion.isValid ? motion : new MeshMotionBinding(tables.version, null)).Bind(m_Properties);

                for (int drawIndex = 0; drawIndex < drawCount; ++drawIndex)
                {
                    MeshDrawCall draw = build.draws[drawIndex];
                    MeshDrawCommandBinding binding = cache.GetBinding(draw.command);
                    if (binding.mesh == null || binding.material == null)
                    {
                        cache.ReportMissing(draw.command);
                        continue;
                    }
                    if (draw.fading != dithering)
                    {
                        dithering = draw.fading;
                        commands.SetKeyword(s_LodDither, dithering);
                    }
                    m_Properties.SetInt(MeshShaderIDs.InstanceOffset, draw.instanceOffset);
                    commands.DrawMeshInstancedIndirect(binding.mesh, binding.submesh, binding.material, binding.passIndex,
                        payload.indirectArgsHandle.buffer, drawIndex * k_ArgsStride * sizeof(uint), m_Properties);
                    drawCalls++;
                }
            }
            finally
            {
                if (dithering)
                {
                    commands.SetKeyword(s_LodDither, false);
                }
                marker.End(commands);
            }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            stats?.RecordDrawList(cache.desc.token, "GPUIndirect", viewIndex, drawCalls, build.instanceCount,
                BufferBytes(payload.indirectArgsHandle), BufferBytes(payload.instanceToEntityHandle), BufferBytes(payload.instanceFadeHandle));
#endif
        }

        internal void RetirePayload(MeshGPUDrawPayload payload)
        {
            if (payload != null)
            {
                m_Retired.Add(payload);
            }
        }

        private void ReleaseBuffers(MeshGPUDrawPayload payload, ResourceReuseFence reuseFence)
        {
            if (payload.indirectArgsHandle.buffer != null)
            {
                m_Pool.ReleaseBuffer(payload.indirectArgsHandle, reuseFence);
            }
            if (payload.commandSlotInfoHandle.buffer != null)
            {
                m_Pool.ReleaseBuffer(payload.commandSlotInfoHandle, reuseFence);
            }
            if (payload.instanceToEntityHandle.buffer != null)
            {
                m_Pool.ReleaseBuffer(payload.instanceToEntityHandle, reuseFence);
            }
            if (payload.instanceFadeHandle.buffer != null)
            {
                m_Pool.ReleaseBuffer(payload.instanceFadeHandle, reuseFence);
            }
            payload.indirectArgsHandle = payload.commandSlotInfoHandle = payload.instanceToEntityHandle = payload.instanceFadeHandle = default;
            payload.argsWait = payload.slotInfoWait = payload.instancesWait = payload.fadeWait = default;
            payload.commandCapacity = payload.drawCapacity = payload.instanceCapacity = payload.fadeCapacity = 0;
        }
        #endregion

        /// <summary>Returns retired view-batch and list buffers to the pool behind <paramref name="reuseFence"/>; the shells become free.</summary>
        internal void FlushRetired(ResourceReuseFence reuseFence)
        {
            foreach (MeshGPUViewBatchPayload payload in m_RetiredViews)
            {
                ReleaseViewBuffers(payload, reuseFence);
                m_FreeViewPayloads.Push(payload);
            }
            m_RetiredViews.Clear();
            foreach (MeshGPUDrawPayload payload in m_Retired)
            {
                ReleaseBuffers(payload, reuseFence);
                m_FreePayloads.Push(payload);
            }
            m_Retired.Clear();
        }

        public void Dispose()
        {
            FlushRetired(default);
            m_FreeViewPayloads.Clear();
            m_FreePayloads.Clear();
        }
    }
}
