using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.Pipeline;
using InfinityTech.Rendering.Volume;

namespace InfinityTech.Rendering.Editor.Validation
{
    public static class InfinityValidationMenus
    {
        private const string MenuRoot = "Window/Infinity/Developer Tools/";
        private const string VolumeStackDumpName = "volume-stack-dump.txt";

        internal static string ProjectLogsDirectory
        {
            get
            {
                string projectRoot = Path.GetDirectoryName(Application.dataPath);
                return Path.Combine(projectRoot, "Logs");
            }
        }

        [MenuItem(MenuRoot + "Fixtures/Open/Volume", false, 50)]
        public static void OpenVolumeFixture()
        {
            OpenSceneWhenEditMode("Assets/Scenes/Validation/Validation_Volume.unity", "Validation_Volume.unity missing. Run " + MenuRoot + "Fixtures/Create/Volume first.");
        }

        [MenuItem(MenuRoot + "Fixtures/Open/Spazon", false, 51)]
        public static void OpenSpazon()
        {
            OpenSceneWhenEditMode("Assets/Scenes/Spazon/Scenes/Scene_Spazon.unity", "Scene_Spazon.unity missing.");
        }

        [MenuItem(MenuRoot + "Fixtures/Open/Decal", false, 53)]
        public static void OpenDecalFixture()
        {
            OpenSceneWhenEditMode("Assets/Scenes/Validation/Validation_Decal.unity", "Validation_Decal.unity missing. Run " + MenuRoot + "Fixtures/Create/Decal first.");
        }

        [MenuItem(MenuRoot + "Fixtures/Open/Local Lights", false, 55)]
        public static void OpenLocalLightsFixture()
        {
            OpenSceneWhenEditMode("Assets/Scenes/Validation/Validation_LocalLights.unity", "Validation_LocalLights.unity missing. Run " + MenuRoot + "Fixtures/Create/Local Lights first.");
        }

        [MenuItem(MenuRoot + "Fixtures/Open/Temporal", false, 56)]
        public static void OpenTemporalFixture()
        {
            OpenSceneWhenEditMode("Assets/Scenes/Validation/Validation_Temporal.unity", "Validation_Temporal.unity missing. Run " + MenuRoot + "Fixtures/Create/Temporal first.");
        }

        [MenuItem(MenuRoot + "Fixtures/Open/Translucent", false, 58)]
        public static void OpenTranslucentFixture()
        {
            OpenSceneWhenEditMode("Assets/Scenes/Validation/Validation_Translucent.unity", "Validation_Translucent.unity missing. Run " + MenuRoot + "Fixtures/Create/Translucent first.");
        }

        [MenuItem(MenuRoot + "Fixtures/Open/Output", false, 59)]
        public static void OpenOutputFixture()
        {
            OpenSceneWhenEditMode("Assets/Scenes/Validation/Validation_Output.unity", "Validation_Output.unity missing. Run " + MenuRoot + "Fixtures/Create/Output first.");
        }

        [MenuItem(MenuRoot + "Diagnostics/Validate Default Volume Profile", false, 49)]
        public static void ValidateDefaultVolumeProfile()
        {
            InfinityRenderPipelineGlobalSettings.Require();
            VolumeProfile profile = InfinityRenderPipelineGlobalSettings.ResolveDefaultVolumeProfile();
            if (!DefaultVolumeProfileFactory.HasRequiredDefaultComponents(profile))
                throw new InvalidOperationException("InfinityRP: default profile is incomplete or required overrides are disabled. Use Graphics Settings for explicit authoring.");
            Debug.Log($"[InfinityRP] Default Volume Profile is valid: {AssetDatabase.GetAssetPath(profile)}");
        }

        private static string FormatCustomDefaultProfileNames()
        {
            if (!VolumeManager.instance.isInitialized || VolumeManager.instance.customDefaultProfiles == null ||
                VolumeManager.instance.customDefaultProfiles.Count == 0)
            {
                return "none";
            }

            StringBuilder names = new StringBuilder();
            for (int i = 0; i < VolumeManager.instance.customDefaultProfiles.Count; ++i)
            {
                if (i > 0)
                {
                    names.Append(',');
                }

                VolumeProfile custom = VolumeManager.instance.customDefaultProfiles[i];
                names.Append(custom != null ? custom.name : "null");
            }

            return names.ToString();
        }

