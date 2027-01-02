using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.UIElements;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.Editor
{
    [Overlay(typeof(SceneView), "Infinity Debug Views", true, defaultDockZone = DockZone.TopToolbar,
        defaultDockPosition = DockPosition.Bottom, defaultLayout = Layout.HorizontalToolbar)]
    internal sealed class InfinityDebugOverlay : Overlay, ICreateHorizontalToolbar, ITransientOverlay
    {
        private SceneView m_SceneView;

        public bool visible => InfinityActive;

        public override void OnCreated()
        {
            m_SceneView = (SceneView)containerWindow;
            m_SceneView.onValidateCameraMode += ValidateCameraMode;
        }

        public override void OnWillBeDestroyed()
        {
            if (m_SceneView != null)
            {
                m_SceneView.onValidateCameraMode -= ValidateCameraMode;
            }
        }

        internal static bool InfinityActive => GraphicsSettings.currentRenderPipeline is InfinityRenderPipelineAsset;

        public override VisualElement CreatePanelContent() => CreateHorizontalToolbarContent();

        public OverlayToolbar CreateHorizontalToolbarContent()
        {
            var toolbar = new OverlayToolbar();
            var selector = new DebugViewSelector(() => m_SceneView.camera);
            toolbar.Add(selector);
            var debugger = new ToolbarButton(() => InfinityRenderingDebugger.OpenForCamera(m_SceneView.camera))
            {
                text = "Inspect", tooltip = "Open Infinity Rendering Debugger for this Scene view"
            };
            toolbar.Add(debugger);
            return toolbar;
        }

        private static bool ValidateCameraMode(SceneView.CameraMode mode)
        {
            if (!InfinityActive)
            {
                return true;
            }
            switch (mode.drawMode)
            {
                case DrawCameraMode.ShadowCascades:
                case DrawCameraMode.RenderPaths:
                case DrawCameraMode.AlphaChannel:
                case DrawCameraMode.Overdraw:
                case DrawCameraMode.Mipmaps:
                case DrawCameraMode.SpriteMask:
                case DrawCameraMode.DeferredDiffuse:
                case DrawCameraMode.DeferredSpecular:
                case DrawCameraMode.DeferredSmoothness:
                case DrawCameraMode.DeferredNormal:
                case DrawCameraMode.ValidateAlbedo:
                case DrawCameraMode.ValidateMetalSpecular:
                case DrawCameraMode.TextureStreaming:
                    return false;
                default:
                    return true;
            }
        }
    }
}
