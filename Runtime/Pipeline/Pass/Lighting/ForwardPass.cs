using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;

using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline
{
    // Forward materials complete their shading in one execution: Scene Color takes the whole result with blending off,
    // and the sideband, when allocated, takes the diffuse share in R (the shaders mask that target to R). The lighting
    // inputs are SurfaceLightingInputs' forward policy; decals are the material stage's.

    internal sealed class ForwardPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly GlobalIlluminationModule m_GlobalIllumination;
        private readonly InfinityRenderPipelineAsset.Settings m_Settings;
        private readonly MeshPassId m_ForwardMeshPass;

        internal ForwardPass(RGBuilder graph, in InfinityRenderPipelineAsset.Settings settings, MeshPassId forwardMeshPass, GlobalIlluminationModule globalIllumination)
        {
            m_GlobalIllumination = globalIllumination;
            m_RGBuilder = graph;
            m_Settings = settings;
            m_ForwardMeshPass = forwardMeshPass;
        }

        private struct ForwardPassData
        {
            public bool hasSideband;
            public RGMeshDrawListHandle meshDrawListHandle;
            public RGRendererListHandle rendererListHandle;
            public SurfaceLightingInputs lighting;
            public bool bindDBuffer;
            public RGTextureHandle dBufferAHandle, dBufferBHandle, dBufferCHandle;
            public ClusteredDecalInputs clusteredDecals;

            public readonly void Bind<TCommands>(in TCommands commands) where TCommands : struct, IRasterCommands
            {
                commands.SetKeyword(GBufferPassUtilityData.SidebandKeyword, hasSideband);
                lighting.BindGlobal(commands);
                commands.SetKeyword(GBufferPassUtilityData.DBufferKeyword, bindDBuffer);
                if (bindDBuffer)
                {
                    commands.SetGlobalTexture(InfinityShaderIDs.DBufferA, dBufferAHandle);
                    commands.SetGlobalTexture(InfinityShaderIDs.DBufferB, dBufferBHandle);
                    commands.SetGlobalTexture(InfinityShaderIDs.DBufferC, dBufferCHandle);
                }
                commands.SetKeyword(GBufferPassUtilityData.ClusteredDecalKeyword, clusteredDecals.active);
                clusteredDecals.BindGlobal(commands);
            }
        }

        internal void RasterForward(in ViewContext context, in RGMeshViewHandle viewHandle)
        {
            RGMeshDrawListHandle forwardMeshDrawListHandle = m_RGBuilder.CreateMeshDrawList(viewHandle, m_ForwardMeshPass);
            RGTextureHandle depthTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer);
            RGTextureHandle lightingTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.LightingBuffer);
            RGRendererListHandle forwardRendererListHandle = m_RGBuilder.CreateRendererList(CameraRendererLists.Create(context.cullingResults, context.camera, InfinityPassIDs.RasterForwardPass,
                new RenderQueueRange(0, 2999), SortingCriteria.OptimizeStateChanges, PerObjectData.Lightmaps | PerObjectData.LightProbe | PerObjectData.OcclusionProbe | PerObjectData.ShadowMask | PerObjectData.LightProbeProxyVolume | PerObjectData.OcclusionProbeProxyVolume, m_Settings.enableInstanceBatch));

            bool hasSideband = context.sideband;

            {
                RGRasterPassHandle<ForwardPassData> passHandle = m_RGBuilder.AddRasterPass<ForwardPassData>(ProfilingSampler.Get(CustomSamplerId.RasterForward));
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(lightingTextureHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                if (hasSideband)
                {
                    passHandle.SetColorAttachment(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.SidebandBuffer), 1, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                }
                passHandle.SetDepthStencilAttachment(depthTextureHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);

                ref ForwardPassData passData = ref passHandle.GetPassData();
                {
                    passData.hasSideband = hasSideband;
                    passData.meshDrawListHandle = passHandle.UseMeshDrawList(forwardMeshDrawListHandle);
                    passData.rendererListHandle = passHandle.UseRendererList(forwardRendererListHandle);
                    SurfaceLightingInputs lighting = SurfaceLightingInputs.Query(m_RGBuilder, context, ESurfaceLightingConsumer.Forward);
                    lighting.globalIllumination = GlobalIlluminationInputs.Query(m_RGBuilder, m_GlobalIllumination);
                    lighting.Read(passHandle);
                    passData.lighting = lighting;
                    passData.bindDBuffer = context.features.IsProduced(EFrameFeature.DBuffer);
                    if (passData.bindDBuffer)
                    {
                        passData.dBufferAHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DBufferA));
                        passData.dBufferBHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DBufferB));
                        passData.dBufferCHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DBufferC));
                    }
                    ClusteredDecalInputs clusteredDecals = ClusteredDecalInputs.Query(m_RGBuilder, context);
                    clusteredDecals.Read(passHandle);
                    passData.clusteredDecals = clusteredDecals;
                }

                //Execute Phase
                passHandle.SetExecuteFunc((in ForwardPassData passData, in RGRasterEncoder cmdEncoder) =>
                {
                    passData.Bind(cmdEncoder);
                    cmdEncoder.SubmitMeshDrawList(passData.meshDrawListHandle);
                    cmdEncoder.DrawRendererList(passData.rendererListHandle);
                });
            }
        }
    }
}