        [MenuItem(MenuRoot + "Diagnostics/Dump Active Volume Stacks", false, 52)]
        public static void DumpActiveVolumeStacks()
        {
            if (!VolumeManager.instance.isInitialized)
            {
                throw new InvalidOperationException("InfinityRP: no initialized VolumeManager to inspect.");
            }

            StringBuilder builder = new StringBuilder();
            builder.Append("VOLUME_STACK_DUMP").AppendLine();
            builder.Append("source=InfinityValidationMenus").AppendLine();
            builder.Append("time=").Append(DateTime.UtcNow.ToString("O")).AppendLine();
            builder.Append("playing=").Append(EditorApplication.isPlaying).AppendLine();
            builder.Append("volumeManagerInitialized=").Append(VolumeManager.instance.isInitialized).AppendLine();

            InfinityRenderPipelineAsset pipelineAsset = GraphicsSettings.currentRenderPipeline as InfinityRenderPipelineAsset;
            VolumeProfile defaultProfile = InfinityRenderPipelineGlobalSettings.ResolveDefaultVolumeProfile();
            builder.Append("defaultProfile=").Append(defaultProfile != null ? defaultProfile.name : "null").AppendLine();
            builder.Append("globalDefaultProfile=").Append(VolumeManager.instance.globalDefaultProfile != null ? VolumeManager.instance.globalDefaultProfile.name : "null").AppendLine();
            builder.Append("qualityDefaultProfile=").Append(VolumeManager.instance.qualityDefaultProfile != null ? VolumeManager.instance.qualityDefaultProfile.name : "null").AppendLine();
            builder.Append("customDefaultProfiles=");
            if (VolumeManager.instance.customDefaultProfiles == null || VolumeManager.instance.customDefaultProfiles.Count == 0)
            {
                builder.Append("none");
            }
            else
            {
                for (int i = 0; i < VolumeManager.instance.customDefaultProfiles.Count; ++i)
                {
                    if (i > 0)
                    {
                        builder.Append(',');
                    }

                    VolumeProfile custom = VolumeManager.instance.customDefaultProfiles[i];
                    builder.Append(custom != null ? custom.name : "null");
                }
            }
            builder.AppendLine();

            UnityEngine.Rendering.Volume[] registered = VolumeManager.instance.GetVolumes(~0);
            builder.Append("registeredVolumes=").Append(registered != null ? registered.Length : 0).AppendLine();
            if (registered != null)
            {
                for (int v = 0; v < registered.Length; ++v)
                {
                    UnityEngine.Rendering.Volume volume = registered[v];
                    if (volume == null)
                    {
                        continue;
                    }

                    builder.Append("  volume=").Append(volume.name);
                    builder.Append(" layer=").Append(volume.gameObject.layer);
                    builder.Append(" global=").Append(volume.isGlobal);
                    builder.Append(" enabled=").Append(volume.enabled);
                    builder.Append(" profile=").Append(volume.sharedProfile != null ? volume.sharedProfile.name : "null");
                    if (volume.sharedProfile != null)
                    {
                        builder.Append(" components=").Append(volume.sharedProfile.components.Count);
                        for (int c = 0; c < volume.sharedProfile.components.Count; ++c)
                        {
                            VolumeComponent component = volume.sharedProfile.components[c];
                            if (component == null)
                            {
                                continue;
                            }

                            builder.Append(" [").Append(component.GetType().Name);
                            builder.Append(" active=").Append(component.active);
                            builder.Append(" overrides=").Append(CountOverrides(component));
                            builder.Append(']');
                        }
                    }

                    builder.AppendLine();
                }
            }

            List<Camera> dumpCameras = new List<Camera>();
            AppendUniqueCameras(dumpCameras, UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Include));
            AppendUniqueCameras(dumpCameras, Camera.allCameras);
            AppendUniqueCameras(dumpCameras, SceneView.GetAllSceneCameras());

