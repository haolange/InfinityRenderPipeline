using InfinityTech.Core;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class ShadingLookupPassUtilityData
    {
        internal static readonly int UAV_ShadingLookupID = Shader.PropertyToID("UAV_ShadingLookup");
        internal static readonly int UAV_PreIntegratedSkinID = Shader.PropertyToID("UAV_PreIntegratedSkin");
    }

    // Registers the shading look-up tables and the diffusion profile buffer of ShadingLookupTables for every camera, and
    // records Compute_ShadingLookup when one of them is not yet produced: the DFG table once, the profile buffer and the
    // pre-integrated skin table whenever the asset's profile records change. Shading passes query the registered handles.
    internal sealed class ShadingLookupPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;
        private readonly InfinityRenderPipelineAsset.Settings m_Settings;
        private readonly ShadingLookupTables m_Tables;
        // One observer for the pipeline's lifetime; each record rewrites its fields before the graph queues it.
        private readonly ShadingLookupProduction m_Production = new ShadingLookupProduction();

        internal ShadingLookupPass(RGBuilder graph, InfinityRenderPipelineResources resources, in InfinityRenderPipelineAsset.Settings settings, ShadingLookupTables tables)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
            m_Settings = settings;
            m_Tables = tables;
        }

        private sealed class ShadingLookupProduction : IRGPassQueueObserver
        {
            public ShadingLookupTables tables;
            public bool generateLookup;
            public bool generateProfiles;
            public void OnQueueFailed() { }
            public void OnQueued()
            {
                if (generateLookup)
                {
                    tables.MarkLookupProduced();
                }
                if (generateProfiles)
                {
                    tables.MarkProfilesProduced();
                }
            }
        }

        private struct ShadingLookupPassData
        {
            public int generateLookup;
            public int generateProfiles;
            public int profileSlotCount;
            public ComputeKernel lookupKernel;
            public ComputeKernel skinKernel;
            public DiffusionProfileRecord[] records;
            public GraphicsBuffer profileBuffer;
            public RGTextureHandle lookupHandle;
            public RGTextureHandle skinHandle;
            public RGBufferHandle profileBufferHandle;
        }

        internal void ComputeShadingLookup(in ViewContext context)
        {
            m_Tables.ResolveLookup(out TextureHandle lookupTextureHandle, out bool lookupHit);
            m_Tables.ResolveProfiles(m_Settings.diffusionProfiles, out BufferHandle profileResourceHandle, out TextureHandle skinTextureHandle, out DiffusionProfileRecord[] records, out bool profilesHit);

            RGTextureHandle lookupHandle = m_RGBuilder.ImportTexture(lookupTextureHandle);
            RGTextureHandle skinHandle = m_RGBuilder.ImportTexture(skinTextureHandle);
            RGBufferHandle profileBufferHandle = m_RGBuilder.ImportBuffer(profileResourceHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.ShadingLookup, lookupHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.PreIntegratedSkin, skinHandle);
            m_RGBuilder.scoper.RegisterBuffer(InfinityShaderIDs.DiffusionProfiles, profileBufferHandle);
            if (lookupHit && profilesHit)
            {
                return;
            }

            RGComputePassHandle<ShadingLookupPassData> passHandle = m_RGBuilder.AddComputePass<ShadingLookupPassData>(ProfilingSampler.Get(CustomSamplerId.ComputeShadingLookup));
            m_Production.tables = m_Tables;
            m_Production.generateLookup = !lookupHit;
            m_Production.generateProfiles = !profilesHit;
            passHandle.SetQueueObserver(m_Production);
            ref ShadingLookupPassData passData = ref passHandle.GetPassData();
            passData = default;
            passData.generateLookup = lookupHit ? 0 : 1;
            passData.generateProfiles = profilesHit ? 0 : 1;
            passData.profileSlotCount = records.Length;
            passData.lookupKernel = m_Resources.kernels.shadingLookup;
            passData.skinKernel = m_Resources.kernels.preIntegratedSkin;
            if (!lookupHit)
            {
                passData.lookupHandle = passHandle.WriteTexture(lookupHandle);
            }
            if (!profilesHit)
            {
                passData.records = records;
                passData.profileBuffer = profileResourceHandle.buffer;
                passData.profileBufferHandle = passHandle.WriteBuffer(profileBufferHandle);
                passData.skinHandle = passHandle.WriteTexture(skinHandle);
            }
            passHandle.EnablePassCulling(false);
            passHandle.SetExecuteFunc((in ShadingLookupPassData passData, in RGComputeEncoder cmdEncoder) =>
            {
                if (passData.generateLookup != 0)
                {
                    ComputeKernel kernel = passData.lookupKernel;
                    cmdEncoder.SetComputeTextureParam(kernel.shader, kernel.index, ShadingLookupPassUtilityData.UAV_ShadingLookupID, passData.lookupHandle);
                    cmdEncoder.DispatchCompute(kernel.shader, kernel.index, kernel.GroupsX(ShadingLookupTables.LookupSize), kernel.GroupsY(ShadingLookupTables.LookupSize), 1);
                }
                if (passData.generateProfiles != 0)
                {
                    ComputeKernel kernel = passData.skinKernel;
                    cmdEncoder.SetBufferData(passData.profileBuffer, passData.records, 0, 0, passData.profileSlotCount);
                    cmdEncoder.SetComputeBufferParam(kernel.shader, kernel.index, PassShaderIDs.SRV_DiffusionProfiles, passData.profileBufferHandle);
                    cmdEncoder.SetComputeTextureParam(kernel.shader, kernel.index, ShadingLookupPassUtilityData.UAV_PreIntegratedSkinID, passData.skinHandle);
                    cmdEncoder.DispatchCompute(kernel.shader, kernel.index, kernel.GroupsX(ShadingLookupTables.PreIntegratedSkinSize), kernel.GroupsY(ShadingLookupTables.PreIntegratedSkinSize), passData.profileSlotCount);
                }
            });
        }
    }
}
