using UnityEngine;
using Unity.Mathematics;
using InfinityTech.Rendering.GPUResource;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.MeshPipeline;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RendererUtils;


#if UNITY_EDITOR
using UnityEditor;
#endif

namespace InfinityTech.Rendering.Pipeline
{
    internal sealed class UtilityPass
    {
        private readonly RGBuilder m_RGBuilder;
#if UNITY_EDITOR
        private readonly InfinityRenderPipelineResources m_Resources;
#endif
        private readonly PostProcessingPass m_PostProcessingPass;
        private readonly UIOverlayPass m_UIOverlayPass;
        private readonly FinalOutputPass m_FinalOutputPass;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        private readonly DebugViewPass m_DebugViewPass;
        private readonly RenderCapturePass m_RenderCapturePass;
#endif

        internal UtilityPass(RGBuilder graph, InfinityRenderPipelineResources resources, PostProcessingPass postProcessingPass, UIOverlayPass uiOverlayPass,
            FinalOutputPass finalOutputPass
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            , DebugViewPass debugViewPass, RenderCapturePass renderCapturePass
#endif
            )
        {
            m_RGBuilder = graph;
#if UNITY_EDITOR
            m_Resources = resources;
#endif
            m_PostProcessingPass = postProcessingPass;
            m_UIOverlayPass = uiOverlayPass;
            m_FinalOutputPass = finalOutputPass;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            m_DebugViewPass = debugViewPass;
            m_RenderCapturePass = renderCapturePass;
#endif
        }

#if UNITY_EDITOR
        // Reuse camera depth only when it already lies on the unjittered display grid.
        private void PrepareEditorOverlayDepth(in ViewContext context, in RGMeshDrawListHandle depthDrawListHandle,
            in RGMeshDrawListHandle recoveryDrawListHandle, DepthPass depthPass)
        {
            RGTextureHandle sourceHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer);
            var dimensions = context.dimensions;
            if (!dimensions.downscaled && context.cameraUniform.currentJitterUV == Vector2.zero)
            {
                m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.DisplayDepthBuffer, sourceHandle);
                return;
            }
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.DisplayDepthBuffer,
                depthPass.RasterEditorDisplayDepth(context, depthDrawListHandle, recoveryDrawListHandle, false));
        }

        // SceneWire Graph
        // Unity's default Scene view wireframe color (Preferences > Colors > Scene > Wireframe).
        private static readonly Color s_SceneWireColor = new Color(0f, 0f, 0f, 0.5f);
        private static readonly int s_SceneWireDepthTextureID = Shader.PropertyToID("SRV_SceneWireDepthTexture");
        private static readonly int s_DisplayDepthTextureID = Shader.PropertyToID("SRV_DisplayDepthTexture");
        private static readonly int s_SceneWireColorID = Shader.PropertyToID("_InfinitySceneWireColor");
        private static readonly int s_SceneWireBackgroundID = Shader.PropertyToID("_InfinitySceneWireBackground");

        private struct SceneWirePassData
        {
            public RGTextureHandle wireDepthHandle;
            public RGTextureHandle sceneDepthHandle;
            public Vector4 background;
            public int shaderPass;
        }

        // The wire line depth composited onto the display color. Overlay tests the lines against the shaded display depth;
        // Only replaces the image with the background and the lines.
        private void RasterSceneWire(in ViewContext context, RGTextureHandle colorTextureHandle, ESceneWireMode mode, RGTextureHandle wireDepthHandle, int shaderPass)
        {
            RGRasterPassHandle<SceneWirePassData> passHandle = m_RGBuilder.AddRasterPass<SceneWirePassData>(PipelineProfiles.Get(CustomSamplerId.RasterSceneWireComposite));
            passHandle.SetColorAttachment(colorTextureHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
            ref SceneWirePassData passData = ref passHandle.GetPassData();
            passData.wireDepthHandle = passHandle.ReadTexture(wireDepthHandle);
            passData.sceneDepthHandle = mode == ESceneWireMode.Overlay
                ? passHandle.ReadTexture(m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DisplayDepthBuffer))
                : passData.wireDepthHandle;
            Color background = context.camera.backgroundColor.linear;
            passData.background = new Vector4(background.r, background.g, background.b, mode == ESceneWireMode.Only ? 1f : 0f);
            passData.shaderPass = shaderPass;
            passHandle.SetExecuteFunc((in SceneWirePassData passData, in RGRasterEncoder commands) =>
            {
                commands.SetGlobalTexture(s_SceneWireDepthTextureID, passData.wireDepthHandle, RenderTextureSubElement.Depth);
                commands.SetGlobalTexture(s_DisplayDepthTextureID, passData.sceneDepthHandle, RenderTextureSubElement.Depth);
                commands.SetGlobalVector(s_SceneWireColorID, s_SceneWireColor);
                commands.SetGlobalVector(s_SceneWireBackgroundID, passData.background);
                commands.DrawProcedural(Matrix4x4.identity, GraphicsUtility.BlitMaterial, passData.shaderPass, MeshTopology.Triangles, 3);
            });
        }

        // Gizmos Graph
        private struct GizmosPassData
        {
            public RendererList rendererList;
            public Vector4 screenParams;
        }

        private void RasterGizmos(in ViewContext context, RGTextureHandle colorTextureHandle)
        {
            if (Handles.ShouldRenderGizmos())
            {
                RGTextureHandle depthTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DisplayDepthBuffer);
                RendererList gizmosRendererList = context.scriptableRenderContext.CreateGizmoRendererList(context.camera, GizmoSubset.PostImageEffects);

                {
                    RGRasterPassHandle<GizmosPassData> passHandle = m_RGBuilder.AddRasterPass<GizmosPassData>(PipelineProfiles.Get(CustomSamplerId.RasterGizmos));
                    passHandle.SetStateBarrier();
                    // Unity forbids drawing gizmos inside BeginRenderPass.
                    passHandle.EnableNativeRenderPass(false);
                    passHandle.SetColorAttachment(colorTextureHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    passHandle.SetDepthStencilAttachment(depthTextureHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);

                    ref GizmosPassData passData = ref passHandle.GetPassData();
                    {
                        passData.rendererList = gizmosRendererList;
                        var size = context.dimensions.displaySize;
                        passData.screenParams = new Vector4(size.x, size.y, 1f + 1f / size.x, 1f + 1f / size.y);
                    }

                    passHandle.SetExecuteFunc((in GizmosPassData passData, in RGRasterEncoder cmdEncoder) =>
                    {
                        cmdEncoder.SetGlobalVector(PassShaderIDs.ScreenParams, passData.screenParams);
                        cmdEncoder.DrawRendererList(passData.rendererList);
                    });
                }
            }
        }