            int dumped = 0;
            for (int i = 0; i < dumpCameras.Count; ++i)
            {
                Camera camera = dumpCameras[i];
                if (camera == null)
                {
                    continue;
                }

                InfinityAdditionalCameraData cameraComponent = camera.GetComponent<InfinityAdditionalCameraData>();
                bool isSceneView = camera.cameraType == CameraType.SceneView;
                if (cameraComponent == null && !isSceneView)
                {
                    continue;
                }

                Transform trigger = cameraComponent != null && cameraComponent.volumeTrigger != null
                    ? cameraComponent.volumeTrigger
                    : camera.transform;
                LayerMask mask = cameraComponent != null ? cameraComponent.volumeLayerMask : ~0;

                VolumeStack stack = VolumeManager.instance.CreateStack();
                try
                {
                    VolumeManager.instance.Update(stack, trigger, mask);
                    ColorGrading grading = stack.GetComponent<ColorGrading>();
                    VolumetricFog fog = stack.GetComponent<VolumetricFog>();

                    builder.Append("camera=").Append(camera.name);
                    builder.Append(" type=").Append(camera.cameraType);
                    builder.Append(" mask=").Append((int)mask);
                    builder.Append(" trigger=").Append(trigger != null ? trigger.name : "null");
                    builder.Append(" matched=").Append(VolumeManager.instance.GetVolumes(mask).Length);
                    builder.AppendLine();

                    builder.Append("  ColorGrading.active=").Append(grading != null && grading.active);
                    if (grading != null)
                    {
                        builder.Append(" ColorSaturation=").Append(grading.ColorSaturation.value.ToString("G4"));
                        builder.Append(" ColorSaturation.override=").Append(grading.ColorSaturation.overrideState);
                        builder.Append(" overrides=").Append(CountOverrides(grading));
                    }
                    builder.AppendLine();

                    builder.Append("  VolumetricFog.active=").Append(fog != null && fog.active);
                    if (fog != null)
                    {
                        builder.Append(" Density=").Append(fog.Density.value.ToString("G4", CultureInfo.InvariantCulture));
                        builder.Append(" Density.override=").Append(fog.Density.overrideState);
                        builder.Append(" MaxDistance=").Append(fog.MaxDistance.value.ToString("G4", CultureInfo.InvariantCulture));
                        builder.Append(" MaxDistance.override=").Append(fog.MaxDistance.overrideState);
                        builder.Append(" Albedo=").Append(fog.Albedo.value.ToString("G4"));
                        builder.Append(" Albedo.override=").Append(fog.Albedo.overrideState);
                        builder.Append(" DepthSlices=").Append(fog.DepthSlices.value);
                        builder.Append(" DepthSlices.override=").Append(fog.DepthSlices.overrideState);
                        builder.Append(" overrides=").Append(CountOverrides(fog));
                    }
                    builder.AppendLine();
                }
                finally
                {
                    VolumeManager.instance.DestroyStack(stack);
                }

                dumped++;
            }

            builder.Append("count=").Append(dumped).AppendLine();
            string path = Path.Combine(EnsureLogsDirectory(), VolumeStackDumpName);
            File.WriteAllText(path, builder.ToString());
            Debug.Log($"[InfinityRP][Validation] Volume stack dump written: {path} cameras={dumped}");
        }

        [MenuItem(MenuRoot + "Diagnostics/Write Log Mark", false, 10)]
        public static void WriteLogMark()
        {
            string logs = EnsureLogsDirectory();
            string stamp = UtcStamp();
            string path = Path.Combine(logs, $"logmark-{stamp}.txt");
            File.WriteAllText(path, $"LOG_MARK={stamp}{Environment.NewLine}time={DateTime.UtcNow:O}{Environment.NewLine}");
            Debug.Log($"[InfinityRP][Validation] LOG_MARK written: {path}");
        }

        [MenuItem(MenuRoot + "Play Mode/Toggle Play", false, 20)]
        public static void TogglePlay()
        {
            EditorApplication.isPlaying = !EditorApplication.isPlaying;
            Debug.Log($"[InfinityRP][Validation] Play={(EditorApplication.isPlaying ? "on" : "off")}");
        }

