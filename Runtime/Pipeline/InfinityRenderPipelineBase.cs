using System;
using UnityEngine;
using UnityEngine.VFX;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Component;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using InfinityTech.Rendering.Pipeline;
using InfinityTech.Rendering.Volume;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.AnalyticShadow;
using InfinityTech.Rendering.Temporal;
using InfinityTech.Rendering.TerrainPipeline;
using InfinityTech.Rendering.SceneModules;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace InfinityTech.Rendering.Pipeline
{
    internal enum EPipelineProfileId
    {
        FrameRendering,
        RecordRG,
        CompileRG,
        ExecuteRG,
        CopyReplayInputs
    }

    internal class CameraUniform
    {
        public int frameIndex;
        public int rawFrameIndex;
        public float2 jitter;
        private int2 m_PriorRenderSize;
        public int2 priorRenderSize => m_ResetHistory ? m_PreparedRenderSize : m_PriorRenderSize;
        public float deltaTime;
        private float m_LastDeltaTime;
        public float lastDeltaTime => m_ResetHistory ? deltaTime : m_LastDeltaTime;
        public Matrix4x4 matrix_WorldToView;
        public Matrix4x4 matrix_ViewToWorld;
        public Matrix4x4 matrix_Proj;
        public Matrix4x4 matrix_InvProj;
        public Matrix4x4 matrix_FlipYProj;
        public Matrix4x4 matrix_FlipYJitterProj;
        public Matrix4x4 matrix_InvFlipYJitterProj;
        public Matrix4x4 matrix_ViewFlipYProj;
        public Matrix4x4 matrix_InvViewFlipYProj;
        public Matrix4x4 matrix_ViewJitterProj;
        public Matrix4x4 matrix_InvViewJitterProj;
        public Matrix4x4 matrix_ViewFlipYJitterProj;
        public Matrix4x4 matrix_InvViewFlipYJitterProj;
        private Matrix4x4 m_Matrix_LastViewFlipYProj;
        public Matrix4x4 matrix_LastViewFlipYProj => m_ResetHistory ? matrix_ViewFlipYProj : m_Matrix_LastViewFlipYProj;
        private Matrix4x4 m_Matrix_LastViewFlipYJitterProj;
        public Matrix4x4 matrix_LastViewFlipYJitterProj => m_ResetHistory ? matrix_ViewFlipYJitterProj : m_Matrix_LastViewFlipYJitterProj;
        // 3-frame unjittered camera history (current / last / lastLast) for STP forward/backward projection.
        public Matrix4x4 unjitteredProj;
        private Matrix4x4 m_LastUnjitteredProj;
        public Matrix4x4 lastUnjitteredProj => m_ResetHistory ? unjitteredProj : m_LastUnjitteredProj;
        private Matrix4x4 m_LastLastUnjitteredProj;
        public Matrix4x4 lastLastUnjitteredProj => m_ResetHistory ? unjitteredProj : m_LastLastUnjitteredProj;
        private Matrix4x4 m_LastWorldToView;
        public Matrix4x4 lastWorldToView => m_ResetHistory ? matrix_WorldToView : m_LastWorldToView;
        private Matrix4x4 m_LastLastWorldToView;
        public Matrix4x4 lastLastWorldToView => m_ResetHistory ? matrix_WorldToView : m_LastLastWorldToView;
        public Vector3 preparedWorldPos;
        private Vector3 m_LastWorldPos;
        public Vector3 lastWorldPos => m_ResetHistory ? preparedWorldPos : m_LastWorldPos;
        private Vector3 m_LastLastWorldPos;
        public Vector3 lastLastWorldPos => m_ResetHistory ? preparedWorldPos : m_LastLastWorldPos;
        public Vector2 currentJitterUV;
        private Vector2 m_PreviousJitterUV;
        public Vector2 previousJitterUV => m_ResetHistory ? currentJitterUV : m_PreviousJitterUV;
        private Vector4 m_DepthParameters;
        private Vector4 m_TemporalParameters;
        private Vector4 m_SkyLightDiffuse;
        private Vector4 m_SkyLightSpecular;
        private Vector3 m_PreparedPosition;
        private Quaternion m_PreparedRotation;
        private Matrix4x4 m_PreparedProjection, m_LastProjection;
        private int2 m_PreparedRenderSize;
        private float m_PreparedDeltaTime;
        private double m_PreparedRealtime;
        private double m_CommittedRealtime;
        // The interval of a camera's first frame, which has no committed frame to measure from.
        private const float NominalFrameSeconds = 1.0f / 60.0f;
        private int m_CommittedFrames;
        private bool m_HasPreparedView;
        private bool m_ResetHistory;

        internal void Discard()
        {
            m_HasPreparedView = false;
            m_ResetHistory = false;
        }

        private bool m_HasCommittedView;
        private Vector3 m_LastCameraPosition;
        private Quaternion m_LastCameraRotation;
        private const float HistoryCutPosition = 2.0f;
        private const float HistoryCutAngle = 20.0f;

        internal bool hasCommittedView => m_HasCommittedView;

        // A jump beyond the cut thresholds or a projection change since the last committed frame.
        internal bool IsCut(Camera camera)
        {
            return Vector3.Distance(camera.transform.position, m_LastCameraPosition) > HistoryCutPosition
                || Quaternion.Angle(camera.transform.rotation, m_LastCameraRotation) > HistoryCutAngle
                || camera.projectionMatrix != m_LastProjection;
        }

        // realtime is FrameContext.realtime. deltaTime is the time since this camera's last committed frame, so a view
        // that is drawn intermittently (an occluded Scene view) sees its own interval, not the Editor tick's.
        internal void UpdateCurrFrameData(Camera camera, int2 renderSize, EHistoryReset historyReset, in TemporalFrameRequirements temporalRequirements, double realtime)
        {
            bool resetHistory = historyReset != EHistoryReset.None;
            m_HasPreparedView = true;
            m_PreparedPosition = camera.transform.position;
            m_PreparedRotation = camera.transform.rotation;
            m_PreparedProjection = camera.projectionMatrix;
            m_PreparedRenderSize = math.max(renderSize, new int2(1, 1));
            m_PreparedRealtime = realtime;
            m_PreparedDeltaTime = m_HasCommittedView ? (float)math.max(realtime - m_CommittedRealtime, 1e-4) : NominalFrameSeconds;
            int phaseCount = math.max(1, temporalRequirements.jitterPhaseCount);
            rawFrameIndex = m_CommittedFrames;
            frameIndex = rawFrameIndex % phaseCount;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (historyReset == EHistoryReset.Locked)
            {
                rawFrameIndex = 0;
                frameIndex = 0;
            }
#endif
            matrix_WorldToView = camera.worldToCameraMatrix;
            matrix_ViewToWorld = matrix_WorldToView.inverse;
            matrix_Proj = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true);
            matrix_FlipYProj = GL.GetGPUProjectionMatrix(camera.projectionMatrix, false);
            unjitteredProj = camera.projectionMatrix;
            preparedWorldPos = m_PreparedPosition;
            // A non-temporal camera always resets, so it never jitters.
            Matrix4x4 jitterProj = default;
            TemporalJitter.CalculateProjectionMatrix(camera, renderSize, temporalRequirements.jitterSpread, rawFrameIndex, phaseCount, ref jitter, ref jitterProj, ref matrix_FlipYJitterProj,
                applyJitter: !resetHistory && temporalRequirements.requiresJitter);
            matrix_InvProj = matrix_Proj.inverse;
            matrix_InvFlipYJitterProj = matrix_FlipYJitterProj.inverse;
            matrix_ViewFlipYProj = matrix_FlipYProj * matrix_WorldToView;
            matrix_InvViewFlipYProj = matrix_ViewFlipYProj.inverse;
            matrix_ViewJitterProj = jitterProj * matrix_WorldToView;
            matrix_InvViewJitterProj = matrix_ViewJitterProj.inverse;
            matrix_ViewFlipYJitterProj = matrix_FlipYJitterProj * matrix_WorldToView;
            matrix_InvViewFlipYJitterProj = matrix_ViewFlipYJitterProj.inverse;
            currentJitterUV = TemporalJitter.ProjectionJitterUV(matrix_FlipYJitterProj, matrix_FlipYProj);
            m_DepthParameters = new Vector4(camera.nearClipPlane, camera.farClipPlane, camera.orthographic ? 1 : 0, SystemInfo.usesReversedZBuffer ? 1 : 0);
            m_TemporalParameters = new Vector4(temporalRequirements.mipBias, temporalRequirements.renderScale, rawFrameIndex, temporalRequirements.isUpscaling ? 1.0f : 0.0f);
            deltaTime = m_PreparedDeltaTime;
            m_ResetHistory = resetHistory;
        }

        internal void SetSkyLight(in SkyLightState skyLight)
        {
            Color diffuseScale = skyLight.ResolveDiffuseScale();
            Color specularScale = skyLight.ResolveSpecularScale();
            float sinYaw = Mathf.Sin(skyLight.rotationRadians);
            float cosYaw = Mathf.Cos(skyLight.rotationRadians);
            m_SkyLightDiffuse = new Vector4(diffuseScale.r - 1.0f, diffuseScale.g - 1.0f, diffuseScale.b - 1.0f, sinYaw);
            m_SkyLightSpecular = new Vector4(specularScale.r - 1.0f, specularScale.g - 1.0f, specularScale.b - 1.0f, cosYaw - 1.0f);
        }

        internal void Commit()
        {
            if (!m_HasPreparedView) return;
            m_HasPreparedView = false;
            m_LastLastUnjitteredProj = lastUnjitteredProj;
            m_LastLastWorldToView = lastWorldToView;
            m_LastLastWorldPos = lastWorldPos;
            m_LastUnjitteredProj = unjitteredProj;
            m_LastWorldToView = matrix_WorldToView;
            m_LastWorldPos = preparedWorldPos;
            m_PriorRenderSize = m_PreparedRenderSize;
            m_LastDeltaTime = m_PreparedDeltaTime;
            m_CommittedRealtime = m_PreparedRealtime;
            m_Matrix_LastViewFlipYProj = matrix_ViewFlipYProj;
            m_Matrix_LastViewFlipYJitterProj = matrix_ViewFlipYJitterProj;
            m_LastCameraPosition = m_PreparedPosition;
            m_LastCameraRotation = m_PreparedRotation;
            m_LastProjection = m_PreparedProjection;
            m_PreviousJitterUV = currentJitterUV;
            m_ResetHistory = false;
            m_CommittedFrames++;
            m_HasCommittedView = true;
        }

        public void SetUniformData(CommandBuffer cmdBuffer, int2 renderSize, UniformBuffer<ViewUniform> viewBuffer)
        {
            float2 resolution = renderSize;
            cmdBuffer.SetGlobalVector(PassShaderIDs.ScreenParams, new Vector4(resolution.x, resolution.y, 1f + 1f / resolution.x, 1f + 1f / resolution.y));
            viewBuffer.Upload(cmdBuffer, CreateViewUniform());
        }

        // Editor overlays use a second depth draw at display resolution with the camera's unjittered projection.
        internal ViewUniform CreateViewUniform(bool unjittered = false)
        {
            Matrix4x4 rasterViewProjection = unjittered ? matrix_Proj * matrix_WorldToView : matrix_ViewJitterProj;
            return new ViewUniform
            {
                matrix_WorldToView = matrix_WorldToView,
                matrix_ViewToWorld = matrix_ViewToWorld,
                matrix_Proj = matrix_Proj,
                matrix_InvProj = matrix_InvProj,
                matrix_FlipYProj = matrix_FlipYProj,
                matrix_FlipYJitterProj = unjittered ? matrix_FlipYProj : matrix_FlipYJitterProj,
                matrix_InvFlipYJitterProj = unjittered ? matrix_FlipYProj.inverse : matrix_InvFlipYJitterProj,
                matrix_ViewJitterProj = rasterViewProjection,
                matrix_InvViewJitterProj = unjittered ? rasterViewProjection.inverse : matrix_InvViewJitterProj,
                matrix_ViewFlipYProj = matrix_ViewFlipYProj,
                matrix_InvViewFlipYProj = matrix_InvViewFlipYProj,
                matrix_ViewFlipYJitterProj = unjittered ? matrix_ViewFlipYProj : matrix_ViewFlipYJitterProj,
                matrix_InvViewFlipYJitterProj = unjittered ? matrix_InvViewFlipYProj : matrix_InvViewFlipYJitterProj,
                matrix_LastViewFlipYProj = matrix_LastViewFlipYProj,
                matrix_LastViewFlipYJitterProj = matrix_LastViewFlipYJitterProj,
                view_DepthParameters = m_DepthParameters,
                view_JitterUV = new Vector4(unjittered ? 0 : currentJitterUV.x, unjittered ? 0 : currentJitterUV.y, previousJitterUV.x, previousJitterUV.y),
                view_TemporalParameters = m_TemporalParameters,
                view_SkyLightDiffuse = m_SkyLightDiffuse,
                view_SkyLightSpecular = m_SkyLightSpecular
            };
        }
    }

    public abstract partial class InfinityRenderPipelineBase : RenderPipeline
    {
        private SupportedRenderingFeatures m_PreviousSupportedFeatures;
        private string m_PreviousGlobalRenderPipeline;
        private const string RtaoAssetDisabled = "Ray tracing is disabled on the RP Asset.";
        private const string RtaoFrameSettings = "Disabled by Frame Settings.";
        private const string RtaoVolumeInactive = "RTAO Volume is inactive.";
        private const string RtaoNotReady = "UnifiedRayTracing is not ready.";
        private const string RtaoNoInstances = "URT accel has no mesh instances.";
        private bool m_PreviousLightsUseLinearIntensity;
        private bool m_PreviousLightsUseColorTemperature;
        private bool m_PreviousUseScriptableRenderPipelineBatching;
#if UNITY_EDITOR
        private static InfinityRenderPipelineBase s_LightmapperStateOwner;
        private InfinityRenderPipelineBase m_PreviousLightmapperStateOwner;
        private bool m_LightmapperStateReleased;
        private UnityEngine.Experimental.GlobalIllumination.Lightmapping.RequestLightsDelegate m_PreviousLightmapperDelegate;
#endif

        private static InfinityRenderPipelineBase s_GlobalStateOwner;

        // The active pipeline's atmosphere cubemap from the last submitted frame (Editor baking-sky tool).
        internal static bool TryGetAtmosphereCubemap(out RenderTexture cubemap)
        {
            cubemap = null;
            InfinityRenderPipelineBase owner = s_GlobalStateOwner;
            return owner != null && owner.renderContext != null && owner.renderContext.atmosphereCache.TryGetCubemap(out cubemap);
        }
        private InfinityRenderPipelineBase m_PreviousGlobalStateOwner;
        private SupportedRenderingFeatures m_InstalledSupportedFeatures;
        private Material m_PreviousBlitMaterial;
        private int m_PreviousAntiAliasing;
        private bool m_InstalledBatching;
        private Material m_InstalledBlitMaterial;
        private VolumeProfile m_InstalledQualityProfile;
        private bool m_OwnsVolumeManager;
        private bool m_ResourcesDisposed;

        private readonly InfinityRenderPipelineAsset.Settings m_Settings;
        // What the derived pipeline records and requires; fixed for the pipeline's lifetime.
        private readonly PipelineCapabilities m_Capabilities;
        private struct ActiveCameraEntry
        {
            public Camera camera;
            public CameraFrameState state;
            public int scopeId;
            public bool endCallbackInvoked;
        }

        private struct FramePreamblePassData
        {
            public UniformBuffer<WindUniform> windBuffer;
            public WindUniform windUniform;
            public UniformBuffer<GlobalIllumination.GlobalIlluminationUniform> globalIlluminationBuffer;
            public GlobalIllumination.GlobalIlluminationUniform globalIlluminationUniform;
        }

        private static readonly RGTransferPassExecuteAction<FramePreamblePassData> s_ExecuteFramePreamble =
            static (in FramePreamblePassData data, in RGTransferEncoder encoder) =>
            {
                data.windBuffer.Upload(encoder.m_Core.commands, data.windUniform);
                data.globalIlluminationBuffer.Upload(encoder.m_Core.commands, data.globalIlluminationUniform);
            };

        private readonly List<AnalyticShadowLight> m_AnalyticLights = new List<AnalyticShadowLight>(64);
        private readonly List<ActiveCameraEntry> m_ActiveCameras = new List<ActiveCameraEntry>(4);
        private readonly Action<int, bool> m_OnScopeCompleted;
        private readonly CameraPreamblePass m_CameraPreamblePass = new CameraPreamblePass();
        private InfinityRenderPipelineGlobalSettings m_GlobalSettings;
        internal InfinityRenderPipelineResources resources;
        internal InfinityRenderPipelineRuntimeShaders shaders => resources.shaders;
        public sealed override RenderPipelineGlobalSettings defaultSettings => m_GlobalSettings;
        // The pipeline-lifetime root. Diagnostics observers read it outside the measured scopes.
        internal readonly RenderContext renderContext;
        // The asset snapshot this pipeline instance renders with (diagnostics read it outside the measured scopes).
        internal InfinityRenderPipelineAsset.Settings settings => m_Settings;

        private protected InfinityRenderPipelineBase(InfinityRenderPipelineAsset asset, in PipelineCapabilities capabilities)
        {
            // Pooled and retired resources are reused or destroyed only after their GPU completion fence passes.
            if (!SystemInfo.supportsGraphicsFence)
                throw new NotSupportedException("InfinityRP requires graphics fences.");
            if (asset == null)
                throw new ArgumentNullException(nameof(asset));
            if (capabilities.featureMask == null)
                throw new ArgumentException("PipelineCapabilities was not constructed.", nameof(capabilities));
            m_Capabilities = capabilities;
            m_Settings = asset.ResolveSettings();
            if (m_Settings.atmosphericalProfile == null)
                throw new ArgumentException("InfinityRP requires a pipeline asset with AtmosphericalProfile.", nameof(asset));
            if (m_Settings.config.hasBlockingConflict)
                throw new NotSupportedException("InfinityRP: " + m_Settings.config.blockingConflict);
            m_GlobalSettings = InfinityRenderPipelineGlobalSettings.Require();
            resources = new InfinityRenderPipelineResources(capabilities.requiredProducers);
            try
            {
                CaptureGraphicsState();
                SetGraphicsSetting();
                QualitySettings.antiAliasing = 0;
                RTHandles.Initialize(Screen.width, Screen.height);

                m_InstalledQualityProfile = asset.qualityVolumeProfile;
                VolumeManager.instance.Initialize(resources.defaultVolumeProfile, m_InstalledQualityProfile);
                m_OwnsVolumeManager = true;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                InfinityDebugDisplaySettings.EnsureRegistered();
#endif

                renderContext = new RenderContext(m_Settings, shaders.meshDrawPipelineCS, capabilities);
                m_OnScopeCompleted = OnScopeCompleted;
                renderContext.graph.onScopeCompleted = m_OnScopeCompleted;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                renderContext.graph.profiles.passRegistered = InfinityDebugDisplaySettings.current.timings.Register;
#endif
            }
            catch (Exception constructionFailure)
            {
                try { ReleaseOwnedResources(); }
                catch (Exception cleanupFailure) { throw new AggregateException(constructionFailure, cleanupFailure); }
                throw;
            }
        }

#if UNITY_EDITOR
        // Unity turns GL.wireframe on around a Wireframe-mode Scene view render, which would rasterize every full-screen
        // and shading draw as lines. The frame is recorded and submitted with it off, so every draw sees the state of a
        // shaded view; the Scene view wire passes rasterize their own lines (RGRasterEncoder.SetWireframe).
        private readonly struct EngineWireframeSuspension : IDisposable
        {
            private readonly bool m_EngineWireframe;

            internal EngineWireframeSuspension(bool engineWireframe)
            {
                m_EngineWireframe = engineWireframe;
                if (engineWireframe)
                {
                    GL.wireframe = false;
                }
            }

            public void Dispose()
            {
                if (m_EngineWireframe)
                {
                    GL.wireframe = true;
                }
            }
        }
#endif

        private FrameClock m_FrameClock;

        // The frame belongs to the base; a derived pipeline contributes only RecordFrame and RecordCamera.
        protected sealed override void Render(ScriptableRenderContext scriptableRenderContext, List<Camera> cameras)
        {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            PipelineDiagnostics.BeginFrame(cameras);
#endif
            FrameClock clock = m_FrameClock;
            bool sampleScene = clock.Sample();
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            // Unity keys native markers by name. Only a debugger-only replay may use local labels.
            renderContext.graph.profiles.localLabels = clock.replay && !UnityEngine.Profiling.Profiler.enabled
                && !InfinityDebugDisplaySettings.current.timings.recordPassTimings;
            renderContext.graph.asyncComputeOverride = InfinityDebugDisplaySettings.current.asyncComputeOverride;
#endif
            var frameContext = new FrameContext(scriptableRenderContext, clock);
            Exception firstCameraException = null;
            bool submitted = false;
            bool frameValid = false;

#if UNITY_EDITOR
            using (new EngineWireframeSuspension(GL.wireframe))
#endif
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            using (new PipelineFrameMeasurement.Scope(false, PipelineFrameMeasurement.enabled ? PipelineFrameMeasurement.CameraTypesOf(cameras) : 0))
#endif
            using (new ProfilingScope(ProfilingSampler.Get(EPipelineProfileId.FrameRendering)))
            {
                using (PipelineCpuMarkers.s_FrameBeginResourcePool.Auto())
                {
                    renderContext.resourcePool.BeginFrame();
                }
                using (PipelineCpuMarkers.s_FrameRecoverQueues.Auto())
                {
                    renderContext.graph.RecoverUnjoinedAsync(scriptableRenderContext, renderContext.resourcePool.requiresQueueDrain);
                    renderContext.resourcePool.QueueDrainAccepted();
                }

                // Even a paused Editor can run scripts that change transforms on each repaint.
                if (sampleScene)
                {
                    SampleScene();
                }
                CommandBuffer cmdBuffer = CommandBufferPool.Get();
                cmdBuffer.SetExecutionFlags(CommandBufferExecutionFlags.None);
                cmdBuffer.Clear();

                bool contextBegan = false;
                try
                {
                    using (PipelineCpuMarkers.s_FrameBeginRendering.Auto())
                    {
                        BeginContextRendering(scriptableRenderContext, cameras);
                    }
                    contextBegan = true;
#if UNITY_EDITOR
                    resources.ResolveShadersAfterImport();
#endif
                    using (PipelineCpuMarkers.s_FrameBeginTransactions.Auto())
                    {
                        IFrameTransaction[] frameTransactions = renderContext.frameTransactions;
                        for (int i = 0; i < frameTransactions.Length; ++i)
                        {
                            frameTransactions[i].BeginFrame();
                        }
                    }
                    // The scene wind is built once per frame and uploaded inside the root frame-preamble pass before any
                    // frame-scope or camera pass that reads it.
                    using (PipelineCpuMarkers.s_FrameUpdateWind.Auto())
                    {
                        renderContext.sceneWorld.wind.Update(frameContext.frame, frameContext.clock.sceneTime);
                    }
                    renderContext.sceneWorld.meshes.BeginFrame();
                    // The world light set follows the committed light table once per frame, before any graph reads it.
                    if (sampleScene)
                    {
                        using var lightScope = PipelineCpuMarkers.s_FrameUpdateWorldLights.Auto();
                        renderContext.sceneWorld.lights.UpdateWorld();
                        m_FrameClock = clock;
                    }
                    WindUniform windUniform = renderContext.sceneWorld.wind.ResolveUniform();
                    GlobalIllumination.GlobalIlluminationUniform giUniform = renderContext.sceneWorld.globalIllumination.ResolveUniform();

                    RGBuilder graph = renderContext.graph;
                    bool frameScopeSucceeded = false;
                    bool hasSurvivingCamera = false;
                    m_ActiveCameras.Clear();
                    try
                    {
                        using (new ProfilingScope(ProfilingSampler.Get(EPipelineProfileId.RecordRG)))
                        {
                            RecordFrameScope(frameContext, cameras, cmdBuffer, windUniform, giUniform, ref firstCameraException, out frameScopeSucceeded);
                            for (int i = 0; i < cameras.Count; ++i)
                            {
                                if (RecordCameraScope(frameContext, cameras[i], cameras, ref firstCameraException))
                                {
                                    hasSurvivingCamera = true;
                                }
                            }
                        }

                        if (!frameScopeSucceeded && !hasSurvivingCamera)
                        {
                            IFrameTransaction[] frameTransactions = renderContext.frameTransactions;
                            for (int t = 0; t < frameTransactions.Length; ++t)
                            {
                                frameTransactions[t].GraphFailed(false);
                            }
                        }
                        else if (graph.passCount > 0)
                        {
                            bool executeStarted = false;
                            try
                            {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                                graph.debugLabel = RGDebugSession.captureEnabled ? "Frame" : null;
#endif
                                using (new ProfilingScope(ProfilingSampler.Get(EPipelineProfileId.CompileRG)))
                                {
                                    graph.Compile();
                                }
                                executeStarted = true;
                                using (new ProfilingScope(ProfilingSampler.Get(EPipelineProfileId.ExecuteRG)))
                                {
                                    graph.ExecuteCompiled(scriptableRenderContext, cmdBuffer);
                                }
                            }
                            catch (Exception exception)
                            {
                                bool queueUncertain = executeStarted && graph.HasQueueSubmissionFailure;
                                FailPendingCameras(exception, queueUncertain);
                                IFrameTransaction[] frameTransactions = renderContext.frameTransactions;
                                for (int t = 0; t < frameTransactions.Length; ++t)
                                {
                                    frameTransactions[t].GraphFailed(queueUncertain);
                                }
                                if (firstCameraException == null)
                                {
                                    firstCameraException = exception;
                                }
                            }
                        }
                    }
                    finally
                    {
                        try
                        {
                            graph.ClearRecordedGraph();
                        }
                        catch (Exception cleanupError)
                        {
                            if (firstCameraException == null)
                            {
                                firstCameraException = cleanupError;
                            }
                            else
                            {
                                Debug.LogException(cleanupError);
                            }
                        }
                        ClosePendingCameras(scriptableRenderContext, ref firstCameraException);
                    }
                }
                catch (Exception exception)
                {
                    if (firstCameraException == null) firstCameraException = exception;
                }

                try
                {
                    frameValid = SubmitFrame(frameContext, cmdBuffer, ref firstCameraException, out submitted);
                }
                finally
                {
                    try
                    {
                        if (contextBegan)
                        {
                            using var endScope = PipelineCpuMarkers.s_FrameEndRendering.Auto();
                            EndContextRendering(scriptableRenderContext, cameras);
                        }
                    }
                    catch (Exception exception)
                    {
                        if (firstCameraException == null) firstCameraException = exception;
                    }
                    finally
                    {
                        try { cmdBuffer.Clear(); }
                        catch (Exception error) { if (firstCameraException == null) firstCameraException = error; }
                        try { CommandBufferPool.Release(cmdBuffer); }
                        catch (Exception error) { if (firstCameraException == null) firstCameraException = error; }
                    }
                }

            }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            PipelineDiagnostics.EndFrame(new PipelineFrameResult(renderContext.cameras.states, frameValid, submitted, firstCameraException,
                renderContext.graph.RetiredResourceCount, PipelineDiagnostics.AggregateRetiredLightBufferCount(renderContext.cameras.states), renderContext.graph.CanRetireSubmittedResources));
#endif
            if (firstCameraException != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstCameraException).Throw();
        }

        // Queues the frame, completes every frame transaction by the outcome and retires what the reuse fence covers.
        // A failure after submission is kept as the frame's first exception.
        private bool SubmitFrame(in FrameContext frameContext, CommandBuffer cmdBuffer, ref Exception firstCameraException, out bool submitted)
        {
            RGBuilder graph = renderContext.graph;
            ResourcePool resourcePool = renderContext.resourcePool;
            using var submitScope = PipelineCpuMarkers.s_FrameSubmit.Auto();
            GraphicsFence poolFence;
            ResourceReuseFence retiredReuseFence;
            using (PipelineCpuMarkers.s_FrameCreateFences.Auto())
            {
                poolFence = cmdBuffer.CreateGraphicsFence(GraphicsFenceType.CPUSynchronisation, SynchronisationStageFlags.AllGPUOperations);
                retiredReuseFence = new ResourceReuseFence
                {
                    hasGraphics = true, graphics = cmdBuffer.CreateAsyncGraphicsFence(), graphicsCompletion = poolFence
                };
            }
            bool frameValid = FrameSubmission.Execute(new ContextFrameSubmission(frameContext.scriptableRenderContext),
                cmdBuffer, ref firstCameraException, out submitted, out bool fenceCommandsQueued, out bool nativeSubmitted);

            try
            {
                using (PipelineCpuMarkers.s_FrameCompleteTransactions.Auto())
                {
                    // The debugger may execute just a prefix. Keep all producers retryable, even on a clean submit.
                    if (!nativeSubmitted || frameContext.clock.replay) renderContext.sceneWorld.meshes.transformVersions.RollbackUnsubmitted();
                    if (!nativeSubmitted) resourcePool.SubmissionUncertain(true);
                    else if (!fenceCommandsQueued || !graph.CanRetireSubmittedResources) resourcePool.SubmissionNeedsJoin();
                    frameValid &= graph.CanRetireSubmittedResources;
                    EFrameOutcome outcome = !frameValid ? EFrameOutcome.Failed : frameContext.clock.replay ? EFrameOutcome.Replay : EFrameOutcome.Committed;
                    renderContext.rayTracing?.CompleteFrame(outcome == EFrameOutcome.Committed);
                    CompleteFrameTransaction(renderContext.frameTransactions, renderContext.cameras.states, outcome);
                }
                if (nativeSubmitted && fenceCommandsQueued && graph.CanRetireSubmittedResources)
                {
                    using (PipelineCpuMarkers.s_FrameRetireResources.Auto())
                    {
                        FlushFrameRetirement(retiredReuseFence);
                        resourcePool.AfterSubmit(poolFence, retiredReuseFence);
                        if (!frameContext.clock.replay)
                        {
                            renderContext.cameras.Recycle(frameContext.frame, retiredReuseFence);
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                if (firstCameraException == null) firstCameraException = exception;
            }
            return frameValid;
        }

        // The frame-scope work recorded inside root scope 0 alongside the frame-preamble uniform upload.
        // A failure discards root scope 0, notifies shared frame transactions, and re-records the preamble for cameras.
        // The viewers of the current Render call (FrameScopeContext.interestPoints), reused per call.
        private readonly List<ViewInterestPoint> m_InterestPoints = new List<ViewInterestPoint>(4);

        private void RecordFramePreamble(RGBuilder graph, in WindUniform windUniform, in GlobalIllumination.GlobalIlluminationUniform giUniform)
        {
            RGTransferPassHandle<FramePreamblePassData> passHandle = graph.AddTransferPass<FramePreamblePassData>(PipelineProfiles.Get(CustomSamplerId.UploadFramePreamble));
            passHandle.SetScopeEntryBarrier();
            ref FramePreamblePassData data = ref passHandle.GetPassData();
            data.windBuffer = renderContext.windUniform;
            data.windUniform = windUniform;
            data.globalIlluminationBuffer = renderContext.globalIlluminationUniform;
            data.globalIlluminationUniform = giUniform;
            passHandle.SetExecuteFunc(s_ExecuteFramePreamble);
        }

        private void RecordFrameScope(in FrameContext frameContext, List<Camera> cameras, CommandBuffer cmdBuffer,
            in WindUniform windUniform, in GlobalIllumination.GlobalIlluminationUniform giUniform,
            ref Exception firstCameraException, out bool succeeded)
        {
            RGBuilder graph = renderContext.graph;
            using (PipelineCpuMarkers.s_FrameCollectViewers.Auto())
            {
                m_InterestPoints.Clear();
                for (int i = 0; i < cameras.Count; ++i)
                {
                    Camera camera = cameras[i];
                    if (camera.cameraType == CameraType.Game || camera.cameraType == CameraType.SceneView || camera.cameraType == CameraType.VR)
                    {
                        m_InterestPoints.Add(new ViewInterestPoint(UnityEntityId.ToUInt64(camera), camera.transform.position));
                    }
                }
            }
            var context = new FrameScopeContext(frameContext, renderContext.sceneWorld, m_Settings.meshBackendPolicy, cameras.Count, m_InterestPoints);
            try
            {
                RecordFramePreamble(graph, in windUniform, in giUniform);
                RecordFrame(context, cmdBuffer);
                succeeded = true;
            }
            catch (Exception exception)
            {
                succeeded = false;
                cmdBuffer.Clear();
                graph.DiscardScope(RGScopeId.Root);
                IFrameTransaction[] frameTransactions = renderContext.frameTransactions;
                for (int i = 0; i < frameTransactions.Length; ++i)
                {
                    frameTransactions[i].GraphFailed(false);
                }
                if (firstCameraException == null)
                {
                    firstCameraException = exception;
                }
                if (cameras.Count > 0)
                {
                    RecordFramePreamble(graph, in windUniform, in giUniform);
                }
            }
        }

        // One camera recorded into its own OrderedScope inside the frame-wide graph.
        // A failure rolls this camera's scope back, closes its BeginCameraRendering pairing immediately, and keeps the frame going.
        private bool RecordCameraScope(in FrameContext frameContext, Camera camera, List<Camera> cameras, ref Exception firstCameraException)
        {
            ScriptableRenderContext scriptableRenderContext = frameContext.scriptableRenderContext;
            RGBuilder graph = renderContext.graph;
            camera.TryGetComponent(out InfinityAdditionalCameraData cameraData);
            CameraFrameState state = BeginCameraState(frameContext.clock, camera, out bool newlyCreated, out int previousSeenFrame);
            using (PipelineCpuMarkers.s_CameraBeginRendering.Auto())
            {
                BeginCameraRendering(scriptableRenderContext, camera);
            }
            int activeIndex = m_ActiveCameras.Count;
            m_ActiveCameras.Add(new ActiveCameraEntry
            {
                camera = camera,
                state = state,
                scopeId = -1,
                endCallbackInvoked = false
            });

            int cameraScopeId = -1;
            try
            {
                CameraSetup setup = PrepareCamera(frameContext, camera, cameras, cameraData, state, newlyCreated, previousSeenFrame);
                ProfilingSampler cameraSampler = renderContext.cameras.GetSampler(camera, cameraData);
                using (RGScopeHandle cameraScope = graph.BeginScope(cameraSampler, setup.dimensions.textureCapacity, ERGSchedulingBoundary.OrderedScope))
                {
                    cameraScopeId = cameraScope.id;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    graph.SetScopeDebugTarget(camera.GetEntityId());
#endif
                    ActiveCameraEntry entry = m_ActiveCameras[activeIndex];
                    entry.scopeId = cameraScopeId;
                    m_ActiveCameras[activeIndex] = entry;

                    SceneCullingResults scene = CullCamera(frameContext, setup);
                    var context = new ViewContext(frameContext, setup, scene);
                    using (PipelineCpuMarkers.s_RecordUploadCameraUniforms.Auto())
                    {
                        m_CameraPreamblePass.Record(graph, context, renderContext.probeVolumes, ResolveLightingUniforms(context));
                    }
                    RecordCamera(context, null);
                    using (PipelineCpuMarkers.s_RecordEnsureRequiredProducers.Auto())
                    {
                        context.features.EnsureRequiredProducers(m_Capabilities.requiredProducers, context.temporalActive);
                    }
                }
                return true;
            }
            catch (Exception exception)
            {
                if (cameraScopeId >= 0)
                {
                    graph.DiscardScope(cameraScopeId);
                }
                ActiveCameraEntry entry = m_ActiveCameras[activeIndex];
                entry.scopeId = -1;
                entry.endCallbackInvoked = true;
                m_ActiveCameras[activeIndex] = entry;
                state.CameraFailed(false);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                PipelineDiagnostics.AfterCamera(camera, false, exception);
#endif
                // Shared frame transactions stay alive for surviving scopes; if nothing survives RecordRG, Render() calls GraphFailed(false).
                try
                {
                    using (PipelineCpuMarkers.s_CameraEndRendering.Auto())
                    {
                        EndCameraRendering(scriptableRenderContext, camera);
                    }
                }
                catch (Exception endError)
                {
                    if (firstCameraException == null)
                    {
                        firstCameraException = endError;
                    }
                    else
                    {
                        Debug.LogException(endError);
                    }
                }
                if (firstCameraException == null)
                {
                    firstCameraException = exception;
                }
                return false;
            }
        }

        private void OnScopeCompleted(int scopeId, bool succeeded)
        {
            if (!succeeded)
            {
                return;
            }
            for (int i = 0; i < m_ActiveCameras.Count; ++i)
            {
                ActiveCameraEntry entry = m_ActiveCameras[i];
                if (entry.scopeId == scopeId && !entry.endCallbackInvoked)
                {
                    entry.state.executeSucceeded = true;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                    PipelineDiagnostics.AfterCamera(entry.camera, true, null);
#endif
                    return;
                }
            }
        }

        private void FailPendingCameras(Exception exception, bool queueUncertain)
        {
            for (int i = 0; i < m_ActiveCameras.Count; ++i)
            {
                ActiveCameraEntry entry = m_ActiveCameras[i];
                if (entry.endCallbackInvoked || entry.state.executeSucceeded)
                {
                    continue;
                }
                entry.state.CameraFailed(queueUncertain);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                PipelineDiagnostics.AfterCamera(entry.camera, false, exception);
#endif
            }
        }

        private void ClosePendingCameras(ScriptableRenderContext scriptableRenderContext, ref Exception firstCameraException)
        {
            try
            {
                for (int i = 0; i < m_ActiveCameras.Count; ++i)
                {
                    ActiveCameraEntry entry = m_ActiveCameras[i];
                    if (entry.endCallbackInvoked)
                    {
                        continue;
                    }
                    entry.endCallbackInvoked = true;
                    m_ActiveCameras[i] = entry;
                    try
                    {
                        using (PipelineCpuMarkers.s_CameraEndRendering.Auto())
                        {
                            EndCameraRendering(scriptableRenderContext, entry.camera);
                        }
                    }
                    catch (Exception endError)
                    {
                        if (firstCameraException == null)
                        {
                            firstCameraException = endError;
                        }
                        else
                        {
                            Debug.LogException(endError);
                        }
                    }
                }
            }
            finally
            {
                m_ActiveCameras.Clear();
            }
        }

        // Marks the camera's cross-frame state as prepared this render. previousSeenFrame is its last render before this one.
        private CameraFrameState BeginCameraState(in FrameClock clock, Camera camera, out bool newlyCreated, out int previousSeenFrame)
        {
            using var stateScope = PipelineCpuMarkers.s_CameraBeginState.Auto();
            CameraFrameState state = renderContext.cameras.GetOrCreate(camera, out newlyCreated);
            previousSeenFrame = state.lastSeenFrame;
            if (!clock.replay)
            {
                state.lastSeenFrame = clock.frame;
            }
            state.camera = camera;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            state.debug = InfinityDebugDisplaySettings.current.ForCamera(camera);
#endif
            state.preparedThisRender = true;
            state.cameraType = camera.cameraType;
            state.executeSucceeded = false;
            return state;
        }

        // Every decision of this camera's frame that does not need culling.
        private CameraSetup PrepareCamera(in FrameContext frameContext, Camera camera, List<Camera> cameras, InfinityAdditionalCameraData cameraData,
            CameraFrameState state, bool newlyCreated, int previousSeenFrame)
        {
            using var prepareScope = PipelineCpuMarkers.s_CameraPrepare.Auto();
            CameraRenderPolicy policy = CameraRenderPolicy.For(camera.cameraType);
            ResolvedFrameSettings frameSettings = FrameSettingsUtility.Resolve(m_Settings.defaultFrameSettings, m_Settings.reflectionFrameSettings,
                policy.renderClass, cameraData != null && cameraData.customFrameSettings,
                cameraData != null ? cameraData.frameSettings : default);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            EDebugView debugView = DebugViewCatalog.AppliesTo(state.cameraType) ? state.debug.view : EDebugView.None;
            state.stableProjection = debugView != EDebugView.None && state.debug.StabilizeProjection();
#endif
            // The temporal backend is chosen first: the camera dimensions and every resource follow its requirements.
            ETemporalCameraOverride cameraOverride = cameraData != null ? cameraData.temporalOverride : ETemporalCameraOverride.FollowPipeline;
            int2 displaySize = new int2(math.max(1, camera.pixelWidth), math.max(1, camera.pixelHeight));
            TemporalFrameRequirements temporalRequirements = resources.temporalPlanner.PlanFrame(
                policy.TemporalInput(displaySize, m_Capabilities.Records(EFrameFeature.TemporalReconstruction), cameraOverride, m_Settings.temporal, newlyCreated),
                out _);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (state.stableProjection)
                temporalRequirements = temporalRequirements.WithoutJitter();
#endif
            CameraDimensionDescriptor dimensions = new CameraDimensionDescriptor(in temporalRequirements, camera.pixelRect);
            TemporalCameraState temporalState = state.GetTemporalState();
            bool backendChanged = temporalState.RequiresBackendSwitchReset(in temporalRequirements);
            EHistoryReset historyReset;
            using (PipelineCpuMarkers.s_CameraPrepareHistory.Auto())
            {
                historyReset = state.ResolveHistoryReset(camera, policy, newlyCreated, previousSeenFrame, frameContext.frame, dimensions, backendChanged);
                temporalState.PrepareFrame(in temporalRequirements);
                dimensions = dimensions.WithCapacity(state.internalCapacity.Prepare(dimensions.internalSize), state.displayCapacity.Prepare(dimensions.displaySize));
                if (!frameContext.clock.replay)
                {
                    state.preparedDimensions = dimensions;
                }
                state.historyCache.SetTextureCapacity(dimensions.textureCapacity);
                state.BeginFrame();
            }

            VolumeSnapshot volumes;
            using (PipelineCpuMarkers.s_CameraUpdateVolumes.Auto())
            {
                ResolveVolumeSelection(camera, cameras, cameraData, out Transform volumeTrigger, out LayerMask volumeLayerMask);
                VolumeManager.instance.Update(state.volumeStack, volumeTrigger, volumeLayerMask);
                volumes = VolumeSnapshot.Capture(state.volumeStack);
            }
            AtmosphereParameter atmosphere = AtmosphereParameter.FromProfile(m_Settings.atmosphericalProfile);
            atmosphere.ThrowIfInvalid();
            SkyLightState skyLight = SkyLightState.Default;
            if (policy.physicalAtmosphere && renderContext.sceneWorld.skyLights.ResolveActive(out SkyLight activeSkyLight))
            {
                skyLight = SkyLightState.FromComponent(activeSkyLight);
            }
            state.cameraUniform.UpdateCurrFrameData(camera, dimensions.internalSize, historyReset, in temporalRequirements, frameContext.realtime);
            state.cameraUniform.SetSkyLight(in skyLight);

            FeatureSupportContext featureSupport = ResolveFeatureSupport(policy, frameSettings, volumes);
            bool requiresMotion = policy.temporal;
            state.vfxBuffers = VFXManager.IsCameraBufferNeeded(camera);
            bool requiresHiZ = policy.temporal || (state.vfxBuffers & VFXCameraBufferTypes.Depth) != 0;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (debugView == EDebugView.MotionMagnitude)
            {
                requiresMotion = true;
            }
            RenderCaptureSession captureSession = RenderCaptureService.current;
            if (captureSession != null && !captureSession.Finished && captureSession.request.Matches(camera))
            {
                requiresMotion |= captureSession.Captures(ECaptureBuffer.Motion);
                requiresHiZ |= captureSession.Captures(ECaptureBuffer.HiZClosest) || captureSession.Captures(ECaptureBuffer.HiZFurthest);
            }
#endif
            using (PipelineCpuMarkers.s_CameraResolveFeatures.Auto())
            {
                state.features.ResolveFrame(new FrameFeatureInputs
                {
                    requiredProducers = m_Capabilities.requiredProducers, frameSettings = frameSettings, temporalActive = temporalRequirements.isActive,
                    requiresMotion = requiresMotion, requiresHiZ = requiresHiZ, volumes = volumes,
                    decalCount = renderContext.sceneWorld.decals.table.count, support = featureSupport
                });
            }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            state.debug.rendering.lastFeatures = state.features;
            state.debug.rendering.lastFrameSettings = frameSettings;
            state.debug.rendering.hasFrameSettings = true;
            state.debug.rendering.lastConfiguration = m_Settings.config;
            state.debug.rendering.hasConfiguration = true;
            state.debug.rendering.lastTemporalRequirements = temporalRequirements;
            state.debug.rendering.hasTemporalRequirements = true;
#endif
            // Unity keeps previous object transforms only for a camera that declares motion vectors. Declare them once,
            // before camera setup and culling; the flag stays on the camera.
            const DepthTextureMode motionOutputs = DepthTextureMode.MotionVectors | DepthTextureMode.Depth;
            if (state.features.ShouldRecord(EFrameFeature.Motion) && (camera.depthTextureMode & motionOutputs) != motionOutputs)
            {
                camera.depthTextureMode |= motionOutputs;
            }

            var setup = new CameraSetup(camera, state, policy, frameSettings, dimensions, historyReset,
                policy.postProcessing && CoreUtils.ArePostProcessesEnabled(camera), !CoreUtils.IsSceneLightingDisabled(camera),
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                debugView,
#endif
                ResolveOutputDecision(camera, state), volumes, atmosphere, featureSupport, temporalRequirements, skyLight);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            PipelineDiagnostics.BeforeCamera(frameContext, setup);
#endif
            return setup;
        }

        private OutputTransformDecision ResolveOutputDecision(Camera camera, CameraFrameState state)
        {
            UpdateHdrTonemapping();
            OutputTransformDecision decision = OutputTransformUtility.ResolveFromHardware(m_Settings.outputMode, m_Settings.hdrEncoding, camera,
                state.hasResolvedBackbufferFormat, state.lastResolvedBackbufferFormat);
            state.lastResolvedBackbufferFormat = decision.backbufferFormat;
            state.hasResolvedBackbufferFormat = decision.backbufferFormat != UnityEngine.Experimental.Rendering.GraphicsFormat.None;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (!state.loggedOutputDecision)
            {
                Debug.Log($"[InfinityRP] Present camera={camera.name} type={camera.cameraType} format={decision.backbufferFormat} colorSpace={decision.colorSpace} policy={decision.policy} authority={(decision.displayTransferAuthority ? "DisplayTransferCapability" : "TextureFormat")}");
                state.loggedOutputDecision = true;
            }
#endif
            return decision;
        }

        // Unity camera preparation, culling and everything that reads the culling results before recording.
        // Stream state (SetupCameraProperties, ViewUniform, LightingCameraState CBs, APV, VFX commands) runs in CameraPreamblePass.
        private SceneCullingResults CullCamera(in FrameContext frameContext, in CameraSetup setup)
        {
            ScriptableRenderContext scriptableRenderContext = frameContext.scriptableRenderContext;
            SceneWorld sceneWorld = renderContext.sceneWorld;
            CameraViewContexts viewContexts = setup.state.GetViewContexts();
            LightContext lightContext = viewContexts.lights;
            Camera camera = setup.camera;
            CullingResults cullingResults;
            MeshCullingContext mainCulling;
            EMeshDrawBackendPolicy requestedBackend;
            using (PipelineCpuMarkers.s_CameraSetup.Auto())
            {
#if UNITY_EDITOR
                if (camera.cameraType == CameraType.SceneView)
                {
                    ScriptableRenderContext.EmitWorldGeometryForSceneView(camera);
                }
#endif

                VFXManager.PrepareCamera(camera);

                using (PipelineCpuMarkers.s_CameraCullScene.Auto())
                {
                    camera.TryGetCullingParameters(out ScriptableCullingParameters cullingParameters);
                    bool castShadows = setup.policy.shadows;
                    // A local light may outrange the asset's Shadow Distance; casters are culled to the longest one in use.
                    cullingParameters.shadowDistance = castShadows && m_Settings.shadowDistance > 0f
                        ? Mathf.Max(m_Settings.shadowDistance, sceneWorld.lights.ResolveLongestShadowDistance()) : 0f;
                    CullingOptions shadowCullingOption = castShadows ? CullingOptions.ShadowCasters : CullingOptions.None;
                    cullingParameters.cullingOptions = shadowCullingOption | CullingOptions.NeedsLighting |
                        CullingOptions.NeedsReflectionProbes | CullingOptions.DisablePerObjectCulling;
                    cullingResults = scriptableRenderContext.Cull(ref cullingParameters);

                    requestedBackend = BeginMeshCamera(camera, m_Settings.meshBackendPolicy);
                    mainCulling = CameraCulling.Context(camera, ref cullingParameters);
                }

                using (PipelineCpuMarkers.s_CameraProcessTerrainLOD.Auto())
                {
                    sceneWorld.terrains.ProcessView(camera, setup.dimensions.internalSize);
                }

                using (PipelineCpuMarkers.s_CameraProcessLights.Auto())
                {
                    ShadowAllocatorSettings shadowSettings;
                    shadowSettings.cascadeMapResolution = m_Settings.cascadeShadowMapResolution;
                    shadowSettings.localAtlasWidth = m_Settings.localShadowAtlasWidth;
                    shadowSettings.localAtlasHeight = m_Settings.localShadowAtlasHeight;
                    shadowSettings.shadowDistance = setup.policy.shadows ? m_Settings.shadowDistance : 0f;
                    shadowSettings.cascadeRatios = m_Settings.cascadeSplitRatios;
                    shadowSettings.maxLocalLights = m_Settings.maxShadowedLocalLights;
                    shadowSettings.cascadeCount = setup.policy.shadows ? m_Settings.cascadeCount : 0;
                    shadowSettings.cascadeBlendWidth = m_Settings.cascadeBlendWidth;
                    shadowSettings.filterGuardTexels = m_Settings.shadowFilter.pcfRadius + 1;
                    if (setup.policy.shadows)
                    {
                        using (PipelineCpuMarkers.s_LightShadowCache.Auto())
                        {
                            ShadowAllocator.ResolveLocalTileBounds(m_Settings.localShadowAtlasWidth, m_Settings.localShadowAtlasHeight, out int minCacheTile, out int maxCacheTile);
                            sceneWorld.lights.shadowCache.Configure(m_Settings.cachedShadowAtlasWidth,
                                m_Settings.localShadowAtlasHeight, minCacheTile, maxCacheTile);
                            if (sceneWorld.lights.shadowCache.SlotCount > 0)
                            {
                                sceneWorld.lights.shadowCache.GetAtlas();
                            }
                        }
                    }
                    lightContext.Build(cullingResults, sceneWorld.lights, camera, shadowSettings, setup.dimensions.internalSize, sceneWorld.meshes,
                        sceneWorld.lights.shadowCasterPass, frameContext.frame, frameContext.realtime, frameContext.clock.replay, setup.policy.shadows ? sceneWorld.lights.shadowCache : null);
                    using (PipelineCpuMarkers.s_LightResolveCookies.Auto())
                    {
                        sceneWorld.lights.cookieAtlas.Configure(m_Settings.cookieAtlasResolution, m_Settings.cookieMaxSize);
                        // A camera with cookies / probes switched off resolves no atlas entries (records carry no cookie index).
                        lightContext.ResolveCookies(setup.frameSettings.IsEnabled(EFrameSetting.LightCookies) ? sceneWorld.lights.cookieAtlas : null,
                            cullingResults, frameContext.frame);
                    }
                }
                using (PipelineCpuMarkers.s_CameraResolveProbes.Auto())
                {
                    sceneWorld.probes.atlas.Configure(m_Settings.reflectionProbeResolution, m_Settings.maxReflectionProbes);
                    // Raster reflection volumes acquire their pinned slots for every camera (Acquire is idempotent within a frame).
                    sceneWorld.probes.UpdateVolumes(frameContext.frame);
                    bool probesEnabled = setup.frameSettings.IsEnabled(EFrameSetting.ReflectionProbes);
                    viewContexts.reflections.Build(probesEnabled ? sceneWorld.probes.atlas : null, sceneWorld.probes.table,
                        probesEnabled ? sceneWorld.probes.RasterReflectionCount : 0, sceneWorld.globalIllumination.reflectionCubes, cullingResults, camera,
                        setup.dimensions.internalSize, frameContext.frame);
                }
                using (PipelineCpuMarkers.s_CameraBuildDecals.Auto())
                {
                    sceneWorld.decals.textures.Configure(m_Settings.decalTextureResolution, m_Settings.decalTextureSlots);
                    viewContexts.decals.Build(sceneWorld.decals.table, sceneWorld.decals.textures, camera, setup.dimensions.internalSize, frameContext.frame);
                }
                using (PipelineCpuMarkers.s_CameraBuildAnalyticShadows.Auto())
                {
                    m_AnalyticLights.Clear();
                    var lightRecords = lightContext.Records;
                    for (int li = 0; li < lightRecords.Length; ++li)
                    {
                        LightRecord lr = lightRecords[li];
                        bool isDir = (lr.flags & LightRecordFlags.Directional) != 0;
                        m_AnalyticLights.Add(new AnalyticShadowLight
                        {
                            isDirectional = isDir,
                            positionWS = new float3(lr.positionRange.x, lr.positionRange.y, lr.positionRange.z),
                            toLightDirWS = -new float3(lr.forward.x, lr.forward.y, lr.forward.z),
                            range = lr.positionRange.w,
                            angularRadius = isDir ? lr.shape.w : lr.shape.x
                        });
                    }
                    bool allowAnalytic = m_Settings.enableAnalyticShadow && setup.frameSettings.IsEnabled(EFrameSetting.AnalyticShadow);
                    viewContexts.analyticShadows.Build(sceneWorld.analyticShadows.table, camera, setup.dimensions.internalSize, m_AnalyticLights,
                        allowAnalytic && m_Settings.enableAnalyticIndirectOcclusion,
                        allowAnalytic && m_Settings.enableAnalyticDirectShadow);
                }
                using (PipelineCpuMarkers.s_CameraResolveContentFeatures.Auto())
                {
                    ShadowAllocator shadowAllocator = lightContext.ShadowAllocator;
                    setup.state.features.ResolveContent(new ContentFeatureInputs
                    {
                        localLightList = lightContext.HasLocalLightList(),
                        contactShadowsEnabled = setup.frameSettings.IsEnabled(EFrameSetting.ContactShadows),
                        contactShadowVolume = VolumeComponentActive(setup.volumes.contactShadow),
                        contactShadowCasters = lightContext.SunHasContactShadow || lightContext.ContactLightCount > 0,
                        lightCookies = lightContext.CookieCount > 0,
                        reflectionProbes = viewContexts.reflections.ProbeCount > 0 || viewContexts.reflections.RasterReflectionCount > 0,
                        shadowMoments = setup.policy.shadows && (shadowAllocator.CascadeUsesMoments || shadowAllocator.LocalMomentSliceCount > 0),
                    }, setup.featureSupport);
                }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                InfinityDebugDisplaySettingsLighting lightingDebug = setup.state.debug.lighting;
                lightingDebug.lastDirectionalCount = lightContext.DirectionalLightCount;
                lightingDebug.lastLocalCount = lightContext.LocalLightCount;
                lightingDebug.lastReflectionProbeCount = viewContexts.reflections.ProbeCount;
                lightingDebug.lastRasterReflectionCount = viewContexts.reflections.RasterReflectionCount;
                lightingDebug.lastDBufferDecalCount = viewContexts.decals.DBufferDecalCount;
                lightingDebug.lastDirectDecalCount = viewContexts.decals.DirectDecalCount;
                lightingDebug.lastClusteredDecalCount = viewContexts.decals.ClusteredDecalCount;
                AnalyticShadowStats analyticStats = viewContexts.analyticShadows.Stats;
                lightingDebug.lastAnalyticOccluderCount = analyticStats.visibleOccluders;
                lightingDebug.lastAnalyticIndirectClusterEntries = analyticStats.indirectClusterEntries;
                lightingDebug.lastAnalyticDirectClusterEntries = analyticStats.directClusterEntries;
                lightingDebug.lastUnsupportedShapeCount = lightContext.UnsupportedShapeCount;
                lightingDebug.lastDistanceCulledCount = lightContext.DistanceCulledCount;
                lightingDebug.lastLightsWithoutData = lightContext.LightsWithoutDataCount;
                lightingDebug.lastDroppedMixedLightCount = lightContext.DroppedMixedLightCount;
#endif
            }

            PreviewEnvironmentSource previewEnvironment = setup.policy.physicalAtmosphere
                ? default
                : PreviewEnvironmentSource.Resolve(in cullingResults);
            return new SceneCullingResults(cullingResults, mainCulling, lightContext, viewContexts.reflections, viewContexts.decals, viewContexts.analyticShadows, sceneWorld.meshes, requestedBackend, viewContexts.decals.TotalDecalCount, previewEnvironment);
        }

        // The derived pipeline's camera-level lighting constant buffers uploaded by CameraPreamblePass.
        private protected virtual CameraLightingUniforms ResolveLightingUniforms(in ViewContext context) => default;

        // The derived pipeline's pass list in submission order, recorded into the render context's graph. cmdBuffer is null
        // in unified frame-graph recording because camera state uploads happen inside CameraPreamblePass. The base checks
        // the required producers after it.
        private protected abstract void RecordCamera(in ViewContext context, CommandBuffer cmdBuffer);

        // The derived pipeline's frame-scope passes, recorded into the render context's graph before the first camera.
        private protected abstract void RecordFrame(in FrameScopeContext context, CommandBuffer cmdBuffer);

        private EMeshDrawBackendPolicy BeginMeshCamera(Camera camera, EMeshDrawBackendPolicy assetPolicy)
        {
            MeshWorld world = renderContext.sceneWorld.meshes;
            EMeshDrawBackendPolicy requestedBackend = assetPolicy;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            InfinityDebugDisplaySettingsMesh debug = InfinityDebugDisplaySettings.current.mesh;
            EMeshDrawBackendPolicy? diagnosticOverride = null;
            if (PipelineDiagnostics.TryOverrideBackend(camera, out EMeshDrawBackendPolicy diagnosticBackend))
                diagnosticOverride = diagnosticBackend;
            requestedBackend = ResolveMeshBackend(diagnosticOverride, debug.backendOverride, assetPolicy);
#endif
            world.BeginCamera(camera);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            debug.requestedBackend = requestedBackend;
            // The backend of every pass that does not need strict back-to-front order; translucent color is always CPU.
            debug.actualBackend = world.SelectBackend(EMeshSortKey.State, requestedBackend);
            debug.backendReason = requestedBackend == EMeshDrawBackendPolicy.CPUDirect ? "Requested CPU Direct"
                : world.gpuBackend.isSupported ? "Indirect drawing supported" : "Indirect drawing unsupported; CPU Direct";
            debug.entityCount = world.entityCount;
            debug.elementSetCount = world.elementSetCount;
            debug.setElementCount = world.setElementCount;
            debug.passCacheCount = world.stats.passCacheCount;
            debug.commandCount = world.stats.commandCount;
#endif
            return requestedBackend;
        }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        /// <summary>A diagnostics override wins, then the Rendering Debugger, then the asset.</summary>
        internal static EMeshDrawBackendPolicy ResolveMeshBackend(EMeshDrawBackendPolicy? diagnosticOverride, EMeshDrawBackendPolicy? debugOverride,
            EMeshDrawBackendPolicy assetPolicy)
        {
            return diagnosticOverride ?? debugOverride ?? assetPolicy;
        }
#endif

        internal static void CompleteFrameTransaction(IFrameTransaction[] shared, Dictionary<int, CameraFrameState> states, EFrameOutcome outcome)
        {
            for (int i = 0; i < shared.Length; ++i)
            {
                if (outcome == EFrameOutcome.Committed) shared[i].CommitFrame();
                else shared[i].RollbackPending();
            }
            foreach (CameraFrameState state in states.Values)
            {
                if (outcome == EFrameOutcome.Committed && state.executeSucceeded) state.CommitFrame();
                else if (state.preparedThisRender) state.RollbackFrame(outcome == EFrameOutcome.Replay);
            }
        }

        private void FlushFrameRetirement(ResourceReuseFence reuseFence)
        {
            renderContext.graph.FlushRetiredResources(reuseFence);
            renderContext.rayTracing?.FlushRetired(reuseFence);
            IFrameTransaction[] frameTransactions = renderContext.frameTransactions;
            for (int i = 0; i < frameTransactions.Length; ++i)
            {
                frameTransactions[i].FlushRetired(reuseFence);
            }
            foreach (CameraFrameState state in renderContext.cameras.states.Values)
            {
                state.FlushRetired(reuseFence);
            }
            renderContext.sceneWorld.meshes.FlushRetired(reuseFence);
        }

        private void CaptureGraphicsState()
        {
            m_PreviousGlobalStateOwner = s_GlobalStateOwner;
#if UNITY_EDITOR
            m_PreviousLightmapperStateOwner = s_LightmapperStateOwner;
            m_PreviousLightmapperDelegate = UnityEngine.Experimental.GlobalIllumination.Lightmapping.GetDelegate();
#endif
            m_PreviousSupportedFeatures = SupportedRenderingFeatures.active;
            m_PreviousGlobalRenderPipeline = Shader.globalRenderPipeline;
            m_PreviousLightsUseLinearIntensity = GraphicsSettings.lightsUseLinearIntensity;
            m_PreviousLightsUseColorTemperature = GraphicsSettings.lightsUseColorTemperature;
            m_PreviousUseScriptableRenderPipelineBatching = GraphicsSettings.useScriptableRenderPipelineBatching;
            m_PreviousAntiAliasing = QualitySettings.antiAliasing;
            m_PreviousBlitMaterial = GraphicsUtility.s_BlitMaterial;
        }

#if UNITY_EDITOR
        private void InstallLightmapperState()
        {
            UnityEngine.Experimental.GlobalIllumination.Lightmapping.SetDelegate(InfinityLightmapperDelegate.Delegate);
            m_LightmapperStateReleased = false;
            s_LightmapperStateOwner = this;
        }

        private void RestoreLightmapperState()
        {
            m_LightmapperStateReleased = true;
            if (s_LightmapperStateOwner != this) return;
            var previousOwner = m_PreviousLightmapperStateOwner;
            var previousDelegate = m_PreviousLightmapperDelegate;
            while (previousOwner != null && previousOwner.m_LightmapperStateReleased)
            {
                if (previousDelegate == InfinityLightmapperDelegate.Delegate)
                    previousDelegate = previousOwner.m_PreviousLightmapperDelegate;
                previousOwner = previousOwner.m_PreviousLightmapperStateOwner;
            }
            s_LightmapperStateOwner = previousOwner;
            if (UnityEngine.Experimental.GlobalIllumination.Lightmapping.GetDelegate() == InfinityLightmapperDelegate.Delegate)
                UnityEngine.Experimental.GlobalIllumination.Lightmapping.SetDelegate(previousDelegate);
        }
#endif

        private void RestoreGraphicsState()
        {
#if UNITY_EDITOR
            RestoreLightmapperState();
#endif
            if (s_GlobalStateOwner != this) return;
            s_GlobalStateOwner = m_PreviousGlobalStateOwner != null && !m_PreviousGlobalStateOwner.m_ResourcesDisposed ? m_PreviousGlobalStateOwner : null;
            // A replacement pipeline may have already installed its own global state.
            if (!ReferenceEquals(SupportedRenderingFeatures.active, m_InstalledSupportedFeatures)) return;
            SupportedRenderingFeatures.active = m_PreviousSupportedFeatures;
            if (Shader.globalRenderPipeline == "InfinityRenderPipeline")
                Shader.globalRenderPipeline = m_PreviousGlobalRenderPipeline;
            if (GraphicsSettings.lightsUseLinearIntensity)
                GraphicsSettings.lightsUseLinearIntensity = m_PreviousLightsUseLinearIntensity;
            if (GraphicsSettings.lightsUseColorTemperature)
                GraphicsSettings.lightsUseColorTemperature = m_PreviousLightsUseColorTemperature;
            if (GraphicsSettings.useScriptableRenderPipelineBatching == m_InstalledBatching)
                GraphicsSettings.useScriptableRenderPipelineBatching = m_PreviousUseScriptableRenderPipelineBatching;
            if (QualitySettings.antiAliasing == 0)
                QualitySettings.antiAliasing = m_PreviousAntiAliasing;
            if (GraphicsUtility.s_BlitMaterial == m_InstalledBlitMaterial)
                GraphicsUtility.s_BlitMaterial = m_PreviousBlitMaterial;
        }

        private static void ResolveVolumeSelection(Camera camera, List<Camera> cameras, InfinityAdditionalCameraData cameraData, out Transform volumeTrigger, out LayerMask volumeLayerMask)
        {
            if (camera.cameraType == CameraType.Preview)
            {
                volumeTrigger = camera.transform;
                volumeLayerMask = 0;
                return;
            }

            InfinityAdditionalCameraData resolved = cameraData;
            if (camera.cameraType == CameraType.SceneView)
            {
                Camera game = FindUniqueActiveGameCamera(cameras);
                if (game != null)
                {
                    game.TryGetComponent(out resolved);
                }
            }

            volumeTrigger = (resolved != null && resolved.volumeTrigger != null) ? resolved.volumeTrigger : camera.transform;
            volumeLayerMask = resolved != null ? resolved.volumeLayerMask : (LayerMask)~0;
        }

        private static Camera FindUniqueActiveGameCamera(List<Camera> cameras)
        {
            Camera found = null;
            for (int i = 0; i < cameras.Count; ++i)
            {
                Camera candidate = cameras[i];
                if (candidate == null || candidate.cameraType != CameraType.Game || !candidate.isActiveAndEnabled)
                {
                    continue;
                }

                if (found != null)
                {
                    return null;
                }

                found = candidate;
            }

            return found;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void SetGraphicsSetting()
        {
            // Resolve dependencies and allocate the feature declaration before any global write.
            m_InstalledBatching = m_Settings.enableSRPBatch;
            m_InstalledBlitMaterial = resources.materials.blitMaterial;
            var installedFeatures = new SupportedRenderingFeatures()
            {
                // Probes are axis aligned (their capture is world aligned); influence and projection boxes blend.
                reflectionProbeModes = SupportedRenderingFeatures.ReflectionProbeModes.None,
                reflectionProbesBlendDistance = true,
                defaultMixedLightingModes = SupportedRenderingFeatures.LightmapMixedBakeModes.IndirectOnly,
                mixedLightingModes = SupportedRenderingFeatures.LightmapMixedBakeModes.IndirectOnly | SupportedRenderingFeatures.LightmapMixedBakeModes.Shadowmask,
                lightmapBakeTypes = LightmapBakeType.Baked | LightmapBakeType.Mixed | LightmapBakeType.Realtime,
                lightmapsModes = LightmapsMode.NonDirectional | LightmapsMode.CombinedDirectional,
                lightProbeProxyVolumes = true,
                // Both own light fields replace Light Probe Groups.
                overridesLightProbeSystem = m_Settings.supportProbeVolume || m_Settings.supportGlobalIllumination,
                skyOcclusion = m_Settings.supportProbeVolume,
                motionVectors = true,
                receiveShadows = true,
                reflectionProbes = true,
                rendererPriority = true,
                overridesFog = true,
                overridesOtherLightingSettings = true,
                editableMaterialRenderQueue = true,
                enlighten = false,
                overridesLODBias = true,
                overridesMaximumLODLevel = true,
                rendersUIOverlay = true,
                supportsHDR = true
            };
            m_InstalledSupportedFeatures = installedFeatures;
            s_GlobalStateOwner = this;
            InheritHdrTonemappingOwnership(m_PreviousGlobalStateOwner);
            SupportedRenderingFeatures.active = installedFeatures;
            Shader.globalRenderPipeline = "InfinityRenderPipeline";

            GraphicsUtility.s_BlitMaterial = m_InstalledBlitMaterial;

            GraphicsSettings.lightsUseLinearIntensity = true;
            GraphicsSettings.lightsUseColorTemperature = true;
            GraphicsSettings.useScriptableRenderPipelineBatching = m_InstalledBatching;
#if UNITY_EDITOR
            InstallLightmapperState();
#endif
        }

        private void SampleScene()
        {
            InvokeProxyUpdate();
            using (PipelineCpuMarkers.s_FrameUpdateMeshResidency.Auto())
            {
                renderContext.sceneWorld.meshes.UpdateResidency();
            }
            // The native renderer scan has two readers: the ray tracing scene and global illumination's occluders.
            if (m_Settings.enableRayTrace || renderContext.sceneWorld.globalIllumination.enabled)
            {
                using (PipelineCpuMarkers.s_FrameSyncNativeRenderers.Auto())
                {
                    renderContext.sceneWorld.natives.Sync();
                }
            }
            if (m_Settings.enableRayTrace && renderContext.rayTracing != null)
            {
                using (PipelineCpuMarkers.s_FrameInitializeRayTracing.Auto())
                {
                    renderContext.rayTracing.TryInitialize();
                }
                using (PipelineCpuMarkers.s_FrameSyncRayTracingGeometry.Auto())
                {
                    renderContext.rayTracing.SyncGeometry(renderContext.sceneWorld.meshes, renderContext.sceneWorld.natives);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void InvokeProxyUpdate()
        {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            using (new PipelineFrameMeasurement.Scope(true, 0))
#endif
            using (PipelineCpuMarkers.s_FrameUpdateProxies.Auto())
            {
                // One scene transaction across the modules, then poses: explicit static notifications and every dynamic transform.
                SceneWorld sceneWorld = renderContext.sceneWorld;
                using (PipelineCpuMarkers.s_SceneUpdateWorld.Auto())
                {
                    sceneWorld.Update();
                }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                using (new PipelineFrameMeasurement.Section(1))
#endif
                using (PipelineCpuMarkers.s_SceneApplyStaticPoses.Auto())
                {
                    sceneWorld.ApplyStaticPoses();
                }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                using (new PipelineFrameMeasurement.Section(0))
#endif
                using (PipelineCpuMarkers.s_SceneUpdateDynamicPoses.Auto())
                {
                    sceneWorld.meshes.UpdateDynamicPoses();
                }
                using (PipelineCpuMarkers.s_SceneScheduleGridBuild.Auto())
                {
                    sceneWorld.meshes.ScheduleGridBuild();
                }
            }
        }

        // A derived pipeline releases its pass-owned pool resources first and then calls this.
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) ReleaseOwnedResources();
        }

        // Idempotent; a derived constructor calls it to roll back after the base constructor succeeded.
        private protected void ReleaseOwnedResources()
        {
            if (m_ResourcesDisposed) return;
            m_ResourcesDisposed = true;
            var failures = new List<Exception>();
            void Release(Action action)
            {
                try { action(); }
                catch (Exception error) { failures.Add(error); }
            }
            bool ownsSharedResources = s_GlobalStateOwner == this;
            if (ownsSharedResources)
            {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                PipelineFrameMeasurement.Dispose();
#endif
                Release(RestoreHdrTonemapping);
            }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (ownsSharedResources) Release(PipelineDiagnostics.PipelineDisposed);
#endif
            // Pass-owned pool resources return before this (the derived Dispose). A failed construction reaches here
            // without the context.
            if (renderContext != null) Release(renderContext.Dispose);

            if (ownsSharedResources && m_OwnsVolumeManager &&
                ReferenceEquals(VolumeManager.instance.globalDefaultProfile, resources.defaultVolumeProfile) &&
                ReferenceEquals(VolumeManager.instance.qualityDefaultProfile, m_InstalledQualityProfile)) Release(VolumeManager.instance.Deinitialize);
            m_OwnsVolumeManager = false;
            Release(RestoreGraphicsState);
            if (failures.Count > 0) throw new AggregateException("InfinityRP resource disposal failed.", failures);
        }

        private static bool VolumeComponentActive(VolumeComponent component)
        {
            return GraphicsUtility.VolumeComponentActive(component);
        }

        // Per-camera support the registry cannot read from resources: the pipeline's features, temporal policy, diffusion
        // profiles and RTAO readiness. RTAO is ready when the pipeline records it and the asset, frame settings, volume and
        // UnifiedRayTracing environment allow it and the acceleration structure has instances; otherwise the reason is kept
        // for the Rendering Debugger, and ambient occlusion falls to GTAO.
        private FeatureSupportContext ResolveFeatureSupport(CameraRenderPolicy policy, in ResolvedFrameSettings frameSettings, in VolumeSnapshot volumes)
        {
            string rtaoReason = null;
            InfinityRayTracingEnvironment rayEnv = renderContext.rayTracing;
            if (!m_Capabilities.Records(EFrameFeature.RTAO))
                rtaoReason = FeatureRegistry.NotRecordedReason;
            else if (!m_Settings.enableRayTrace)
                rtaoReason = RtaoAssetDisabled;
            else if (!frameSettings.IsEnabled(EFrameSetting.RayTracedAmbientOcclusion))
                rtaoReason = RtaoFrameSettings;
            else if (!VolumeComponentActive(volumes.rayTracingAmbientOcclusion))
                rtaoReason = RtaoVolumeInactive;
            else if (rayEnv == null || !rayEnv.IsReady)
                rtaoReason = rayEnv != null && !string.IsNullOrEmpty(rayEnv.BlockReason) ? rayEnv.BlockReason : RtaoNotReady;
            else if (rayEnv.InstanceCount == 0)
                rtaoReason = RtaoNoInstances;
            rayEnv?.SetBlockReason(rtaoReason ?? string.Empty);
            return new FeatureSupportContext
            {
                pipelineFeatures = m_Capabilities.featureMask,
                resourceReasons = resources.featureResourceReasons,
                temporal = policy.temporal,
                hasDiffusionProfiles = m_Settings.hasDiffusionProfiles,
                renderingLayers = m_Settings.config.enableRenderingLayers,
                rayTracedOcclusionReady = rtaoReason == null,
                rayTracedOcclusionReason = rtaoReason,
            };
        }
    }
}
