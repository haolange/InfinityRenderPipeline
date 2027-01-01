#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Pipeline
{
    [Serializable]
    internal sealed class RenderCaptureRequest
    {
        public string outputDirectory, fixture, scene, camera;
        public CameraType cameraType = CameraType.Game;
        public string cameraEntity;
        public bool requestRepaint;
        public bool useFirstFrameDimensions;
        public bool captureRegionOnly;
        public Vector2Int waitForSizeChangeFrom;
        internal bool Matches(Camera target) => target.cameraType == cameraType &&
            (string.IsNullOrEmpty(cameraEntity) ? target.name == camera &&
                (cameraType == CameraType.SceneView || target.gameObject.scene.name == scene) : target.GetEntityId().ToString() == cameraEntity);
        public int width, height, warmupFrames = 120, frameCount = 3, frameInterval = 1;
        public float timeoutSeconds = 120;
        public bool includeConfidence = true;
        public bool lockHistoryReset;
        // A normal capture is the beauty image. Set this only to record a frame whose debug view is already active.
        public bool allowDebugView;
        public MeshPipeline.EMeshDrawBackendPolicy meshBackend = MeshPipeline.EMeshDrawBackendPolicy.Auto;
        public string[] buffers = { "DisplayColor", "Lighting" };
        public RectInt roi;
    }

    internal sealed class CaptureRetirement
    {
        public bool recorded, submitted, terminal, retired;
        public bool queueUncertain, hasDrainFence;
        public GraphicsFence drainFence;
        internal void QueueFailed()
        {
            recorded = true;
            queueUncertain = true;
        }
        internal bool ResolveUncertainQueue()
        {
            if (!queueUncertain || terminal || !submitted || !hasDrainFence || !drainFence.passed)
            {
                return false;
            }
            terminal = true;
            return true;
        }
        public bool CanRetire => !recorded || (submitted && terminal);
        public void Retire()
        {
            if (retired || !CanRetire)
            {
                throw new InvalidOperationException("Capture staging is still owned by queued GPU work.");
            }
            retired = true;
        }
    }

    internal sealed class RenderCaptureSession
    {
        [Serializable] internal sealed class BufferEvidence
        {
            public string semantic, producer, sourceQueue, queue = "Graphics", format, file, error;
            public string colorSpace, transferEncoding;
            public int width, height, layers, samples, producerFrame, recordedFrame, completionFrame, submissionFrame, sourceMip, captureIndex;
            public long bytes;
            public string resourceKind = "Texture", bufferTarget;
            public int bufferCount, bufferStride;
            public bool historyReset, submitted, readbackTerminal, retired;
            public TextureDescriptor sourceDescriptor;
            public RectInt sourceRoi;
            public RawCaptureStatistics statistics;
        }
        [Serializable] private sealed class ShadowEvidence
        {
            public int frame, validCount;
            public Vector4 splitDistances;
            public bool[] valid = new bool[4];
            public Matrix4x4[] rasterMatrices = new Matrix4x4[4], cullingMatrices = new Matrix4x4[4];
            public Vector4[] spheres = new Vector4[4], bias = new Vector4[4];
        }
        [Serializable] private sealed class CameraEvidence
        {
            public int frame, width, height, captureIndex, internalWidth, internalHeight;
            public Rect presentViewport;
            public string outputPolicy, outputTargetFormat;
            public string presentTarget, targetTexture, activeTexture;
            public int sourceWidth, sourceHeight, targetWidth, targetHeight;
            public Vector4 presentScaleBias;
            public bool presentExecuted;
            public bool postProcessingEnabled, sceneLightingEnabled;
            public string cameraType, motionPhase, debugView;
            public double gameTime, realtime;
            public Vector2 currentJitterUV, previousJitterUV;
            public string entity;
            public bool historyReset;
            public bool temporalColorValid;
            public string temporalColorSource;
            public Vector4 temporalColorGrid;
            public Vector3 position;
            public Quaternion rotation;
            public Matrix4x4 view, projection, jitteredViewProjection, inverseJitteredViewProjection, previousJitteredViewProjection, motionViewProjection, previousMotionViewProjection;
        }
        [Serializable] private sealed class SessionEvidence
        {
            public string status = "Warming", error, persistenceError, unity, api, gpu, platform, scene, camera;
            public int successfulFrames, capturedFrames, outstanding, retired, nativeRetired;
            public string[] volumeSnapshots;
            public List<ShadowEvidence> shadows = new List<ShadowEvidence>();
            public List<CameraEvidence> frames = new List<CameraEvidence>();
            public List<BufferEvidence> buffers = new List<BufferEvidence>();
            public List<NativeDisplayProbe.Evidence> nativeDisplays = new List<NativeDisplayProbe.Evidence>();
        }
        internal sealed class Staging : RenderGraph.IRGPassQueueObserver
        {
            public RenderTexture texture;
            public RTHandle handle;
            public readonly CaptureRetirement lifetime = new CaptureRetirement();
            public BufferEvidence evidence;
            public RenderCaptureSession owner;
            public GraphicsFormat readbackFormat;
            public void OnQueued() => lifetime.recorded = true;
            public void OnQueueFailed() => lifetime.QueueFailed();
            public void Complete(AsyncGPUReadbackRequest request) => owner.OnReadback(this, request);
        }

        internal readonly RenderCaptureRequest request;
        private readonly SessionEvidence m_Evidence;
        private readonly List<Staging> m_Staging = new List<Staging>();
        private readonly List<NativeDisplayProbe> m_NativeProbes = new List<NativeDisplayProbe>();
        private readonly double m_Started;
        private bool m_StopRecording, m_CameraSucceeded, m_CaptureThisFrame, m_DidCapture, m_PersistenceFailed;
        private Camera m_Camera;
        private bool m_CameraAssigned;
        private int m_LastGraphFrame = -1;
        private int m_CaptureIndex;
        private int m_Frame;
        private int m_CountedFrame;
        private bool m_HasCountedFrame;
        private bool m_CountThisFrame;
        private bool m_DimensionsResolved;
        internal int CapturedFrames => m_Evidence.capturedFrames;
        internal int SuccessfulFrames => m_Evidence.successfulFrames;
        public bool Finished => m_StopRecording && m_Staging.Count == 0 && m_NativeProbes.Count == 0;
        public bool CaptureThisFrame => m_CaptureThisFrame;
        internal string Status => m_Evidence.status;
        internal int OutstandingCount => m_Staging.Count + m_NativeProbes.Count;

        private readonly ECaptureBuffer m_Buffers;

        internal bool Captures(ECaptureBuffer buffer) => (m_Buffers & buffer) != 0;

        internal RenderCaptureSession(RenderCaptureRequest captureRequest)
        {
            Validate(captureRequest);
            request = JsonUtility.FromJson<RenderCaptureRequest>(JsonUtility.ToJson(captureRequest));
            foreach (string semantic in request.buffers)
            {
                RenderCaptureService.TryParseBuffer(semantic, out ECaptureBuffer buffer);
                m_Buffers |= buffer;
            }
            Directory.CreateDirectory(request.outputDirectory);
            File.WriteAllText(Path.Combine(request.outputDirectory, "request.json"), JsonUtility.ToJson(request, true));
            m_Started = Time.realtimeSinceStartupAsDouble;
            m_Evidence = new SessionEvidence { unity = Application.unityVersion, api = SystemInfo.graphicsDeviceType.ToString(),
                gpu = SystemInfo.graphicsDeviceName, platform = Application.platform.ToString(), scene = request.scene, camera = request.camera };
            Save(true);
        }

        internal static void Validate(RenderCaptureRequest request)
        {
            if (request == null || !Path.IsPathRooted(request.outputDirectory ?? "") || Directory.Exists(request.outputDirectory))
                throw new ArgumentException("Capture requires a new absolute output directory.");
            if (string.IsNullOrWhiteSpace(request.fixture) || string.IsNullOrWhiteSpace(request.scene) || string.IsNullOrWhiteSpace(request.camera))
                throw new ArgumentException("Capture requires fixed fixture, scene and camera identifiers.");
            if (request.width < 1 || request.height < 1 || request.warmupFrames < 0 || request.frameCount < 1 || request.frameCount > 128 || request.frameInterval < 1 || request.timeoutSeconds <= 0)
                throw new ArgumentException("Invalid capture dimensions, frame range or timeout.");
            if (request.roi.width < 1 || request.roi.height < 1 || request.roi.xMin < 0 || request.roi.yMin < 0 || request.roi.xMax > request.width || request.roi.yMax > request.height)
                throw new ArgumentException("Declare a nonempty in-bounds ROI before capture.");
            if (request.captureRegionOnly && request.useFirstFrameDimensions)
                throw new ArgumentException("Region capture requires explicit frame dimensions.");
            if (request.buffers == null || request.buffers.Length == 0)
            {
                throw new ArgumentException("Capture requires explicit source buffers.");
            }
            if (request.cameraType != CameraType.Game && request.cameraType != CameraType.SceneView)
                throw new ArgumentException("Normal capture supports explicitly selected Game and SceneView cameras.");
            ECaptureBuffer requested = ECaptureBuffer.None;
            foreach (string semantic in request.buffers)
            {
                if (!RenderCaptureService.TryParseBuffer(semantic, out ECaptureBuffer buffer) || (requested & buffer) != 0)
                    throw new ArgumentException("Unknown or duplicate capture source: " + semantic);
                requested |= buffer;
            }
            if ((requested & ECaptureBuffer.TAAReprojection) != 0 && !request.includeConfidence)
                throw new ArgumentException("TAA reprojection capture requires diagnostics for this frame.");
        }

        // frame is FrameContext.frame. BeforeCamera passes that value; this session does not read Time.frameCount here.
        internal void PrepareCamera(int frame, in CameraSetup setup)
        {
            Camera camera = setup.camera;
            CameraFrameState state = setup.state;
            m_CaptureThisFrame = false;
            if (m_StopRecording || !request.Matches(camera))
            {
                return;
            }
            if (m_CameraAssigned && m_Camera != camera)
            {
                Fail("The fixed capture camera was replaced.");
                return;
            }
            if (request.useFirstFrameDimensions && !m_DimensionsResolved)
            {
                if (request.waitForSizeChangeFrom.x > 0 && camera.pixelWidth == request.waitForSizeChangeFrom.x && camera.pixelHeight == request.waitForSizeChangeFrom.y)
                {
                    return;
                }
                request.width = camera.pixelWidth;
                request.height = camera.pixelHeight;
                request.roi = new RectInt(0, 0, request.width, request.height);
                m_DimensionsResolved = true;
                File.WriteAllText(Path.Combine(request.outputDirectory, "resolved-target.json"), JsonUtility.ToJson(request, true));
            }
            m_Camera = camera;
            m_CameraAssigned = true;
            m_CountThisFrame = false;
            // A Game view repaint renders again inside the same player frame. Count and capture that frame once.
            if (m_HasCountedFrame && frame == m_CountedFrame)
            {
                return;
            }
            m_CountThisFrame = true;
            m_Frame = frame;
            m_CaptureIndex++;
            // The view is the one CameraSetup resolved for this camera. A beauty capture rejects any other view;
            // an opted-in capture records that view and still reads post from its own buffer.
            if (camera.pixelWidth != request.width || camera.pixelHeight != request.height
                || (setup.debugView != EDebugView.None && !request.allowDebugView))
            { Fail("Camera dimensions or normal-beauty DebugView contract changed."); return; }
            if (setup.resetsHistory)
            {
                m_Evidence.successfulFrames = 0;
            }
            m_CaptureThisFrame = m_Evidence.successfulFrames >= request.warmupFrames &&
                (m_Evidence.successfulFrames - request.warmupFrames) % request.frameInterval == 0;
            if (m_CaptureThisFrame)
            {
                m_Evidence.status = "Capturing";
                m_Evidence.frames.Add(new CameraEvidence { gameTime = Time.timeAsDouble, realtime = Time.realtimeSinceStartupAsDouble, frame = m_Frame, captureIndex = m_CaptureIndex, cameraType = camera.cameraType.ToString(), motionPhase = PipelineDiagnostics.motionPhase,
                    currentJitterUV = state.cameraUniform.currentJitterUV, previousJitterUV = state.cameraUniform.previousJitterUV, width = camera.pixelWidth, height = camera.pixelHeight,
                    entity = camera.GetEntityId().ToString(), historyReset = setup.resetsHistory, debugView = setup.debugView.ToString(),
                    postProcessingEnabled = setup.postProcessingEnabled, sceneLightingEnabled = setup.sceneLightingEnabled,
                    internalWidth = setup.dimensions.internalSize.x, internalHeight = setup.dimensions.internalSize.y, presentViewport = setup.dimensions.outputViewport,
                    position = camera.transform.position, rotation = camera.transform.rotation, view = camera.worldToCameraMatrix,
                    projection = camera.projectionMatrix, jitteredViewProjection = state.cameraUniform.matrix_ViewFlipYJitterProj,
                    inverseJitteredViewProjection = state.cameraUniform.matrix_InvViewFlipYJitterProj,
                    previousJitteredViewProjection = state.cameraUniform.matrix_LastViewFlipYJitterProj,
                    motionViewProjection = state.cameraUniform.matrix_ViewFlipYProj, previousMotionViewProjection = state.cameraUniform.matrix_LastViewFlipYProj });
                var snapshots = new List<string>();
                VolumeProfile defaultProfile = InfinityRenderPipelineGlobalSettings.ResolveDefaultVolumeProfile();
                foreach (VolumeComponent component in defaultProfile.components)
                {
                    VolumeComponent blended = state.volumeStack.GetComponent(component.GetType());
                    if (blended == null)
                    {
                        Fail("Required Volume registry type missing: " + component.GetType().FullName);
                        return;
                    }
                    snapshots.Add(JsonUtility.ToJson(blended));
                }
                m_Evidence.volumeSnapshots = snapshots.ToArray();
            }
        }

        internal void RecordTemporalColorState(Camera camera, in TemporalColorView source, bool upscaling)
        {
            if (!m_CaptureThisFrame || m_Camera != camera || m_Evidence.frames.Count == 0)
            {
                return;
            }
            var frame = m_Evidence.frames[m_Evidence.frames.Count - 1];
            frame.temporalColorValid = source.valid;
            frame.temporalColorSource = upscaling ? "UnsharpenedUpscale" : "UnsharpenedTAA";
            frame.temporalColorGrid = source.resolution;
        }

        internal void RecordShadowState(LightPipeline.ShadowAllocator allocator)
        {
            var shadow = new ShadowEvidence { frame = m_Frame, validCount = allocator.CascadeAllocatedCount, splitDistances = allocator.CascadeSplitDistances };
            for (int i = 0; i < 4; i++)
            {
                shadow.valid[i] = allocator.CascadeSlices[i].valid;
                shadow.rasterMatrices[i] = allocator.CascadeMatrices[i];
                shadow.cullingMatrices[i] = allocator.CascadeSlices[i].cullingMatrix;
                shadow.spheres[i] = allocator.CascadeSpheres[i];
                shadow.bias[i] = allocator.CascadeSlices[i].casterBias;
            }
            m_Evidence.shadows.Add(shadow);
        }

        internal Staging Reserve(string semantic, string producer, TextureDescriptor descriptor, bool historyReset)
        {
            if (!m_CaptureThisFrame || m_StopRecording)
            {
                throw new InvalidOperationException("No capture frame was prepared.");
            }
            if (descriptor.width < 1 || descriptor.height < 1 || descriptor.slices != 1 || descriptor.dimension != TextureDimension.Tex2D || descriptor.msaaSamples != EMSAASamples.None || descriptor.useMipMap)
                throw new InvalidOperationException("Capture source requires an explicit single-mip, non-MSAA 2D descriptor.");
            RectInt sourceRoi = ScaleRoi(descriptor.width, descriptor.height);
            int width = request.captureRegionOnly ? sourceRoi.width : descriptor.width;
            int height = request.captureRegionOnly ? sourceRoi.height : descriptor.height;
            RTHandle handle = RTHandles.Alloc(width, height, new RTHandleAllocInfo("CaptureStaging_" + semantic)
            {
                slices = descriptor.slices,
                format = descriptor.depthStencilFormat != GraphicsFormat.None ? descriptor.depthStencilFormat : descriptor.colorFormat,
                filterMode = FilterMode.Point,
                wrapModeU = TextureWrapMode.Clamp,
                wrapModeV = TextureWrapMode.Clamp,
                wrapModeW = TextureWrapMode.Clamp,
                dimension = descriptor.dimension,
                isShadowMap = descriptor.isShadowMap
            });
            RenderTexture texture = handle.rt;
            if (texture == null || !texture.IsCreated())
            {
                RTHandles.Release(handle);
                throw new InvalidOperationException("Capture staging allocation failed.");
            }
            GraphicsFormat readbackFormat = descriptor.depthStencilFormat == GraphicsFormat.None ? texture.graphicsFormat : texture.depthStencilFormat;
            var evidence = new BufferEvidence { semantic = semantic, producer = producer, format = readbackFormat.ToString(),
                colorSpace = semantic == "DisplayColor" || semantic == "PostProcess" ? "DisplayLinear-Rec709" : "SemanticData",
                transferEncoding = semantic == "DisplayColor" || semantic == "PostProcess" ? "Linear; final target transfer belongs to Present" : "None",
                width = texture.width, height = texture.height, layers = texture.volumeDepth, samples = texture.antiAliasing,
                producerFrame = m_Frame, recordedFrame = m_Frame, captureIndex = m_CaptureIndex, historyReset = historyReset, sourceDescriptor = descriptor,
                sourceRoi = sourceRoi };
            var staging = new Staging { texture = texture, handle = handle, evidence = evidence, owner = this, readbackFormat = readbackFormat };
            m_Staging.Add(staging);
            m_Evidence.buffers.Add(evidence);
            m_DidCapture = true;
            Save();
            return staging;
        }

        internal void RecordPresent(Camera camera, in Rect viewport, in Vector4 scaleBias, int width, int height, bool executed)
        {
            if (!m_CaptureThisFrame || m_Evidence.frames.Count == 0)
            {
                return;
            }
            CameraEvidence frame = m_Evidence.frames[m_Evidence.frames.Count - 1];
            frame.presentViewport = viewport;
            frame.presentScaleBias = scaleBias;
            frame.sourceWidth = width;
            frame.sourceHeight = height;
            frame.presentExecuted = executed;
            if (camera != null)
            {
                frame.presentTarget = camera.targetTexture != null ? "RenderTexture:" + camera.targetTexture.GetEntityId() : "BuiltinRenderTextureType.CameraTarget";
                frame.targetTexture = camera.targetTexture == null ? "null" : camera.targetTexture.GetEntityId().ToString();
                frame.activeTexture = camera.activeTexture == null ? "null" : camera.activeTexture.GetEntityId().ToString();
                var texture = camera.targetTexture != null ? camera.targetTexture : camera.activeTexture;
                if (texture != null)
                {
                    frame.targetWidth = texture.width;
                    frame.targetHeight = texture.height;
                }
            }
        }

        internal void RecordOutputDecision(in OutputTransformDecision decision)
        {
            if (!m_CaptureThisFrame || m_Evidence.frames.Count == 0)
            {
                return;
            }
            CameraEvidence frame = m_Evidence.frames[m_Evidence.frames.Count - 1];
            frame.outputPolicy = decision.policy.ToString();
            frame.outputTargetFormat = decision.backbufferFormat.ToString();
        }

        private RectInt ScaleRoi(int width, int height)
        {
            int left = (int)((long)request.roi.xMin * width / request.width);
            int bottom = (int)((long)request.roi.yMin * height / request.height);
            int right = (int)(((long)request.roi.xMax * width + request.width - 1) / request.width);
            int top = (int)(((long)request.roi.yMax * height + request.height - 1) / request.height);
            return new RectInt(left, bottom, right - left, top - bottom);
        }

        internal void CameraExecuted(Camera camera, bool success, Exception exception = null)
        {
            if (Finished)
            {
                return;
            }
            if (camera != m_Camera)
            {
                return;
            }
            m_CameraSucceeded = success;
            if (!success)
            {
                Fail(exception != null ? exception.ToString() : "Captured camera graph failed; frame cannot count as successful.");
            }
        }

        internal NativeDisplayProbe ReserveNativeProbe()
        {
            if (!m_CaptureThisFrame || m_StopRecording)
            {
                return null;
            }
            NativeDisplayProbe probe = NativeDisplayProbe.Create(m_Frame);
            if (probe != null)
            {
                m_NativeProbes.Add(probe);
                m_Evidence.nativeDisplays.Add(probe.evidence);
            }
            return probe;
        }

        internal void RecordGraph(RenderGraph.RGBuilder graph, int frame)
        {
            if (m_LastGraphFrame == m_CaptureIndex)
            {
                return;
            }
            var report = new System.Text.StringBuilder();
            report.Append("graph ").Append(string.IsNullOrEmpty(graph.debugLabel) ? graph.name : graph.debugLabel)
                .Append(" frame ").Append(frame)
                .Append(" camera ").Append(m_Camera != null ? m_Camera.name : string.Empty)
                .Append(" scopes ").Append(graph.ScopeCount)
                .Append(" compile ").Append(string.Join(",", RenderGraph.RGCpuMarkers.CompileStageNames))
                .AppendLine();
            for (int i = 0; i < graph.ScopeCount; ++i)
            {
                RenderGraph.RGScopeRecord scope = graph.GetScopeRecord(i);
                report.Append("scope ").Append(i)
                    .Append(" parent ").Append(scope.parentScopeId.value)
                    .Append(" boundary ").Append(scope.boundary)
                    .Append(" discarded ").Append(scope.discarded)
                    .Append(" label ").Append(graph.GetScopeLabel(i))
                    .AppendLine();
            }
            report.Append(graph.DescribeCompiledGraph());
            File.WriteAllText(Path.Combine(request.outputDirectory, "compiled-graph-" + m_CaptureIndex + "-" + frame + ".txt"), report.ToString());
            m_LastGraphFrame = m_CaptureIndex;
        }

        internal void AfterSubmit()
        {
            if (Finished)
            {
                return;
            }
            foreach (NativeDisplayProbe probe in m_NativeProbes)
                if (probe.lifetime.recorded)
                {
                    probe.lifetime.submitted = true;
                }
            foreach (Staging staging in m_Staging)
            {
                if (!staging.lifetime.recorded || staging.lifetime.submitted)
                {
                    continue;
                }
                staging.lifetime.submitted = staging.evidence.submitted = true;
                staging.evidence.submissionFrame = m_Frame;
            }
            bool needsDrainFence = false;
            foreach (Staging staging in m_Staging)
                needsDrainFence |= staging.lifetime.queueUncertain && !staging.lifetime.hasDrainFence;
            foreach (NativeDisplayProbe probe in m_NativeProbes)
                needsDrainFence |= probe.lifetime.queueUncertain && !probe.lifetime.hasDrainFence;
            if (needsDrainFence)
            {
                // This exceptional path synchronously drains native readback requests after Submit.
                // No normal-frame capture waits here. Requests that never existed carry no data.
                AsyncGPUReadback.WaitAllRequests();
                foreach (Staging staging in m_Staging)
                {
                    if (!staging.lifetime.queueUncertain || staging.lifetime.terminal)
                    {
                        continue;
                    }
                    staging.lifetime.terminal = true;
                    staging.evidence.error = "Uncertain queue drained without a native readback callback; no data available.";
                    Fail(staging.evidence.error);
                }
                var commands = CommandBufferPool.Get();
                try
                {
                    GraphicsFence fence = commands.CreateAsyncGraphicsFence();
                    Graphics.ExecuteCommandBuffer(commands);
                    foreach (Staging staging in m_Staging)
                    {
                        if (!staging.lifetime.queueUncertain || staging.lifetime.hasDrainFence)
                        {
                            continue;
                        }
                        staging.lifetime.drainFence = fence;
                        staging.lifetime.hasDrainFence = true;
                    }
                    foreach (NativeDisplayProbe probe in m_NativeProbes)
                    {
                        if (!probe.lifetime.queueUncertain || probe.lifetime.hasDrainFence)
                        {
                            continue;
                        }
                        probe.lifetime.drainFence = fence;
                        probe.lifetime.hasDrainFence = true;
                    }
                }
                finally
                {
                    commands.Clear();
                    CommandBufferPool.Release(commands);
                }
            }
            if (m_CountThisFrame && m_CameraSucceeded && !m_StopRecording)
            {
                m_CountedFrame = m_Frame;
                m_HasCountedFrame = true;
                m_Evidence.successfulFrames++;
                if (m_DidCapture && ++m_Evidence.capturedFrames >= request.frameCount)
                { m_StopRecording = true; m_Evidence.status = "Draining"; }
            }
            m_CountThisFrame = false;
            m_CameraSucceeded = false;
            m_CaptureThisFrame = false;
            m_DidCapture = false;
            Pump();
        }

        private void OnReadback(Staging staging, AsyncGPUReadbackRequest readback)
        {
            try
            {
                // Readback completion is the callback's clock. It is not the recorded frame (m_Frame).
                staging.evidence.completionFrame = Time.frameCount;
                if (readback.hasError)
                {
                    throw new InvalidOperationException("GPU readback failed without data substitution.");
                }
                byte[] bytes = readback.GetData<byte>().ToArray();
                staging.evidence.bytes = bytes.LongLength;
                staging.evidence.file = staging.evidence.semantic + "-" + staging.evidence.captureIndex + "-" + staging.evidence.producerFrame + ".bin";
                File.WriteAllBytes(Path.Combine(request.outputDirectory, staging.evidence.file), bytes);
                RectInt statisticsRoi = request.captureRegionOnly
                    ? new RectInt(0, 0, staging.evidence.width, staging.evidence.height)
                    : staging.evidence.sourceRoi;
                staging.evidence.statistics = RawCaptureStatistics.Compute(bytes, staging.readbackFormat,
                    staging.evidence.width, staging.evidence.height, statisticsRoi);
                if (staging.evidence.statistics.nonFinite != 0)
                {
                    Fail("Raw GPU data contains NaN/Inf; preserved without sanitization.");
                }
            }
            catch (Exception error)
            {
                staging.evidence.error = error.ToString();
                Fail(error.ToString());
            }
            finally
            {
                staging.lifetime.terminal = staging.evidence.readbackTerminal = true;
                Pump();
            }
        }

        internal void Cancel(string reason = "Cancelled")
        {
            if (Finished)
            {
                return;
            }
            m_StopRecording = true;
            m_CaptureThisFrame = false;
            if (m_Evidence.status != "Failed")
            {
                m_Evidence.status = reason;
            }
            Save();
            Pump();
        }
        internal void Fail(string reason)
        {
            m_StopRecording = true;
            m_CaptureThisFrame = false;
            m_Evidence.status = "Failed";
            if (string.IsNullOrEmpty(m_Evidence.error))
            {
                m_Evidence.error = reason;
            }
            Save();
        }
        internal void Pump()
        {
            if (Finished)
            {
                return;
            }
            if (!m_StopRecording && Time.realtimeSinceStartupAsDouble - m_Started > request.timeoutSeconds)
            {
                Cancel("TimedOut");
            }
            for (int i = m_Staging.Count - 1; i >= 0; --i)
            {
                Staging staging = m_Staging[i];
                if (!staging.lifetime.CanRetire || (!staging.lifetime.recorded && !m_StopRecording))
                {
                    continue;
                }
                staging.lifetime.Retire();
                if (staging.handle != null)
                {
                    RTHandles.Release(staging.handle);
                }
                staging.evidence.retired = true;
                m_Staging.RemoveAt(i);
                m_Evidence.retired++;
            }
            for (int i = m_NativeProbes.Count - 1; i >= 0; --i)
            {
                NativeDisplayProbe probe = m_NativeProbes[i];
                if (!probe.lifetime.recorded && !m_StopRecording)
                {
                    continue;
                }
                if (!probe.Poll())
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(probe.evidence.error))
                {
                    Fail(probe.evidence.error);
                }
                m_NativeProbes.RemoveAt(i);
                m_Evidence.nativeRetired++;
            }
            if (Finished && m_Evidence.status == "Draining")
            {
                m_Evidence.status = "Completed";
            }
            Save();
        }
        private void Save(bool requirePersistence = false)
        {
            m_Evidence.outstanding = m_Staging.Count + m_NativeProbes.Count;
            try
            {
                File.WriteAllText(Path.Combine(request.outputDirectory, "capture.json"), JsonUtility.ToJson(m_Evidence, true));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                // Evidence failure stops new recording, but cannot interrupt terminal GPU retirement.
                m_StopRecording = true;
                m_CaptureThisFrame = false;
                m_Evidence.status = "Failed";
                if (string.IsNullOrEmpty(m_Evidence.persistenceError))
                {
                    m_Evidence.persistenceError = error.ToString();
                }
                if (!m_PersistenceFailed)
                {
                    m_PersistenceFailed = true;
                    Debug.LogException(error);
                }
                if (requirePersistence)
                {
                    throw;
                }
            }
        }
    }
}
#endif
