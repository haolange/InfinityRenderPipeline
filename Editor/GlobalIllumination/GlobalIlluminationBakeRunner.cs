using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Rendering.Pipeline;
using Object = UnityEngine.Object;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// Bakes global illumination volumes on request: the scene is extracted on the main thread, the engine-free baker's ray
    /// stages run on a worker thread, and on the main thread the materials are captured at the surfels by the runtime's capture
    /// pass (GlobalIlluminationMaterialEvaluator) and the result is written as a payload (.bytes, a TextAsset) and a
    /// GlobalIlluminationAsset next to the scene, then assigned to the volume with its cooked lights and owners; the scene is
    /// marked dirty, never saved. The assignment is not undoable: the payload file it describes would not follow an Undo. No
    /// bake starts in Play mode, whose scene changes are discarded while the payload file would stay. Cancelling, or entering
    /// Play mode, abandons the running bake's result and the waiting ones. One bake runs at a time; the others wait.
    /// </summary>
    internal static class GlobalIlluminationBakeRunner
    {
        private sealed class Job
        {
            public GlobalIlluminationComponent volume;
            public EGlobalIlluminationProfile profile;
            public InfinityAdditionalLightData[] cookedLights;
            public GlobalIlluminationComponent.CookedOwner[] cookedOwners;
            public BakeScene scene;
            public BakeSettings settings;
            public Task<BakeResult> task;
            public double startTime;
        }

        private static readonly Queue<(GlobalIlluminationComponent volume, EGlobalIlluminationProfile profile)> s_Queue = new Queue<(GlobalIlluminationComponent, EGlobalIlluminationProfile)>();
        private static Job s_Job;

        // A bake can be requested: none runs, and the Editor is in Edit mode.
        internal static bool canBake => s_Job == null && !EditorApplication.isPlayingOrWillChangePlaymode;

        private const string MenuPath = "Window/Infinity/Lighting & Baking/Bake Global Illumination";

        [MenuItem(MenuPath, true)]
        private static bool ValidateBakeAllVolumes() => canBake;

        [MenuItem(MenuPath)]
        private static void BakeAllVolumes()
        {
            EGlobalIlluminationProfile profile = ResolveActiveProfile();
            foreach (GlobalIlluminationComponent volume in GlobalIlluminationSceneExtraction.FindSorted<GlobalIlluminationComponent>())
            {
                Enqueue(volume, profile);
            }
        }

        // The profile the active pipeline asset reads; Standard when the active pipeline is not Infinity.
        internal static EGlobalIlluminationProfile ResolveActiveProfile()
        {
            return GraphicsSettings.currentRenderPipeline is InfinityRenderPipelineAsset asset
                ? asset.ResolveSettings().globalIllumination.profile
                : EGlobalIlluminationProfile.Standard;
        }

        internal static void Enqueue(GlobalIlluminationComponent volume, EGlobalIlluminationProfile profile)
        {
            s_Queue.Enqueue((volume, profile));
            if (s_Job == null)
            {
                StartNext();
            }
        }

        private static void StartNext()
        {
            while (s_Queue.Count > 0)
            {
                (GlobalIlluminationComponent volume, EGlobalIlluminationProfile profile) = s_Queue.Dequeue();
                if (volume == null)
                {
                    continue;
                }
                BakeScene scene = GlobalIlluminationSceneExtraction.Extract(volume, out InfinityAdditionalLightData[] cookedLights,
                    out GlobalIlluminationComponent.CookedOwner[] cookedOwners);
                BakeSettings settings = BakeSettings.Default(profile);
                settings.transportDistance = Mathf.Min(volume.transportDistance, PageAddress.PageSize);
                s_Job = new Job
                {
                    volume = volume,
                    profile = profile,
                    cookedLights = cookedLights,
                    cookedOwners = cookedOwners,
                    scene = scene,
                    settings = settings,
                    startTime = EditorApplication.timeSinceStartup,
                    task = Task.Run(() => GlobalIlluminationBaker.BakeTransport(scene, new BvhRayCaster(scene), settings)),
                };
                EditorApplication.update += Poll;
                return;
            }
        }

        private static void Poll()
        {
            Job job = s_Job;
            double elapsed = EditorApplication.timeSinceStartup - job.startTime;
            string name = job.volume != null ? job.volume.name : "a removed volume";
            bool cancelled = EditorApplication.isPlayingOrWillChangePlaymode
                || (!job.task.IsCompleted && EditorUtility.DisplayCancelableProgressBar("Global Illumination", $"Baking {name} ({job.profile}), {elapsed:F0} s", 0.5f));
            if (cancelled)
            {
                Finish();
                s_Queue.Clear();
                Debug.Log($"InfinityRP: the global illumination bake of {name} was cancelled; its result is discarded.");
                return;
            }
            if (!job.task.IsCompleted)
            {
                return;
            }
            Finish();
            if (job.task.IsFaulted)
            {
                Debug.LogException(job.task.Exception.GetBaseException(), job.volume);
            }
            else if (job.volume != null)
            {
                // The materials render here, on the main thread, before the payload is written.
                BakeResult result = job.task.Result;
                GlobalIlluminationBaker.WritePayload(result, job.scene, job.settings, new GlobalIlluminationMaterialEvaluator(job.cookedOwners));
                Write(job, result);
            }
            StartNext();
        }

        private static void Finish()
        {
            EditorUtility.ClearProgressBar();
            EditorApplication.update -= Poll;
            s_Job = null;
        }

        private static void Write(Job job, BakeResult result)
        {
            GlobalIlluminationComponent volume = job.volume;
            string scenePath = volume.gameObject.scene.path;
            string parent = string.IsNullOrEmpty(scenePath) ? "Assets" : Path.GetDirectoryName(scenePath).Replace('\\', '/');
            string folderName = (string.IsNullOrEmpty(scenePath) ? "Untitled" : Path.GetFileNameWithoutExtension(scenePath)) + "_GlobalIllumination";
            string folder = parent + "/" + folderName;
            if (!AssetDatabase.IsValidFolder(folder))
            {
                AssetDatabase.CreateFolder(parent, folderName);
            }
            // The volume's object id keeps two volumes of one name apart, and the name is reduced to file-name characters.
            var fileName = new System.Text.StringBuilder(volume.name.Length);
            foreach (char character in volume.name)
            {
                fileName.Append(char.IsLetterOrDigit(character) || character == '-' || character == '_' ? character : '_');
            }
            ulong objectId = GlobalObjectId.GetGlobalObjectIdSlow(volume).targetObjectId;
            string stem = $"{folder}/{fileName}_{objectId:X}_{job.profile}";
            File.WriteAllBytes(stem + ".bytes", result.payload);
            AssetDatabase.ImportAsset(stem + ".bytes", ImportAssetOptions.ForceSynchronousImport);
            TextAsset payload = AssetDatabase.LoadAssetAtPath<TextAsset>(stem + ".bytes");

            GlobalIlluminationAsset asset = AssetDatabase.LoadAssetAtPath<GlobalIlluminationAsset>(stem + ".asset");
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<GlobalIlluminationAsset>();
                asset.Assign(job.profile, payload);
                AssetDatabase.CreateAsset(asset, stem + ".asset");
            }
            else
            {
                asset.Assign(job.profile, payload);
                EditorUtility.SetDirty(asset);
            }
            AssetDatabase.SaveAssetIfDirty(asset);

            volume.AssignCook(job.profile, asset, job.cookedLights, job.cookedOwners);
            EditorUtility.SetDirty(volume);
            PrefabUtility.RecordPrefabInstancePropertyModifications(volume);
            EditorSceneManager.MarkSceneDirty(volume.gameObject.scene);
            BakeReport report = result.report;
            Debug.Log($"InfinityRP: baked global illumination of {volume.name} ({job.profile}): {report.pageCount} pages, {report.probeCount} probes, " +
                $"{report.surfelCount} surfels, {report.clusterCount} clusters, {result.payload.Length / 1048576.0:F1} MiB.", volume);
        }
    }
}
