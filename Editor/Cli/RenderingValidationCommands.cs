using System;
using System.IO;
using System.Linq;
using Unity.Pipeline.Commands;
using UnityEditor;
using UnityEngine;
using InfinityTech.Rendering.MeshPipeline;
using UnityEngine.Rendering;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.Editor
{
    internal static class RenderingValidationCommands
    {
        private const string CaptureHolder = "infinity_capture";
        private const string VisualHolder = "infinity_visual_fixture";
        private const string MotionHolder = "infinity_camera_motion";
        private static EditorWindow s_GameCaptureView;
        private static RenderCaptureSession s_CaptureSession;

        [CliCommand("infinity_render_state", "Read active cameras and baked lighting state without saving assets.")]
        public static object State() => new
        {
            project = Path.GetDirectoryName(Application.dataPath),
            pid = System.Diagnostics.Process.GetCurrentProcess().Id,
            unity = Application.unityVersion,
            playing = EditorApplication.isPlaying,
            lightmaps = LightmapSettings.lightmaps.Length,
            lightmapsMode = LightmapSettings.lightmapsMode.ToString(),
            shadowmaskMode = QualitySettings.shadowmaskMode.ToString(),
            cameras = Camera.allCameras.Concat(SceneView.GetAllSceneCameras()).Distinct().Select(c => new { c.name, entity = c.GetEntityId().ToString(),
                scene = c.gameObject.scene.path, sceneName = c.gameObject.scene.name, dirty = c.gameObject.scene.isDirty,
                c.pixelWidth, c.pixelHeight, type = c.cameraType.ToString() }).ToArray()
        };

        [CliCommand("infinity_capture_start", "Start a normal RenderGraph frame capture from an explicit request JSON file; returns acceptance, not completion. requestPath is a JSON file of RenderCaptureRequest.")]
        public static object CaptureStart(string requestPath)
        {
            if (EditorApplication.isCompiling || UnityEngine.FrameDebugger.enabled)
                throw new InvalidOperationException("Normal capture requires a running, noncompiling Editor.");
            var request = JsonUtility.FromJson<RenderCaptureRequest>(File.ReadAllText(Path.GetFullPath(requestPath)));
            if ((RenderCaptureService.current != null && !RenderCaptureService.current.Finished)
                || (CameraMotionValidation.current != null && !CameraMotionValidation.current.Finished)
                || (VisualLightingValidation.current != null && !VisualLightingValidation.current.Finished))
                throw new InvalidOperationException("An active validation session must finish draining before capture starts.");
            if (EditorApplication.isPaused && !request.requestRepaint)
                throw new InvalidOperationException("Paused capture requires explicit bounded normal-view repaint.");
            EditorWindow gameView = null;
            if (request.requestRepaint && request.cameraType == CameraType.Game)
                gameView = Resources.FindObjectsOfTypeAll<EditorWindow>().Single(w => w.GetType().FullName == "UnityEditor.GameView");
            if (request.cameraType == CameraType.Game && !EditorApplication.isPlaying)
                throw new InvalidOperationException("Game capture requires Play mode; SceneView capture uses normal Editor repaint.");
            var matches = Camera.allCameras.Concat(SceneView.GetAllSceneCameras()).Distinct().Where(c => request.Matches(c)).ToArray();
            if (matches.Length != 1) throw new InvalidOperationException("Select exactly one camera by requested type, scene and exact name or entity.");
            request.cameraEntity = matches[0].GetEntityId().ToString();
            // A completed session may still have its final update callback queued.
            StopCapturePump();
            RenderCaptureService.Start(request);
            s_GameCaptureView = gameView;
            s_CaptureSession = RenderCaptureService.current;
            ReloadLock.Acquire(CaptureHolder);
            EditorApplication.update += Pump;
            return CaptureStatus();
        }

        [CliCommand("infinity_capture_status", "Read capture status and outstanding retirement count.")]
        public static object CaptureStatus() => new { status = RenderCaptureService.current?.Status ?? "Idle",
            finished = RenderCaptureService.current?.Finished ?? true,
            outstanding = RenderCaptureService.current?.OutstandingCount ?? 0,
            evidence = RenderCaptureService.current?.request.outputDirectory };

        [CliCommand("infinity_capture_cancel", "Cancel capture and continue draining owned staging resources.")]
        public static object CaptureCancel() { RenderCaptureService.Cancel(); return CaptureStatus(); }

        private static System.Reflection.MethodInfo TestMethod(string name)
        {
            var type = Type.GetType("InfinityTech.Rendering.Tests.ValidationTestRunner, Unity.RenderPipelines.Infinity.Tests", true);
            return type.GetMethod(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                ?? throw new MissingMethodException(type.FullName, name);
        }

        [CliCommand("infinity_tests_start", "Run the shared EditMode test engine with optional name/category filters, Infinity or all assemblies, and real XML.")]
        public static object TestsStart(string outputDirectory, string filter = null, string category = null, bool allAssemblies = false)
            => TestMethod("RunValidation").Invoke(null, new object[] { outputDirectory, filter, category, allAssemblies });

        [CliCommand("infinity_tests_status", "Read the active XML test run identity and evidence directory.")]
        public static object TestsStatus() => TestMethod("Status").Invoke(null, null);

        [CliCommand("infinity_tests_cancel", "Cancel the active shared test run.")]
        public static void TestsCancel() => TestMethod("Cancel").Invoke(null, null);

        [CliCommand("infinity_visual_fixture_start", "Run transient native/Mesh CPU/GPU baked-lighting and mixed-shadow fixtures, restoring original cameras/lights/maps after drain.")]
        public static object VisualStart(string outputDirectory, bool pauseForVisual = false, string scenario = null)
        {
            ReloadLock.Acquire(VisualHolder);
            try { VisualLightingValidation.Start(outputDirectory, pauseForVisual, scenario); }
            catch { ReloadLock.Release(VisualHolder); throw; }
            EditorApplication.update += PumpVisual;
            return VisualStatus();
        }
        [CliCommand("infinity_visual_fixture_status", "Read fixture progress and restoration state.")]
        public static object VisualStatus() => VisualLightingValidation.current?.State;
        [CliCommand("infinity_visual_fixture_cancel", "Cancel fixtures, drain pending capture, and restore owned temporary state.")]
        public static void VisualCancel() => VisualLightingValidation.current?.Cancel();
        [CliCommand("infinity_visual_fixture_advance", "Continue a fixture paused for actual window inspection.")]
        public static void VisualAdvance() => VisualLightingValidation.current?.Advance();

        private static void PumpVisual()
        {
            try
            {
                VisualLightingValidation.current?.Tick();
                if (VisualLightingValidation.current != null && !VisualLightingValidation.current.Finished) return;
            }
            catch (Exception error)
            {
                // A failing tick never finishes; stop pumping and release the lock instead of holding it forever.
                Debug.LogException(error);
                VisualLightingValidation.current?.Cancel();
            }
            EditorApplication.update -= PumpVisual;
            ReloadLock.Release(VisualHolder);
        }

        [CliCommand("infinity_mesh_state", "Read current MeshWorld entity, element, pass-cache, memory and draw data for the selected Editor without altering it.")]
        public static object MeshState(bool includeEntities = false)
        {
            var pipeline = RenderPipelineManager.currentPipeline as InfinityRenderPipelineBase;
            if (pipeline == null) throw new InvalidOperationException("Infinity is not the active pipeline.");
            MeshWorld world = pipeline.renderContext.sceneWorld.meshes;
            var entities = new System.Collections.Generic.List<object>();
            if (includeEntities || world.entityCount <= 256)
            {
                for (int i = 0; i < world.entityHighWater; i++)
                {
                    if (!world.IsEntitySlotLive(i)) continue;
                    MeshEntity entity = world.entities[i];
                    int count = entity.elementSetIndex >= 0 ? world.elementSets[entity.elementSetIndex].elementCount : 0;
                    entities.Add(new { slot = i, bounds = world.entityBounds[i].ToString(), layer = entity.desc.layerMask,
                        flags = entity.desc.flags.ToString(), elementSetIndex = entity.elementSetIndex, elements = count });
                }
            }
            MeshWorldMemorySnapshot mem = world.ReadMemorySnapshot();
            var passes = new System.Collections.Generic.List<object>(mem.passes.Count);
            foreach (MeshPassMemorySnapshot p in mem.passes)
            {
                passes.Add(new { pass = p.passName, token = p.passToken, memberEntities = p.memberEntityCount,
                    maxInstances = p.maxInstanceCount, maxFadingInstances = p.maxFadingInstanceCount,
                    commands = p.commandCount, commandHighWater = p.commandHighWater, setElementLength = p.setElementLength,
                    cpuBytes = p.cpuTotalBytes, gpuBytes = p.gpuTotalBytes,
                    estimatedGpuListPayloadBytes = p.estimatedGpuListPayloadBytes,
                    estimatedCpuListInstanceBytes = p.estimatedCpuListInstanceBytes });
            }
            var listDraws = new System.Collections.Generic.List<object>(world.stats.listDrawStats.Count);
            int totalSubmittedDraws = 0;
            foreach (MeshListDrawStat d in world.stats.listDrawStats)
            {
                totalSubmittedDraws += d.drawCount;
                listDraws.Add(new { pass = d.passToken, backend = d.backend, viewIndex = d.viewIndex,
                    drawCount = d.drawCount, instanceCount = d.instanceCount,
                    indirectArgsBytes = d.indirectArgsBytes, instanceToEntityBytes = d.instanceToEntityBytes, instanceFadeBytes = d.instanceFadeBytes });
            }
            return new {
                entityCount = world.entityCount,
                entityHighWater = world.entityHighWater,
                elementSetCount = world.elementSetCount,
                elementSetHighWater = world.elementSetHighWater,
                setElementCount = world.setElementCount,
                setElementHighWater = world.setElementHighWater,
                sectionCount = world.sectionCount,
                materialCount = world.materialCount,
                dynamicCount = world.dynamicEntityCount,
                structuralRevision = world.structuralRevision,
                transformRevision = world.transformRevision,
                lastRecordedCamera = world.stats.camera != null ? world.stats.camera.name : null,
                lastCameraRecordedViewProductions = world.stats.viewProductions,
                lastCameraRecordedViewUploads = world.stats.viewUploadPasses,
                lastCameraRecordedDrawListProductions = world.stats.drawListProductions,
                lastCameraRecordedDrawListDispatches = world.stats.drawListKernelDispatches,
                lastCameraViewCullingJobs = world.stats.viewCullingJobs,
                lastCameraLodEvaluations = world.stats.lodEvaluations,
                lastCameraPlaneTests = world.stats.planeTests,
                lastCameraLightPlaneTests = world.stats.lightPlaneTests,
                lastCameraSubmittedDrawLists = listDraws.Count,
                lastCameraTotalSubmittedDraws = totalSubmittedDraws,
                memory = new {
                    worldCpuTotalBytes = mem.worldCpuTotalBytes,
                    entitiesCpuBytes = mem.entitiesCpuBytes,
                    entityTransformsCpuBytes = mem.entityTransformsCpuBytes,
                    entityBoundsCpuBytes = mem.entityBoundsCpuBytes,
                    elementSetsCpuBytes = mem.elementSetsCpuBytes,
                    setElementsCpuBytes = mem.setElementsCpuBytes,
                    sectionsCpuBytes = mem.sectionsCpuBytes,
                    materialsCpuBytes = mem.materialsCpuBytes,
                    gpuEntityCapacity = mem.gpuEntityCapacity,
                    worldGpuColumnsBytes = mem.worldGpuColumnsBytes,
                    transformVersionCount = mem.transformVersionCount,
                    transformVersionGpuBytes = mem.transformVersionGpuBytes,
                    passCpuTotalBytes = mem.passCpuTotalBytes,
                    passGpuTotalBytes = mem.passGpuTotalBytes,
                    worldAndPassCpuTotalBytes = mem.worldAndPassCpuTotalBytes,
                    worldAndPassGpuTotalBytes = mem.worldAndPassGpuTotalBytes
                },
                entities,
                passes,
                listDraws
            };
        }

        [CliCommand("infinity_scene_view_dock", "Restore an explicitly selected floating SceneView beside the sole Game tab; does not save assets.")]
        public static object DockSceneView(string cameraEntity)
        {
            var view = SceneView.sceneViews.Cast<SceneView>().Single(v => v.camera.GetEntityId().ToString() == cameraEntity);
            SceneViewDockSnapshot.DockBeforeGame(view);
            return new { cameraEntity, docked = view.docked };
        }

        [CliCommand("infinity_camera_motion_start", "Run normal-frame camera motion, disocclusion, resize and camera-switch captures; restore the original camera after drain. requestPath is a JSON file of CameraMotionRequest.")]
        public static object MotionStart(string requestPath)
        {
            ReloadLock.Acquire(MotionHolder);
            try { CameraMotionValidation.Start(JsonUtility.FromJson<CameraMotionRequest>(File.ReadAllText(requestPath))); }
            catch { ReloadLock.Release(MotionHolder); throw; }
            EditorApplication.update += PumpMotion;
            return MotionStatus();
        }
        [CliCommand("infinity_camera_motion_status", "Read camera-motion validation status.")]
        public static object MotionStatus() => CameraMotionValidation.current?.State;
        [CliCommand("infinity_camera_motion_cancel", "Cancel motion capture, drain and restore the selected camera.")]
        public static void MotionCancel() => CameraMotionValidation.current?.Cancel();
        private static void PumpMotion()
        {
            try
            {
                CameraMotionValidation.current?.Tick();
                if (CameraMotionValidation.current != null && !CameraMotionValidation.current.Finished) return;
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                CameraMotionValidation.current?.Cancel();
            }
            EditorApplication.update -= PumpMotion;
            ReloadLock.Release(MotionHolder);
        }

        [CliCommand("infinity_frame_tree_start", "Export the frame tree for an explicit Game camera. pathsOnly snapshots event paths without replaying payloads.")]
        public static object FrameTreeStart(string outputDirectory, string camera, string scene, bool pathsOnly = false)
            => FrameDebuggerCapture.Start(outputDirectory, camera, scene, pathsOnly);
        [CliCommand("infinity_frame_tree_status", "Read frame tree status and evidence.")]
        public static object FrameTreeStatus() => FrameDebuggerCapture.Status();
        [CliCommand("infinity_frame_tree_cancel", "Cancel frame tree capture and restore Frame Debugger and pause state.")]
        public static void FrameTreeCancel() => FrameDebuggerCapture.Cancel();

        private static void Pump()
        {
            try
            {
                PumpCapture();
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                s_CaptureSession?.Cancel(error.Message);
                StopCapturePump();
            }
        }

        private static void PumpCapture()
        {
            var session = s_CaptureSession;
            if (session != null && session.request.cameraType == CameraType.Game && !EditorApplication.isPlaying) session.Cancel("PlayModeEnded");
            if (session != null && !session.Finished && session.request.cameraType == CameraType.SceneView && session.request.requestRepaint)
                foreach (SceneView view in SceneView.sceneViews)
                    if (session.request.Matches(view.camera)) view.Repaint();
            if (session != null && !session.Finished && session.request.cameraType == CameraType.Game && session.request.requestRepaint)
            {
                if (s_GameCaptureView == null) session.Cancel("Selected GameView was closed.");
                else { EditorApplication.QueuePlayerLoopUpdate(); s_GameCaptureView.Repaint(); }
            }
            session?.Pump();
            if (session != null && !session.Finished) return;
            StopCapturePump();
        }
        [CliCommand("infinity_async_compute_override", "Get or set the non-serialized async-compute override for Play mode A/B profiling (empty = query, off/false = graphics only, on/true/default = pipeline default). Does not save assets.")]
        public static object AsyncComputeOverride(string mode = "")
        {
            if (!string.IsNullOrEmpty(mode))
            {
                InfinityDebugDisplaySettings.current.rendering.asyncComputeOverride = ParseAsyncComputeOverride(mode);
            }
            bool? current = InfinityDebugDisplaySettings.current.rendering.asyncComputeOverride;
            return new
            {
                asyncComputeOverride = FormatAsyncComputeOverride(current),
                hardwareSupported = SystemInfo.supportsAsyncCompute,
                effectiveEnabled = SystemInfo.supportsAsyncCompute && (current ?? true)
            };
        }

        internal static bool? ParseAsyncComputeOverride(string mode)
        {
            string normalized = mode.Trim().ToLowerInvariant();
            switch (normalized)
            {
                case "default":
                case "auto":
                    return null;
                case "on":
                case "true":
                    return true;
                case "off":
                case "false":
                    return false;
                default:
                    throw new ArgumentException($"Invalid asyncCompute override '{mode}'. Expected 'default', 'on', or 'off'.", nameof(mode));
            }
        }

        internal static string FormatAsyncComputeOverride(bool? value) => !value.HasValue ? "default" : value.Value ? "on" : "off";

        private static void StopCapturePump()
        {
            EditorApplication.update -= Pump;
            ReloadLock.Release(CaptureHolder);
            s_GameCaptureView = null;
            s_CaptureSession = null;
        }
    }
}
