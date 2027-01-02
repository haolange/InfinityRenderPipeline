using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;
using UnityEngine.Experimental.Rendering;

using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class TranslucentPassUtilityData
    {
        internal static readonly int HalfDepthID = Shader.PropertyToID("_TranslucentHalfDepth");
        internal static readonly int HalfColorID = Shader.PropertyToID("_TranslucentHalfColor");
        internal static readonly int PixelScaleID = Shader.PropertyToID("_TranslucentPixelScale");
        internal static readonly GlobalKeyword ReactiveKeyword = GlobalKeyword.Create("INFINITY_WRITE_REACTIVE_MASK");
        internal static readonly string DepthTextureName = "TranslucentDepthTexture";
        internal static readonly GlobalKeyword VolumetricFogKeyword = GlobalKeyword.Create("_VOLUMETRIC_FOG");
        internal static readonly GlobalKeyword AerialKeyword = GlobalKeyword.Create("_AERIAL_PERSPECTIVE");
        internal static readonly GlobalKeyword RefractionKeyword = GlobalKeyword.Create("_REFRACTION_PYRAMID");
    }

    internal sealed class TranslucentPass
    {
        private readonly InfinityRenderPipelineResources m_Resources;
        private readonly RGBuilder m_RGBuilder;
        private readonly GlobalIlluminationModule m_GlobalIllumination;
        private readonly InfinityRenderPipelineAsset.Settings m_Settings;
        private readonly MeshPassId m_TranslucentDepthMeshPass, m_TranslucentT0MeshPass, m_TranslucentT1MeshPass, m_TranslucentT2MeshPass;

        internal TranslucentPass(RGBuilder graph, InfinityRenderPipelineResources resources, in InfinityRenderPipelineAsset.Settings settings, MeshPassId translucentDepthMeshPass,
            MeshPassId translucentT0MeshPass, MeshPassId translucentT1MeshPass, MeshPassId translucentT2MeshPass, GlobalIlluminationModule globalIllumination)
        {
            m_GlobalIllumination = globalIllumination;
            m_Resources = resources;
            m_RGBuilder = graph;
            m_Settings = settings;
            m_TranslucentDepthMeshPass = translucentDepthMeshPass;
            m_TranslucentT0MeshPass = translucentT0MeshPass;
            m_TranslucentT1MeshPass = translucentT1MeshPass;
            m_TranslucentT2MeshPass = translucentT2MeshPass;
        }

        private struct TranslucentDepthPassData
        {
            public RGMeshDrawListHandle meshDrawListHandle;
            public RGRendererListHandle rendererListHandle;
        }

        private struct TranslucentColorPassData
        {
            public RGMeshDrawListHandle meshDrawListHandle;
            public RGRendererListHandle rendererListHandle;
            public bool halfResolution;
            public RGTextureHandle sceneDepthHandle;
            public bool writeReactive;
            public bool bindFog;
            public bool bindAerial;
            public bool bindPyramid;
            public float fogMaxDistance;
            public float aerialDistance;
            public RGTextureHandle volumetricFogHandle;
            public RGTextureHandle volumetricFogTransmittanceHandle;
            public RGTextureHandle aerialLutHandle;
            public RGTextureHandle aerialTransmittanceHandle;
            public RGTextureHandle colorPyramidHandle;
            public RGTextureHandle translucentDepthHandle;
            public SurfaceLightingInputs lighting;
        }

        internal void RasterTranslucentDepth(in ViewContext context, in RGMeshViewHandle viewHandle)
        {
            RGMeshDrawListHandle depthMeshDrawListHandle = m_RGBuilder.CreateMeshDrawList(viewHandle, m_TranslucentDepthMeshPass);
            TextureDescriptor translucentDepthDsc = new TextureDescriptor(context.dimensions.internalSize.x, context.dimensions.internalSize.y, ETextureSizingDomain.Internal);
            {
                translucentDepthDsc.name = TranslucentPassUtilityData.DepthTextureName;
                translucentDepthDsc.dimension = TextureDimension.Tex2D;
                translucentDepthDsc.depthStencilFormat = GraphicsFormat.D32_SFloat;
            }
            RGTextureHandle translucentDepthTextureHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.TranslucentDepthBuffer, translucentDepthDsc);

            RGRendererListHandle depthRendererListHandle = m_RGBuilder.CreateRendererList(CameraRendererLists.Create(context.cullingResults, context.camera, InfinityPassIDs.RasterTranslucentDepthPass,
                new RenderQueueRange(InfinityMeshPasses.TranslucentQueueMin, InfinityMeshPasses.TranslucentQueueMax), SortingCriteria.QuantizedFrontToBack, PerObjectData.None, m_Settings.enableInstanceBatch));

            {
                RGRasterPassHandle<TranslucentDepthPassData> passHandle = m_RGBuilder.AddRasterPass<TranslucentDepthPassData>(PipelineProfiles.Get(CustomSamplerId.RasterTranslucentDepth));
                passHandle.EnablePassCulling(false);
                passHandle.SetDepthStencilAttachment(translucentDepthTextureHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);

                ref TranslucentDepthPassData passData = ref passHandle.GetPassData();
                passData.meshDrawListHandle = passHandle.UseMeshDrawList(depthMeshDrawListHandle);
                passData.rendererListHandle = passHandle.UseRendererList(depthRendererListHandle);

                passHandle.SetExecuteFunc((in TranslucentDepthPassData passData, in RGRasterEncoder cmdEncoder) =>
                {
                    cmdEncoder.SubmitMeshDrawList(passData.meshDrawListHandle);
                    cmdEncoder.DrawRendererList(passData.rendererListHandle);
                });
            }
        }

        // These attachments belong to this camera recording. Reusing color introduces the WAR edge
        // from T0 resolve to T2 clear and prevents the scheduler from keeping two half colors alive.
        private RGTextureHandle m_HalfDepthHandle;
        private RGTextureHandle m_HalfColorHandle;
        private readonly HalfResolutionLists m_HalfResolutionLists = new HalfResolutionLists();

        internal void Prepare(in ViewContext context)
        {
            m_HalfDepthHandle = default;
            m_HalfColorHandle = default;
            m_HalfResolutionLists.Prepare(context, m_Settings.enableInstanceBatch);
        }

        internal void RasterTranslucentT0(in ViewContext context, in RGMeshViewHandle viewHandle)
        {
            RenderColor(context, viewHandle, m_TranslucentT0MeshPass, InfinityPassIDs.RasterTranslucentT0Pass, CustomSamplerId.RasterTranslucentT0, bindFog: true, bindPyramid: false);
            RenderLowResolutionGroup(context, viewHandle, InfinityPassIDs.RasterTranslucentT0Pass, bindFog: true);
        }

        internal void RasterTranslucentT1(in ViewContext context, in RGMeshViewHandle viewHandle)
        {
            RenderColor(context, viewHandle, m_TranslucentT1MeshPass, InfinityPassIDs.RasterTranslucentT1Pass, CustomSamplerId.RasterTranslucentT1, bindFog: false, bindPyramid: true);
        }

        internal void RasterTranslucentT2(in ViewContext context, in RGMeshViewHandle viewHandle)
        {
            RenderColor(context, viewHandle, m_TranslucentT2MeshPass, InfinityPassIDs.RasterTranslucentT2Pass, CustomSamplerId.RasterTranslucentT2, bindFog: false, bindPyramid: false);
            RenderLowResolutionGroup(context, viewHandle, InfinityPassIDs.RasterTranslucentT2Pass, bindFog: false);
        }

        internal const PerObjectData LightingData = PerObjectData.Lightmaps | PerObjectData.LightProbe | PerObjectData.ShadowMask
            | PerObjectData.OcclusionProbe | PerObjectData.LightProbeProxyVolume | PerObjectData.OcclusionProbeProxyVolume;

        private void RenderLowResolutionGroup(in ViewContext context, in RGMeshViewHandle viewHandle, ShaderTagId lightMode, bool bindFog)
        {
            MeshPassId lowPass = bindFog ? InfinityMeshPasses.TranslucentHalfT0 : InfinityMeshPasses.TranslucentHalfT2;
            RendererList native = m_HalfResolutionLists.Get(context, bindFog);
            if (!native.isValid && context.meshes.GetPassCache(lowPass).memberEntityCount == 0)
                return;

            bool half = context.frameSettings.IsEnabled(EFrameSetting.HalfResolutionTransparency);
            if (half && !m_HalfDepthHandle.IsValid())
            {
                var size = context.dimensions.internalSize;
                int width = (size.x + 1) / 2;
                int height = (size.y + 1) / 2;
                var descriptor = new TextureDescriptor(width, height, ETextureSizingDomain.Internal, 2)
                {
                    name = "TranslucentHalfDepth",
                    dimension = TextureDimension.Tex2D,
                    depthStencilFormat = GraphicsFormat.D16_UNorm,
                    colorFormat = GraphicsFormat.None
                };
                m_HalfDepthHandle = m_RGBuilder.CreateTexture(descriptor);
                RecordReconstruction(context, m_HalfDepthHandle, default, CustomSamplerId.RasterTranslucentHalfDepth);
                descriptor.name = "TranslucentHalfColor";
                descriptor.depthStencilFormat = GraphicsFormat.None;
                descriptor.colorFormat = GraphicsFormat.R16G16B16A16_SFloat;
                descriptor.clearColor = Color.clear;
                m_HalfColorHandle = m_RGBuilder.CreateTexture(descriptor);
            }
            RenderColor(context, viewHandle, lowPass, lightMode,
                half ? (bindFog ? CustomSamplerId.RasterTranslucentHalfT0 : CustomSamplerId.RasterTranslucentHalfT2)
                     : (bindFog ? CustomSamplerId.RasterTranslucentT0 : CustomSamplerId.RasterTranslucentT2), bindFog, false,
                native.isValid ? m_RGBuilder.ImportRendererList(native) : default, m_HalfColorHandle, m_HalfDepthHandle);
            if (half)
                RecordReconstruction(context, m_HalfDepthHandle, m_HalfColorHandle, bindFog ? CustomSamplerId.RasterTranslucentResolveT0 : CustomSamplerId.RasterTranslucentResolveT2);
        }

        private struct ReconstructionData
        {
            internal RGTextureHandle depthHandle, halfDepthHandle, colorHandle;
            internal int pass;
            internal bool reactive;
        }

        private void RecordReconstruction(in ViewContext context, RGTextureHandle halfDepthHandle, RGTextureHandle colorHandle, CustomSamplerId id)
        {
            var pass = m_RGBuilder.AddRasterPass<ReconstructionData>(PipelineProfiles.Get(id));
            ref var data = ref pass.GetPassData();
            data = default;
            data.depthHandle = pass.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer));
            data.reactive = colorHandle.IsValid() && context.temporalRequirements.requiresReactiveMask;
            if (colorHandle.IsValid())
            {
                data.pass = m_Resources.blitPasses.translucentResolve;
                data.halfDepthHandle = pass.ReadTexture(halfDepthHandle);
                data.colorHandle = pass.ReadTexture(colorHandle);
                pass.SetColorAttachment(m_RGBuilder.scoper.QueryTexture(context.sceneColor.fogged), 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                if (data.reactive)
                {
                    pass.SetColorAttachment(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.ReactiveMaskBuffer), 1, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    pass.SetDepthStencilAttachment(data.depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                }
            }
            else
            {
                data.pass = m_Resources.blitPasses.translucentHalfDepth;
                pass.SetDepthStencilAttachment(halfDepthHandle, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store, EDepthAccess.Write);
            }
            pass.SetExecuteFunc((in ReconstructionData input, in RGRasterEncoder commands) =>
            {
                commands.SetGlobalTexture(PassShaderIDs.InfinitySourceDepth, input.depthHandle);
                if (input.colorHandle.IsValid())
                {
                    commands.SetKeyword(TranslucentPassUtilityData.ReactiveKeyword, input.reactive);
                    commands.SetGlobalTexture(TranslucentPassUtilityData.HalfDepthID, input.halfDepthHandle);
                    commands.SetGlobalTexture(TranslucentPassUtilityData.HalfColorID, input.colorHandle);
                }
                commands.DrawProcedural(Matrix4x4.identity, GraphicsUtility.BlitMaterial, input.pass, MeshTopology.Triangles, 3);
            });
        }

        private void RenderColor(in ViewContext context, in RGMeshViewHandle viewHandle, MeshPassId meshPass, ShaderTagId lightMode,
            CustomSamplerId samplerId, bool bindFog, bool bindPyramid, RGRendererListHandle preparedHandle = default, RGTextureHandle colorHandle = default, RGTextureHandle depthHandle = default)
        {
            bool half = colorHandle.IsValid();
            RGMeshDrawListHandle meshDrawListHandle = m_RGBuilder.CreateMeshDrawList(viewHandle, meshPass);
            RGTextureHandle sceneColorHandle = m_RGBuilder.scoper.QueryTexture(context.sceneColor.fogged);
            RGTextureHandle depthTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer);
            bool writeReactive = !half && context.temporalRequirements.requiresReactiveMask;
            bool initializeReactive = false;
            RGTextureHandle reactiveMaskHandle = default;
            if (writeReactive && !m_RGBuilder.scoper.TryQueryTexture(InfinityShaderIDs.ReactiveMaskBuffer, out reactiveMaskHandle))
            {
                var size = context.dimensions.internalSize;
                var descriptor = new TextureDescriptor(size.x, size.y, ETextureSizingDomain.Internal)
                {
                    name = "ReactiveMask", colorFormat = GraphicsFormat.R8_UNorm,
                    depthStencilFormat = GraphicsFormat.None, dimension = TextureDimension.Tex2D,
                    clearColor = Color.clear, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
                };
                reactiveMaskHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.ReactiveMaskBuffer, descriptor);
                initializeReactive = true;
            }
            bool writeMotion = !half && context.features.ShouldRecord(EFrameFeature.Motion);
            RGTextureHandle motionTextureHandle = writeMotion ? m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.MotionBuffer) : default;

            bool hasFog = bindFog && context.features.ShouldRecord(EFrameFeature.VolumetricFog);
            bool hasAerial = bindFog && context.policy.physicalAtmosphere;
            bool hasPyramid = bindPyramid && context.features.ShouldRecord(EFrameFeature.ColorPyramid);
            RGTextureHandle volumetricFogHandle = hasFog ? m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.VolumetricFogBuffer) : default;
            RGTextureHandle volumetricFogTransmittanceHandle = hasFog ? m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.VolumetricFogTransmittanceBuffer) : default;
            RGTextureHandle aerialLutHandle = hasAerial ? m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.AtmosphereAerialPerspectiveLUT) : default;
            RGTextureHandle aerialTransmittanceHandle = hasAerial ? m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.AtmosphereAerialTransmittance) : default;
            RGTextureHandle colorPyramidHandle = hasPyramid ? m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.ColorPyramidBuffer) : default;
            // RasterTranslucentDepth runs before every translucent color pass and always registers its target.
            RGTextureHandle translucentDepthHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.TranslucentDepthBuffer);

            float fogMaxDistance = context.volumes.volumetricFog.MaxDistance.value;
            float aerialDistance = context.atmosphere.aerialPerspectiveDistance;

            // Lit translucent surfaces read the renderer's baked lighting like forward opaque ones.
            RGRendererListHandle rendererListHandle = preparedHandle;
            if (meshPass.index == m_TranslucentT0MeshPass.index || meshPass.index == m_TranslucentT1MeshPass.index || meshPass.index == m_TranslucentT2MeshPass.index)
            {
                PerObjectData perObjectData = LightingData;
                if (writeMotion)
                    perObjectData |= PerObjectData.MotionVectors;
                var parameters = samplerId == CustomSamplerId.RasterTranslucentT2
                    ? CameraRendererLists.CreateWithUnlit(context.cullingResults, context.camera, lightMode, InfinityRenderQueue.k_RenderQueue_AllTransparent,
                        SortingCriteria.CommonTransparent, perObjectData, m_Settings.enableInstanceBatch)
                    : CameraRendererLists.Create(context.cullingResults, context.camera, lightMode, InfinityRenderQueue.k_RenderQueue_AllTransparent,
                        SortingCriteria.CommonTransparent, perObjectData, m_Settings.enableInstanceBatch);
                rendererListHandle = m_RGBuilder.CreateRendererList(parameters);
            }
            {
                RGRasterPassHandle<TranslucentColorPassData> passHandle = m_RGBuilder.AddRasterPass<TranslucentColorPassData>(PipelineProfiles.Get(samplerId));
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(half ? colorHandle : sceneColorHandle, 0, half ? RenderBufferLoadAction.Clear : RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                if (writeReactive)
                    passHandle.SetColorAttachment(reactiveMaskHandle, 1, initializeReactive ? RenderBufferLoadAction.Clear : RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                if (writeMotion)
                    passHandle.SetColorAttachment(motionTextureHandle, writeReactive ? 2 : 1, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                passHandle.SetDepthStencilAttachment(half ? depthHandle : depthTextureHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);

                ref TranslucentColorPassData passData = ref passHandle.GetPassData();
                passData.meshDrawListHandle = passHandle.UseMeshDrawList(meshDrawListHandle);
                passData.halfResolution = half;
                passData.sceneDepthHandle = passHandle.ReadTexture(depthTextureHandle);
                passData.rendererListHandle = rendererListHandle.IsValid ? passHandle.UseRendererList(rendererListHandle) : default;
                passData.writeReactive = writeReactive;
                passData.bindFog = hasFog;
                passData.bindAerial = hasAerial;
                passData.bindPyramid = hasPyramid;
                passData.fogMaxDistance = fogMaxDistance;
                passData.aerialDistance = aerialDistance;
                if (hasFog)
                {
                    passData.volumetricFogHandle = passHandle.ReadTexture(volumetricFogHandle);
                    passData.volumetricFogTransmittanceHandle = passHandle.ReadTexture(volumetricFogTransmittanceHandle);
                }
                if (hasAerial)
                {
                    passData.aerialLutHandle = passHandle.ReadTexture(aerialLutHandle);
                    passData.aerialTransmittanceHandle = passHandle.ReadTexture(aerialTransmittanceHandle);
                }
                if (hasPyramid)
                {
                    passData.colorPyramidHandle = passHandle.ReadTexture(colorPyramidHandle);
                }
                passData.translucentDepthHandle = passHandle.ReadTexture(translucentDepthHandle);
                SurfaceLightingInputs lighting = SurfaceLightingInputs.Query(m_RGBuilder, context, ESurfaceLightingConsumer.Translucent, m_GlobalIllumination);
                lighting.Read(passHandle);
                passData.lighting = lighting;

                passHandle.SetExecuteFunc((in TranslucentColorPassData passData, in RGRasterEncoder cmdEncoder) =>
                {
                    cmdEncoder.SetGlobalTexture(InfinityShaderIDs.DepthBuffer, passData.sceneDepthHandle);
                    cmdEncoder.SetGlobalFloat(TranslucentPassUtilityData.PixelScaleID, passData.halfResolution ? 2 : 1);
                    cmdEncoder.SetKeyword(TranslucentPassUtilityData.ReactiveKeyword, passData.writeReactive);
                    cmdEncoder.SetKeyword(TranslucentPassUtilityData.VolumetricFogKeyword, passData.bindFog);
                    cmdEncoder.SetKeyword(TranslucentPassUtilityData.AerialKeyword, passData.bindAerial);
                    cmdEncoder.SetKeyword(TranslucentPassUtilityData.RefractionKeyword, passData.bindPyramid);
                    cmdEncoder.SetGlobalFloat(PassShaderIDs.VolFog_MaxDistance, passData.fogMaxDistance);
                    cmdEncoder.SetGlobalFloat(PassShaderIDs.VolFog_AerialDistance, passData.aerialDistance);
                    if (passData.bindFog)
                    {
                        cmdEncoder.SetGlobalTexture(InfinityShaderIDs.VolumetricFogBuffer, passData.volumetricFogHandle);
                        cmdEncoder.SetGlobalTexture(InfinityShaderIDs.VolumetricFogTransmittanceBuffer, passData.volumetricFogTransmittanceHandle);
                    }
                    if (passData.bindAerial)
                    {
                        cmdEncoder.SetGlobalTexture(InfinityShaderIDs.AtmosphereAerialPerspectiveLUT, passData.aerialLutHandle);
                        cmdEncoder.SetGlobalTexture(InfinityShaderIDs.AtmosphereAerialTransmittance, passData.aerialTransmittanceHandle);
                    }
                    if (passData.bindPyramid)
                    {
                        cmdEncoder.SetGlobalTexture(InfinityShaderIDs.ColorPyramidBuffer, passData.colorPyramidHandle);
                    }
                    cmdEncoder.SetGlobalTexture(InfinityShaderIDs.TranslucentDepthBuffer, passData.translucentDepthHandle);
                    passData.lighting.BindGlobal(cmdEncoder);
                    cmdEncoder.SubmitMeshDrawList(passData.meshDrawListHandle);
                    if (passData.rendererListHandle.IsValid)
                        cmdEncoder.DrawRendererList(passData.rendererListHandle);
                    if (passData.halfResolution)
                        cmdEncoder.SetGlobalFloat(TranslucentPassUtilityData.PixelScaleID, 1);
                });
            }
        }
    }
}
