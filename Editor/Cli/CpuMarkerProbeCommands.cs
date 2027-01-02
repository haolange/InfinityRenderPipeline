using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Unity.Profiling;
using Unity.Pipeline.Commands;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.Pipeline;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Editor
{
    [Serializable]
    internal sealed class CpuMarkerProbeRequest
    {
        public string outputDirectory;
        public string camera;
        public string meshBackend = "";
        public string asyncCompute = "";
        public int warmupFrames = 300;
        public int sampleFrames = 300;
        public bool moveCamera = true;
        public float cameraPathRadius = 4f;
        public bool captureAllocations = true;
        // false: a Scene view camera rendering during the probe fails it. true: Scene view Render calls are measured too,
        // and allocations are reported per camera type of each Render call.
        public bool includeSceneView;
        public bool enableSceneMeshShadows;
        public int workerSampleFrames;
        public bool sampleGpuFrameTiming = true;
    }

    // Reads the CPU ProfilerMarker tables outside the pipeline. It does not allocate during the sampled frames.
    internal static class CpuMarkerProbeCommands
    {
        private static CpuMarkerProbeSession s_Session;
        private static readonly Observer s_Observer = new Observer();

        private sealed class Observer : PipelineFrameObserver
        {
            internal override void BeginFrame(List<Camera> cameras) => s_Session?.BeginFrame(cameras);
            internal override void EndFrame(in PipelineFrameResult result) => s_Session?.EndFrame(result);
        }

        [CliCommand("infinity_cpu_markers_start", "Record CPU marker means, call counts and optional GC.Alloc stacks in Play mode. Does not save assets. requestPath is a JSON file of CpuMarkerProbeRequest.")]
        public static object Start(string requestPath)
        {
            if (s_Session != null && !s_Session.Finished)
            {
                throw new InvalidOperationException("A CPU marker probe is already active.");
            }
            if (!EditorApplication.isPlaying || EditorApplication.isCompiling)
            {
                throw new InvalidOperationException("The CPU marker probe requires Play mode and a noncompiling Editor.");
            }
            if (CompilationPipeline.codeOptimization != CodeOptimization.Release)
            {
                throw new InvalidOperationException("Editor Code Optimization must be Release.");
            }
            CpuMarkerProbeRequest request = JsonUtility.FromJson<CpuMarkerProbeRequest>(File.ReadAllText(Path.GetFullPath(requestPath)));
            PipelineDiagnostics.Register(s_Observer);
            s_Session = new CpuMarkerProbeSession(request);
            return Status();
        }

        [CliCommand("infinity_cpu_markers_status", "Read CPU marker probe progress and its evidence directory.")]
        public static object Status() => s_Session == null
            ? (object)new { status = "Idle" }
            : new { status = s_Session.Status, finished = s_Session.Finished, frames = s_Session.SampledFrames, error = s_Session.Error, evidence = s_Session.OutputDirectory };

        [CliCommand("infinity_cpu_markers_cancel", "Cancel the CPU marker probe and restore the camera, backend and profiler flags.")]
        public static object Cancel()
        {
            s_Session?.Stop("Cancelled");
            return Status();
        }
    }

    internal sealed class CpuMarkerProbeSession
    {
        private const string ReloadHolder = "infinity_cpu_markers";
        private const int WindowCount = 3;
        // Allocation buckets by the camera types of one Render call: Game, SceneView, and any other combination.
        private static readonly string[] s_CameraTypeBuckets = { "Game", "SceneView", "Other" };
        private const int SampleCapacity = 512;
        private static readonly ProfilerRecorderOptions s_Options = ProfilerRecorderOptions.CollectOnlyOnCurrentThread | ProfilerRecorderOptions.WrapAroundWhenCapacityReached;
        private static readonly FieldInfo s_InlineMarker = typeof(ProfilingSampler).GetField("m_InlineMarker", BindingFlags.Instance | BindingFlags.NonPublic);

        private readonly CpuMarkerProbeRequest m_Request;
        private readonly Camera m_Camera;
        private readonly Vector3 m_CameraPosition;
        private readonly Quaternion m_CameraRotation;
        private readonly bool m_PreviousRunInBackground;
        private readonly bool m_PreviousMeasurement;
        private readonly EMeshDrawBackendPolicy? m_PreviousBackend;
        private readonly bool? m_PreviousAsyncComputeOverride;
        private readonly bool m_PreviousProfiler;
        private readonly bool m_PreviousProfilerEnabled;
        private readonly int m_PreviousProfilerMaxMem;
        private readonly bool m_PreviousAllocationCallstacks;
        private readonly bool m_PreviousProfileEditor;
        private readonly SceneShadowOverrideScope m_ShadowScope;
        private readonly FrameTimingCollector m_FrameTimings = new FrameTimingCollector();
        private readonly string[] m_Names;
        private readonly int[] m_CoverageGroups;
        private readonly ProfilerRecorder[] m_Recorders;
        private readonly long[] m_TimeNs;
        private readonly long[] m_Calls;
        private readonly long[] m_CoverageTimeNs;
        private static readonly string[] s_ParentNames = { "Inl_RecordRG", "Inl_CompileRG", "Inl_ExecuteRG", "Camera.ProcessLights", "Mesh.UpdateResidency" };
        private readonly int[] m_TableParents;
        private readonly long[] m_ParentTimeNs;
        private readonly long[] m_ParentCalls;
        private readonly ProfilerRecorder[] m_Parents;
        private readonly long[] m_WindowAllocations;
        private readonly long[] m_WindowSubmitAllocations;
        private readonly int[] m_WindowFrames;
        private int m_Frame;
        private int m_Sampled;
        private int m_AllocFrames;
        private int m_WorkerFramesRemaining;
        private int m_WorkerStartFrame = -1;
        private bool m_Sampling;
        private bool m_ContainsCamera;
        private bool m_WorkerTail;
        private bool m_Allocating;
        private List<ProbeMarkerSummary> m_WorkerMarkers;
        private int m_WorkerFrames;
        private ProbeMeshSnapshotSummary m_MeshSnapshot;
        private string m_Status = "Warmup";
        private string m_Error;

        internal bool Finished { get; private set; }
        internal int SampledFrames => m_Sampled;
        internal string Status => m_Status;
        internal string Error => m_Error;
        internal string OutputDirectory => m_Request.outputDirectory;

        internal CpuMarkerProbeSession(CpuMarkerProbeRequest request)
        {
            if (request == null || string.IsNullOrEmpty(request.outputDirectory) || !Path.IsPathRooted(request.outputDirectory) || Directory.Exists(request.outputDirectory))
            {
                throw new ArgumentException("A new absolute outputDirectory is required.");
            }
            if (request.warmupFrames < 0 || request.sampleFrames < WindowCount || request.sampleFrames % WindowCount != 0)
            {
                throw new ArgumentException("sampleFrames must be a positive multiple of 3.");
            }
            if (request.moveCamera && request.cameraPathRadius <= 0f)
            {
                throw new ArgumentException("cameraPathRadius must be positive when the camera moves.");
            }
            Camera[] matches = SelectCameras(request.camera);
            if (matches.Length != 1)
            {
                throw new InvalidOperationException("Select exactly one active Game camera by exact name.");
            }
            m_Request = request;
            m_Camera = matches[0];
            m_CameraPosition = m_Camera.transform.position;
            m_CameraRotation = m_Camera.transform.rotation;
            List<string> names = new List<string>();
            List<ProfilerMarker> markers = new List<ProfilerMarker>();
            Add(names, markers, PipelineCpuMarkers.Names, PipelineCpuMarkers.Markers);
            Add(names, markers, LightCpuMarkers.Names, LightCpuMarkers.Markers);
            Add(names, markers, MeshCpuMarkers.Names, MeshCpuMarkers.Markers);
            Add(names, markers, RGCpuMarkers.Names, RGCpuMarkers.Markers);
            m_Names = names.ToArray();
            m_CoverageGroups = Array.ConvertAll(m_Names, CoverageGroup);
            m_Recorders = new ProfilerRecorder[markers.Count];
            m_TimeNs = new long[markers.Count];
            m_Calls = new long[markers.Count];
            m_CoverageTimeNs = new long[s_ParentNames.Length];
            m_ParentTimeNs = new long[s_ParentNames.Length];
            m_ParentCalls = new long[s_ParentNames.Length];
            m_WindowAllocations = new long[WindowCount * s_CameraTypeBuckets.Length];
            m_WindowSubmitAllocations = new long[WindowCount * s_CameraTypeBuckets.Length];
            m_WindowFrames = new int[WindowCount * s_CameraTypeBuckets.Length];
            m_Parents = new[] { Inline(EPipelineProfileId.RecordRG), Inline(EPipelineProfileId.CompileRG), Inline(EPipelineProfileId.ExecuteRG) };
            m_TableParents = new int[s_ParentNames.Length - m_Parents.Length];
            for (int i = 0; i < m_TableParents.Length; ++i)
            {
                string parent = s_ParentNames[i + m_Parents.Length];
                m_TableParents[i] = names.IndexOf(parent);
                if (m_TableParents[i] < 0)
                    throw new InvalidOperationException("Unregistered CPU marker " + parent);
            }
            for (int i = 0; i < markers.Count; ++i)
            {
                m_Recorders[i] = new ProfilerRecorder(markers[i], SampleCapacity, s_Options);
            }
            Directory.CreateDirectory(request.outputDirectory);
            m_PreviousRunInBackground = Application.runInBackground;
            Application.runInBackground = true;
            m_PreviousMeasurement = PipelineFrameMeasurement.enabled;
            m_PreviousBackend = InfinityDebugDisplaySettings.current.mesh.backendOverride;
            m_PreviousAsyncComputeOverride = InfinityDebugDisplaySettings.current.asyncComputeOverride;
            m_PreviousProfiler = ProfilerDriver.enabled;
            m_PreviousProfilerEnabled = Profiler.enabled;
            m_PreviousProfilerMaxMem = Profiler.maxUsedMemory;
            m_PreviousAllocationCallstacks = Profiler.enableAllocationCallstacks;
            m_PreviousProfileEditor = ProfilerDriver.profileEditor;
            try
            {
                if (!string.IsNullOrEmpty(request.meshBackend))
                {
                    InfinityDebugDisplaySettings.current.mesh.backendOverride = (EMeshDrawBackendPolicy)Enum.Parse(typeof(EMeshDrawBackendPolicy), request.meshBackend);
                }
                if (!string.IsNullOrEmpty(request.asyncCompute))
                {
                    InfinityDebugDisplaySettings.current.asyncComputeOverride = RenderingValidationCommands.ParseAsyncComputeOverride(request.asyncCompute);
                }
                m_ShadowScope = new SceneShadowOverrideScope(request.enableSceneMeshShadows);
                PipelineFrameMeasurement.enabled = true;
                for (int i = 0; i < m_Recorders.Length; ++i)
                {
                    m_Recorders[i].Start();
                }
                for (int i = 0; i < m_Parents.Length; ++i)
                {
                    m_Parents[i].Start();
                }

                EditorApplication.update += OnUpdate;
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
                AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
                ReloadLock.Acquire(ReloadHolder);
            }
            catch (Exception error)
            {
                Stop("Failed", error);
                throw new InvalidOperationException("The CPU marker probe failed to start; evidence: " + Path.Combine(request.outputDirectory, "markers.json"), error);
            }
        }

        private static Camera[] SelectCameras(string name)
        {
            var found = new List<Camera>();
            Camera[] cameras = Camera.allCameras;
            for (int i = 0; i < cameras.Length; ++i)
            {
                Camera camera = cameras[i];
                if (camera.cameraType == CameraType.Game && camera.isActiveAndEnabled && (string.IsNullOrEmpty(name) || camera.name == name))
                {
                    found.Add(camera);
                }
            }
            return found.ToArray();
        }

        private static void Add(List<string> names, List<ProfilerMarker> markers, IReadOnlyList<string> sourceNames, IReadOnlyList<ProfilerMarker> sourceMarkers)
        {
            for (int i = 0; i < sourceNames.Count; ++i)
            {
                names.Add(sourceNames[i]);
                markers.Add(sourceMarkers[i]);
            }
        }

        private static ProfilerRecorder Inline(EPipelineProfileId id)
        {
            if (s_InlineMarker == null)
            {
                throw new InvalidOperationException("ProfilingSampler has no inline CPU marker.");
            }
            ProfilingSampler sampler = ProfilingSampler.Get(id);
            ProfilerMarker marker = (ProfilerMarker)s_InlineMarker.GetValue(sampler);
            return new ProfilerRecorder(marker, SampleCapacity, s_Options);
        }

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingPlayMode)
            {
                Stop("Cancelled", new InvalidOperationException("Play mode ended before the probe finished."));
            }
        }

        private void OnBeforeReload() => Stop("Cancelled", new InvalidOperationException("A forced assembly reload started before the probe finished."));

        internal void BeginFrame(List<Camera> cameras)
        {
            if (Finished)
            {
                return;
            }
            if (!m_Request.includeSceneView)
            {
                for (int i = 0; i < cameras.Count; ++i)
                {
                    if (cameras[i].cameraType == CameraType.SceneView)
                    {
                        Stop("Failed", new InvalidOperationException("A Scene view camera rendered during the probe. Close Scene views, or set includeSceneView."));
                        return;
                    }
                }
            }
            m_ContainsCamera = cameras.Contains(m_Camera);
        }

        // Read only closed samples. The beginContextRendering callback is inside Frame.BeginRendering.
        internal void EndFrame(in PipelineFrameResult result)
        {
            if (Finished || !m_Sampling || m_Allocating || m_Sampled >= m_Request.sampleFrames)
            {
                return;
            }
            if (!result.frameValid || result.error != null)
            {
                Stop("Failed", result.error ?? new InvalidOperationException("Frame submission failed during CPU profiling."));
                return;
            }
            AccumulateRenderRecord();
            if (m_ContainsCamera)
            {
                Accumulate();
                m_Sampled++;
            }
        }

        private int CurrentWindow()
        {
            int window = m_Sampled / (m_Request.sampleFrames / WindowCount);
            return window >= WindowCount ? WindowCount - 1 : window;
        }

        private void AccumulateRenderRecord()
        {
            int types = PipelineFrameMeasurement.frameCameraTypes;
            int bucket = types == (int)CameraType.Game ? 0 : types == (int)CameraType.SceneView ? 1 : 2;
            int index = bucket * WindowCount + CurrentWindow();
            m_WindowAllocations[index] += PipelineFrameMeasurement.frameAllocations;
            m_WindowSubmitAllocations[index] += PipelineFrameMeasurement.nativeSubmitAllocations;
            m_WindowFrames[index]++;
        }

        private void Accumulate()
        {
            for (int i = 0; i < m_Recorders.Length; ++i)
            {
                Read(ref m_Recorders[i], out long time, out int calls);
                m_TimeNs[i] += time;
                m_Calls[i] += calls;
                int group = m_CoverageGroups[i];
                if (group >= 0)
                {
                    m_CoverageTimeNs[group] += time;
                }
            }
            for (int i = 0; i < m_Parents.Length; ++i)
            {
                Read(ref m_Parents[i], out long time, out int calls);
                m_ParentTimeNs[i] += time;
                m_ParentCalls[i] += calls;
            }
            for (int i = 0; i < m_TableParents.Length; ++i)
            {
                int parent = i + m_Parents.Length;
                m_ParentTimeNs[parent] = m_TimeNs[m_TableParents[i]];
                m_ParentCalls[parent] = m_Calls[m_TableParents[i]];
            }
        }

        private void ResetRecorders()
        {
            for (int i = 0; i < m_Recorders.Length; ++i)
            {
                m_Recorders[i].Reset();
                m_Recorders[i].Start();
            }
            for (int i = 0; i < m_Parents.Length; ++i)
            {
                m_Parents[i].Reset();
                m_Parents[i].Start();
            }
        }

        private static void Read(ref ProfilerRecorder recorder, out long time, out int calls)
        {
            calls = recorder.Count;
            time = 0;
            for (int i = 0; i < calls; ++i)
            {
                time += recorder.GetSample(i).Value;
            }
            recorder.Reset();
            recorder.Start();
        }

        // Only direct children contribute to coverage, in s_ParentNames order.
        private static int CoverageGroup(string name)
        {
            if (name.StartsWith("Record.", StringComparison.Ordinal) && name != "Record.PostProcessing")
            {
                return 0;
            }
            if (name.StartsWith("RG.Compile.", StringComparison.Ordinal))
            {
                return 1;
            }
            if (name == "RG.Execute.Prepare" || name == "RG.Execute.RendererLists"
                || name == "RG.Execute.Submit" || name == "RG.Execute.Clear")
            {
                return 2;
            }
            if ((name.StartsWith("Shadow.", StringComparison.Ordinal) && name != "Shadow.CasterQuery")
                || (name.StartsWith("Light.", StringComparison.Ordinal) && name != "Light.TileRect"))
            {
                return 3;
            }
            if (name == "Mesh.ResidencyGate")
            {
                return 4;
            }
            return -1;
        }

        private void OnUpdate()
        {
            if (Finished)
            {
                return;
            }
            Pump();
            try
            {
                Move();
                m_Frame++;
                if (!m_Sampling)
                {
                    if (m_Frame <= m_Request.warmupFrames)
                    {
                        return;
                    }
                    m_Sampling = true;
                    m_Status = "Sampling";
                    ResetRecorders();
                    return;
                }
                if (!m_Allocating && !m_WorkerTail && m_Sampled >= m_Request.sampleFrames)
                {
                    if (RenderPipelineManager.currentPipeline is InfinityRenderPipelineBase pipeline)
                    {
                        m_MeshSnapshot = ProbeMetricsHelper.CaptureMeshSnapshot(pipeline);
                    }
                    if (m_Request.workerSampleFrames > 0)
                    {
                        m_WorkerTail = true;
                        m_Status = "WorkerProfiling";
                        m_WorkerFramesRemaining = m_Request.workerSampleFrames;
                        Profiler.maxUsedMemory = 512 * 1024 * 1024;
                        ProfilerDriver.enabled = true;
                        Profiler.enabled = true;
                        m_WorkerStartFrame = ProfilerDriver.lastFrameIndex + 1;
                        return;
                    }
                    if (!m_Request.captureAllocations)
                    {
                        WriteMarkers();
                        Stop("Completed");
                        return;
                    }
                    StartAllocations();
                    return;
                }
                if (m_WorkerTail)
                {
                    m_WorkerFramesRemaining--;
                    if (m_WorkerFramesRemaining <= 0)
                    {
                        m_WorkerTail = false;
                        int lastFrame = ProfilerDriver.lastFrameIndex;
                        if (lastFrame >= m_WorkerStartFrame && m_WorkerStartFrame >= 0)
                        {
                            m_WorkerMarkers = ProbeMetricsHelper.CollectProfilerJobMarkers(m_WorkerStartFrame, lastFrame, out m_WorkerFrames);
                        }
                        if (!m_Request.captureAllocations)
                        {
                            WriteMarkers();
                            Stop("Completed");
                            return;
                        }
                        StartAllocations();
                    }
                    return;
                }
                if (m_Request.sampleGpuFrameTiming && !m_Allocating)
                {
                    m_FrameTimings.Sample();
                }
                if (m_Allocating)
                {
                    m_AllocFrames++;
                    if (m_AllocFrames >= 3)
                    {
                        // Freeze the completed frame before walking it. Never sample the allocation report itself.
                        Profiler.enableAllocationCallstacks = false;
                        Profiler.enabled = false;
                        ProfilerDriver.enabled = false;
                        WriteMarkers();
                        WriteAllocations();
                        Stop("Completed");
                    }
                }
            }
            catch (Exception error)
            {
                Stop("Failed", error);
            }
        }

        private void StartAllocations()
        {
            m_Allocating = true;
            ProfilerDriver.profileEditor = m_Request.includeSceneView;
            m_Status = "Allocations";
            ProfilerDriver.enabled = true;
            Profiler.enabled = true;
            Profiler.enableAllocationCallstacks = true;
            m_AllocFrames = 0;
        }

        private void Pump()
        {
            EditorApplication.QueuePlayerLoopUpdate();
            if (m_Request.includeSceneView)
            {
                SceneView.RepaintAll();
            }
            Type gameView = Type.GetType("UnityEditor.GameView, UnityEditor");
            if (gameView == null)
            {
                return;
            }
            UnityEngine.Object[] views = Resources.FindObjectsOfTypeAll(gameView);
            for (int i = 0; i < views.Length; ++i)
            {
                if (views[i] is EditorWindow window)
                {
                    window.Repaint();
                }
            }
        }

        private void Move()
        {
            if (!m_Request.moveCamera || m_Camera == null)
            {
                return;
            }
            float angle = Time.realtimeSinceStartup * 0.35f;
            Vector3 right = m_CameraRotation * Vector3.right;
            Vector3 forward = m_CameraRotation * Vector3.forward;
            m_Camera.transform.SetPositionAndRotation(
                m_CameraPosition + (right * Mathf.Sin(angle) + forward * Mathf.Cos(angle)) * m_Request.cameraPathRadius,
                m_CameraRotation);
        }

        private void WriteMarkers()
        {
            var text = new StringBuilder();
            text.Append("{\n");
            Field("scene", m_Camera.gameObject.scene.path, text, true);
            Field("camera", m_Camera.name, text, true);
            Field("backend", string.IsNullOrEmpty(m_Request.meshBackend) ? "Asset" : m_Request.meshBackend, text, true);
            Field("asyncCompute", RenderingValidationCommands.FormatAsyncComputeOverride(InfinityDebugDisplaySettings.current.asyncComputeOverride), text, true);
            text.Append("  \"sampleFrames\": ").Append(m_Sampled.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            text.Append("  \"parents\": [\n");
            for (int i = 0; i < s_ParentNames.Length; ++i)
            {
                double meanMs = m_Sampled == 0 ? 0 : m_ParentTimeNs[i] / 1e6 / m_Sampled;
                double childMs = m_Sampled == 0 ? 0 : m_CoverageTimeNs[i] / 1e6 / m_Sampled;
                double calls = m_Sampled == 0 ? 0 : (double)m_ParentCalls[i] / m_Sampled;
                text.Append("    { \"name\": \"").Append(s_ParentNames[i]).Append("\", \"meanMs\": ").Append(meanMs.ToString("R", CultureInfo.InvariantCulture));
                text.Append(", \"callsPerFrame\": ").Append(calls.ToString("R", CultureInfo.InvariantCulture));
                text.Append(", \"directChildMs\": ").Append(childMs.ToString("R", CultureInfo.InvariantCulture));
                double gap = meanMs <= 0 ? 0 : Math.Abs(childMs - meanMs) / meanMs;
                text.Append(", \"gap\": ").Append(gap.ToString("R", CultureInfo.InvariantCulture)).Append(" }");
                text.Append(i + 1 == s_ParentNames.Length ? "\n" : ",\n");
            }
            text.Append("  ],\n  \"includeSceneView\": ").Append(m_Request.includeSceneView ? "true" : "false");
            text.Append(",\n  \"windowsByCameraType\": [\n");
            for (int bucket = 0; bucket < s_CameraTypeBuckets.Length; ++bucket)
            {
                text.Append("    { \"cameraTypes\": \"").Append(s_CameraTypeBuckets[bucket]).Append("\", \"windows\": [");
                for (int window = 0; window < WindowCount; ++window)
                {
                    int i = bucket * WindowCount + window;
                    double mean = m_WindowFrames[i] == 0 ? 0 : (double)m_WindowAllocations[i] / m_WindowFrames[i];
                    double submit = m_WindowFrames[i] == 0 ? 0 : (double)m_WindowSubmitAllocations[i] / m_WindowFrames[i];
                    text.Append(" { \"renderCalls\": ").Append(m_WindowFrames[i].ToString(CultureInfo.InvariantCulture));
                    text.Append(", \"frameAllocationsMean\": ").Append(mean.ToString("R", CultureInfo.InvariantCulture));
                    text.Append(", \"nativeSubmitAllocationsMean\": ").Append(submit.ToString("R", CultureInfo.InvariantCulture)).Append(" }");
                    text.Append(window + 1 == WindowCount ? " " : ",");
                }
                text.Append(bucket + 1 == s_CameraTypeBuckets.Length ? "] }\n" : "] },\n");
            }
            text.Append("  ],\n  \"markers\": [\n");
            for (int i = 0; i < m_Names.Length; ++i)
            {
                double meanMs = m_Sampled == 0 ? 0 : m_TimeNs[i] / 1e6 / m_Sampled;
                double calls = m_Sampled == 0 ? 0 : (double)m_Calls[i] / m_Sampled;
                text.Append("    { \"name\": \"").Append(m_Names[i]).Append("\", \"meanMs\": ").Append(meanMs.ToString("R", CultureInfo.InvariantCulture));
                text.Append(", \"callsPerFrame\": ").Append(calls.ToString("R", CultureInfo.InvariantCulture));
                text.Append(", \"valid\": ").Append(m_Recorders[i].Valid ? "true" : "false").Append(" }");
                text.Append(i + 1 == m_Names.Length ? "\n" : ",\n");
            }
            text.Append("  ]\n}\n");
            File.WriteAllText(Path.Combine(m_Request.outputDirectory, "markers.json"), text.ToString());
            if (m_MeshSnapshot != null)
            {
                File.WriteAllText(Path.Combine(m_Request.outputDirectory, "mesh-snapshot.json"), JsonUtility.ToJson(m_MeshSnapshot, true));
            }
            if (m_WorkerMarkers != null)
            {
                File.WriteAllText(Path.Combine(m_Request.outputDirectory, "worker-markers.json"),
                    JsonUtility.ToJson(new WorkerMarkersReport { frames = m_WorkerFrames, gpuFrameMs = m_FrameTimings.GpuStat(), cpuFrameTimingMs = m_FrameTimings.CpuStat(), markers = m_WorkerMarkers }, true));
            }
            else if (m_Request.sampleGpuFrameTiming)
            {
                File.WriteAllText(Path.Combine(m_Request.outputDirectory, "worker-markers.json"),
                    JsonUtility.ToJson(new WorkerMarkersReport { frames = 0, gpuFrameMs = m_FrameTimings.GpuStat(), cpuFrameTimingMs = m_FrameTimings.CpuStat(), markers = new List<ProbeMarkerSummary>() }, true));
            }
        }

        [Serializable]
        private sealed class WorkerMarkersReport
        {
            public int frames;
            public RuntimeProbeStat gpuFrameMs;
            public RuntimeProbeStat cpuFrameTimingMs;
            public List<ProbeMarkerSummary> markers;
        }

        private static void Field(string name, string value, StringBuilder text, bool comma)
        {
            text.Append("  \"").Append(name).Append("\": \"").Append(value.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append(comma ? "\",\n" : "\"\n");
        }

        private void WriteAllocations()
        {
            var text = new StringBuilder();
            int frame = ProfilerDriver.lastFrameIndex;
            text.Append("frame ").Append(frame.ToString(CultureInfo.InvariantCulture)).Append('\n');
            if (frame < 0)
            {
                File.WriteAllText(Path.Combine(m_Request.outputDirectory, "alloc-stacks.txt"), text.ToString());
                return;
            }
            using (RawFrameDataView view = ProfilerDriver.GetRawFrameDataView(frame, 0))
            {
                var addresses = new List<ulong>(64);
                var symbols = new Dictionary<ulong, string>();
                var path = new List<string>(32);
                var totals = new Dictionary<string, double>();
                // Each camera records under its own sampler, named after the camera, so a path names its camera.
                var sceneCameras = new HashSet<string>();
                foreach (object sceneView in SceneView.sceneViews)
                {
                    if (sceneView is SceneView open && open.camera != null)
                    {
                        sceneCameras.Add("Inl_" + open.camera.name);
                    }
                }
                int allocation = view.GetMarkerId("GC.Alloc");
                int sample = 0;
                int sampleCount = view.sampleCount;
                while (sample < sampleCount)
                {
                    Walk(view, ref sample, allocation, addresses, symbols, path, totals, sceneCameras);
                }
                var rows = new List<KeyValuePair<string, double>>(totals);
                rows.Sort((a, b) => b.Value.CompareTo(a.Value));
                for (int i = 0; i < rows.Count; ++i)
                {
                    text.Append(rows[i].Value.ToString("R", CultureInfo.InvariantCulture)).Append('\t').Append(rows[i].Key).Append('\n');
                }
            }
            File.WriteAllText(Path.Combine(m_Request.outputDirectory, "alloc-stacks.txt"), text.ToString());
        }

        // Resolve each allocation's own stack before aggregation. A hierarchy item can merge unrelated allocations.
        private static void Walk(RawFrameDataView view, ref int cursor, int allocation, List<ulong> addresses,
            Dictionary<ulong, string> symbols, List<string> path, Dictionary<string, double> totals, HashSet<string> sceneCameras)
        {
            int sample = cursor++;
            path.Add(view.GetSampleName(sample));
            if (view.GetSampleMarkerId(sample) == allocation)
            {
                addresses.Clear();
                view.GetSampleCallstack(sample, addresses);
                var stack = new StringBuilder();
                foreach (ulong address in addresses)
                {
                    if (!symbols.TryGetValue(address, out string symbol))
                    {
                        symbol = view.ResolveMethodInfo(address).methodName;
                        symbols.Add(address, symbol);
                    }
                    stack.AppendLine(symbol);
                }
                string key = (Interests(path) ? "record-or-execute" : "other") + " " + CameraTypeOf(path, sceneCameras)
                    + "\n" + string.Join(" > ", path) + "\n" + stack;
                totals.TryGetValue(key, out double sum);
                totals[key] = sum + view.GetSampleMetadataAsLong(sample, 0);
            }
            int children = view.GetSampleChildrenCount(sample);
            for (int i = 0; i < children; ++i)
            {
                Walk(view, ref cursor, allocation, addresses, symbols, path, totals, sceneCameras);
            }
            path.RemoveAt(path.Count - 1);
        }

        private static string CameraTypeOf(List<string> path, HashSet<string> sceneCameras)
        {
            for (int i = 0; i < path.Count; ++i)
            {
                if (sceneCameras.Contains(path[i]))
                {
                    return "SceneView";
                }
            }
            return "Game-or-shared";
        }

        private static bool Interests(List<string> path)
        {
            for (int i = 0; i < path.Count; ++i)
            {
                string name = path[i];
                if (name == "Inl_RecordRG" || name == "Inl_CompileRG" || name == "Inl_ExecuteRG" || name.StartsWith("Record.", StringComparison.Ordinal) || name.StartsWith("RG.", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        internal void Stop(string status, Exception error = null)
        {
            if (Finished)
            {
                return;
            }
            Finished = true;
            m_Status = status;
            if (error != null)
            {
                m_Error = error.ToString();
                File.WriteAllText(Path.Combine(m_Request.outputDirectory, "error.txt"), m_Error);
            }

            EditorApplication.update -= OnUpdate;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeReload;
            if (m_Recorders != null)
            {
                for (int i = 0; i < m_Recorders.Length; ++i)
                {
                    if (m_Recorders[i].Valid)
                    {
                        m_Recorders[i].Dispose();
                    }
                }
            }
            if (m_Parents != null)
            {
                for (int i = 0; i < m_Parents.Length; ++i)
                {
                    if (m_Parents[i].Valid)
                    {
                        m_Parents[i].Dispose();
                    }
                }
            }
            if (m_Camera != null)
            {
                m_Camera.transform.SetPositionAndRotation(m_CameraPosition, m_CameraRotation);
            }
            if (InfinityDebugDisplaySettings.current != null)
            {
                InfinityDebugDisplaySettings.current.mesh.backendOverride = m_PreviousBackend;
                InfinityDebugDisplaySettings.current.asyncComputeOverride = m_PreviousAsyncComputeOverride;
            }
            PipelineFrameMeasurement.enabled = m_PreviousMeasurement;
            Profiler.enableAllocationCallstacks = m_PreviousAllocationCallstacks;
            Profiler.enabled = m_PreviousProfilerEnabled;
            ProfilerDriver.enabled = m_PreviousProfiler;
            ProfilerDriver.profileEditor = m_PreviousProfileEditor;
            Profiler.maxUsedMemory = m_PreviousProfilerMaxMem;
            m_ShadowScope?.Dispose();
            Application.runInBackground = m_PreviousRunInBackground;
            ReloadLock.Release(ReloadHolder);
        }
    }
}