#endif

        internal void RecordCameraOutput(in ViewContext context, in RGMeshDrawListHandle depthDrawListHandle,
            in RGMeshDrawListHandle recoveryDrawListHandle, DepthPass depthPass)
        {
            ESceneWireMode wire = ESceneWireMode.None;
            bool gizmos = false;
#if UNITY_EDITOR
            if (context.policy.editorOverlays)
            {
                gizmos = Handles.ShouldRenderGizmos();
                for (int viewIndex = 0; viewIndex < SceneView.sceneViews.Count; ++viewIndex)
                {
                    var view = (SceneView)SceneView.sceneViews[viewIndex];
                    if (view.camera != context.camera)
                    {
                        continue;
                    }
                    DrawCameraMode drawMode = view.cameraMode.drawMode;
                    wire = drawMode == DrawCameraMode.Wireframe ? ESceneWireMode.Only
                        : drawMode == DrawCameraMode.TexturedWire ? ESceneWireMode.Overlay : ESceneWireMode.None;
                    break;
                }
            }
#endif
            bool debugOutput = false, linearCapture = false;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            debugOutput = m_DebugViewPass.PrepareDisplay(context, out RGTextureHandle debugInputHandle);
            var capture = RenderCaptureService.current;
            linearCapture = capture != null && !capture.Finished && capture.request.Matches(context.camera) &&
                capture.Captures(ECaptureBuffer.DisplayColor | ECaptureBuffer.PostProcess);
#endif
            var plan = new OutputPlan(context.camera.cameraType == CameraType.Game && context.camera.targetTexture == null,
                context.outputDecision.policy, debugOutput, linearCapture, wire, gizmos);
            RGTextureHandle targetHandle = m_FinalOutputPass.ImportCameraOutput(context);
            using (PipelineCpuMarkers.s_RecordPostProcessing.Auto())
            {
                m_PostProcessingPass.RasterPostProcessing(context, plan, targetHandle);
            }
            if (plan.linearIntermediate)
            {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                if (debugOutput)
                    m_DebugViewPass.ComputeDebugView(context, debugInputHandle);
#endif
                RGTextureHandle displayHandle = m_RGBuilder.scoper.QueryTexture(SceneColorKeys.Display(debugOutput));
#if UNITY_EDITOR
                if (plan.wire == ESceneWireMode.None)
                {
                    if (plan.gizmos)
                    {
                        PrepareEditorOverlayDepth(context, depthDrawListHandle, recoveryDrawListHandle, depthPass);
                    }
                }
                else
                {
                    RGTextureHandle wireDepthHandle = depthPass.RasterEditorDisplayDepth(context, depthDrawListHandle, recoveryDrawListHandle, true);
                    if (plan.wire == ESceneWireMode.Overlay)
                    {
                        PrepareEditorOverlayDepth(context, depthDrawListHandle, recoveryDrawListHandle, depthPass);
                    }
                    else
                    {
                        // The wireframe alone hides the shaded surfaces: gizmos are occluded by the lines only.
                        m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.DisplayDepthBuffer, wireDepthHandle);
                    }
                    RasterSceneWire(context, displayHandle, plan.wire, wireDepthHandle, m_Resources.blitPasses.sceneWireComposite);
                }
                if (plan.gizmos)
                {
                    RasterGizmos(context, displayHandle);
                }
#endif
                m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.DisplayColorBuffer, displayHandle);
                if (plan.uiOverlay)
                {
                    m_UIOverlayPass.RasterUIOverlay(context, m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DisplayColorBuffer), false);
                }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                m_RenderCapturePass.RecordNormalFrameCapture(context);
#endif
                m_FinalOutputPass.RasterFinalOutput(context, m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DisplayColorBuffer), targetHandle, true);
            }
            else
            {
                // Hardware sRGB targets decode before blending and encode after it.
                if (plan.uiOverlay)
                {
                    m_UIOverlayPass.RasterUIOverlay(context, targetHandle, true);
                }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                m_RenderCapturePass.RecordNormalFrameCapture(context);
#endif
            }
            context.features.ThrowIfCannotProduce(EFrameFeature.Display);
            context.features.MarkProduced(EFrameFeature.Display);
        }
    }
}
