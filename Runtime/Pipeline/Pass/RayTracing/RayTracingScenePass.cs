using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.UnifiedRayTracing;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class RayTracingSceneShaderIDs
    {
        // The instance table every kernel that reads hits binds (RayTracingInstances.hlsl).
        internal static readonly int SRV_RayTracingInstances = Shader.PropertyToID("SRV_RayTracingInstances");
    }

    /// <summary>
    /// The frame's ray tracing scene, before any camera: uploads the instance table when it changed and builds the
    /// acceleration structure when an instance changed, so every frame-scope and camera ray tracing pass traces one current
    /// scene. Registers the table for the frame-scope passes that read hits. Records nothing without a ready environment.
    /// </summary>
    internal sealed class RayTracingScenePass
    {
        readonly RGBuilder m_RGBuilder;
        readonly InfinityRayTracingEnvironment m_RayTracing;

        internal RayTracingScenePass(RGBuilder graph, InfinityRayTracingEnvironment rayTracing)
        {
            m_RGBuilder = graph;
            m_RayTracing = rayTracing;
        }

        struct RayTracingInstanceUploadPassData
        {
            public GraphicsBuffer buffer;
            public NativeArray<RayTracingInstanceRecord> records;
        }

        struct RayTracingScenePassData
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

            GraphicsBuffer instanceBuffer = environment.PrepareInstanceRecordBuffer();
            RGBufferHandle instanceBufferHandle = m_RGBuilder.ImportBuffer(instanceBuffer, "RayTracingInstances");
            if (environment.InstanceRecordsDirty)
            {
                RGTransferPassHandle<RayTracingInstanceUploadPassData> passHandle = m_RGBuilder.AddTransferPass<RayTracingInstanceUploadPassData>(
                    ProfilingSampler.Get(CustomSamplerId.UploadRayTracingInstances));
                ref RayTracingInstanceUploadPassData passData = ref passHandle.GetPassData();
                passData.buffer = instanceBuffer;
                passData.records = environment.InstanceRecords;
                instanceBufferHandle = passHandle.WriteBuffer(instanceBufferHandle);
                passHandle.EnablePassCulling(false);
                passHandle.SetQueueObserver(environment.instanceUploadObserver);
                passHandle.SetExecuteFunc((in RayTracingInstanceUploadPassData data, in RGTransferEncoder commands) => commands.SetBufferData(data.buffer, data.records));
            }
            m_RGBuilder.scoper.RegisterBuffer(RayTracingSceneShaderIDs.SRV_RayTracingInstances, instanceBufferHandle);

            if (environment.NeedsBuild)
            {
                RGRayTracingPassHandle<RayTracingScenePassData> passHandle = m_RGBuilder.AddRayTracingPass<RayTracingScenePassData>(
                    ProfilingSampler.Get(CustomSamplerId.BuildRayTracingScene));
                ref RayTracingScenePassData passData = ref passHandle.GetPassData();
                passData.accel = environment.Accel;
                passData.buildScratch = environment.PrepareBuildScratch();
                passHandle.SetQueueObserver(environment);
                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in RayTracingScenePassData data, in RGRaytracingEncoder commands) => commands.BuildUnifiedAccel(data.accel, data.buildScratch));
            }
        }
    }
}
