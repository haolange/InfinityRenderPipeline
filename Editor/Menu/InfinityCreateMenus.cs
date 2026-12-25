using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Rendering.Decal;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.Editor
{
    /// <summary>
    /// GameObject/Light/Infinity (every light shape, authored in Unreal form and synced to the native Light),
    /// GameObject/Rendering/Infinity (volumes, decal, reflection probes, light probe group, wind zones) and
    /// Assets/Create/Rendering/Infinity (volume profile with the default components). Each object is created under the
    /// context object or at the Scene view pivot, selected, and undoable.
    /// </summary>
    internal static class InfinityCreateMenus
    {
        private const string LightMenu = "GameObject/Light/Infinity/";
        private const string RenderingMenu = "GameObject/Rendering/Infinity/";
        private const int LightPriority = 10;
        private const int RenderingPriority = 10;
        internal const string DefaultDecalMaterialPath = "Assets/InfinityDefaultDecal.mat";

        private delegate void ShapeEdit(ref LightSourceShape shape);

        [MenuItem(LightMenu + "Directional Light", false, LightPriority)]
        private static void CreateDirectional(MenuCommand command) =>
            CreateLight(command, "Directional Light", LightSourceShape.DefaultDirectional());

        [MenuItem(LightMenu + "Point Light", false, LightPriority + 1)]
        private static void CreatePoint(MenuCommand command) =>
            CreateLight(command, "Point Light", LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional));

        [MenuItem(LightMenu + "Sphere Light", false, LightPriority + 2)]
        private static void CreateSphere(MenuCommand command) =>
            CreateLight(command, "Sphere Light", LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional),
                (ref LightSourceShape s) => s.sourceRadius = 0.1f);

        [MenuItem(LightMenu + "Tube Light", false, LightPriority + 3)]
        private static void CreateTube(MenuCommand command) =>
            CreateLight(command, "Tube Light", LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional),
                (ref LightSourceShape s) => { s.sourceLength = 1.0f; s.sourceRadius = 0.05f; });

        [MenuItem(LightMenu + "Spot Light (Cone)", false, LightPriority + 4)]
        private static void CreateCone(MenuCommand command) =>
            CreateLight(command, "Spot Light", LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Cone));

        [MenuItem(LightMenu + "Spot Light (Pyramid)", false, LightPriority + 5)]
        private static void CreatePyramid(MenuCommand command) =>
            CreateLight(command, "Pyramid Light", LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Pyramid));

        [MenuItem(LightMenu + "Spot Light (Box)", false, LightPriority + 6)]
        private static void CreateBox(MenuCommand command) =>
            CreateLight(command, "Box Light", LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.ParallelBox));

        [MenuItem(LightMenu + "Rect Light", false, LightPriority + 7)]
        private static void CreateRect(MenuCommand command) =>
            CreateLight(command, "Rect Light", LightSourceShape.DefaultLocal(ELocalLightEmitter.Rectangle, ELocalLightDistribution.Hemisphere));

        [MenuItem(LightMenu + "Disk Light", false, LightPriority + 8)]
        private static void CreateDisk(MenuCommand command) =>
            CreateLight(command, "Disk Light", LightSourceShape.DefaultLocal(ELocalLightEmitter.Disk, ELocalLightDistribution.Hemisphere));

        [MenuItem(LightMenu + "Spot Light (Disk Cone)", false, LightPriority + 9)]
        private static void CreateDiskCone(MenuCommand command) =>
            CreateLight(command, "Disk Spot Light", LightSourceShape.DefaultLocal(ELocalLightEmitter.Disk, ELocalLightDistribution.Cone));

        private static void CreateLight(MenuCommand command, string name, LightSourceShape shape, ShapeEdit edit = null)
        {
            GameObject go = Place(new GameObject(name), command);
            Light light = go.AddComponent<Light>();
            if (shape.kind == ELightKind.Directional)
            {
                go.transform.rotation = Quaternion.Euler(50, -30, 0);
                light.shadows = LightShadows.Soft;
            }
            else if (shape.distribution != ELocalLightDistribution.Omnidirectional)
            {
                // Directional beams and planar emitters point down by default.
                go.transform.rotation = Quaternion.Euler(90, 0, 0);
            }
            InfinityAdditionalLightData data = InfinityAdditionalLightData.GetOrCreate(light, false);
            edit?.Invoke(ref shape);
            data.SetShape(shape);
            Finish(go, "Create " + name);
        }

        [MenuItem(RenderingMenu + "Global Volume", false, RenderingPriority)]
        private static void CreateGlobalVolume(MenuCommand command)
        {
            GameObject go = Place(new GameObject("Global Volume"), command);
            UnityEngine.Rendering.Volume volume = go.AddComponent<UnityEngine.Rendering.Volume>();
            volume.isGlobal = true;
            Finish(go, "Create Global Volume");
        }

        [MenuItem(RenderingMenu + "Local Volume (Box)", false, RenderingPriority + 1)]
        private static void CreateBoxVolume(MenuCommand command)
        {
            GameObject go = Place(new GameObject("Local Volume"), command);
            BoxCollider box = go.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = new Vector3(10, 10, 10);
            UnityEngine.Rendering.Volume volume = go.AddComponent<UnityEngine.Rendering.Volume>();
            volume.isGlobal = false;
            volume.blendDistance = 1.0f;
            Finish(go, "Create Local Volume");
        }

        [MenuItem(RenderingMenu + "Decal Projector", false, RenderingPriority + 20)]
        private static void CreateDecal(MenuCommand command)
        {
            GameObject go = Place(new GameObject("Decal Projector"), command);
            go.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            go.AddComponent<MeshRenderer>().sharedMaterial = DefaultDecalMaterial();
            go.AddComponent<DecalComponent>();
            go.transform.localScale = new Vector3(2, 1, 2);
            Finish(go, "Create Decal Projector");
        }

        [MenuItem(RenderingMenu + "Reflection Probe (Box)", false, RenderingPriority + 40)]
        private static void CreateBoxProbe(MenuCommand command) => CreateProbe(command, "Reflection Probe", false);

        [MenuItem(RenderingMenu + "Reflection Probe (Sphere)", false, RenderingPriority + 41)]
        private static void CreateSphereProbe(MenuCommand command) => CreateProbe(command, "Reflection Probe (Sphere)", true);

        private static void CreateProbe(MenuCommand command, string name, bool sphere)
        {
            GameObject go = Place(new GameObject(name), command);
            ReflectionProbe probe = go.AddComponent<ReflectionProbe>();
            probe.size = new Vector3(10, 10, 10);
            probe.blendDistance = 1.0f;
            probe.mode = ReflectionProbeMode.Baked;
            if (sphere)
            {
                var data = go.AddComponent<InfinityAdditionalReflectionProbeData>();
                data.influence = EReflectionProbeInfluence.Sphere;
                data.sphereRadius = 5.0f;
            }
            Finish(go, "Create " + name);
        }

        [MenuItem(RenderingMenu + "Wind Zone (Directional)", false, RenderingPriority + 60)]
        private static void CreateDirectionalWindZone(MenuCommand command) => CreateWindZone(command, "Wind Zone", WindZoneMode.Directional);

        [MenuItem(RenderingMenu + "Wind Zone (Spherical)", false, RenderingPriority + 61)]
        private static void CreateSphericalWindZone(MenuCommand command) => CreateWindZone(command, "Wind Zone (Spherical)", WindZoneMode.Spherical);

        // A WindZone with the data that registers it with the pipeline's wind.
        private static void CreateWindZone(MenuCommand command, string name, WindZoneMode mode)
        {
            GameObject go = Place(new GameObject(name), command);
            WindZone zone = go.AddComponent<WindZone>();
            zone.mode = mode;
            zone.radius = 20.0f;
            InfinityAdditionalWindZoneData.GetOrCreate(zone, false);
            Finish(go, "Create " + name);
        }

        [MenuItem(RenderingMenu + "Light Probe Group", false, RenderingPriority + 42)]
        private static void CreateLightProbeGroup(MenuCommand command)
        {
            GameObject go = Place(new GameObject("Light Probe Group"), command);
            go.AddComponent<LightProbeGroup>();
            Finish(go, "Create Light Probe Group");
        }

        [MenuItem("Assets/Create/Rendering/Infinity/Volume Profile (Defaults)", false, 10)]
        private static void CreateVolumeProfile()
        {
            string path = EditorUtility.SaveFilePanelInProject("Create Infinity Volume Profile", "New Infinity Volume Profile", "asset", "Choose a new asset path.");
            if (string.IsNullOrEmpty(path)) return;
            path = AssetDatabase.GenerateUniqueAssetPath(path);
            VolumeProfile profile = DefaultVolumeProfileFactory.CreateInMemory();
            AssetDatabase.CreateAsset(profile, path);
            foreach (VolumeComponent component in profile.components)
                AssetDatabase.AddObjectToAsset(component, profile);
            AssetDatabase.SaveAssetIfDirty(profile);
            Selection.activeObject = profile;
        }

        // A decal material asset shared by menu-created projectors (a scene cannot keep an in-memory material).
        internal static Material DefaultDecalMaterial()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(DefaultDecalMaterialPath);
            if (material != null) return material;
            Shader shader = Shader.Find("InfinityPipeline/Decal");
            if (shader == null) return null;
            material = new Material(shader) { name = "InfinityDefaultDecal" };
            material.SetColor("_BaseColor", new Color(0.5f, 0.5f, 0.5f, 1));
            DecalTargetUtility.ApplyPassState(material);
            AssetDatabase.CreateAsset(material, DefaultDecalMaterialPath);
            return material;
        }

        private static GameObject Place(GameObject go, MenuCommand command)
        {
            var parent = command?.context as GameObject;
            if (parent != null)
            {
                GameObjectUtility.SetParentAndAlign(go, parent);
            }
            else if (SceneView.lastActiveSceneView != null)
            {
                go.transform.position = SceneView.lastActiveSceneView.pivot;
            }
            return go;
        }

        private static void Finish(GameObject go, string undoName)
        {
            GameObjectUtility.EnsureUniqueNameForSibling(go);
            Undo.RegisterCreatedObjectUndo(go, undoName);
            Selection.activeGameObject = go;
        }
    }
}
