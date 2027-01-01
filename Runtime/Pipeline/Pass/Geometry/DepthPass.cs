using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class DepthPassUtilityData
    {
        internal static readonly string TextureName = "DepthTexture";
    }

    internal sealed class DepthPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineAsset.Settings m_Settings;
        // The depth pass of the pipeline's mesh pass table.
        private readonly MeshPassId m_DepthMeshPass;

        internal DepthPass(RGBuilder graph, in InfinityRenderPipelineAsset.Settings settings, MeshPassId depthMeshPass)
        {
            m_RGBuilder = graph;
            m_Settings = settings;
            m_DepthMeshPass = depthMeshPass;
        }

        internal struct DepthPassData
        {
            public RGMeshDrawListHandle meshDrawListHandle;
            public RGRendererListHandle rendererListHandle;
        }

        // viewHandle is the mesh view the depth list draws: the main view, or with two-stage occlusion the history view.
        internal RGMeshDrawListHandle RasterDepth(in ViewContext context, in RGMeshViewHandle viewHandle)
        {
            context.features.ThrowIfCannotProduce(EFrameFeature.Depth);
            RGMeshDrawListHandle depthMeshDrawListHandle = m_RGBuilder.CreateMeshDrawList(viewHandle, m_DepthMeshPass);
            TextureDescriptor depthTextureDsc = TextureDescriptor.CreateDepthStencil(
                DepthPassUtilityData.TextureName,
                context.dimensions.internalSize.x,
                context.dimensions.internalSize.y,
                m_Settings.config.depthStencilFormat,
                ETextureSizingDomain.Internal);
            RGTextureHandle depthTextureHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.DepthBuffer, depthTextureDsc);
            RGRendererListHandle depthRendererListHandle = m_RGBuilder.CreateRendererList(CameraRendererLists.Create(context.cullingResults, context.camera, InfinityPassIDs.RasterDepthPass,
                new RenderQueueRange(0, 2999), SortingCriteria.QuantizedFrontToBack, PerObjectData.None, m_Settings.enableInstanceBatch));

            {
                RGRasterPassHandle<DepthPassData> passHandle = m_RGBuilder.AddRasterPass<DepthPassData>(PipelineProfiles.Get(CustomSamplerId.RasterDepth));
                passHandle.SetDepthStencilAttachment(depthTextureHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);

                ref DepthPassData passData = ref passHandle.GetPassData();
                passData.meshDrawListHandle = passHandle.UseMeshDrawList(depthMeshDrawListHandle);
                passData.rendererListHandle = passHandle.UseRendererList(depthRendererListHandle);

                passHandle.SetExecuteFunc((in DepthPassData passData, in RGRasterEncoder cmdEncoder) =>
                {
                    cmdEncoder.SubmitMeshDrawList(passData.meshDrawListHandle);
                    cmdEncoder.DrawRendererList(passData.rendererListHandle);
                });
            }

            context.features.MarkProduced(EFrameFeature.Depth);
            return depthMeshDrawListHandle;
        }

#if UNITY_EDITOR
        private static readonly int s_ViewUniformId = Shader.PropertyToID(nameof(ViewUniform));

        private struct EditorOverlayDepthPassData
        {
            public RGMeshDrawListHandle meshDrawListHandle;
            public RGMeshDrawListHandle recoveryDrawListHandle;
            public RGRendererListHandle rendererListHandle;
            public RGConstantsHandle unjitteredViewHandle;
            public UniformBuffer<ViewUniform> cameraView;
            public Vector4 displayScreenParams, renderScreenParams;
            public bool wireframe;
        }

        // A resampled jittered depth cannot recover a stable silhouette from a single frame. Draw the same opaque
        // geometry on the display grid using the unjittered view, then restore the camera's normal global constants.
        // With wireframe the same lists rasterize as lines: the depth of the Scene view wireframe, for every surface the
        // frame draws, mesh components included (Unity's wire overlay sees only Renderers).
        internal RGTextureHandle RasterEditorDisplayDepth(in ViewContext context, in RGMeshDrawListHandle depthDrawListHandle,
            in RGMeshDrawListHandle recoveryDrawListHandle, bool wireframe)
        {
            var size = context.dimensions.displaySize;
            var renderSize = context.dimensions.internalSize;
            var descriptor = TextureDescriptor.CreateDepthStencil(wireframe ? "SceneWireDepthTexture" : "DisplayDepthTexture", size.x, size.y,
                m_Settings.config.depthStencilFormat, ETextureSizingDomain.Display);
            RGTextureHandle depthHandle = m_RGBuilder.CreateTexture(descriptor);
            RGRendererListHandle rendererHandle = m_RGBuilder.CreateRendererList(CameraRendererLists.Create(context.cullingResults, context.camera,
                InfinityPassIDs.RasterDepthPass, new RenderQueueRange(0, 2999), SortingCriteria.QuantizedFrontToBack,
                PerObjectData.None, m_Settings.enableInstanceBatch));

            RGRasterPassHandle<EditorOverlayDepthPassData> passHandle = m_RGBuilder.AddRasterPass<EditorOverlayDepthPassData>(
                PipelineProfiles.Get(wireframe ? CustomSamplerId.RasterSceneWireDepth : CustomSamplerId.RasterEditorOverlayDepth));
            passHandle.EnablePassCulling(false);
            passHandle.EnableNativeRenderPass(false);
            passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
            ref EditorOverlayDepthPassData data = ref passHandle.GetPassData();
            data.meshDrawListHandle = passHandle.UseMeshDrawList(depthDrawListHandle);
            data.recoveryDrawListHandle = recoveryDrawListHandle.IsValid ? passHandle.UseMeshDrawList(recoveryDrawListHandle) : default;
            data.rendererListHandle = passHandle.UseRendererList(rendererHandle);
            data.unjitteredViewHandle = passHandle.WriteConstants(context.cameraUniform.CreateViewUniform(unjittered: true));
            data.cameraView = context.state.viewUniform;
            data.displayScreenParams = new Vector4(size.x, size.y, 1f + 1f / size.x, 1f + 1f / size.y);
            data.renderScreenParams = new Vector4(renderSize.x, renderSize.y, 1f + 1f / renderSize.x, 1f + 1f / renderSize.y);
            data.wireframe = wireframe;
            passHandle.SetExecuteFunc((in EditorOverlayDepthPassData passData, in RGRasterEncoder commands) =>
            {
                commands.SetGlobalConstantBuffer(s_ViewUniformId, passData.unjitteredViewHandle);
                commands.SetGlobalVector(PassShaderIDs.ScreenParams, passData.displayScreenParams);
                commands.SetWireframe(passData.wireframe);
                try
                {
                    commands.SubmitMeshDrawList(passData.meshDrawListHandle);
                    if (passData.recoveryDrawListHandle.IsValid)
                        commands.SubmitMeshDrawList(passData.recoveryDrawListHandle);
                    commands.DrawRendererList(passData.rendererListHandle);
                }
                finally
                {
                    commands.SetWireframe(false);
                    passData.cameraView.Bind(commands);
                    commands.SetGlobalVector(PassShaderIDs.ScreenParams, passData.renderScreenParams);
                }
            });
            return depthHandle;
        }
#endif
    }
}
