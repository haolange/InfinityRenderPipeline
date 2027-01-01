using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.UnifiedRayTracing;
using InfinityTech.Core;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class RayTracingSceneShaderIDs
    {
        // The scene every kernel that reads hits binds: the instance table (RayTracingInstances.hlsl), the instance transforms,
        // and the geometry table's positions and indices (RayTracingGeometry.hlsl).
        internal static readonly int SRV_RayTracingInstances = Shader.PropertyToID("SRV_RayTracingInstances");
        internal static readonly int SRV_RayTracingInstanceTransforms = Shader.PropertyToID("SRV_RayTracingInstanceTransforms");
        internal static readonly int SRV_RayTracingPositions = Shader.PropertyToID("SRV_RayTracingPositions");
        internal static readonly int SRV_RayTracingIndices = Shader.PropertyToID("SRV_RayTracingIndices");
    }

    internal static class RayTracingScenePassUtilityData
    {
        // Compute_RayTracingGeometry.compute: the mesh buffer a copy reads, the pools it writes and its per-dispatch
        // parameters (source offset, source stride or base vertex, count, destination).
        internal static readonly int SRV_GeometrySourceID = Shader.PropertyToID("SRV_RayTracingGeometrySource");
        internal static readonly int UAV_PositionsID = Shader.PropertyToID("UAV_RayTracingPositions");
        internal static readonly int UAV_IndicesID = Shader.PropertyToID("UAV_RayTracingIndices");
        internal static readonly int GeometryCopyID = Shader.PropertyToID("RayTracingGeometryCopy");
        // The most thread groups one dispatch launches in x; a longer copy is dispatched in parts.
        internal const int MaxGroupsPerDispatch = 65535;
    }

    /// <summary>
    /// The frame's ray tracing scene, before any camera: uploads the instance table and the changed instance transforms,
    /// copies the geometry of new geometry table entries, and builds the acceleration structure when an instance changed, so
    /// every frame-scope and camera ray tracing pass traces one current scene. Registers the table, the transforms and the
    /// geometry pools for the frame-scope passes that read hits. Records nothing without a ready environment.
    /// </summary>
    internal sealed class RayTracingScenePass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;
        private readonly InfinityRayTracingEnvironment m_RayTracing;
        // The copy pass's per-dispatch parameters, written before each dispatch (the command buffer copies them).
        private readonly int[] m_CopyParameters = new int[4];

        /// <param name="rayTracing">The environment; null when the asset has ray tracing off, and the geometry kernels are then
        /// not required.</param>
        internal RayTracingScenePass(RGBuilder graph, InfinityRenderPipelineResources resources, InfinityRayTracingEnvironment rayTracing)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
            m_RayTracing = rayTracing;
            if (rayTracing != null)
            {
                PipelineKernels kernels = resources.kernels;
                ThrowIfMissing(kernels.rayTracingCopyPositionsFloat32);
                ThrowIfMissing(kernels.rayTracingCopyPositionsFloat16);
                ThrowIfMissing(kernels.rayTracingCopyIndices16);
                ThrowIfMissing(kernels.rayTracingCopyIndices32);
            }
        }

        private static void ThrowIfMissing(in ComputeKernel kernel)
        {
            if (!kernel.isValid)
            {
                throw new InvalidOperationException("InfinityRP: " + kernel.missingReason);
            }
        }

        private struct RayTracingInstanceUploadPassData
        {
            public GraphicsBuffer recordBuffer;
            // Not created when the table is clean.
            public NativeArray<RayTracingInstanceRecord> records;
            public GraphicsBuffer transformBuffer;
            public NativeArray<RayTracingInstanceTransform> transforms;
            public int transformFirst;
            public int transformCount;
        }

        private struct RayTracingGeometryCopyPassData
        {
            public List<RayTracingGeometryTable.Copy> copies;
            public ComputeKernel copyPositionsFloat32;
            public ComputeKernel copyPositionsFloat16;
            public ComputeKernel copyIndices16;
            public ComputeKernel copyIndices32;
            public int[] parameters;
            public RGBufferHandle positionsHandle;
            public RGBufferHandle indicesHandle;
        }

        private struct RayTracingScenePassData
        {
            public IRayTracingAccelStruct accel;
            public GraphicsBuffer buildScratch;
        }

        internal void BuildScene(in FrameScopeContext context)
        {
            InfinityRayTracingEnvironment environment = m_RayTracing;
            if (environment == null || !environment.IsReady || environment.InstanceCount == 0)
            {
                return;
            }

            using var featureScope = m_RGBuilder.Profile(ProfilingSampler.Get(EFeatureProfileId.SceneAcceleration));
            BufferHandle recordBufferHandle = environment.PrepareInstanceRecordBuffer();
            BufferHandle transformBufferHandle = environment.PrepareInstanceTransformBuffer();
            RGBufferHandle recordsHandle = m_RGBuilder.ImportBuffer(recordBufferHandle);
            RGBufferHandle transformsHandle = m_RGBuilder.ImportBuffer(transformBufferHandle);
            int transformCount = environment.DirtyTransformCount;
            if (environment.InstanceRecordsDirty || transformCount > 0)
            {
                RGTransferPassHandle<RayTracingInstanceUploadPassData> passHandle = m_RGBuilder.AddTransferPass<RayTracingInstanceUploadPassData>(
                    PipelineProfiles.Get(CustomSamplerId.UploadRayTracingInstances));
                ref RayTracingInstanceUploadPassData passData = ref passHandle.GetPassData();
                passData.recordBuffer = recordBufferHandle.buffer;
                passData.records = environment.InstanceRecordsDirty ? environment.InstanceRecords : default;
                passData.transformBuffer = transformBufferHandle.buffer;
                passData.transforms = environment.InstanceTransforms;
                passData.transformFirst = environment.DirtyTransformFirst;
                passData.transformCount = transformCount;
                recordsHandle = passHandle.WriteBuffer(recordsHandle);
                transformsHandle = passHandle.WriteBuffer(transformsHandle);
                passHandle.EnablePassCulling(false);
                passHandle.SetQueueObserver(environment.instanceUploadObserver);
                passHandle.SetExecuteFunc((in RayTracingInstanceUploadPassData data, in RGTransferEncoder commands) => UploadInstances(data, commands));
            }
            m_RGBuilder.scoper.RegisterBuffer(RayTracingSceneShaderIDs.SRV_RayTracingInstances, recordsHandle);
            m_RGBuilder.scoper.RegisterBuffer(RayTracingSceneShaderIDs.SRV_RayTracingInstanceTransforms, transformsHandle);

            RayTracingGeometryTable geometry = environment.GeometryTable;
            RGBufferHandle positionsHandle = m_RGBuilder.ImportBuffer(geometry.PreparePositionPool());
            RGBufferHandle indicesHandle = m_RGBuilder.ImportBuffer(geometry.PrepareIndexPool());
            List<RayTracingGeometryTable.Copy> copies = geometry.RecordCopies();
            if (copies.Count > 0)
            {
                PipelineKernels kernels = m_Resources.kernels;
                RGComputePassHandle<RayTracingGeometryCopyPassData> passHandle = m_RGBuilder.AddComputePass<RayTracingGeometryCopyPassData>(
                    PipelineProfiles.Get(CustomSamplerId.ComputeRayTracingGeometryCopy));
                ref RayTracingGeometryCopyPassData passData = ref passHandle.GetPassData();
                passData.copies = copies;
                passData.copyPositionsFloat32 = kernels.rayTracingCopyPositionsFloat32;
                passData.copyPositionsFloat16 = kernels.rayTracingCopyPositionsFloat16;
                passData.copyIndices16 = kernels.rayTracingCopyIndices16;
                passData.copyIndices32 = kernels.rayTracingCopyIndices32;
                passData.parameters = m_CopyParameters;
                passData.positionsHandle = positionsHandle = passHandle.WriteBuffer(positionsHandle);
                passData.indicesHandle = indicesHandle = passHandle.WriteBuffer(indicesHandle);
                passHandle.EnablePassCulling(false);
                passHandle.SetQueueObserver(geometry);
                passHandle.SetExecuteFunc((in RayTracingGeometryCopyPassData data, in RGComputeEncoder commands) => CopyGeometry(data, commands));
            }
            m_RGBuilder.scoper.RegisterBuffer(RayTracingSceneShaderIDs.SRV_RayTracingPositions, positionsHandle);
            m_RGBuilder.scoper.RegisterBuffer(RayTracingSceneShaderIDs.SRV_RayTracingIndices, indicesHandle);

            if (environment.NeedsBuild)
            {
                RGRayTracingPassHandle<RayTracingScenePassData> passHandle = m_RGBuilder.AddRayTracingPass<RayTracingScenePassData>(
                    PipelineProfiles.Get(CustomSamplerId.RayTracingSceneBuild));
                ref RayTracingScenePassData passData = ref passHandle.GetPassData();
                passData.accel = environment.Accel;
                passData.buildScratch = environment.PrepareBuildScratch();
                passHandle.SetQueueObserver(environment);
                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in RayTracingScenePassData data, in RGRaytracingEncoder commands) => commands.BuildUnifiedAccel(data.accel, data.buildScratch));
            }
        }

        private static void UploadInstances(in RayTracingInstanceUploadPassData data, in RGTransferEncoder commands)
        {
            if (data.records.IsCreated)
            {
                commands.SetBufferData(data.recordBuffer, data.records);
            }
            if (data.transformCount > 0)
            {
                commands.SetBufferData(data.transformBuffer, data.transforms, data.transformFirst, data.transformFirst, data.transformCount);
            }
        }

        // One kernel per source format; a copy longer than one dispatch's groups is dispatched in parts, each a whole copy of
        // its own range.
        private static void CopyGeometry(in RayTracingGeometryCopyPassData data, in RGComputeEncoder commands)
        {
            for (int i = 0; i < data.copies.Count; ++i)
            {
                RayTracingGeometryTable.Copy copy = data.copies[i];
                bool positions = copy.kind == RayTracingGeometryTable.ECopyKind.PositionsFloat32 || copy.kind == RayTracingGeometryTable.ECopyKind.PositionsFloat16;
                ComputeKernel kernel = copy.kind switch
                {
                    RayTracingGeometryTable.ECopyKind.PositionsFloat32 => data.copyPositionsFloat32,
                    RayTracingGeometryTable.ECopyKind.PositionsFloat16 => data.copyPositionsFloat16,
                    RayTracingGeometryTable.ECopyKind.Indices16 => data.copyIndices16,
                    _ => data.copyIndices32,
                };
                commands.SetComputeBufferParam(kernel.shader, kernel.index, RayTracingScenePassUtilityData.SRV_GeometrySourceID, copy.source);
                if (positions)
                {
                    commands.SetComputeBufferParam(kernel.shader, kernel.index, RayTracingScenePassUtilityData.UAV_PositionsID, data.positionsHandle);
                }
                else
                {
                    commands.SetComputeBufferParam(kernel.shader, kernel.index, RayTracingScenePassUtilityData.UAV_IndicesID, data.indicesHandle);
                }
                int itemsPerDispatch = RayTracingScenePassUtilityData.MaxGroupsPerDispatch * kernel.groupSizeX;
                for (int first = 0; first < copy.count; first += itemsPerDispatch)
                {
                    int count = Math.Min(itemsPerDispatch, copy.count - first);
                    data.parameters[0] = positions ? copy.sourceOffset + first * copy.sourceStride : copy.sourceOffset + first;
                    data.parameters[1] = positions ? copy.sourceStride : copy.baseVertex;
                    data.parameters[2] = count;
                    data.parameters[3] = copy.destination + first;
                    commands.SetComputeIntParams(kernel.shader, RayTracingScenePassUtilityData.GeometryCopyID, data.parameters);
                    commands.DispatchCompute(kernel.shader, kernel.index, kernel.GroupsX(count), 1, 1);
                }
            }
        }
    }
}
