using System.Collections.Generic;
using Unity.Profiling;

namespace InfinityTech.Rendering.Pipeline
{
    // Frame, camera and graph recording stages. Pass ProfilingSamplers stay on the GPU and execute track.
    internal static class PipelineCpuMarkers
    {
        private static readonly List<string> s_Names = new List<string>();
        private static readonly List<ProfilerMarker> s_Markers = new List<ProfilerMarker>();

        private static ProfilerMarker Define(string name)
        {
            ProfilerMarker marker = new ProfilerMarker(name);
            s_Names.Add(name);
            s_Markers.Add(marker);
            return marker;
        }

        internal static IReadOnlyList<string> Names => s_Names;
        internal static IReadOnlyList<ProfilerMarker> Markers => s_Markers;

        internal static readonly ProfilerMarker s_CameraBeginRendering = Define("Camera.BeginRendering");
        internal static readonly ProfilerMarker s_CameraBeginState = Define("Camera.BeginState");
        internal static readonly ProfilerMarker s_CameraEndRendering = Define("Camera.EndRendering");
        internal static readonly ProfilerMarker s_CameraPrepare = Define("Camera.Prepare");
        internal static readonly ProfilerMarker s_CameraPrepareHistory = Define("Camera.PrepareHistory");
        internal static readonly ProfilerMarker s_CameraProcessVFX = Define("Camera.ProcessVFX");
        internal static readonly ProfilerMarker s_CameraResolveFeatures = Define("Camera.ResolveFeatures");
        internal static readonly ProfilerMarker s_CameraSetupProbeVolumes = Define("Camera.SetupProbeVolumes");
        internal static readonly ProfilerMarker s_CameraUpdateVolumes = Define("Camera.UpdateVolumes");
        internal static readonly ProfilerMarker s_CameraSetup = Define("Camera.Setup");
        internal static readonly ProfilerMarker s_CameraCullScene = Define("Camera.CullScene");
        internal static readonly ProfilerMarker s_CameraProcessTerrainLOD = Define("Camera.ProcessTerrainLOD");
        internal static readonly ProfilerMarker s_CameraProcessLights = Define("Camera.ProcessLights");
        internal static readonly ProfilerMarker s_CameraBuildDecals = Define("Camera.BuildDecals");
        internal static readonly ProfilerMarker s_CameraBuildAnalyticShadows = Define("Camera.BuildAnalyticShadows");
        internal static readonly ProfilerMarker s_FrameBeginRendering = Define("Frame.BeginRendering");
        internal static readonly ProfilerMarker s_FrameBeginResourcePool = Define("Frame.BeginResourcePool");
        internal static readonly ProfilerMarker s_FrameBeginTransactions = Define("Frame.BeginTransactions");
        internal static readonly ProfilerMarker s_FrameCollectViewers = Define("Frame.CollectViewers");
        internal static readonly ProfilerMarker s_FrameCompleteTransactions = Define("Frame.CompleteTransactions");
        internal static readonly ProfilerMarker s_FrameCreateFences = Define("Frame.CreateFences");
        internal static readonly ProfilerMarker s_FrameEndRendering = Define("Frame.EndRendering");
        internal static readonly ProfilerMarker s_FrameInitializeRayTracing = Define("Frame.InitializeRayTracing");
        internal static readonly ProfilerMarker s_FrameNativeSubmit = Define("Frame.NativeSubmit");
        internal static readonly ProfilerMarker s_FrameQueueFences = Define("Frame.QueueFences");
        internal static readonly ProfilerMarker s_FrameQueueUniforms = Define("Frame.QueueUniforms");
        internal static readonly ProfilerMarker s_FrameRecoverQueues = Define("Frame.RecoverQueues");
        internal static readonly ProfilerMarker s_FrameRetireResources = Define("Frame.RetireResources");
        internal static readonly ProfilerMarker s_FrameSubmit = Define("Frame.Submit");
        internal static readonly ProfilerMarker s_FrameSyncNativeRenderers = Define("Frame.SyncNativeRenderers");
        internal static readonly ProfilerMarker s_FrameSyncRayTracingGeometry = Define("Frame.SyncRayTracingGeometry");
        internal static readonly ProfilerMarker s_FrameUpdateMeshResidency = Define("Frame.UpdateMeshResidency");
        internal static readonly ProfilerMarker s_FrameUpdateWind = Define("Frame.UpdateWind");
        internal static readonly ProfilerMarker s_FrameUpdateWorldLights = Define("Frame.UpdateWorldLights");
        internal static readonly ProfilerMarker s_FrameUpdateProxies = Define("Frame.UpdateProxies");
        internal static readonly ProfilerMarker s_SceneUpdateWorld = Define("Scene.UpdateWorld");
        internal static readonly ProfilerMarker s_SceneApplyStaticPoses = Define("Scene.ApplyStaticPoses");
        internal static readonly ProfilerMarker s_SceneUpdateDynamicPoses = Define("Scene.UpdateDynamicPoses");
        internal static readonly ProfilerMarker s_SceneScheduleGridBuild = Define("Scene.ScheduleGridBuild");
        internal static readonly ProfilerMarker s_RecordBuildRayTracingScene = Define("Record.BuildRayTracingScene");
        internal static readonly ProfilerMarker s_RecordGlobalIllumination = Define("Record.GlobalIllumination");

