using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Component;
using InfinityTech.Rendering.Editor;
using InfinityTech.Rendering.Volume;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.Editor.Validation
{
    public static class CreateLocalLightsValidationScene
    {

        [MenuItem("Window/Infinity/Developer Tools/Fixtures/Create/Local Lights", false, 55)]
        public static void Create() => CreateInDirectory("Assets/Scenes/Validation");

        internal static void CreateInDirectory(string sceneDirectory)
        {
            if (string.IsNullOrWhiteSpace(sceneDirectory) || !sceneDirectory.StartsWith("Assets/", System.StringComparison.Ordinal) ||
                sceneDirectory.Contains("..") || sceneDirectory.Contains('\\') || sceneDirectory.EndsWith("/", System.StringComparison.Ordinal))
                throw new System.ArgumentException("Fixture directory must be a project-relative Assets subdirectory.");
            if (!ValidationFixture.LeavePlayMode(() => CreateInDirectory(sceneDirectory)))
            {
                return;
            }
            string ScenePath = sceneDirectory + "/Validation_LocalLights.unity";
            string MaterialDirectory = sceneDirectory + "/LocalLightsMaterials";
            string VolumeProfilePath = sceneDirectory + "/Validation_LocalLights_Volume.asset";
            Directory.CreateDirectory(Path.GetFullPath(MaterialDirectory));
            AssetDatabase.Refresh();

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

            string groundMatPath = MaterialDirectory + "/Ground.mat";
            Material groundExisting = AssetDatabase.LoadAssetAtPath<Material>(groundMatPath);
            if (groundExisting != null)
            {
                AssetDatabase.DeleteAsset(groundMatPath);
            }

            Material groundMaterial = new Material(litShader);
            groundMaterial.SetColor("_BaseColor", new Color(0.65f, 0.65f, 0.62f, 1.0f));
            groundMaterial.SetFloat("_Roughness", 0.45f);
            groundMaterial.SetFloat("_SpecularLevel", 0.4f);
            MaterialRouteUtility.ApplyPassState(groundMaterial);
            AssetDatabase.CreateAsset(groundMaterial, groundMatPath);

            GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground";
            ground.transform.position = Vector3.zero;
            ground.transform.localScale = new Vector3(3.0f, 1.0f, 3.0f);
            ground.GetComponent<MeshRenderer>().sharedMaterial = groundMaterial;

            CreateCaster("Caster_Point", new Vector3(-2.2f, 0.45f, 0.4f), new Vector3(0.7f, 0.9f, 0.7f), groundMaterial);
            CreateCaster("Caster_Spot", new Vector3(2.0f, 0.4f, -0.2f), new Vector3(0.6f, 0.8f, 0.6f), groundMaterial);
            CreateCaster("Caster_Sun", new Vector3(0.0f, 0.35f, 1.6f), new Vector3(0.8f, 0.7f, 0.5f), groundMaterial);

            GameObject directionalGo = new GameObject("Directional Light");
            Light directional = directionalGo.AddComponent<Light>();
            InfinityAdditionalLightData directionalExt = directionalGo.AddComponent<InfinityAdditionalLightData>();
            directionalExt.SetShape(LightSourceShape.DefaultDirectional());
            directionalExt.color = new Color(1.0f, 0.96f, 0.88f, 1.0f);
            directionalExt.intensity = 1.2f;
            directionalExt.castShadows = true;
            directionalGo.transform.rotation = Quaternion.Euler(50.0f, -35.0f, 0.0f);
            RenderSettings.sun = directional;

            GameObject pointGo = new GameObject("Point Light");
            pointGo.AddComponent<Light>();
            InfinityAdditionalLightData pointExt = pointGo.AddComponent<InfinityAdditionalLightData>();
            pointExt.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional));
            pointExt.color = new Color(1.0f, 0.25f, 0.18f, 1.0f);
            pointExt.intensity = 12.0f;
            pointExt.range = 8.0f;
            pointExt.castShadows = true;
            pointGo.transform.position = new Vector3(-2.4f, 2.2f, 0.6f);

            GameObject spotGo = new GameObject("Spot Light");
            spotGo.AddComponent<Light>();
            InfinityAdditionalLightData spotExt = spotGo.AddComponent<InfinityAdditionalLightData>();
            spotExt.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Cone));
            spotExt.color = new Color(0.2f, 0.85f, 0.35f, 1.0f);
            spotExt.intensity = 22.0f;
            spotExt.range = 10.0f;
            spotExt.spotAngle = 50.0f;
            spotExt.innerSpotAngle = 25.0f;
            spotExt.castShadows = true;
            spotGo.transform.position = new Vector3(2.6f, 3.0f, -1.4f);
            spotGo.transform.LookAt(new Vector3(2.0f, 0.0f, 0.0f));

            GameObject rectGo = new GameObject("Rect Light");
            rectGo.AddComponent<Light>();
            InfinityAdditionalLightData rectExt = rectGo.AddComponent<InfinityAdditionalLightData>();
            LightSourceShape rectShape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Rectangle, ELocalLightDistribution.Hemisphere);
            rectShape.sourceWidth = 2.2f;
            rectShape.sourceHeight = 1.1f;
            rectExt.SetShape(rectShape);
            rectExt.color = new Color(0.25f, 0.45f, 1.0f, 1.0f);
            rectExt.intensity = 8.26f;
            rectExt.range = 12.0f;
            rectExt.castShadows = false;
            rectGo.transform.position = new Vector3(0.0f, 2.6f, 0.2f);
            rectGo.transform.rotation = Quaternion.Euler(90.0f, 0.0f, 0.0f);

            VolumeProfile volumeProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            VolumetricFog fog = volumeProfile.Add<VolumetricFog>(true);
            fog.active = false;
            VolumetricCloud cloud = volumeProfile.Add<VolumetricCloud>(true);
            cloud.active = false;
            AssetDatabase.CreateAsset(volumeProfile, VolumeProfilePath);
            AssetDatabase.AddObjectToAsset(fog, volumeProfile);
            AssetDatabase.AddObjectToAsset(cloud, volumeProfile);
            EditorUtility.SetDirty(volumeProfile);

            GameObject volumeGo = new GameObject("Global Volume");
            UnityEngine.Rendering.Volume volume = volumeGo.AddComponent<UnityEngine.Rendering.Volume>();
            volume.isGlobal = true;
            volume.priority = 100.0f;
            volume.sharedProfile = volumeProfile;

            GameObject cameraGo = new GameObject("Camera");
            Camera camera = cameraGo.AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.transform.position = new Vector3(0.0f, 4.2f, -8.0f);
            camera.transform.LookAt(new Vector3(0.0f, 0.2f, 0.0f));
            camera.cullingMask = ~0;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.12f, 0.13f, 0.16f, 1.0f);
            cameraGo.AddComponent<InfinityAdditionalCameraData>();
            ValidationSceneUtility.EnsureLitLivenessMarker(camera);

            ValidationFixture.SaveSceneAndAssets(scene, ScenePath, new UnityEngine.Object[] { groundMaterial, volumeProfile });
            AssetDatabase.Refresh();
            Debug.Log($"[InfinityRP][Validation] Local lights fixture written: {ScenePath}");
        }

        private static void CreateCaster(string name, Vector3 position, Vector3 scale, Material material)
        {
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = name;
            cube.transform.position = position;
            cube.transform.localScale = scale;
            cube.GetComponent<MeshRenderer>().sharedMaterial = material;
        }
    }
}
