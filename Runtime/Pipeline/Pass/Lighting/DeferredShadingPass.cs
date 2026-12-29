using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline
{
    // GPU-RECORD: CBV_DeferredShadingParameters Shaders/Pass/Lighting/DeferredShading.shader
    [StructLayout(LayoutKind.Sequential)]
    internal struct DeferredShadingParameters
    {
        public Vector4 resolution;
        public int hasRenderingLayers;
        public int padding0;
        public int padding1;
        public int padding2;
    }

    internal static class DeferredShadingPassUtilityData
    {
        internal static readonly int CBV_DeferredShadingParametersID = Shader.PropertyToID("CBV_DeferredShadingParameters");
    }

    // Shades every deferred pixel with the Surface model (Shaders/Pass/Lighting/DeferredShading.shader): direct light,
    // environment specular and SSGI onto the indirect diffuse the geometry draw stored. Blend One SrcAlpha scales that
    // indirect term by occlusion and by one minus the SSGI confidence. The stencil test admits only pixels with the
    // deferred bit; pixels without it keep the indirect color. Emission is the next pass.
    internal sealed class DeferredShadingPass
    {

        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;
        private readonly InfinityRenderPipelineAsset.Settings m_Settings;
        private readonly Material m_Material;
        private readonly GlobalIlluminationModule m_GlobalIllumination;

        internal DeferredShadingPass(RGBuilder graph, InfinityRenderPipelineResources resources,
            in InfinityRenderPipelineAsset.Settings settings, GlobalIlluminationModule globalIllumination)
        {
            m_GlobalIllumination = globalIllumination;
            m_RGBuilder = graph;
            m_Resources = resources;
            m_Settings = settings;
            Shader shader = resources.shaders.deferredShadingShader;
            if (shader == null)
            {
                throw new InvalidOperationException("The deferred shading shader is not assigned.");
            }
            m_Material = CoreUtils.CreateEngineMaterial(shader);
        }

        private struct DeferredShadingPassData
        {
            public RGConstantsHandle parametersHandle;
            public SurfaceLightingInputs lighting;
            public bool hasSideband;
            public RGTextureHandle sidebandHandle;
            public RGTextureHandle gBufferAHandle;
            public RGTextureHandle gBufferBHandle;
            public RGTextureHandle depthTextureHandle;
            public Material material;
        }

        public void Dispose()
        {
            CoreUtils.Destroy(m_Material);
        }

        internal void RasterDeferredShading(in ViewContext context)
        {
            context.features.ThrowIfCannotProduce(EFrameFeature.DeferredShading);

            int width = context.dimensions.internalSize.x;
            int height = context.dimensions.internalSize.y;
            bool hasSideband = context.sideband;

            RGRasterPassHandle<DeferredShadingPassData> passHandle = m_RGBuilder.AddRasterPass<DeferredShadingPassData>(ProfilingSampler.Get(CustomSamplerId.RasterDeferredShading));
            ref DeferredShadingPassData passData = ref passHandle.GetPassData();
            passData.material = m_Material;
            passData.parametersHandle = passHandle.WriteConstants(new DeferredShadingParameters
            {
                resolution = new Vector4(width, height, 1.0f / width, 1.0f / height),
                hasRenderingLayers = m_Settings.config.enableRenderingLayers ? 1 : 0
            });

            // Scene Color is the blend destination. The stencil test reads the depth attachment; the shader samples that depth.
            RGTextureHandle lightingTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.LightingBuffer);
            passHandle.SetColorAttachment(lightingTextureHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
            RGTextureHandle depthTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer);
            passHandle.SetDepthStencilAttachment(depthTextureHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
            passData.depthTextureHandle = passHandle.ReadTexture(depthTextureHandle);
            passData.hasSideband = hasSideband;
            if (hasSideband)
            {
                passData.sidebandHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.SidebandBuffer));
            }
            passData.gBufferAHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.GBufferA));
            passData.gBufferBHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.GBufferB));
            SurfaceLightingInputs lighting = SurfaceLightingInputs.Query(m_RGBuilder, context, ESurfaceLightingConsumer.Deferred, m_GlobalIllumination);
            lighting.Read(passHandle);
            passData.lighting = lighting;

            passHandle.SetExecuteFunc((in DeferredShadingPassData passData, in RGRasterEncoder cmdEncoder) =>
            {
                cmdEncoder.SetKeyword(GBufferPassUtilityData.SidebandKeyword, passData.hasSideband);
                if (passData.hasSideband)
                {
                    cmdEncoder.SetGlobalTexture(PassShaderIDs.SRV_Sideband, passData.sidebandHandle);
                }
                cmdEncoder.SetGlobalConstantBuffer(DeferredShadingPassUtilityData.CBV_DeferredShadingParametersID, passData.parametersHandle);
                cmdEncoder.SetGlobalTexture(PassShaderIDs.SRV_GBufferTextureA, passData.gBufferAHandle);
                cmdEncoder.SetGlobalTexture(PassShaderIDs.SRV_GBufferTextureB, passData.gBufferBHandle);
                cmdEncoder.SetGlobalTexture(PassShaderIDs.SRV_DepthTexture, passData.depthTextureHandle);
                passData.lighting.BindGlobal(cmdEncoder);
                cmdEncoder.DrawProcedural(Matrix4x4.identity, passData.material, 0, MeshTopology.Triangles, 3);
            });

            context.features.MarkProduced(EFrameFeature.DeferredShading);
        }
    }
}