        internal static readonly ProfilerMarker s_RecordUploadCameraUniforms = Define("Record.UploadCameraUniforms");
        internal static readonly ProfilerMarker s_RecordUploadLightData = Define("Record.UploadLightData");
        internal static readonly ProfilerMarker s_RecordUploadAnalyticShadow = Define("Record.UploadAnalyticShadow");
        internal static readonly ProfilerMarker s_RecordComputeLightCookies = Define("Record.ComputeLightCookies");
        internal static readonly ProfilerMarker s_RecordComputeReflectionProbes = Define("Record.ComputeReflectionProbes");
        internal static readonly ProfilerMarker s_RecordComputeCombineLuts = Define("Record.ComputeCombineLuts");
        internal static readonly ProfilerMarker s_RecordComputeAtmosphericLUT = Define("Record.ComputeAtmosphericLUT");
        internal static readonly ProfilerMarker s_RecordComputeShadingLookup = Define("Record.ComputeShadingLookup");
        internal static readonly ProfilerMarker s_RecordComputeTemporalColorPyramid = Define("Record.ComputeTemporalColorPyramid");
        internal static readonly ProfilerMarker s_RecordPrepareMeshMotion = Define("Record.PrepareMeshMotion");
        internal static readonly ProfilerMarker s_RecordCullMainMeshViews = Define("Record.CullMainMeshViews");
        internal static readonly ProfilerMarker s_RecordRasterDepth = Define("Record.RasterDepth");
        internal static readonly ProfilerMarker s_RecordCreateMeshEarlyOccluder = Define("Record.CreateMeshEarlyOccluder");
        internal static readonly ProfilerMarker s_RecordCullEarlyMeshViews = Define("Record.CullEarlyMeshViews");
        internal static readonly ProfilerMarker s_RecordRasterDepthRecovery = Define("Record.RasterDepthRecovery");
        internal static readonly ProfilerMarker s_RecordRasterDBuffer = Define("Record.RasterDBuffer");
        internal static readonly ProfilerMarker s_RecordRasterDirectDecals = Define("Record.RasterDirectDecals");
        internal static readonly ProfilerMarker s_RecordRasterGBuffer = Define("Record.RasterGBuffer");
        internal static readonly ProfilerMarker s_RecordRasterReflections = Define("Record.RasterReflections");
        internal static readonly ProfilerMarker s_RecordRasterMotion = Define("Record.RasterMotion");
        internal static readonly ProfilerMarker s_RecordComputeHiZ = Define("Record.ComputeHiZ");
        internal static readonly ProfilerMarker s_RecordComputeHalfResDownsample = Define("Record.ComputeHalfResDownsample");
        internal static readonly ProfilerMarker s_RecordComputeLightTileMask = Define("Record.ComputeLightTileMask");
        internal static readonly ProfilerMarker s_RecordTraceOcclusion = Define("Record.TraceOcclusion");
        internal static readonly ProfilerMarker s_RecordComputeGroundTruthOcclusion = Define("Record.ComputeGroundTruthOcclusion");
        internal static readonly ProfilerMarker s_RecordComputeContactShadow = Define("Record.ComputeContactShadow");
        internal static readonly ProfilerMarker s_RecordComputeScreenSpaceReflection = Define("Record.ComputeScreenSpaceReflection");
        internal static readonly ProfilerMarker s_RecordComputeScreenSpaceIndirect = Define("Record.ComputeScreenSpaceIndirect");
        internal static readonly ProfilerMarker s_RecordCullShadowCasterSplits = Define("Record.CullShadowCasterSplits");
        internal static readonly ProfilerMarker s_RecordRasterCascadeShadow = Define("Record.RasterCascadeShadow");
        internal static readonly ProfilerMarker s_RecordRasterLocalShadow = Define("Record.RasterLocalShadow");
        internal static readonly ProfilerMarker s_RecordComputeShadowMoments = Define("Record.ComputeShadowMoments");
        internal static readonly ProfilerMarker s_RecordRasterDeferredShading = Define("Record.RasterDeferredShading");
        internal static readonly ProfilerMarker s_RecordRasterEmissive = Define("Record.RasterEmissive");
        internal static readonly ProfilerMarker s_RecordDeferredLightingCapture = Define("Record.DeferredLightingCapture");
        internal static readonly ProfilerMarker s_RecordRasterForward = Define("Record.RasterForward");
        internal static readonly ProfilerMarker s_RecordRasterSubsurfaceScattering = Define("Record.RasterSubsurfaceScattering");
        internal static readonly ProfilerMarker s_RecordComputeAtmosphericSkyAndFog = Define("Record.ComputeAtmosphericSkyAndFog");
        internal static readonly ProfilerMarker s_RecordLightingCapture = Define("Record.LightingCapture");
        internal static readonly ProfilerMarker s_RecordRasterTranslucentDepth = Define("Record.RasterTranslucentDepth");
        internal static readonly ProfilerMarker s_RecordComputeVolumetricCloud = Define("Record.ComputeVolumetricCloud");
        internal static readonly ProfilerMarker s_RecordComputeVolumetricFog = Define("Record.ComputeVolumetricFog");
        internal static readonly ProfilerMarker s_RecordComputeFogComposite = Define("Record.ComputeFogComposite");
        internal static readonly ProfilerMarker s_RecordRasterTranslucentT0 = Define("Record.RasterTranslucentT0");
        internal static readonly ProfilerMarker s_RecordComputeColorPyramid = Define("Record.ComputeColorPyramid");
        internal static readonly ProfilerMarker s_RecordRasterTranslucentT1 = Define("Record.RasterTranslucentT1");
        internal static readonly ProfilerMarker s_RecordRasterTranslucentT2 = Define("Record.RasterTranslucentT2");
        internal static readonly ProfilerMarker s_RecordComputeTemporalReconstruction = Define("Record.ComputeTemporalReconstruction");
        internal static readonly ProfilerMarker s_RecordCameraOutput = Define("Record.CameraOutput");
        internal static readonly ProfilerMarker s_RecordUploadDecalData = Define("Record.UploadDecalData");
        internal static readonly ProfilerMarker s_RecordPostProcessing = Define("Record.PostProcessing");
        internal static readonly ProfilerMarker s_RecordEnsureRequiredProducers = Define("Record.EnsureRequiredProducers");

        internal static readonly ProfilerMarker s_LightShadowCache = Define("Light.ShadowCache");
        internal static readonly ProfilerMarker s_LightResolveCookies = Define("Light.ResolveCookies");
        internal static readonly ProfilerMarker s_CameraResolveProbes = Define("Camera.ResolveProbes");
        internal static readonly ProfilerMarker s_CameraResolveContentFeatures = Define("Camera.ResolveContentFeatures");
        internal static readonly ProfilerMarker s_CameraQueueSetupCommands = Define("Camera.QueueSetupCommands");
    }
}
