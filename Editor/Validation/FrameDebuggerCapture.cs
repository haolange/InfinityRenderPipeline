using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Editor
{
    internal static class FrameDebuggerCapture
    {
        private const BindingFlags Static = BindingFlags.Public | BindingFlags.Static;
        private const BindingFlags Instance = BindingFlags.Public | BindingFlags.Instance;
        private const string Namespace = "UnityEditorInternal.FrameDebuggerInternal.";
        [Serializable] private sealed class EventEvidence
        {
            public int index, instanceCount, groupsX, groupsY, groupsZ, renderTargetWidth, renderTargetHeight, renderTargetFormat, renderTargetCount, vertexCount, drawCallCount;
            public string type, name, objectName, shader, pass, lightMode, renderTarget, computeShader, computeKernel;
            public bool dataReady, isBackbuffer;
        }
        [Serializable] private sealed class KernelDispatchEvidence
        {
            public string kernel;
            public int dispatches;
        }
        // One mesh producer path (a view's ComputeMeshView or a list's ComputeMeshDrawList) and the dispatches under it.
        [Serializable] private sealed class MeshProducerEvidence
        {
            public string name;
            public int dispatches;
            public List<KernelDispatchEvidence> kernels;
        }
        [Serializable] private sealed class Evidence
        {
            public string status, error, cleanupError, persistenceError, unity, camera, cameraEntity, cameraSampler, scene;
            public int nativeCount, eventCount;
            public bool pathsOnly;
            public List<EventEvidence> events = new List<EventEvidence>();
            public List<MeshProducerEvidence> meshViews = new List<MeshProducerEvidence>();
            public List<MeshProducerEvidence> meshDrawLists = new List<MeshProducerEvidence>();
        }
        private static Type s_Utility, s_DataType;
        private static string s_Directory;
        private static Evidence s_Evidence;
        private static double s_Deadline;
        private static bool s_WasEnabled;
        private static int s_PreviousLimit;
        private static int s_ProfilerGuid;
        private static bool s_WasPaused;
        private static int s_EventIndex;
        private static bool s_Selected;
        private static EditorWindow s_GameView, s_PreviousFocus;
        private static int s_EventsHash;
        private static bool s_HasCandidate;

        internal static void Start() => Start(null, null, null);

        internal static string Start(string outputDirectory, string cameraName, string sceneName, bool pathsOnly = false)
        {
            if (s_Evidence != null)
            {
                throw new InvalidOperationException("A Frame Debugger export is already active.");
            }
            if (!EditorApplication.isPlaying)
                throw new InvalidOperationException("Run an active Game camera before capturing the Editor frame tree.");
            if (Pipeline.RenderCaptureService.current != null && !Pipeline.RenderCaptureService.current.Finished)
                throw new InvalidOperationException("Normal-frame capture must finish before enabling Frame Debugger.");
            s_Utility = FindType(Namespace + "FrameDebuggerUtility");
            if (!pathsOnly)
            {
                s_DataType = FindType(Namespace + "FrameDebuggerEventData");
                RequireMethod("GetFrameEventData");
            }
            RequireMethod("GetFrameEvents");
            RequireMethod("GetFrameEventInfoName");
            RequireMethod("SetEnabled");
            s_Directory = outputDirectory == null ? Path.GetFullPath(Path.Combine(Application.dataPath, "../../InfinityRP-Validation",
                "frame-tree-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ") + "-" + Guid.NewGuid().ToString("N"))) : Path.GetFullPath(outputDirectory);
            if (Directory.Exists(s_Directory))
            {
                throw new ArgumentException("Frame tree requires a new evidence directory.");
            }
            s_WasEnabled = FrameDebugger.enabled;
            s_WasPaused = EditorApplication.isPaused;
            s_ProfilerGuid = UnityEditorInternal.ProfilerDriver.connectedProfiler;
            s_PreviousLimit = Convert.ToInt32(s_Utility.GetProperty("limit", Static).GetValue(null));
            Camera camera = cameraName == null ? Validation.ValidationSceneUtility.RequireActiveGameCamera() : Camera.allCameras.Single(c => c.cameraType == CameraType.Game && c.isActiveAndEnabled && c.name == cameraName && c.gameObject.scene.name == sceneName);
            var pipeline = RenderPipelineManager.currentPipeline as Pipeline.InfinityRenderPipelineBase
                ?? throw new InvalidOperationException("Frame tree requires an active Infinity render pipeline.");
            Pipeline.CameraStateTable cameraStates = pipeline.renderContext.cameras;
            string cameraSampler = CameraSamplerName(camera, cameraStates);
            if (Camera.allCameras.Concat(SceneView.GetAllSceneCameras()).Distinct().Any(c =>
            {
                if (c == camera || !c.isActiveAndEnabled)
                    return false;
                string other = CameraSamplerName(c, cameraStates);
                return other == cameraSampler || other.StartsWith(cameraSampler + "/", StringComparison.Ordinal)
                    || cameraSampler.StartsWith(other + "/", StringComparison.Ordinal);
            }))
                throw new InvalidOperationException("Frame tree requires a unique camera profiler scope.");
            if (!pathsOnly)
            {
                var views = Resources.FindObjectsOfTypeAll<EditorWindow>().Where(window => window.GetType().FullName == "UnityEditor.GameView").ToArray();
                s_GameView = views.Length == 1 ? views[0] : views.FirstOrDefault(window => window.hasFocus);
                if (s_GameView == null)
                    throw new InvalidOperationException("Open and focus the Game view for the selected camera before exporting event data.");
            }
            s_PreviousFocus = EditorWindow.focusedWindow;
            Directory.CreateDirectory(s_Directory);
            s_Evidence = new Evidence { status = "WaitingForFrame", pathsOnly = pathsOnly, unity = Application.unityVersion,
                camera = camera.name, cameraEntity = camera.GetEntityId().ToString(), scene = camera.gameObject.scene.name,
                cameraSampler = cameraSampler };
            s_Deadline = EditorApplication.timeSinceStartup + 30;
            s_EventIndex = 0;
            s_HasCandidate = false;
            s_Selected = false;
            try
            {
                Save();
                EditorApplication.update += Tick;
                AssemblyReloadEvents.beforeAssemblyReload += Abort;
                if (!s_WasEnabled)
                {
                    // Unity 6.6 FrameDebugger.enabled is read-only. SetEnabled(guid)
                    // without the Frame Debugger window produces count=0. Open the
                    // window and EnableFrameDebugger first; that also pauses Play
                    // after the next recorded frame.
                    EditorApplication.isPaused = true;
                    EnableViaWindow();
                    Repaint();
                }
            }
            catch (Exception error)
            {
                Complete("Failed", error);
                throw;
            }
            return s_Directory;
        }

        private static void Tick()
        {
            try
            {
                int count = Convert.ToInt32(s_Utility.GetProperty("count", Static).GetValue(null));
                if (count == 0)
                {
                    if (EditorApplication.timeSinceStartup > s_Deadline)
                    {
                        throw new TimeoutException("Frame Debugger produced no events for the active Game camera.");
                    }
                    return;
                }
                Array events = (Array)RequireMethod("GetFrameEvents").Invoke(null, null);
                if (s_Evidence.events.Count == 0)
                {
                    // Pausing a maximized Game view can restore the dock and resize the render targets.
                    // Start only after the same tree survived a repaint. Never rebase a partial capture.
                    int hash = (int)s_Utility.GetProperty("eventsHash", Static).GetValue(null);
                    if (!s_HasCandidate || s_EventsHash != hash)
                    {
                        if (EditorApplication.timeSinceStartup > s_Deadline)
                            throw new TimeoutException("Frame Debugger did not produce a stable event tree.");
                        s_HasCandidate = true;
                        s_EventsHash = hash;
                        Repaint();
                        return;
                    }
                    s_Evidence.nativeCount = count;
                    s_Evidence.eventCount = events.Length;
                    bool targetFound = false;
                    for (int i = 0; i < events.Length; i++)
                    {
                        object frameEvent = events.GetValue(i);
                        string name = (string)RequireMethod("GetFrameEventInfoName").Invoke(null, new object[] { i });
                        UnityEngine.Object obj = Read(frameEvent, "m_Obj") as UnityEngine.Object;
                        s_Evidence.events.Add(new EventEvidence { index = i, type = Read(frameEvent, "m_Type").ToString(), name = name,
                            objectName = obj != null ? obj.name : "" });
                        targetFound |= HasCameraScope(name, s_Evidence.cameraSampler);
                    }
                    if (!targetFound)
                    {
                        throw new InvalidOperationException("The nonempty frame tree does not identify the requested Game camera.");
                    }
                    // Path-only callers do not need a separate native payload replay per event.
                    if (s_Evidence.pathsOnly)
                    {
                        Complete("Completed");
                        return;
                    }
                    // The tree can be populated with a hidden Game tab while its native payload stays empty.
                    s_GameView.Focus();
                    s_Evidence.status = "ReadingEvents";
                    Save();
                }
                if (events.Length != s_Evidence.eventCount || (int)s_Utility.GetProperty("eventsHash", Static).GetValue(null) != s_EventsHash)
                    throw new InvalidOperationException("Frame event tree changed during the paused capture.");
                if (s_EventIndex < events.Length)
                {
                    // Native payload belongs to the selected replay limit, and arrives on a later repaint.
                    var limit = s_Utility.GetProperty("limit", Static);
                    if (!s_Selected)
                    {
                        s_Selected = true;
                        s_Deadline = EditorApplication.timeSinceStartup + 10;
                    }
                    // Unity can reset the limit to the last event when the window first populates.
                    if ((int)limit.GetValue(null) != s_EventIndex + 1)
                    {
                        if (EditorApplication.timeSinceStartup > s_Deadline)
                            throw new TimeoutException("Frame Debugger did not select event " + s_EventIndex);
                        limit.SetValue(null, s_EventIndex + 1);
                        Repaint();
                        return;
                    }
                    object data = Activator.CreateInstance(s_DataType, true);
                    bool ready = (bool)RequireMethod("GetFrameEventData").Invoke(null, new[] { (object)s_EventIndex, data });
                    if (!ready || Convert.ToInt32(Read(data, "m_FrameEventIndex")) != s_EventIndex)
                    {
                        if (EditorApplication.timeSinceStartup > s_Deadline)
                            throw new TimeoutException("Frame Debugger payload unavailable for event " + s_EventIndex);
                        Repaint();
                        return;
                    }
                    EventEvidence row = s_Evidence.events[s_EventIndex];
                    row.dataReady = true;
                    row.shader = Read(data, "m_RealShaderName") as string;
                    row.pass = Read(data, "m_PassName") as string;
                    row.lightMode = Read(data, "m_PassLightMode") as string;
                    row.computeShader = Read(data, "m_ComputeShaderName") as string;
                    row.computeKernel = Read(data, "m_ComputeShaderKernelName") as string;
                    row.groupsX = Convert.ToInt32(Read(data, "m_ComputeShaderThreadGroupsX"));
                    row.groupsY = Convert.ToInt32(Read(data, "m_ComputeShaderThreadGroupsY"));
                    row.groupsZ = Convert.ToInt32(Read(data, "m_ComputeShaderThreadGroupsZ"));
                    row.renderTarget = Read(data, "m_RenderTargetName") as string;
                    row.renderTargetWidth = Convert.ToInt32(Read(data, "m_RenderTargetWidth"));
                    row.renderTargetHeight = Convert.ToInt32(Read(data, "m_RenderTargetHeight"));
                    row.renderTargetFormat = Convert.ToInt32(Read(data, "m_RenderTargetFormat"));
                    row.renderTargetCount = Convert.ToInt32(Read(data, "m_RenderTargetCount"));
                    row.vertexCount = Convert.ToInt32(Read(data, "m_VertexCount"));
                    row.instanceCount = Convert.ToInt32(Read(data, "m_InstanceCount"));
                    row.drawCallCount = Convert.ToInt32(Read(data, "m_DrawCallCount"));
                    row.isBackbuffer = (bool)Read(data, "m_RenderTargetIsBackBuffer");
                    s_EventIndex++;
                    s_Selected = false;
                    return;
                }
                Complete("Completed");
                Debug.Log("[InfinityRP] Editor Game-camera frame tree: " + s_Directory);
            }
            catch (Exception error)
            {
                Complete("Failed", error);
                Debug.LogException(error);
            }
        }
        internal static object Status() => new { active = s_Evidence != null, evidence = s_Directory,
            report = s_Directory != null && File.Exists(Path.Combine(s_Directory, "frame-tree.json")) ? File.ReadAllText(Path.Combine(s_Directory, "frame-tree.json")) : null };
        internal static void Cancel() => Complete("Cancelled");

        private static void Abort() => Complete("InterruptedByAssemblyReload");

        private static void Complete(string status, Exception error = null)
        {
            Evidence evidence = s_Evidence;
            if (evidence == null)
            {
                return;
            }
            evidence.status = status;
            evidence.error = error?.ToString();
            if (status == "Completed" && !evidence.pathsOnly)
            {
                evidence.meshViews = MeshProducers(evidence, "/ComputeMeshView/");
                evidence.meshDrawLists = MeshProducers(evidence, "/ComputeMeshDrawList/");
            }
            // Unsubscribe before restoration so a failed native call cannot leave an active session.
            EditorApplication.update -= Tick;
            AssemblyReloadEvents.beforeAssemblyReload -= Abort;
            try
            {
                try
                {
                    if (!s_WasEnabled)
                    {
                        RequireMethod("SetEnabled").Invoke(null, new object[] { false, s_ProfilerGuid });
                    }
                    else
                    {
                        s_Utility.GetProperty("limit", Static).SetValue(null, s_PreviousLimit);
                    }
                }
                catch (Exception cleanupError)
                {
                    evidence.cleanupError = cleanupError.ToString();
                    evidence.status = "Failed";
                    Debug.LogException(cleanupError);
                }
                finally
                {
                    try
                    {
                        EditorApplication.isPaused = s_WasPaused;
                        if (s_PreviousFocus != null) s_PreviousFocus.Focus();
                    }
                    catch (Exception pauseError)
                    {
                        evidence.cleanupError += "\n" + pauseError;
                        evidence.status = "Failed";
                        Debug.LogException(pauseError);
                    }
                }
                try
                {
                    Save();
                }
                catch (Exception persistenceError)
                {
                    evidence.persistenceError = persistenceError.ToString();
                    evidence.status = "Failed";
                    Debug.LogError("[InfinityRP] Frame tree evidence could not be saved. " + JsonUtility.ToJson(evidence));
                    Debug.LogException(persistenceError);
                }
            }
            finally
            {
                s_PreviousFocus = null;
                s_GameView = null;
                s_Evidence = null;
            }
        }
        // Ready dispatches of the selected camera under one mesh producer pass name, grouped by event path and kernel.
        private static List<MeshProducerEvidence> MeshProducers(Evidence evidence, string scope) => evidence.events
            .Where(e => e.dataReady && e.type == "ComputeDispatch" && HasCameraScope(e.name, evidence.cameraSampler) && e.name.Contains(scope))
            .GroupBy(e => e.name)
            .Select(group => new MeshProducerEvidence
            {
                name = group.Key,
                dispatches = group.Count(),
                kernels = group.GroupBy(e => e.computeKernel)
                    .Select(kernel => new KernelDispatchEvidence { kernel = kernel.Key, dispatches = kernel.Count() }).ToList()
            }).ToList();
        private static void Repaint()
        {
            if (s_GameView != null) s_GameView.Repaint();
            typeof(EditorApplication).GetMethod("SetSceneRepaintDirty",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Invoke(null, null);
        }
        private static void Save() => File.WriteAllText(Path.Combine(s_Directory, "frame-tree.json"), JsonUtility.ToJson(s_Evidence, true));
        private static bool HasCameraScope(string path, string cameraScope) =>
            !string.IsNullOrEmpty(path) && (path == cameraScope || path.StartsWith(cameraScope + "/", StringComparison.Ordinal));
        private static string CameraSamplerName(Camera camera, Pipeline.CameraStateTable cameraStates)
        {
            ProfilingSampler custom = camera.GetComponent<InfinityTech.Component.InfinityAdditionalCameraData>()?.viewProfiler;
            if (custom != null)
                return custom.name;
            return cameraStates.TryGetSampler(camera, out ProfilingSampler sampler) ? sampler.name : camera.name;
        }
        private static MethodInfo RequireMethod(string name) => s_Utility.GetMethod(name, Static) ?? throw new MissingMethodException(s_Utility.FullName, name);
        private static object Read(object data, string name) => (data.GetType().GetField(name, Instance) ?? throw new MissingFieldException(data.GetType().FullName, name)).GetValue(data);
        private static void EnableViaWindow()
        {
            Type windowType = null;
            foreach (Assembly assembly in UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies())
            {
                windowType = assembly.GetType("UnityEditor.FrameDebuggerWindow", false);
                if (windowType != null)
                    break;
            }

            if (windowType == null)
            {
                RequireMethod("SetEnabled").Invoke(null, new object[] { true, s_ProfilerGuid });
                return;
            }

            MethodInfo open = windowType.GetMethod("OpenWindow", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            object window = open != null ? open.Invoke(null, null) : null;
            MethodInfo enable = windowType.GetMethod("EnableFrameDebugger", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (window == null || enable == null)
            {
                RequireMethod("SetEnabled").Invoke(null, new object[] { true, s_ProfilerGuid });
                return;
            }

            enable.Invoke(window, null);
        }

        private static Type FindType(string name)
        {
            foreach (Assembly assembly in UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies())
            {
                Type type = assembly.GetType(name, false);
                if (type != null)
                {
                    return type;
                }
            }
            throw new TypeLoadException(name);
        }
    }
}
