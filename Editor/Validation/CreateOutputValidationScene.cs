using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using InfinityTech.Component;
using InfinityTech.Rendering.Editor;
using InfinityTech.Rendering.Volume;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.Editor.Validation
{
    public static class CreateOutputValidationScene
    {
        private const string SceneDirectory = "Assets/Scenes/Validation";
        private const string ScenePath = SceneDirectory + "/Validation_Output.unity";
        private const string MaterialDirectory = SceneDirectory + "/OutputMaterials";
        private const string VolumeProfilePath = SceneDirectory + "/Validation_Output_Volume.asset";

        [MenuItem("Window/Infinity/Developer Tools/Fixtures/Create/Output", false, 59)]
        public static void Create()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorApplication.isPlaying = false;
                EditorApplication.delayCall += Create;
                return;
            }

            Directory.CreateDirectory(Path.Combine(Application.dataPath, "Scenes/Validation/OutputMaterials"));

            if (File.Exists(ScenePath))
            {
                AssetDatabase.DeleteAsset(ScenePath);
            }

            if (AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeProfilePath) != null)
            {
                AssetDatabase.DeleteAsset(VolumeProfilePath);
            }

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            Shader litShader = Shader.Find("InfinityPipeline/Surface");
            if (litShader == null)
            {
                throw new System.InvalidOperationException("InfinityRP Validation: InfinityPipeline/Surface shader missing.");
            }

            Material cardMaterial = CreateEmissiveCard(MaterialDirectory + "/GrayCard18.mat", litShader, new Color(0.18f, 0.18f, 0.18f, 1.0f));

            GameObject card = GameObject.CreatePrimitive(PrimitiveType.Quad);
            card.name = "GrayCard18";
            card.transform.position = Vector3.zero;
            card.transform.rotation = Quaternion.identity;
            card.transform.localScale = new Vector3(2.0f, 2.0f, 1.0f);
            card.GetComponent<MeshRenderer>().sharedMaterial = cardMaterial;

            VolumeProfile profile = ScriptableObject.CreateInstance<VolumeProfile>();
            Exposure exposure = profile.Add<Exposure>(true);
            OverrideAll(exposure);
            exposure.mode.value = EExposureMode.Manual;
            exposure.evCompensation.value = 0.0f;
            AssetDatabase.CreateAsset(profile, VolumeProfilePath);

            GameObject volumeGo = new GameObject("Global Volume");
            UnityEngine.Rendering.Volume volume = volumeGo.AddComponent<UnityEngine.Rendering.Volume>();
            volume.isGlobal = true;
            volume.priority = 100.0f;
            volume.sharedProfile = profile;

            GameObject cameraGo = new GameObject("Camera");
            Camera camera = cameraGo.AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.transform.position = new Vector3(0.0f, 0.0f, -1.6f);
            camera.transform.LookAt(Vector3.zero);
            camera.cullingMask = ~0;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.0f, 0.0f, 0.0f, 1.0f);
            camera.fieldOfView = 40.0f;
            cameraGo.AddComponent<InfinityAdditionalCameraData>();
            ValidationSceneUtility.EnsureLitLivenessMarker(camera);

            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[InfinityRP][Validation] Output fixture written: {ScenePath}");
        }

        private static Material CreateEmissiveCard(string assetPath, Shader litShader, Color emission)
        {
            Material existing = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (existing != null)
            {
                AssetDatabase.DeleteAsset(assetPath);
            }

            Material material = new Material(litShader);
            material.SetColor("_BaseColor", new Color(0.18f, 0.18f, 0.18f, 1.0f));
            material.SetFloat("_Roughness", 1.0f);
            material.SetFloat("_SpecularLevel", 0.0f);
            material.SetColor("_EmissionColor", emission);
            MaterialRouteUtility.ApplyPassState(material);
            AssetDatabase.CreateAsset(material, assetPath);
            return material;
        }

        private static void OverrideAll(VolumeComponent component)
        {
            component.active = true;
            var parameters = component.parameters;
            if (parameters == null)
            {
                return;
            }

            for (int i = 0; i < parameters.Count; ++i)
            {
                VolumeParameter parameter = parameters[i];
                if (parameter != null)
                {
                    parameter.overrideState = true;
                }
            }
        }
    }
}
