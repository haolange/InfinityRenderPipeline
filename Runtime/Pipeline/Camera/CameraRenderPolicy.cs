using Unity.Mathematics;
using UnityEngine;
using InfinityTech.Rendering.Temporal;

namespace InfinityTech.Rendering.Pipeline
{
    public enum ECameraRenderClass
    {
        // Game and SceneView: jitter, temporal history, post-processing and display encoding.
        Full = 0,
        // Material/asset previews: one-shot frames. No jitter or history; post and display encoding stay.
        Preview = 1,
        // Reflection-probe faces: HDR scene-linear radiance. No jitter, history, exposure, tonemapping or encoding.
        Capture = 2,
    }

    // What a camera type is allowed to record. Feature gating and frame setup read this policy instead of
    // testing CameraType in individual passes.
    public readonly struct CameraRenderPolicy
    {
        public readonly ECameraRenderClass renderClass;

        public CameraRenderPolicy(ECameraRenderClass renderClass)
        {
            this.renderClass = renderClass;
        }

        // Jitter, TAA/SR and every feature that accumulates history (SSR, SSGI, GTAO, volumetric fog/cloud).
        public bool temporal => renderClass == ECameraRenderClass.Full;

        // This camera's temporal plan request. Every temporal camera, Scene view included, may upscale at the quality-preset
        // render scale of the resolved backend; the Editor overlays read display-resolution depth redrawn for them (DepthPass.RasterEditorDisplayDepth).
        internal TemporalPlanInput TemporalInput(int2 displaySize, bool temporalRecorded, ETemporalCameraOverride cameraOverride,
            in TemporalSettings settings, bool forceHistoryReset)
        {
            bool allowed = temporal && temporalRecorded;
            return new TemporalPlanInput(displaySize, allowed, allowed, cameraOverride, settings, forceHistoryReset);
        }

        // Exposure, bloom, ACES/grading LUT, vignette and grain. Capture cameras store radiance, not display values.
        public bool postProcessing => renderClass != ECameraRenderClass.Capture;
        // Shadow casting and sampling; previews light directly without scene shadow maps.
        public bool shadows => renderClass != ECameraRenderClass.Preview;
        // Full post stack (auto-exposure, bloom, vignette, grain); previews keep lightweight CombineLUT + PostCombine.
        public bool fullPostProcessing => renderClass == ECameraRenderClass.Full;
        // Scene-view wireframes and editor gizmos belong only to full interactive views.
        public bool editorOverlays => renderClass == ECameraRenderClass.Full;
        // Physical planet atmosphere LUTs and aerial scattering; previews use studio or explicit environment cubemap IBL.
        public bool physicalAtmosphere => renderClass != ECameraRenderClass.Preview;

        public static CameraRenderPolicy For(CameraType cameraType)
        {
            switch (cameraType)
            {
                case CameraType.Reflection:
                    return new CameraRenderPolicy(ECameraRenderClass.Capture);
                case CameraType.Preview:
                    return new CameraRenderPolicy(ECameraRenderClass.Preview);
                default:
                    return new CameraRenderPolicy(ECameraRenderClass.Full);
            }
        }
    }
}