        [MenuItem(MenuRoot + "Play Mode/Enter Play", false, 21)]
        public static void EnterPlay()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.Log("[InfinityRP][Validation] Play=on");
                return;
            }

            EditorApplication.isPlaying = true;
            Debug.Log("[InfinityRP][Validation] Play=on");
        }

        [MenuItem(MenuRoot + "Play Mode/Exit Play", false, 22)]
        public static void ExitPlay()
        {
            if (!EditorApplication.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.Log("[InfinityRP][Validation] Play=off");
                return;
            }

            EditorApplication.isPlaying = false;
            Debug.Log("[InfinityRP][Validation] Play=off");
        }

        [MenuItem(MenuRoot + "Diagnostics/Dump Local Lights State", false, 56)]
        public static void DumpLocalLightsState()
        {
            string logs = EnsureLogsDirectory();
            string path = Path.Combine(logs, "local-lights-state-dump.txt");
            StringBuilder builder = new StringBuilder();
            builder.Append("time=").Append(DateTime.UtcNow.ToString("O")).AppendLine();
            builder.Append("playing=").Append(EditorApplication.isPlaying).AppendLine();

            InfinityRenderPipelineBase pipeline = RenderPipelineManager.currentPipeline as InfinityRenderPipelineBase;
            if (pipeline == null || pipeline.renderContext == null)
            {
                builder.Append("pipeline=null").AppendLine();
                File.WriteAllText(path, builder.ToString());
                Debug.Log($"[InfinityRP][Validation] Local lights dump: {path}");
                return;
            }

            int dumpedCameras = 0;
            foreach (CameraFrameState state in pipeline.renderContext.cameras.states.Values)
            {
                if (!state.TryGetExtension(CameraViewContexts.Key, out CameraViewContexts viewContexts))
                {
                    continue;
                }
                builder.Append("camera=").Append(state.camera != null ? state.camera.name : state.cameraId.ToString()).AppendLine();
                viewContexts.lights.WriteValidationDump(builder);
                dumpedCameras++;
            }
            if (dumpedCameras == 0)
            {
                builder.Append("cameras=0").AppendLine();
            }
            Light[] lights = UnityEngine.Object.FindObjectsByType<Light>();
            builder.Append("sceneLights=").Append(lights.Length).AppendLine();
            for (int i = 0; i < lights.Length; ++i)
            {
                Light light = lights[i];
                builder.Append("  scene=").Append(light.name);
                builder.Append(" type=").Append(light.type);
                builder.Append(" intensity=").Append(light.intensity);
                builder.Append(" shadows=").Append(light.shadows);
                builder.Append(" range=").Append(light.range);
                builder.AppendLine();
            }

            File.WriteAllText(path, builder.ToString());
            Debug.Log($"[InfinityRP][Validation] Local lights dump: {path}\n{builder}");
        }

        [MenuItem(MenuRoot + "Diagnostics/Dump Decal State", false, 54)]
        public static void DumpDecalState()
        {
            string logs = EnsureLogsDirectory();
            string path = Path.Combine(logs, "decal-state-dump.txt");
            StringBuilder builder = new StringBuilder();
            builder.Append("DECAL_STATE_DUMP").AppendLine();
            builder.Append("time=").Append(DateTime.UtcNow.ToString("O")).AppendLine();
            builder.Append("playing=").Append(EditorApplication.isPlaying).AppendLine();

            InfinityRenderPipelineBase pipeline = RenderPipelineManager.currentPipeline as InfinityRenderPipelineBase;
            if (pipeline == null || pipeline.renderContext == null)
            {
                builder.Append("pipeline=null").AppendLine();
                File.WriteAllText(path, builder.ToString());
                Debug.Log($"[InfinityRP][Validation] Decal state dump: {path}");
                return;
            }

            RenderContext renderContext = pipeline.renderContext;
            MeshWorld world = renderContext.sceneWorld.meshes;
            builder.Append("worldDecalCount=").Append(renderContext.sceneWorld.decals.table.count).AppendLine();
            builder.Append("worldLights=").Append(renderContext.sceneWorld.lights.table.count).AppendLine();
            foreach (CameraFrameState state in renderContext.cameras.states.Values)
            {
                if (!state.TryGetExtension(CameraViewContexts.Key, out CameraViewContexts viewContexts))
                {
                    continue;
                }
                builder.Append("camera=").Append(state.camera != null ? state.camera.name : state.cameraId.ToString())
                    .Append(" directionalLights=").Append(viewContexts.lights.DirectionalLightCount)
                    .Append(" localLights=").Append(viewContexts.lights.LocalLightCount).AppendLine();
            }
            builder.Append("meshEntities=").Append(world.entityCount).AppendLine();
            builder.Append("meshElementSets=").Append(world.elementSetCount).AppendLine();
            builder.Append("meshSetElements=").Append(world.setElementCount).AppendLine();
            builder.Append("dynamicMeshEntities=").Append(world.dynamicEntityCount).AppendLine();

            MeshComponent[] meshes = UnityEngine.Object.FindObjectsByType<MeshComponent>();
            builder.Append("meshComponents=").Append(meshes.Length).AppendLine();
            for (int i = 0; i < meshes.Length; ++i)
            {
                MeshComponent mesh = meshes[i];
                builder.Append("  mesh=").Append(mesh.name);
                builder.Append(" asset=").Append(mesh.MeshAsset != null ? mesh.MeshAsset.name : "null");
                builder.Append(" lods=").Append(mesh.MeshAsset != null ? mesh.MeshAsset.lodCount : 0);
                builder.Append(" materials=").Append(mesh.Materials.Length);
                if (mesh.Materials.Length > 0 && mesh.Materials[0] != null)
                {
                    Material material = mesh.Materials[0];
                    builder.Append(" shader=").Append(material.shader != null ? material.shader.name : "null");
                    builder.Append(" depthPass=").Append(MeshPassShaderUtility.FindPassIndex(material, "RasterDepthPass"));
                    builder.Append(" gbufferPass=").Append(MeshPassShaderUtility.FindPassIndex(material, "RasterGBufferPass"));
                    builder.Append(" gbufferEnabled=").Append(material.GetShaderPassEnabled("RasterGBufferPass"));
                }
                builder.AppendLine();
            }

            DecalComponent[] decals = UnityEngine.Object.FindObjectsByType<DecalComponent>();
            builder.Append("decalComponents=").Append(decals.Length).AppendLine();
            InfinityAdditionalLightData[] lights = UnityEngine.Object.FindObjectsByType<InfinityAdditionalLightData>();
            builder.Append("lightComponents=").Append(lights.Length).AppendLine();
            for (int i = 0; i < lights.Length; ++i)
            {
                InfinityAdditionalLightData light = lights[i];
                builder.Append("  light=").Append(light.name);
                builder.Append(" shape=").Append(LightShapeUtility.IsValidCombination(light.shape.kind, light.shape.emitter, light.shape.distribution)
                    ? LightShapeUtility.Resolve(light.shape).ToString() : "invalid");
                builder.Append(" intensity=").Append(light.intensity);
                builder.Append(" castShadows=").Append(light.castShadows);
                builder.Append(" enabled=").Append(light.isActiveAndEnabled);
                builder.AppendLine();
            }

            File.WriteAllText(path, builder.ToString());
            Debug.Log($"[InfinityRP][Validation] Decal state dump: {path}\n{builder}");
        }

        [MenuItem(MenuRoot + "Diagnostics/Dump Frame Debugger", false, 40)]
        public static void DumpFrameDebugger() => FrameDebuggerCapture.Start();

        private static void OpenSceneWhenEditMode(string path, string missingMessage)
        {
            if (!File.Exists(path))
            {
                throw new InvalidOperationException(missingMessage);
            }

            if (EditorApplication.isPlaying)
            {
                EditorApplication.isPlaying = false;
                EditorApplication.delayCall += () => OpenSceneAfterPlayExit(path);
                Debug.Log($"[InfinityRP][Validation] Play is on; exiting play then opening {path}");
                return;
            }

            EditorSceneManager.OpenScene(path);
        }

        private static void OpenSceneAfterPlayExit(string path)
        {
            if (EditorApplication.isPlaying)
            {
                EditorApplication.delayCall += () => OpenSceneAfterPlayExit(path);
                return;
            }

            EditorSceneManager.OpenScene(path);
        }

        private static void AppendUniqueCameras(List<Camera> dest, Camera[] source)
        {
            if (source == null)
            {
                return;
            }

            for (int i = 0; i < source.Length; ++i)
            {
                Camera camera = source[i];
                if (camera == null || dest.Contains(camera))
                {
                    continue;
                }

                dest.Add(camera);
            }
        }

        private static int CountOverrides(VolumeComponent component)
        {
            if (component == null || component.parameters == null)
            {
                return 0;
            }

            int count = 0;
            for (int i = 0; i < component.parameters.Count; ++i)
            {
                VolumeParameter parameter = component.parameters[i];
                if (parameter != null && parameter.overrideState)
                {
                    count++;
                }
            }

            return count;
        }

        private static string EnsureLogsDirectory()
        {
            string logs = ProjectLogsDirectory;
            Directory.CreateDirectory(logs);
            return logs;
        }

        private static string UtcStamp()
        {
            return DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        }
    }
}
