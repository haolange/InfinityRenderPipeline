using UnityEngine;
using Unity.Mathematics;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Core;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class AtmosphericSkyFogPassUtilityData
    {
        internal static readonly int SRV_SunBufferID = Shader.PropertyToID("SRV_SunBuffer");
        internal static readonly int SRV_AtmosphereGGXPrefilterID = Shader.PropertyToID("SRV_AtmosphereGGXPrefilter");
    }

    internal sealed class AtmosphericSkyFogPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;

        internal AtmosphericSkyFogPass(RGBuilder graph, InfinityRenderPipelineResources resources)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
        }

        private struct AtmosphericSkyFogPassData
        {
            public RGConstantsHandle parametersHandle;
            public int2 resolution;
            public ComputeKernel compositeKernel;
            public ComputeShader atmosphericLUTShader;
            public RGTextureHandle lightingTextureHandle;
            public RGTextureHandle depthTextureHandle;
            public RGTextureHandle skyViewLUTHandle;
            public RGTextureHandle aerialPerspectiveLUTHandle;
            public RGTextureHandle aerialTransmittanceHandle;
            public RGTextureHandle atmosphereCubemapHandle;
            public RGTextureHandle ggxPrefilterHandle;
            public RGBufferHandle sunBufferHandle;
        }

        internal void ComputeAtmosphericSkyAndFog(in ViewContext context)
        {
            RGTextureHandle lightingTextureHandle = m_RGBuilder.scoper.QueryTexture(context.sceneColor.opaque);
            RGTextureHandle depthTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer);
            AtmosphereParameter parameter = context.atmosphere;
            int2 resolution = new int2(context.dimensions.internalSize.x, context.dimensions.internalSize.y);

            if (!context.policy.physicalAtmosphere)
            {
                RGTextureHandle ggxPrefilterHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.AtmosphereGGXPrefilter);
                RGComputePassHandle<AtmosphericSkyFogPassData> passHandle = m_RGBuilder.AddComputePass<AtmosphericSkyFogPassData>(ProfilingSampler.Get(CustomSamplerId.ComputeAtmosphericSkyAndFog));
                ref AtmosphericSkyFogPassData passData = ref passHandle.GetPassData();
                passData.parametersHandle = passHandle.WriteConstants(AtmosphericLUTPass.CreateAtmosphereConstants(parameter, Vector4.zero, Vector4.zero));
                passData.resolution = resolution;
                passData.compositeKernel = m_Resources.kernels.previewSkyComposite;
                passData.atmosphericLUTShader = m_Resources.shaders.atmosphericLUTShader;
                passData.lightingTextureHandle = passHandle.ReadTexture(lightingTextureHandle);
                passHandle.WriteTexture(lightingTextureHandle);
                passData.depthTextureHandle = passHandle.ReadTexture(depthTextureHandle);
                passData.ggxPrefilterHandle = passHandle.ReadTexture(ggxPrefilterHandle);
                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in AtmosphericSkyFogPassData passData, in RGComputeEncoder cmdEncoder) =>
                {
                    cmdEncoder.SetComputeConstantBufferParam(passData.atmosphericLUTShader, AtmosphericLUTPassUtilityData.CBV_AtmosphereParametersID, passData.parametersHandle);
                    cmdEncoder.SetComputeTextureParam(passData.atmosphericLUTShader, passData.compositeKernel.index, PassShaderIDs.SRV_DepthTexture, passData.depthTextureHandle);
                    cmdEncoder.SetComputeTextureParam(passData.atmosphericLUTShader, passData.compositeKernel.index, AtmosphericSkyFogPassUtilityData.SRV_AtmosphereGGXPrefilterID, passData.ggxPrefilterHandle);
                    cmdEncoder.SetComputeTextureParam(passData.atmosphericLUTShader, passData.compositeKernel.index, PassShaderIDs.UAV_LightingTexture, passData.lightingTextureHandle);
                    cmdEncoder.DispatchCompute(passData.atmosphericLUTShader, passData.compositeKernel.index, passData.compositeKernel.GroupsX(passData.resolution.x), passData.compositeKernel.GroupsY(passData.resolution.y), 1);
                });
                return;
            }

            RGTextureHandle skyViewLUTHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.AtmosphereSkyViewLUT);
            RGTextureHandle aerialPerspectiveLUTHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.AtmosphereAerialPerspectiveLUT);
            RGTextureHandle aerialTransmittanceHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.AtmosphereAerialTransmittance);
            RGTextureHandle atmosphereCubemapHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.AtmosphereCubemap);
            RGBufferHandle sunBufferHandle = m_RGBuilder.scoper.QueryBuffer(InfinityShaderIDs.AtmosphereSunBuffer);

            LightContext.ResolveSun(context.lights, out Vector4 sunDirection, out Vector4 sunIlluminance);
            SkyLightState skyLight = context.skyLight;

            {
                RGComputePassHandle<AtmosphericSkyFogPassData> passHandle = m_RGBuilder.AddComputePass<AtmosphericSkyFogPassData>(ProfilingSampler.Get(CustomSamplerId.ComputeAtmosphericSkyAndFog));
                ref AtmosphericSkyFogPassData passData = ref passHandle.GetPassData();
                AtmosphereConstants constants = AtmosphericLUTPass.CreateAtmosphereConstants(parameter, sunDirection, sunIlluminance);
                constants.skyBackgroundMode = skyLight.usesCubemapBackground ? 1 : 0;
                constants.enableAerialPerspective = skyLight.enableAerialPerspective ? 1 : 0;
                Color backgroundScale = skyLight.ResolveBackgroundScale();
                constants.skyBackgroundTint = new Vector4(backgroundScale.r, backgroundScale.g, backgroundScale.b, 1.0f);
                passData.parametersHandle = passHandle.WriteConstants(constants);
                passData.resolution = resolution;
                passData.compositeKernel = m_Resources.kernels.atmosphereComposite;
                passData.atmosphericLUTShader = m_Resources.shaders.atmosphericLUTShader;
                passData.lightingTextureHandle = passHandle.ReadTexture(lightingTextureHandle);
                passHandle.WriteTexture(lightingTextureHandle);
                passData.depthTextureHandle = passHandle.ReadTexture(depthTextureHandle);
                passData.skyViewLUTHandle = passHandle.ReadTexture(skyViewLUTHandle);
                passData.aerialPerspectiveLUTHandle = passHandle.ReadTexture(aerialPerspectiveLUTHandle);
                passData.aerialTransmittanceHandle = passHandle.ReadTexture(aerialTransmittanceHandle);
                passData.atmosphereCubemapHandle = passHandle.ReadTexture(atmosphereCubemapHandle);
                passData.sunBufferHandle = passHandle.ReadBuffer(sunBufferHandle);

                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in AtmosphericSkyFogPassData passData, in RGComputeEncoder cmdEncoder) =>
                {
                    cmdEncoder.SetComputeConstantBufferParam(passData.atmosphericLUTShader, AtmosphericLUTPassUtilityData.CBV_AtmosphereParametersID, passData.parametersHandle);
                    cmdEncoder.SetComputeTextureParam(passData.atmosphericLUTShader, passData.compositeKernel.index, PassShaderIDs.SRV_SkyViewLUT, passData.skyViewLUTHandle);
                    cmdEncoder.SetComputeTextureParam(passData.atmosphericLUTShader, passData.compositeKernel.index, PassShaderIDs.SRV_AerialPerspectiveLUT, passData.aerialPerspectiveLUTHandle);
                    cmdEncoder.SetComputeTextureParam(passData.atmosphericLUTShader, passData.compositeKernel.index, PassShaderIDs.SRV_AerialTransmittance, passData.aerialTransmittanceHandle);
                    cmdEncoder.SetComputeTextureParam(passData.atmosphericLUTShader, passData.compositeKernel.index, AtmosphericLUTPassUtilityData.SRV_AtmosphereCubemapID, passData.atmosphereCubemapHandle);
                    cmdEncoder.SetComputeTextureParam(passData.atmosphericLUTShader, passData.compositeKernel.index, PassShaderIDs.SRV_DepthTexture, passData.depthTextureHandle);
                    cmdEncoder.SetComputeBufferParam(passData.atmosphericLUTShader, passData.compositeKernel.index, AtmosphericSkyFogPassUtilityData.SRV_SunBufferID, passData.sunBufferHandle);
                    cmdEncoder.SetComputeTextureParam(passData.atmosphericLUTShader, passData.compositeKernel.index, PassShaderIDs.UAV_LightingTexture, passData.lightingTextureHandle);
                    cmdEncoder.DispatchCompute(passData.atmosphericLUTShader, passData.compositeKernel.index, passData.compositeKernel.GroupsX(passData.resolution.x), passData.compositeKernel.GroupsY(passData.resolution.y), 1);
                });
            }
        }
    }
}
