using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    // Public IDs describe the work independently of the display hierarchy.
    internal static class PipelineProfiles
    {
        internal static readonly ProfilingSampler s_FrameUploadUniforms = new ProfilingSampler("Frame.UploadUniforms");
        internal static readonly ProfilingSampler s_CameraUploadViewUniforms = new ProfilingSampler("Camera.UploadViewUniforms");

#if ENABLE_PROFILER
        private static readonly ProfilingSampler[] s_Labels = CreateLabels();

        private static ProfilingSampler[] CreateLabels()
        {
            var labels = new ProfilingSampler[(int)CustomSamplerId.Max];
            foreach (CustomSamplerId id in System.Enum.GetValues(typeof(CustomSamplerId)))
            {
                if (id != CustomSamplerId.Max)
                {
                    labels[(int)id] = new ProfilingSampler(LocalName(id));
                }
            }
            return labels;
        }

        private static string LocalName(CustomSamplerId id)
        {
            return id switch
            {
                CustomSamplerId.RasterDirectDecals => "RasterDecals",
                CustomSamplerId.RasterDirectDecalReplaceA => "RasterReplaceGBufferA",
                CustomSamplerId.RasterDirectDecalReplaceB => "RasterReplaceGBufferB",
                CustomSamplerId.RasterLocalShadow => "RasterShadowMap",
                CustomSamplerId.RasterShadowDepthTileCopy => "RasterDepthTileCopy",
                CustomSamplerId.UploadRayTracingInstances => "UploadInstances",
                CustomSamplerId.ComputeRayTracingGeometryCopy => "ComputeGeometryCopy",
                CustomSamplerId.RayTracingSceneBuild => "RayTracingBuild",
                CustomSamplerId.UploadGlobalIllumination => "UploadSceneData",
                CustomSamplerId.ComputeGlobalIlluminationScatter => "ComputeScatter",
                CustomSamplerId.RayTracingGlobalIlluminationVisibility => "RayTracingVisibility",
                CustomSamplerId.RasterGlobalIlluminationShadow => "RasterShadow",
                CustomSamplerId.RasterGlobalIlluminationMaterialCapture => "RasterMaterialCapture",
                CustomSamplerId.ComputeGlobalIlluminationShadowResolve => "ComputeShadowResolve",
                CustomSamplerId.ComputeGlobalIlluminationSurfelRelighting => "ComputeSurfelRelighting",
                CustomSamplerId.ComputeGlobalIlluminationClusterAverage => "ComputeClusterAverage",
                CustomSamplerId.ComputeGlobalIlluminationProbeGather => "ComputeProbeGather",
                CustomSamplerId.ComputeGlobalIlluminationSeamResolve => "ComputeSeamResolve",
                CustomSamplerId.ComputeGlobalIlluminationReflectionRelighting => "ComputeReflectionRelighting",
                CustomSamplerId.ComputeGlobalIlluminationSurfelSweep => "ComputeSurfelSweep",
                CustomSamplerId.RayTracingGlobalIlluminationTransport => "RayTracingTransport",
                CustomSamplerId.ComputeAmbientOcclusionDenoise => "ComputeDenoise",
                CustomSamplerId.RasterSubsurfaceExtract => "RasterDiffuseExtract",
                CustomSamplerId.RasterSubsurfaceScatter => "RasterDiffuseScatter",
                CustomSamplerId.RasterPostCombine => "RasterCombine",
                CustomSamplerId.ComputeTemporalFSRAccumulate => "ComputeFSRAccumulate",
                CustomSamplerId.ComputeTemporalFSRClear => "ComputeFSRClear",
                CustomSamplerId.ComputeTemporalFSRFinalizeLuma => "ComputeFSRFinalizeLuma",
                CustomSamplerId.ComputeTemporalFSRLumaInstability => "ComputeFSRLumaInstability",
                CustomSamplerId.ComputeTemporalFSRLumaPyramid => "ComputeFSRLumaPyramid",
                CustomSamplerId.ComputeTemporalFSRPrepareInputs => "ComputeFSRPrepareInputs",
                CustomSamplerId.ComputeTemporalFSRPrepareReactivity => "ComputeFSRPrepareReactivity",
                CustomSamplerId.ComputeTemporalFSRRCAS => "ComputeFSRRCAS",
                CustomSamplerId.ComputeTemporalFSRShadingChange => "ComputeFSRShadingChange",
                CustomSamplerId.ComputeTemporalFSRShadingPyramid => "ComputeFSRShadingPyramid",
                CustomSamplerId.ComputeTemporalNativeAA => "ComputeNativeAA",
                CustomSamplerId.ComputeTemporalNativeUpscale => "ComputeNativeUpscale",
                CustomSamplerId.ComputeTemporalSGSRActivate => "ComputeSGSRActivate",
                CustomSamplerId.ComputeTemporalSGSRConvert => "ComputeSGSRConvert",
                CustomSamplerId.ComputeTemporalSGSRSharpen => "ComputeSGSRSharpen",
                CustomSamplerId.ComputeTemporalSGSRUpscale => "ComputeSGSRUpscale",
                CustomSamplerId.ComputeTemporalSTPPreTAA => "ComputeSTPPreTAA",
                CustomSamplerId.ComputeTemporalSTPSetup => "ComputeSTPSetup",
                CustomSamplerId.ComputeTemporalSTPSharpen => "ComputeSTPSharpen",
                CustomSamplerId.ComputeTemporalSTPTAA => "ComputeSTPTAA",
                CustomSamplerId.RasterDecalTextureCopy => "RasterTextureCopy",
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                CustomSamplerId.ComputeCaptureDepth => "ComputeDepth",
                CustomSamplerId.ComputeCaptureLightMask => "ComputeLightMask",
                CustomSamplerId.ComputeCaptureRadiance => "ComputeRadiance",
                CustomSamplerId.CopyCaptureNormalFrame => "CopyTexture",
#endif
                _ => id.ToString()
            };
        }
#endif

        internal static ProfilingSampler Get(CustomSamplerId id)
        {
#if ENABLE_PROFILER
            return s_Labels[(int)id];
#else
            return null;
#endif
        }
    }
}
