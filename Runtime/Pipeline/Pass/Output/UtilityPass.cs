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
        readonly RGBuilder m_RGBuilder;
        readonly PostProcessingPass m_PostProcessingPass;
        readonly UIOverlayPass m_UIOverlayPass;
        readonly FinalOutputPass m_FinalOutputPass;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        readonly DebugViewPass m_DebugViewPass;
        readonly RenderCapturePass m_RenderCapturePass;
#endif

        internal UtilityPass(RGBuilder graph, PostProcessingPass postProcessingPass, UIOverlayPass uiOverlayPass,
            FinalOutputPass finalOutputPass
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            , DebugViewPass debugViewPass, RenderCapturePass renderCapturePass
#endif
            )
        {
            m_RGBuilder = graph;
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
        void PrepareEditorOverlayDepth(in ViewContext context, in RGMeshDrawListHandle depthDrawListHandle,
            in RGMeshDrawListHandle recoveryDrawListHandle, DepthPass depthPass)
        {
            RGTextureHandle sourceHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer);
            var dimensions = context.dimensions;
            if (!dimensions.downscaled && context.cameraUniform.currentJitterUV == Vector2.zero)
            {
                m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.DisplayDepthBuffer, sourceHandle);
                return;
            }
            depthPass.RasterEditorOverlayDepth(context, depthDrawListHandle, recoveryDrawListHandle);
        }

        // WireOverlay Graph
        struct WireOverlayPassData
        {
            public RendererList rendererList;
            public Vector4 screenParams;
        }
        
        void RasterWireOverlay(in ViewContext context)
        {
            RGTextureHandle depthTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DisplayDepthBuffer);
            RGTextureHandle colorTextureHandle = m_RGBuilder.scoper.QueryTexture(context.sceneColor.display);

            RendererList wireOverlayRendererList = context.scriptableRenderContext.CreateWireOverlayRendererList(context.camera);

            {
                RGRasterPassHandle<WireOverlayPassData> passHandle = m_RGBuilder.AddRasterPass<WireOverlayPassData>(ProfilingSampler.Get(CustomSamplerId.RasterWireOverlay));
                // Unity forbids drawing gizmos / wire overlay inside BeginRenderPass.
                passHandle.EnableNativeRenderPass(false);
                passHandle.SetColorAttachment(colorTextureHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                passHandle.SetDepthStencilAttachment(depthTextureHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);

                ref WireOverlayPassData passData = ref passHandle.GetPassData();
                {
                    passData.rendererList = wireOverlayRendererList;
                    var size = context.dimensions.displaySize;
                    passData.screenParams = new Vector4(size.x, size.y, 1f + 1f / size.x, 1f + 1f / size.y);
                }

                passHandle.SetExecuteFunc((in WireOverlayPassData passData, in RGRasterEncoder cmdEncoder) =>
                {
                    cmdEncoder.SetGlobalVector(PassShaderIDs.ScreenParams, passData.screenParams);
                    cmdEncoder.DrawRendererList(passData.rendererList);
                });
            }
        }
        
        // Gizmos Graph
        struct GizmosPassData
        {
            public RendererList rendererList;
            public Vector4 screenParams;
        }

        void RasterGizmos(in ViewContext context)
        {
            if (Handles.ShouldRenderGizmos())
            {
                RGTextureHandle depthTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DisplayDepthBuffer);
                RGTextureHandle colorTextureHandle = m_RGBuilder.scoper.QueryTexture(context.sceneColor.display);

                RendererList gizmosRendererList = context.scriptableRenderContext.CreateGizmoRendererList(context.camera, GizmoSubset.PostImageEffects);

                {
                    RGRasterPassHandle<GizmosPassData> passHandle = m_RGBuilder.AddRasterPass<GizmosPassData>(ProfilingSampler.Get(CustomSamplerId.RasterGizmos));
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
            bool wire = false, gizmos = false;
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
                    wire = view.cameraMode.drawMode == DrawCameraMode.TexturedWire || view.cameraMode.drawMode == DrawCameraMode.Wireframe;
                    break;
                }
            }
#endif
            bool debugOutput = false, linearCapture = false;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            debugOutput = context.debugView != EDebugView.None;
            var capture = RenderCaptureService.current;
            linearCapture = capture != null && !capture.Finished && capture.request.Matches(context.camera) &&
                capture.Captures(ECaptureBuffer.DisplayColor | ECaptureBuffer.PostProcess);
#endif
            var plan = new OutputPlan(context.camera.cameraType == CameraType.Game && context.camera.targetTexture == null,
                context.outputDecision.policy, debugOutput, linearCapture, wire, gizmos);
            RGTextureHandle targetHandle = m_FinalOutputPass.ImportCameraOutput(context);
            m_PostProcessingPass.RasterPostProcessing(context, plan, targetHandle);
            if (plan.linearIntermediate)
            {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                m_DebugViewPass.ComputeDebugView(context);
#endif
#if UNITY_EDITOR
                if (plan.editorDepth)
                {
                    PrepareEditorOverlayDepth(context, depthDrawListHandle, recoveryDrawListHandle, depthPass);
                }
                if (plan.wireOverlay)
                {
                    RasterWireOverlay(context);
                }
                if (plan.gizmos)
                {
                    RasterGizmos(context);
                }
#endif
                m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.DisplayColorBuffer, m_RGBuilder.scoper.QueryTexture(context.sceneColor.display));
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
