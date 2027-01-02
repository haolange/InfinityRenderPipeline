using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Component;
using InfinityTech.Rendering.Decal;
using InfinityTech.Rendering.Editor;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.Editor.Validation
{
    public static class CreateDecalValidationScene
    {

        [MenuItem("Window/Infinity/Developer Tools/Fixtures/Create/Decal", false, 53)]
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
            string ScenePath = sceneDirectory + "/Validation_Decal.unity";
            string MaterialDirectory = sceneDirectory + "/DecalMaterials";
            Directory.CreateDirectory(Path.GetFullPath(MaterialDirectory));
            AssetDatabase.Refresh();

            if (File.Exists(ScenePath))
            {
                AssetDatabase.DeleteAsset(ScenePath);
            }

            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            GameObject lightGo = new GameObject("Directional Light");
            Light light = lightGo.AddComponent<Light>();
            InfinityAdditionalLightData lightComponent = lightGo.AddComponent<InfinityAdditionalLightData>();
            lightComponent.SetShape(LightSourceShape.DefaultDirectional());
            lightComponent.intensity = 3.0f;
            lightComponent.color = Color.white;
            lightComponent.castShadows = false;
            lightGo.transform.rotation = Quaternion.Euler(50.0f, -30.0f, 0.0f);
            RenderSettings.sun = light;

            GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground";
            ground.transform.position = Vector3.zero;
            ground.transform.localScale = new Vector3(2.0f, 1.0f, 2.0f);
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
            groundMaterial.SetColor("_BaseColor", new Color(0.72f, 0.72f, 0.70f, 1.0f));
            groundMaterial.SetFloat("_Roughness", 0.55f);
            groundMaterial.SetFloat("_SpecularLevel", 0.35f);
            if (groundMaterial.HasProperty("_EmissionColor"))
            {
                groundMaterial.SetColor("_EmissionColor", new Color(0.35f, 0.35f, 0.32f, 1.0f));
            }
            MaterialRouteUtility.ApplyPassState(groundMaterial);
            AssetDatabase.CreateAsset(groundMaterial, groundMatPath);
            ground.GetComponent<MeshRenderer>().sharedMaterial = groundMaterial;

            Shader decalShader = Shader.Find("InfinityPipeline/Decal");
            if (decalShader == null)
            {
                throw new System.InvalidOperationException("InfinityRP Validation: InfinityPipeline/Decal shader missing.");
            }

            Material red = CreateDecal(MaterialDirectory, "Decal_Red", new Vector3(-0.6f, 0.5f, 0.0f), new Vector3(3.0f, 1.5f, 3.0f), new Color(0.85f, 0.15f, 0.12f, 0.85f), 0, decalShader);
            Material green = CreateDecal(MaterialDirectory, "Decal_Green", new Vector3(0.2f, 0.5f, 0.2f), new Vector3(3.0f, 1.5f, 3.0f), new Color(0.12f, 0.75f, 0.22f, 0.75f), 1, decalShader);
            Material blue = CreateDecal(MaterialDirectory, "Decal_Blue", new Vector3(0.4f, 0.5f, -0.3f), new Vector3(3.0f, 1.5f, 3.0f), new Color(0.15f, 0.28f, 0.85f, 0.65f), 2, decalShader);

            GameObject cameraGo = new GameObject("Camera");
            Camera camera = cameraGo.AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.transform.position = new Vector3(0.0f, 3.2f, -6.0f);
            camera.transform.LookAt(Vector3.zero);
            camera.cullingMask = ~0;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.18f, 0.18f, 0.20f, 1.0f);
            cameraGo.AddComponent<InfinityAdditionalCameraData>();
            ValidationSceneUtility.EnsureLitLivenessMarker(camera);

            ValidationFixture.SaveSceneAndAssets(scene, ScenePath, new UnityEngine.Object[] { groundMaterial, red, green, blue });
            AssetDatabase.Refresh();
            Debug.Log($"[InfinityRP][Validation] Decal fixture written: {ScenePath}");
        }

        private static Material CreateDecal(string MaterialDirectory, string name, Vector3 position, Vector3 scale, Color color, int drawOrder, Shader decalShader)
        {
            string materialPath = MaterialDirectory + "/" + name + ".mat";
            Material existing = AssetDatabase.LoadAssetAtPath<Material>(materialPath);
            if (existing != null)
            {
                AssetDatabase.DeleteAsset(materialPath);
            }

            Material material = new Material(decalShader);
            material.SetColor("_BaseColor", color);
            material.SetFloat("_Roughness", 0.35f);
            DecalTargetUtility.ApplyPassState(material);
            AssetDatabase.CreateAsset(material, materialPath);

            GameObject decalGo = new GameObject(name);
            decalGo.transform.position = position;
            decalGo.transform.localScale = scale;
            MeshFilter filter = decalGo.AddComponent<MeshFilter>();
            MeshRenderer renderer = decalGo.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            DecalComponent decal = decalGo.AddComponent<DecalComponent>();
            decal.drawOrder = drawOrder;
            renderer.rendererPriority = drawOrder;
            if (filter.sharedMesh == null)
            {
                filter.sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            }
            return material;
        }
    }
}
