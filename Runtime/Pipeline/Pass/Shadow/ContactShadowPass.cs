using System.Runtime.InteropServices;
using UnityEngine;
using InfinityTech.Core;
using Unity.Mathematics;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.Volume;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Rendering.Pipeline
{
    // GPU-RECORD: CBV_ContactShadowParameters Shaders/Pass/Shadow/Compute_ContactShadow.compute
    [StructLayout(LayoutKind.Sequential)]
    internal struct ContactShadowParameters
    {
        public Vector4 resolution;
        public Vector4 depthParams;
        public int numSteps;
        public int sunNumSteps;
        public int frameIndex;
        public float maxDistance;
        public float thickness;
        public float intensity;
        public float fadeDistance;
        public int padding0;
    }

    internal static class ContactShadowPassUtilityData
    {
        internal static readonly int CBV_ContactShadowParametersID = Shader.PropertyToID("CBV_ContactShadowParameters");
        internal static readonly string SunTextureName = "ContactShadowSun";
        internal static readonly string MaskTextureName = "ContactShadowMask";
        internal static readonly int UAV_ContactShadowSunID = Shader.PropertyToID("UAV_ContactShadowSun");
        internal static readonly int UAV_ContactShadowMaskID = Shader.PropertyToID("UAV_ContactShadowMask");
        // Consumers compile contact resources only in their enabled Deferred or Forward variant.
        internal static readonly int SRV_ContactShadowSunID = Shader.PropertyToID("SRV_ContactShadowSun");
        internal static readonly int SRV_ContactShadowMaskID = Shader.PropertyToID("SRV_ContactShadowMask");

        // x, y = m22, m23 of the GPU projection (linear view depth from device depth), z = 1 when orthographic.
        internal static Vector4 DepthParams(Camera camera)
        {
            Matrix4x4 projection = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true);
            return new Vector4(projection.m22, projection.m23, camera.orthographic ? 1 : 0, 0);
        }
    }

    internal sealed class ContactShadowPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;

        internal ContactShadowPass(RGBuilder graph, InfinityRenderPipelineResources resources)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
        }

        private struct ContactShadowPassData
        {
            public RGConstantsHandle parametersHandle;
            public int2 resolution;
            public LightLoopInputs lightLoop;
            public RGBufferHandle lightRecordBufferHandle;
            public ComputeKernel kernel;
            public RGTextureHandle depthTextureHandle;
            public RGTextureHandle sunTextureHandle;
            public RGTextureHandle maskTextureHandle;
            public bool writeSun;
            public bool writeMask;
            public LocalKeyword sunKeyword;
            public LocalKeyword maskKeyword;
        }

        // Requested in the content phase: the Volume is active and the sun or a local light has Contact Shadows on.
        internal void ComputeContactShadow(in ViewContext context)
        {
            if (!context.features.ShouldRecord(EFrameFeature.ContactShadow))
            {
                return;
            }
            context.features.ThrowIfCannotProduce(EFrameFeature.ContactShadow);
            ContactShadowSettings settings = context.volumes.contactShadow.Resolve();

            int width = context.dimensions.internalSize.x;
            int height = context.dimensions.internalSize.y;

            TextureDescriptor sunDsc = new TextureDescriptor(width, height, ETextureSizingDomain.Internal)
            {
                name = ContactShadowPassUtilityData.SunTextureName,
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R8_UNorm,
                depthStencilFormat = GraphicsFormat.None,
                enableRandomWrite = true
            };
            bool writeSun = context.lights.SunHasContactShadow;
            bool writeMask = context.lights.ContactLightCount > 0;
            RGTextureHandle sunTextureHandle = writeSun
                ? m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.ContactShadowBuffer, sunDsc)
                : default;
            TextureDescriptor maskDsc = sunDsc;
            maskDsc.name = ContactShadowPassUtilityData.MaskTextureName;
            maskDsc.colorFormat = GraphicsFormat.R32_UInt;
            RGTextureHandle maskTextureHandle = writeMask
                ? m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.ContactShadowMaskBuffer, maskDsc)
                : default;

            {
                RGComputePassHandle<ContactShadowPassData> passHandle = m_RGBuilder.AddComputePass<ContactShadowPassData>(PipelineProfiles.Get(CustomSamplerId.ComputeContactShadow));
                ref ContactShadowPassData passData = ref passHandle.GetPassData();
                passData.resolution = new int2(width, height);
                passData.parametersHandle = passHandle.WriteConstants(new ContactShadowParameters
                {
                    resolution = new Vector4(width, height, 1.0f / width, 1.0f / height),
                    depthParams = ContactShadowPassUtilityData.DepthParams(context.camera),
                    numSteps = settings.numSteps,
                    sunNumSteps = settings.sunNumSteps,
                    frameIndex = context.cameraUniform.rawFrameIndex,
                    maxDistance = settings.maxDistance,
                    thickness = settings.thickness,
                    intensity = settings.intensity,
                    fadeDistance = settings.fadeDistance
                });
                LightLoopInputs lightLoop = LightTileMaskPass.QueryLightLoop(m_RGBuilder, context, includeCookies: false);
                lightLoop.Read(passHandle);
                passData.lightLoop = lightLoop;
                passData.lightRecordBufferHandle = passHandle.ReadBuffer(m_RGBuilder.scoper.QueryBuffer(LightShaderIDs.LightRecordBuffer));
                passData.kernel = m_Resources.kernels.contactShadow;
                passData.depthTextureHandle = passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer));
                passData.writeSun = writeSun;
                passData.writeMask = writeMask;
                passData.sunKeyword = m_Resources.kernels.contactSun;
                passData.maskKeyword = m_Resources.kernels.contactMask;
                passData.sunTextureHandle = writeSun ? passHandle.WriteTexture(sunTextureHandle) : default;
                passData.maskTextureHandle = writeMask ? passHandle.WriteTexture(maskTextureHandle) : default;

                passHandle.EnablePassCulling(false);
                passHandle.EnableAsyncCompute(true);
                passHandle.SetExecuteFunc((in ContactShadowPassData passData, in RGComputeEncoder cmdEncoder) =>
                {
                    ComputeKernel kernel = passData.kernel;
                    ComputeShader shader = kernel.shader;
                    cmdEncoder.SetComputeConstantBufferParam(shader, ContactShadowPassUtilityData.CBV_ContactShadowParametersID, passData.parametersHandle);
                    passData.lightLoop.Bind(cmdEncoder, shader, kernel.index);
                    cmdEncoder.SetComputeBufferParam(shader, kernel.index, LightShaderIDs.LightRecordBuffer, passData.lightRecordBufferHandle);
                    cmdEncoder.SetComputeTextureParam(shader, kernel.index, PassShaderIDs.SRV_DepthTexture, passData.depthTextureHandle);
                    cmdEncoder.SetKeyword(shader, passData.sunKeyword, passData.writeSun);
                    cmdEncoder.SetKeyword(shader, passData.maskKeyword, passData.writeMask);
                    if (passData.writeSun)
                    {
                        cmdEncoder.SetComputeTextureParam(shader, kernel.index, ContactShadowPassUtilityData.UAV_ContactShadowSunID, passData.sunTextureHandle);
                    }
                    if (passData.writeMask)
                    {
                        cmdEncoder.SetComputeTextureParam(shader, kernel.index, ContactShadowPassUtilityData.UAV_ContactShadowMaskID, passData.maskTextureHandle);
                    }
                    cmdEncoder.DispatchCompute(shader, kernel.index, kernel.GroupsX(passData.resolution.x), kernel.GroupsY(passData.resolution.y), 1);
                });
            }

            context.features.MarkProduced(EFrameFeature.ContactShadow);
        }
    }
}
