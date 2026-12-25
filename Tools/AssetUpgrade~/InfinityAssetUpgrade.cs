using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace InfinityTech.Rendering.Editor.AssetUpgrade
{
    // One-time upgrade of a project's assets to the Infinity Shader material library (README.md beside this file). It
    // compiles against the old and the new package alike: it names no package type, reads assets through SerializedObject
    // property paths, and reaches the new package's material utilities by reflection.
    //   Capture (old package): records every material on a replaced shader, every serialized reference to a replaced or
    //                          deleted package asset, and every raster reflection volume, clustered decal and Light of the
    //                          open scenes and the prefab assets into <project>/intermediate/infinity-asset-upgrade/<run>/manifest.json.
    //   Apply (new package):   rewrites them from the newest manifest, saves only the assets and scenes it changed and
    //                          writes apply-report.json beside the manifest. A second Apply changes nothing.
    internal static class InfinityAssetUpgrade
    {
        private const string MenuRoot = "Tools/Infinity Asset Upgrade/";
        private const string RunRoot = "intermediate/infinity-asset-upgrade";
        // The main object of a ScriptedImporter asset added as "MainAsset" (InfinityShaderImporter).
        private const long ComposedShaderFileID = -6465566751694194690;

        private enum EShaderKind
        {
            Lit,
            Skin,
            Unlit,
            Terrain,
            Decal,
        }

        // Replaced package shaders: old GUID -> (kind, GUID of the composed shader that replaces it).
        private static readonly Dictionary<string, (EShaderKind kind, string target)> s_ReplacedShaders = new Dictionary<string, (EShaderKind, string)>
        {
            { "6420b6a33e6ddca4ea1932d4965fe051", (EShaderKind.Lit, "6420b6a33e6ddca4ea1932d4965fe051") },
            { "33c52623e71d4e27b0bc17783b928443", (EShaderKind.Skin, "6420b6a33e6ddca4ea1932d4965fe051") },
            { "9c4e7a1b2d3f40c8a6e5b0d1c2a3f4e5", (EShaderKind.Unlit, "9c4e7a1b2d3f40c8a6e5b0d1c2a3f4e5") },
            { "a4fe470b436749a4a9dced5e3c5ff2cb", (EShaderKind.Terrain, "a4fe470b436749a4a9dced5e3c5ff2cb") },
            { "7fbc00609cac49ec8725567f12f6f60f", (EShaderKind.Terrain, "7fbc00609cac49ec8725567f12f6f60f") },
            { "3d29709e3f85bb049ac386852d78e79d", (EShaderKind.Terrain, "3d29709e3f85bb049ac386852d78e79d") },
            { "fb356b101ead4f38b70032c72b11f545", (EShaderKind.Terrain, "fb356b101ead4f38b70032c72b11f545") },
            // InfinityPipeline/Decal (Shaders/Surface/Decal.shader, the former InfinityDecal): a hand-written shader, so its
            // main object keeps the shader importer's identifier.
            { DecalShaderGuid, (EShaderKind.Decal, DecalShaderGuid) },
        };
        private const string DecalShaderGuid = "3e8c1a6b90d24f0aa7d5c2e4b1f60893";
        private const string DecalComponentType = "InfinityTech.Component.DecalComponent";
        // Materials Apply creates for the look clustered decals kept on the component.
        private const string GeneratedMaterialFolder = "Assets/InfinityAssetUpgrade";

        // InfinityPipeline/RasterReflection (Shaders/Surface/RasterReflection.shader, the former InfinityRasterReflection):
        // its cube, intensity and blend distance moved from the material to InfinityRasterReflectionVolume.
        private const string RasterReflectionShaderGuid = "c4863904c5864c41ae182a1514c1b236";
        private const string RasterReflectionVolumeType = "InfinityTech.Component.InfinityRasterReflectionVolume";
        private const string LightDataType = "InfinityTech.Component.InfinityAdditionalLightData";
        // A Light's YAML object header (class ID 108).
        private const string LightYamlHeader = "--- !u!108 ";
        private static readonly string[] s_RetiredRasterReflectionProperties = { "_ReflectionCube", "_Intensity", "_ReflectionBlendDistance" };

        // Deleted package assets: the offline look-up table baker, its outputs and orphaned materials.
        private static readonly Dictionary<string, string> s_DeletedAssets = new Dictionary<string, string>
        {
            { "e89dca435d9323a4c9caccc3f51a3fbf", "Shaders/Utility/DrawSystemLUT.shader" },
            { "a5a7314cc1c44954ba16e75ca67a2f6a", "Runtime/Resources/Materials/M_SystemLUT.mat" },
            { "38b1fbc959d6ae34796666ebc6459c57", "Runtime/Resources/Materials/M_DefaultLit.mat" },
            { "b4177bcc66374884e90a1309ae00cae3", "Runtime/Resources/Materials/M_ShadowScatter.mat" },
            { "8ee178bda3ee0d442b72a95782db25fb", "Runtime/Resources/Textures/Prefilter/T_PrefilterDiffuse.asset" },
            { "75896e38c8f3e6d47b32dace41c31020", "Runtime/Resources/Textures/System_LUT/LUT_Cloth-GF.asset" },
            { "7e98b69cd77f18049b42b746889f8307", "Runtime/Resources/Textures/System_LUT/LUT_Diffuse-GF.asset" },
            { "ffd7f7b5cb283dc49a0362b74efb8321", "Runtime/Resources/Textures/System_LUT/LUT_PBR-GF.asset" },
            { "b3f6f84753397004c853059e9cfbfa4b", "Runtime/Resources/Textures/System_LUT/LUT_Proxy-Shadow.asset" },
            { "0a30efa9e67ca2040be4463ff3dac1e7", "Runtime/Resources/Textures/System_LUT/LUT_Skin-Scatter.asset" },
            { "49ad12f24950fdc4cae2949af5e76b19", "Runtime/Resources/Textures/System_LUT/LUT_Skin-Scatter1.png" },
            { "4bf4ceff37054b04ca6608eb98c10080", "Runtime/Resources/Textures/System_LUT/LUT_Skin-Shadow.asset" },
            { "46f4271b4ad9df2439447d2ec5e11869", "Runtime/Resources/Textures/System_LUT/LUT_Skin-Shadow1.png" },
        };

        // Saved properties no composed shader declares; Apply removes them once their values have moved.
        private static readonly Dictionary<EShaderKind, string[]> s_RetiredProperties = new Dictionary<EShaderKind, string[]>
        {
            { EShaderKind.Lit, new[] { "_MainTex", "_NormalTexture", "_BaseColorTile", "_NormalTile", "_Reflectance", "UseBaseColorTex", "Iridescence", "_Iridescence_Distance", "_PixelDepthOffset", "_ZTest", "_ZWrite" } },
            { EShaderKind.Skin, new[] { "_MainTex", "_NormalTexture", "_OcclusionTexture", "_BaseColorTile", "_NormalTile" } },
            { EShaderKind.Unlit, new[] { "_MainTex", "_Cutoff" } },
            { EShaderKind.Terrain, new[] { "_ZTest", "_ZWrite" } },
            { EShaderKind.Decal, new[] { "_MainTex", "_Specular", "_Occlusion" } },
        };

        private static readonly Dictionary<EShaderKind, string[]> s_RetiredKeywords = new Dictionary<EShaderKind, string[]>
        {
            { EShaderKind.Lit, new[] { "_UseAlbedoTex", "_Iridescence" } },
            { EShaderKind.Skin, new string[0] },
            { EShaderKind.Unlit, new string[0] },
            { EShaderKind.Terrain, new string[0] },
            { EShaderKind.Decal, new string[0] },
        };

        // JsonUtility writes a missing reference as an empty object, never null: test it with HasAsset.
        [Serializable]
        private sealed class AssetReference
        {
            public string guid;
            public long fileID;
            public string name;
        }

        [Serializable]
        private sealed class TextureValue
        {
            public string name;
            public AssetReference texture;
            public Vector2 scale;
            public Vector2 offset;
        }

        [Serializable]
        private sealed class FloatValue
        {
            public string name;
            public float value;
        }

        [Serializable]
        private sealed class ColorValue
        {
            public string name;
            public Color value;
        }

        [Serializable]
        private sealed class MaterialRecord
        {
            public string guid;
            public string path;
            public AssetReference shader;
            public bool variant;
            public List<TextureValue> textures = new List<TextureValue>();
            public List<FloatValue> floats = new List<FloatValue>();
            public List<ColorValue> colors = new List<ColorValue>();
            public List<string> keywords = new List<string>();
        }

        [Serializable]
        private sealed class ReferenceRecord
        {
            public string assetPath;
            public long objectFileID;
            public string propertyPath;
            public AssetReference target;
        }

        // A raster reflection volume as the old package stored it: blend distance as a share of its unit cube, cube and
        // intensity on its material.
        [Serializable]
        private sealed class VolumeRecord
        {
            public string globalObjectId;
            public string path;
            public float blendDistance;
            public float smallestScale;
            public AssetReference cubemap;
            public float intensity;
        }

        // A clustered decal as the old package stored it: its look on the component (clustered* fields).
        [Serializable]
        private sealed class ClusteredDecalRecord
        {
            public string globalObjectId;
            public string path;
            public Color color;
            public float roughness;
            public float metallic;
            public float specular;
            public bool affectAlbedo;
            public bool affectNormal;
            public bool affectMaterial;
        }

        // A RasterReflection material whose cube and intensity Capture copied into the records of its volumes. Apply removes
        // the retired properties of these materials only.
        [Serializable]
        private sealed class RetiredMaterialRecord
        {
            public string guid;
            public string path;
        }

        // A Light as the old package rendered it: its physical values on the native Light, its shape on the additional data
        // when authored there, otherwise derived from the native type and extent. Apply writes these values (never the live
        // native ones) to InfinityAdditionalLightData, which owns them in the new package.
        [Serializable]
        private sealed class LightRecord
        {
            public string globalObjectId;
            public string path;
            // The light's transform path below its prefab asset root ("" for the root); empty for scene lights.
            public string hierarchyPath;
            // The same path as sibling indices ("0/2/1"): names are not unique among siblings.
            public string hierarchyIndices;
            public bool hadData;
            public bool shapeAuthored;
            public int nativeType;
            public float shapeRadius;
            public Vector2 areaSize;
            public float shadowAngle;
            public Color color;
            public float colorTemperature;
            public bool useColorTemperature;
            public float intensity;
            public int lightUnit;
            public float luxAtDistance;
            public float range;
            public float spotAngle;
            public float innerSpotAngle;
            public bool castShadows;
            public float shadowStrength;
            public float shadowBias;
            public float shadowNormalBias;
            public float shadowNearPlane;
            public AssetReference cookie;
            public Vector2 cookieSize;
            public int renderingLayerMask;
        }

        [Serializable]
        private sealed class Manifest
        {
            public string capturedAt;
            public string unityVersion;
            public List<MaterialRecord> materials = new List<MaterialRecord>();
            public List<ReferenceRecord> references = new List<ReferenceRecord>();
            public List<VolumeRecord> volumes = new List<VolumeRecord>();
            public List<RetiredMaterialRecord> retiredMaterials = new List<RetiredMaterialRecord>();
            public List<ClusteredDecalRecord> clusteredDecals = new List<ClusteredDecalRecord>();
            public List<LightRecord> lights = new List<LightRecord>();
        }

        [Serializable]
        private sealed class AssetChange
        {
            public string path;
            public List<string> changes = new List<string>();
            public List<string> warnings = new List<string>();
        }

        [Serializable]
        private sealed class ApplyReport
        {
            public string manifest;
            public string appliedAt;
            public int changedAssets;
            public List<AssetChange> assets = new List<AssetChange>();
        }

        // ------------------------------------------------------------------------------------------------------------
        // Capture

        [MenuItem(MenuRoot + "1. Capture (old package)")]
        private static void CaptureMenu()
        {
            string path = Capture();
            EditorUtility.RevealInFinder(path);
        }

        private static string Capture()
        {
            var manifest = new Manifest { capturedAt = DateTime.UtcNow.ToString("o"), unityVersion = Application.unityVersion };
            foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                AssetReference shader = Reference(material != null ? material.shader : null);
                if (shader == null || !s_ReplacedShaders.ContainsKey(shader.guid))
                {
                    continue;
                }
                manifest.materials.Add(CaptureMaterial(material, guid, path, shader));
            }
            foreach (string path in AssetDatabase.GetAllAssetPaths().Where(p => p.StartsWith("Assets/", StringComparison.Ordinal)).OrderBy(p => p, StringComparer.Ordinal))
            {
                if (!path.EndsWith(".asset", StringComparison.Ordinal) && !path.EndsWith(".mat", StringComparison.Ordinal))
                {
                    continue;
                }
                CaptureReferences(path, manifest.references);
            }
            CaptureSceneComponents(manifest);

            string run = Path.Combine(ProjectRoot(), RunRoot, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(run);
            string manifestPath = Path.Combine(run, "manifest.json");
            File.WriteAllText(manifestPath, JsonUtility.ToJson(manifest, true));
            Debug.Log($"Infinity asset upgrade: captured {manifest.materials.Count} material(s), {manifest.references.Count} reference(s), {manifest.volumes.Count} raster reflection volume(s), {manifest.clusteredDecals.Count} clustered decal(s) and {manifest.lights.Count} light(s) into {manifestPath}.");
            return manifestPath;
        }

        private static MaterialRecord CaptureMaterial(Material material, string guid, string path, AssetReference shader)
        {
            var record = new MaterialRecord { guid = guid, path = path, shader = shader };
            var serialized = new SerializedObject(material);
            record.variant = serialized.FindProperty("m_Parent")?.objectReferenceValue != null;
            SerializedProperty textures = serialized.FindProperty("m_SavedProperties.m_TexEnvs");
            for (int index = 0; index < textures.arraySize; ++index)
            {
                SerializedProperty entry = textures.GetArrayElementAtIndex(index);
                SerializedProperty value = entry.FindPropertyRelative("second");
                record.textures.Add(new TextureValue
                {
                    name = entry.FindPropertyRelative("first").stringValue,
                    texture = Reference(value.FindPropertyRelative("m_Texture").objectReferenceValue),
                    scale = value.FindPropertyRelative("m_Scale").vector2Value,
                    offset = value.FindPropertyRelative("m_Offset").vector2Value,
                });
            }
            SerializedProperty floats = serialized.FindProperty("m_SavedProperties.m_Floats");
            for (int index = 0; index < floats.arraySize; ++index)
            {
                SerializedProperty entry = floats.GetArrayElementAtIndex(index);
                record.floats.Add(new FloatValue { name = entry.FindPropertyRelative("first").stringValue, value = entry.FindPropertyRelative("second").floatValue });
            }
            SerializedProperty colors = serialized.FindProperty("m_SavedProperties.m_Colors");
            for (int index = 0; index < colors.arraySize; ++index)
            {
                SerializedProperty entry = colors.GetArrayElementAtIndex(index);
                record.colors.Add(new ColorValue { name = entry.FindPropertyRelative("first").stringValue, value = entry.FindPropertyRelative("second").colorValue });
            }
            foreach (string arrayName in new[] { "m_ValidKeywords", "m_InvalidKeywords" })
            {
                SerializedProperty keywords = serialized.FindProperty(arrayName);
                for (int index = 0; keywords != null && index < keywords.arraySize; ++index)
                {
                    record.keywords.Add(keywords.GetArrayElementAtIndex(index).stringValue);
                }
            }
            return record;
        }

        private static void CaptureReferences(string path, List<ReferenceRecord> references)
        {
            foreach (UnityEngine.Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (asset == null || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string _, out long objectFileID))
                {
                    continue;
                }
                var serialized = new SerializedObject(asset);
                SerializedProperty property = serialized.GetIterator();
                bool enterChildren = true;
                while (property.Next(enterChildren))
                {
                    // Arrays of plain values (heightmaps, vertex streams) hold no reference: step over them whole.
                    enterChildren = !(property.isArray && Array.IndexOf(s_ValueElementTypes, property.arrayElementType) >= 0);
                    if (property.propertyType != SerializedPropertyType.ObjectReference || property.propertyPath == "m_Shader")
                    {
                        continue;
                    }
                    AssetReference target = Reference(property.objectReferenceValue);
                    if (target != null && (s_ReplacedShaders.ContainsKey(target.guid) || s_DeletedAssets.ContainsKey(target.guid)))
                    {
                        references.Add(new ReferenceRecord { assetPath = path, objectFileID = objectFileID, propertyPath = property.propertyPath, target = target });
                    }
                }
            }
        }

        private static readonly string[] s_ValueElementTypes =
        {
            "float", "double", "int", "bool", "char", "UInt8", "SInt8", "UInt16", "SInt16", "UInt32", "SInt32", "UInt64", "SInt64",
            "Vector2f", "Vector3f", "Vector4f", "ColorRGBA", "Quaternionf", "Matrix4x4f", "string",
        };

        // Volumes and clustered decals of every loaded scene and of every prefab asset. A scene with either must be open:
        // Capture refuses before it records anything, since Apply retires the values those components would need.
        private static void CaptureSceneComponents(Manifest manifest)
        {
            List<string> unloaded = UnloadedComponentScenes();
            if (unloaded.Count > 0)
            {
                throw new InvalidOperationException("Open these scenes (additively is enough) and run Capture again; they hold lights, raster reflection volumes, clustered decals or instances of prefabs with a light, volume or decal, or cannot be read as text: "
                    + string.Join(", ", unloaded));
            }
            for (int index = 0; index < SceneManager.sceneCount; ++index)
            {
                Scene scene = SceneManager.GetSceneAt(index);
                if (!scene.isLoaded)
                {
                    continue;
                }
                foreach (GameObject root in scene.GetRootGameObjects())
                {
                    CaptureComponents(root, scene.path, manifest);
                    CaptureLights(root, scene.path, false, manifest);
                }
            }
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab != null)
                {
                    CaptureComponents(prefab, path, manifest);
                    // A model asset is generated by its importer and cannot hold a component: its lights are upgraded in
                    // the scenes and prefabs that instantiate it.
                    if (path.EndsWith(".prefab", StringComparison.Ordinal))
                    {
                        CaptureLights(prefab, path, true, manifest);
                    }
                }
            }
        }

        // Scene assets that are not loaded and hold a volume or a clustered decal, directly or as an instance of a prefab
        // with a volume or a decal (an instance's text names the prefab, not the script), or are not text so that cannot be
        // told.
        private static List<string> UnloadedComponentScenes()
        {
            var result = new List<string>();
            string volumeGuid = ScriptGuid(RasterReflectionVolumeType);
            string decalGuid = ScriptGuid(DecalComponentType);
            List<string> prefabGuids = ComponentPrefabGuids();
            var loaded = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < SceneManager.sceneCount; ++index)
            {
                Scene scene = SceneManager.GetSceneAt(index);
                if (scene.isLoaded)
                {
                    loaded.Add(scene.path);
                }
            }
            foreach (string guid in AssetDatabase.FindAssets("t:Scene", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (loaded.Contains(path))
                {
                    continue;
                }
                string text = File.ReadAllText(Path.Combine(ProjectRoot(), path));
                bool volumes = volumeGuid != null && text.Contains("guid: " + volumeGuid);
                // A clustered decal serializes its execution mode as 2.
                bool clusteredDecals = decalGuid != null && text.Contains("guid: " + decalGuid) && text.Contains("executionMode: 2");
                bool prefabInstances = prefabGuids.Any(prefabGuid => text.Contains("guid: " + prefabGuid));
                bool lights = text.Contains(LightYamlHeader);
                if (!text.StartsWith("%YAML", StringComparison.Ordinal) || volumes || clusteredDecals || prefabInstances || lights)
                {
                    result.Add(path);
                }
            }
            return result;
        }

        // Prefab assets that hold a volume, a decal or a light, nested and variant prefabs included (their components list
        // the inherited ones). Any decal counts: an instance may override its execution mode to clustered.
        private static List<string> ComponentPrefabGuids()
        {
            var guids = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" }))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                if (prefab == null)
                {
                    continue;
                }
                if (prefab.GetComponentsInChildren<Light>(true).Length > 0)
                {
                    guids.Add(guid);
                    continue;
                }
                foreach (MonoBehaviour behaviour in prefab.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    string typeName = behaviour != null ? behaviour.GetType().FullName : null;
                    if (typeName == RasterReflectionVolumeType || typeName == DecalComponentType)
                    {
                        guids.Add(guid);
                        break;
                    }
                }
            }
            return guids;
        }

        private static string ScriptGuid(string typeName)
        {
            MonoScript script = MonoImporter.GetAllRuntimeMonoScripts().FirstOrDefault(s => s != null && s.GetClass()?.FullName == typeName);
            return script != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out string guid, out long _) ? guid : null;
        }

        private static void CaptureComponents(GameObject root, string path, Manifest manifest)
        {
            foreach (MonoBehaviour behaviour in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                string typeName = behaviour != null ? behaviour.GetType().FullName : null;
                if (typeName == RasterReflectionVolumeType)
                {
                    CaptureVolume(behaviour, path, manifest);
                }
                else if (typeName == DecalComponentType)
                {
                    CaptureClusteredDecal(behaviour, path, manifest);
                }
            }
        }

        private static void CaptureVolume(MonoBehaviour behaviour, string path, Manifest manifest)
        {
            Vector3 scale = behaviour.transform.lossyScale;
            Material material = behaviour.TryGetComponent(out MeshRenderer meshRenderer) ? meshRenderer.sharedMaterial : null;
            AssetReference materialShader = Reference(material != null ? material.shader : null);
            if (HasAsset(materialShader) && materialShader.guid == RasterReflectionShaderGuid
                && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material, out string materialGuid, out long _)
                && !manifest.retiredMaterials.Any(m => m.guid == materialGuid))
            {
                manifest.retiredMaterials.Add(new RetiredMaterialRecord { guid = materialGuid, path = AssetDatabase.GetAssetPath(material) });
            }
            manifest.volumes.Add(new VolumeRecord
            {
                globalObjectId = GlobalObjectId.GetGlobalObjectIdSlow(behaviour).ToString(),
                path = path,
                blendDistance = new SerializedObject(behaviour).FindProperty("blendDistance").floatValue,
                smallestScale = Mathf.Min(Mathf.Abs(scale.x), Mathf.Min(Mathf.Abs(scale.y), Mathf.Abs(scale.z))),
                cubemap = material != null && material.HasTexture("_ReflectionCube") ? Reference(material.GetTexture("_ReflectionCube")) : null,
                intensity = material != null && material.HasFloat("_Intensity") ? material.GetFloat("_Intensity") : 1.0f,
            });
        }

        // Only a clustered decal (execution mode 2) kept its look on the component; a drawn decal's look is its material.
        private static void CaptureClusteredDecal(MonoBehaviour behaviour, string path, Manifest manifest)
        {
            var serialized = new SerializedObject(behaviour);
            SerializedProperty mode = serialized.FindProperty("executionMode");
            SerializedProperty color = serialized.FindProperty("clusteredColor");
            if (mode == null || mode.intValue != 2 || color == null)
            {
                return;
            }
            manifest.clusteredDecals.Add(new ClusteredDecalRecord
            {
                globalObjectId = GlobalObjectId.GetGlobalObjectIdSlow(behaviour).ToString(),
                path = path,
                color = color.colorValue,
                roughness = serialized.FindProperty("clusteredRoughness").floatValue,
                metallic = serialized.FindProperty("clusteredMetallic").floatValue,
                specular = serialized.FindProperty("clusteredSpecular").floatValue,
                affectAlbedo = serialized.FindProperty("clusteredAffectAlbedo").boolValue,
                affectNormal = serialized.FindProperty("clusteredAffectNormal").boolValue,
                affectMaterial = serialized.FindProperty("clusteredAffectMaterial").boolValue,
            });
        }

        private static bool s_WarnedNewPackageCapture;

        private static string SiblingIndexPath(Transform transform, Transform root)
        {
            string path = "";
            for (Transform current = transform; current != root; current = current.parent)
            {
                path = path.Length == 0 ? current.GetSiblingIndex().ToString() : current.GetSiblingIndex() + "/" + path;
            }
            return path;
        }

        // The transform a captured prefab light names: by sibling indices when the manifest has them (and the name at the
        // end still matches), else by the name path.
        private static Transform ResolvePrefabLight(Transform root, LightRecord record)
        {
            if (record.hierarchyPath.Length == 0)
            {
                return root;
            }
            if (!string.IsNullOrEmpty(record.hierarchyIndices))
            {
                Transform current = root;
                foreach (string part in record.hierarchyIndices.Split('/'))
                {
                    int index = int.Parse(part);
                    current = current != null && index < current.childCount ? current.GetChild(index) : null;
                }
                string name = record.hierarchyPath.Substring(record.hierarchyPath.LastIndexOf('/') + 1);
                if (current != null && current.name == name)
                {
                    return current;
                }
            }
            return root.Find(record.hierarchyPath);
        }

        private static void CaptureLights(GameObject root, string path, bool prefabAsset, Manifest manifest)
        {
            foreach (Light light in root.GetComponentsInChildren<Light>(true))
            {
                MonoBehaviour data = light.GetComponents<MonoBehaviour>().FirstOrDefault(b => b != null && b.GetType().FullName == LightDataType);
                // The old package's component authored its shape only once m_ShapeAuthored was set; a component without
                // the flag already is the new package's, whose shape is always authored.
                SerializedProperty authored = data != null ? new SerializedObject(data).FindProperty("m_ShapeAuthored") : null;
                if (data != null && authored == null && !s_WarnedNewPackageCapture)
                {
                    s_WarnedNewPackageCapture = true;
                    Debug.LogWarning("InfinityAssetUpgrade: Capture is running on the new package. A light whose shape the old package derived from the native Light cannot be told apart any more and keeps the component's stored shape; capture on the old package for an exact upgrade.");
                }
                manifest.lights.Add(new LightRecord
                {
                    globalObjectId = GlobalObjectId.GetGlobalObjectIdSlow(light).ToString(),
                    path = path,
                    hierarchyPath = prefabAsset ? AnimationUtility.CalculateTransformPath(light.transform, root.transform) : "",
                    hierarchyIndices = prefabAsset ? SiblingIndexPath(light.transform, root.transform) : "",
                    hadData = data != null,
                    shapeAuthored = data != null && (authored == null || authored.boolValue),
                    nativeType = (int)light.type,
                    shapeRadius = light.shapeRadius,
                    areaSize = light.areaSize,
                    shadowAngle = light.shadowAngle,
                    color = light.color,
                    colorTemperature = light.colorTemperature,
                    useColorTemperature = light.useColorTemperature,
                    intensity = light.intensity,
                    lightUnit = (int)light.lightUnit,
                    luxAtDistance = light.luxAtDistance,
                    range = light.range,
                    spotAngle = light.spotAngle,
                    innerSpotAngle = light.innerSpotAngle,
                    castShadows = light.shadows != LightShadows.None,
                    shadowStrength = light.shadowStrength,
                    shadowBias = light.shadowBias,
                    shadowNormalBias = light.shadowNormalBias,
                    shadowNearPlane = light.shadowNearPlane,
                    cookie = Reference(light.cookie),
                    cookieSize = light.cookieSize2D,
                    renderingLayerMask = light.renderingLayerMask,
                });
            }
        }

        private static bool HasAsset(AssetReference reference) => reference != null && !string.IsNullOrEmpty(reference.guid);

        // The referenced texture by GUID and local file id: an asset file can hold several textures.
        private static Texture LoadTexture(AssetReference reference)
        {
            string path = AssetDatabase.GUIDToAssetPath(reference.guid);
            foreach (UnityEngine.Object candidate in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (candidate is Texture texture && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(candidate, out _, out long fileID) && fileID == reference.fileID)
                {
                    return texture;
                }
            }
            return AssetDatabase.LoadAssetAtPath<Texture>(path);
        }

        private static AssetReference Reference(UnityEngine.Object value)
        {
            if (value == null || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value, out string guid, out long fileID))
            {
                return null;
            }
            return new AssetReference { guid = guid, fileID = fileID, name = value.name };
        }

        // ------------------------------------------------------------------------------------------------------------
        // Apply

        [MenuItem(MenuRoot + "2. Apply (new package)")]
        private static void ApplyMenu()
        {
            ApplyReport report = Apply(LatestManifest());
            Debug.Log($"Infinity asset upgrade: {report.changedAssets} asset(s) changed; report beside {report.manifest}.");
        }

        private static string LatestManifest()
        {
            string root = Path.Combine(ProjectRoot(), RunRoot);
            string latest = Directory.Exists(root)
                ? Directory.GetDirectories(root).OrderBy(d => d, StringComparer.Ordinal).Select(d => Path.Combine(d, "manifest.json")).LastOrDefault(File.Exists)
                : null;
            if (latest == null)
            {
                throw new InvalidOperationException("Run Capture on the old package first: no manifest under " + root + ".");
            }
            return latest;
        }

        private static ApplyReport Apply(string manifestPath)
        {
            var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(manifestPath));
            MethodInfo applyTextureKeywords = UtilityMethod("InfinityTech.Rendering.MaterialPipeline.MaterialKeywordUtility", "ApplyTextureKeywords");
            MethodInfo applyPassState = UtilityMethod("InfinityTech.Rendering.MaterialPipeline.MaterialRouteUtility", "ApplyPassState");
            MethodInfo applyDecalPassState = UtilityMethod("InfinityTech.Rendering.Decal.DecalTargetUtility", "ApplyPassState");
            var report = new ApplyReport { manifest = manifestPath, appliedAt = DateTime.UtcNow.ToString("o") };
            var changedPaths = new HashSet<string>(StringComparer.Ordinal);

            foreach (MaterialRecord record in manifest.materials)
            {
                var change = new AssetChange { path = record.path };
                var material = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(record.guid));
                if (material == null)
                {
                    change.warnings.Add("The material no longer exists.");
                    report.assets.Add(change);
                    continue;
                }
                change.path = AssetDatabase.GetAssetPath(material);
                string before = EditorJsonUtility.ToJson(material);
                ApplyMaterial(material, record, change, applyTextureKeywords, applyPassState, applyDecalPassState);
                if (EditorJsonUtility.ToJson(material) != before)
                {
                    EditorUtility.SetDirty(material);
                    AssetDatabase.SaveAssetIfDirty(material);
                    if (changedPaths.Add(change.path))
                    {
                        report.changedAssets += 1;
                    }
                }
                if (change.changes.Count > 0 || change.warnings.Count > 0)
                {
                    report.assets.Add(change);
                }
            }

            foreach (IGrouping<string, ReferenceRecord> group in manifest.references.GroupBy(r => r.assetPath))
            {
                var change = new AssetChange { path = group.Key };
                bool changed = false;
                foreach (ReferenceRecord record in group)
                {
                    changed |= ApplyReference(record, change);
                }
                if (changed)
                {
                    foreach (UnityEngine.Object asset in AssetDatabase.LoadAllAssetsAtPath(group.Key))
                    {
                        if (asset != null && EditorUtility.IsDirty(asset))
                        {
                            AssetDatabase.SaveAssetIfDirty(asset);
                        }
                    }
                    if (changedPaths.Add(group.Key))
                    {
                        report.changedAssets += 1;
                    }
                }
                if (change.changes.Count > 0 || change.warnings.Count > 0)
                {
                    report.assets.Add(change);
                }
            }

            ApplyGlobalSettingsResources(report, changedPaths);
            ApplyVolumes(manifest.volumes, report);
            RetireRasterReflectionMaterials(manifest.retiredMaterials, report);
            ApplyClusteredDecals(manifest.clusteredDecals, applyTextureKeywords, applyDecalPassState, report);
            Type lightDataType = PackageType(LightDataType);
            ApplyLights(manifest.lights, lightDataType, report);
            ApplyLightCurves(lightDataType, report, changedPaths);

            File.WriteAllText(Path.Combine(Path.GetDirectoryName(manifestPath), "apply-report.json"), JsonUtility.ToJson(report, true));
            return report;
        }

        private static void ApplyMaterial(Material material, MaterialRecord record, AssetChange change, MethodInfo applyTextureKeywords, MethodInfo applyPassState,
            MethodInfo applyDecalPassState)
        {
            (EShaderKind kind, string targetGuid) = s_ReplacedShaders[record.shader.guid];
            var shader = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(targetGuid)) as Shader;
            if (shader == null)
            {
                throw new InvalidOperationException("The composed shader " + targetGuid + " is missing: run Apply on the new package.");
            }
            if (kind != EShaderKind.Decal && (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(shader, out string _, out long shaderFileID) || shaderFileID != ComposedShaderFileID))
            {
                change.warnings.Add($"{shader.name} has main object {shaderFileID}, expected {ComposedShaderFileID}.");
            }
            if (material.shader != shader)
            {
                material.shader = shader;
                change.changes.Add($"shader {record.shader.name} ({record.shader.fileID}) -> {shader.name}");
            }
            if (record.variant)
            {
                change.warnings.Add("Material variant: its parent's upgrade supplies the values it does not override; review the overrides.");
            }

            switch (kind)
            {
                case EShaderKind.Lit:
                    ApplyLit(material, record, change);
                    break;
                case EShaderKind.Skin:
                    ApplySkin(material, record, change);
                    break;
                case EShaderKind.Unlit:
                    SetTexture(material, "_BaseMap", Texture(record, "_MainTex"), change);
                    SetTextureTransform(material, "_BaseMap", Texture(record, "_MainTex")?.scale ?? Vector2.one, Texture(record, "_MainTex")?.offset ?? Vector2.zero, change);
                    SetFloat(material, "_AlphaCutoff", Float(record, "_Cutoff", 0.5f), change);
                    break;
                case EShaderKind.Terrain:
                    break;
                case EShaderKind.Decal:
                    ApplyDecal(material, record, change);
                    break;
            }

            RemoveRetired(material, s_RetiredProperties[kind], change);
            foreach (string keyword in s_RetiredKeywords[kind])
            {
                RemoveKeyword(material, keyword, change);
            }
            // Unlit, terrain and decals take no surface route; Surface materials get their route and pass state, decals the
            // pass enables and replace masks of their target.
            if (kind != EShaderKind.Terrain)
            {
                applyTextureKeywords.Invoke(null, new object[] { material });
            }
            if (kind == EShaderKind.Lit || kind == EShaderKind.Skin)
            {
                applyPassState.Invoke(null, new object[] { material });
            }
            if (kind == EShaderKind.Decal)
            {
                applyDecalPassState.Invoke(null, new object[] { material });
            }
        }

        // InfinityDecal: _MainTex -> _BaseMap, _Specular -> _SpecularLevel; _Occlusion multiplied the base color, so it folds
        // into _BaseColor (in linear, where the shader multiplied). The affect choices keep their defaults (all on), which is
        // what the drawn passes did.
        private static void ApplyDecal(Material material, MaterialRecord record, AssetChange change)
        {
            SetTexture(material, "_BaseMap", Texture(record, "_MainTex"), change);
            SetFloat(material, "_SpecularLevel", Float(record, "_Specular", 0.5f), change);
            ColorValue baseColor = record.colors.FirstOrDefault(c => c.name == "_BaseColor");
            float occlusion = Float(record, "_Occlusion", 1.0f);
            if (baseColor != null && occlusion != 1.0f)
            {
                Color linear = baseColor.value.linear;
                SetColor(material, "_BaseColor", new Color(linear.r * occlusion, linear.g * occlusion, linear.b * occlusion, linear.a).gamma, change);
            }
        }

        // InfinityLit: _MainTex -> _BaseMap tiled uniformly by _BaseColorTile (the old shader sampled _MainTex
        // unconditionally regardless of UseBaseColorTex); the normal map by _NormalTile; _Reflectance was the
        // metallic. Surface tiles every map by _BaseMap_ST.
        private static void ApplyLit(Material material, MaterialRecord record, AssetChange change)
        {
            TextureValue main = Texture(record, "_MainTex");
            TextureValue normal = Texture(record, "_NormalTexture");
            float baseTile = Float(record, "_BaseColorTile", 1);
            float normalTile = Float(record, "_NormalTile", 1);
            SetTexture(material, "_BaseMap", main, change);
            SetTextureTransform(material, "_BaseMap", new Vector2(baseTile, baseTile), Vector2.zero, change);
            SetTexture(material, "_NormalMap", normal, change);
            if (HasAsset(normal?.texture) && !Mathf.Approximately(baseTile, normalTile))
            {
                change.warnings.Add($"The normal map tiled by {normalTile} now follows the base tiling {baseTile}.");
            }
            SetFloat(material, "_Metallic", Float(record, "_Reflectance", 0), change);
            if (record.keywords.Contains("_Iridescence") || Float(record, "Iridescence", 0) > 0.5f)
            {
                SetKeyword(material, "_IRIDESCENCE", change);
                SetFloat(material, "_Iridescence", 1, change);
                SetFloat(material, "_IridescenceThickness", Float(record, "_Iridescence_Distance", 1), change);
            }
            if (!Mathf.Approximately(Float(record, "_PixelDepthOffset", 0), 0))
            {
                change.warnings.Add("_PixelDepthOffset had no effect on InfinityLit and has no Surface equivalent; it is dropped.");
            }
        }

        // InfinitySkin: the Skin preset of Surface (screen-space scattering and the second specular lobe). The occlusion map
        // moves from its R channel to the G channel Surface reads.
        private static void ApplySkin(Material material, MaterialRecord record, AssetChange change)
        {
            float baseTile = Float(record, "_BaseColorTile", 1);
            TextureValue normal = Texture(record, "_NormalTexture");
            TextureValue occlusion = Texture(record, "_OcclusionTexture");
            SetTexture(material, "_BaseMap", Texture(record, "_MainTex"), change);
            SetTextureTransform(material, "_BaseMap", new Vector2(baseTile, baseTile), Vector2.zero, change);
            SetTexture(material, "_NormalMap", normal, change);
            SetTexture(material, "_OcclusionMap", occlusion, change);
            SetFloat(material, "_Metallic", 0, change);
            SetKeyword(material, "_SUBSURFACE_SCREENSPACE", change);
            SetKeyword(material, "_MULTILOBE", change);
            if (HasAsset(normal?.texture) && !Mathf.Approximately(baseTile, Float(record, "_NormalTile", 1)))
            {
                change.warnings.Add($"The normal map tiling {Float(record, "_NormalTile", 1)} now follows the base tiling {baseTile}.");
            }
            if (HasAsset(occlusion?.texture) && AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(occlusion.texture.guid)) is Texture2D map
                && GraphicsFormatHasNoGreen(map))
            {
                change.warnings.Add($"Occlusion map {map.name} has no green channel; Surface reads occlusion from G. Reimport it with RGB channels.");
            }
        }

        private static bool GraphicsFormatHasNoGreen(Texture2D texture)
        {
            return UnityEngine.Experimental.Rendering.GraphicsFormatUtility.GetComponentCount(texture.graphicsFormat) == 1
                && !UnityEngine.Experimental.Rendering.GraphicsFormatUtility.IsAlphaOnlyFormat(texture.graphicsFormat);
        }

        // Blend distance becomes meters (the old share of the unit cube times its smallest scale, the conservative axis);
        // cube and intensity move from the volume's material to the component. A prefab instance whose property follows its
        // source and would receive the source's own value is left to inherit it, so Apply adds no override. Changed scenes
        // are saved once.
        private static void ApplyVolumes(List<VolumeRecord> volumes, ApplyReport report)
        {
            var byId = new Dictionary<string, VolumeRecord>(StringComparer.Ordinal);
            foreach (VolumeRecord record in volumes)
            {
                byId[record.globalObjectId] = record;
            }
            var changedScenes = new HashSet<Scene>();
            foreach (VolumeRecord record in volumes)
            {
                var change = new AssetChange { path = record.path };
                UnityEngine.Object volume = Load(record.globalObjectId);
                if (volume == null)
                {
                    change.warnings.Add($"Volume {record.globalObjectId} is not loaded: open {record.path} and run Apply again.");
                    report.assets.Add(change);
                    continue;
                }
                VolumeRecord source = SourceRecord(volume, byId);
                var serialized = new SerializedObject(volume);
                float blend = TargetBlend(record);
                SerializedProperty blendDistance = serialized.FindProperty("blendDistance");
                if (blendDistance.floatValue != blend && !Inherits(blendDistance, source != null && TargetBlend(source) == blend))
                {
                    blendDistance.floatValue = blend;
                    change.changes.Add($"blendDistance {record.blendDistance} (unit cube) -> {blend} m");
                }
                Texture cube = TargetCube(record);
                SerializedProperty cubemap = serialized.FindProperty("cubemap");
                if (cubemap.objectReferenceValue != cube && !Inherits(cubemap, source != null && TargetCube(source) == cube))
                {
                    cubemap.objectReferenceValue = cube;
                    change.changes.Add("cubemap = " + (cube != null ? cube.name : "None"));
                }
                if (HasAsset(record.cubemap) && cube == null)
                {
                    change.warnings.Add($"Cubemap {record.cubemap.name} ({record.cubemap.guid}) is missing.");
                }
                SerializedProperty intensity = serialized.FindProperty("intensity");
                if (intensity.floatValue != record.intensity && !Inherits(intensity, source != null && source.intensity == record.intensity))
                {
                    intensity.floatValue = record.intensity;
                    change.changes.Add($"intensity = {record.intensity}");
                }
                if (serialized.ApplyModifiedPropertiesWithoutUndo())
                {
                    var component = (UnityEngine.Component)volume;
                    if (component.gameObject.scene.IsValid())
                    {
                        EditorSceneManager.MarkSceneDirty(component.gameObject.scene);
                        changedScenes.Add(component.gameObject.scene);
                    }
                    else
                    {
                        EditorUtility.SetDirty(volume);
                        AssetDatabase.SaveAssetIfDirty(volume);
                    }
                    report.changedAssets += 1;
                }
                if (change.changes.Count > 0 || change.warnings.Count > 0)
                {
                    report.assets.Add(change);
                }
            }
            foreach (Scene scene in changedScenes)
            {
                EditorSceneManager.SaveScene(scene);
            }
        }

        private static UnityEngine.Object Load(string globalObjectId)
            => GlobalObjectId.TryParse(globalObjectId, out GlobalObjectId id) ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) : null;

        // The record of the prefab object this volume instantiates, if Capture recorded it.
        private static VolumeRecord SourceRecord(UnityEngine.Object volume, Dictionary<string, VolumeRecord> byId)
        {
            UnityEngine.Object source = PrefabUtility.GetCorrespondingObjectFromSource(volume);
            return source != null && byId.TryGetValue(GlobalObjectId.GetGlobalObjectIdSlow(source).ToString(), out VolumeRecord record) ? record : null;
        }

        // True when the property is not overridden and its source converts to the same value: the instance inherits it.
        private static bool Inherits(SerializedProperty property, bool sourceGivesSameValue) => sourceGivesSameValue && !property.prefabOverride;

        private static float TargetBlend(VolumeRecord record) => record.blendDistance * record.smallestScale;

        private static Texture TargetCube(VolumeRecord record)
            => HasAsset(record.cubemap) ? AssetDatabase.LoadAssetAtPath<Texture>(AssetDatabase.GUIDToAssetPath(record.cubemap.guid)) : null;

        private static void RetireRasterReflectionMaterials(List<RetiredMaterialRecord> materials, ApplyReport report)
        {
            foreach (RetiredMaterialRecord record in materials)
            {
                var material = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(record.guid));
                if (material == null)
                {
                    continue;
                }
                var change = new AssetChange { path = AssetDatabase.GetAssetPath(material) };
                RemoveRetired(material, s_RetiredRasterReflectionProperties, change);
                if (change.changes.Count > 0)
                {
                    EditorUtility.SetDirty(material);
                    AssetDatabase.SaveAssetIfDirty(material);
                    report.changedAssets += 1;
                    report.assets.Add(change);
                }
            }
        }

        // A clustered decal takes its look from its material: each distinct captured look becomes one InfinityPipeline/Decal
        // material (named by the look, so a second Apply finds it) that the decal's renderer gets. A prefab instance that
        // follows its prefab and has the prefab's look is left to inherit the material, so Apply adds no override.
        private static void ApplyClusteredDecals(List<ClusteredDecalRecord> decals, MethodInfo applyTextureKeywords, MethodInfo applyDecalPassState, ApplyReport report)
        {
            if (decals.Count == 0)
            {
                return;
            }
            var shader = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(DecalShaderGuid)) as Shader;
            if (shader == null)
            {
                throw new InvalidOperationException("InfinityPipeline/Decal (" + DecalShaderGuid + ") is missing: run Apply on the new package.");
            }
            var byId = new Dictionary<string, ClusteredDecalRecord>(StringComparer.Ordinal);
            foreach (ClusteredDecalRecord record in decals)
            {
                byId[record.globalObjectId] = record;
            }
            var changedScenes = new HashSet<Scene>();
            foreach (ClusteredDecalRecord record in decals)
            {
                var change = new AssetChange { path = record.path };
                var decal = Load(record.globalObjectId) as UnityEngine.Component;
                if (decal == null)
                {
                    change.warnings.Add($"Clustered decal {record.globalObjectId} is not loaded: open {record.path} and run Apply again.");
                    report.assets.Add(change);
                    continue;
                }
                Material material = LookMaterial(record, shader, applyTextureKeywords, applyDecalPassState, report);
                var meshRenderer = decal.GetComponent<MeshRenderer>();
                var serialized = new SerializedObject(meshRenderer);
                SerializedProperty materials = serialized.FindProperty("m_Materials");
                if (materials.arraySize == 0)
                {
                    materials.arraySize = 1;
                }
                SerializedProperty slot = materials.GetArrayElementAtIndex(0);
                UnityEngine.Object source = PrefabUtility.GetCorrespondingObjectFromSource(decal);
                bool inherits = source != null && !slot.prefabOverride
                    && byId.TryGetValue(GlobalObjectId.GetGlobalObjectIdSlow(source).ToString(), out ClusteredDecalRecord sourceRecord)
                    && LookName(sourceRecord) == LookName(record);
                if (slot.objectReferenceValue != material && !inherits)
                {
                    slot.objectReferenceValue = material;
                    change.changes.Add("material = " + AssetDatabase.GetAssetPath(material));
                }
                if (serialized.ApplyModifiedPropertiesWithoutUndo())
                {
                    if (decal.gameObject.scene.IsValid())
                    {
                        EditorSceneManager.MarkSceneDirty(decal.gameObject.scene);
                        changedScenes.Add(decal.gameObject.scene);
                    }
                    else
                    {
                        EditorUtility.SetDirty(meshRenderer);
                        AssetDatabase.SaveAssetIfDirty(meshRenderer);
                    }
                    report.changedAssets += 1;
                }
                if (change.changes.Count > 0 || change.warnings.Count > 0)
                {
                    report.assets.Add(change);
                }
            }
            foreach (Scene scene in changedScenes)
            {
                EditorSceneManager.SaveScene(scene);
            }
        }

        // The material of one captured look: found by its name, or created.
        private static Material LookMaterial(ClusteredDecalRecord record, Shader shader, MethodInfo applyTextureKeywords, MethodInfo applyDecalPassState, ApplyReport report)
        {
            string path = GeneratedMaterialFolder + "/" + LookName(record) + ".mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material != null)
            {
                return material;
            }
            if (!AssetDatabase.IsValidFolder(GeneratedMaterialFolder))
            {
                AssetDatabase.CreateFolder("Assets", GeneratedMaterialFolder.Substring("Assets/".Length));
            }
            material = new Material(shader) { name = LookName(record) };
            // The old record uploaded clusteredColor.linear, as the material's color property is uploaded now.
            material.SetColor("_BaseColor", record.color);
            material.SetFloat("_Roughness", record.roughness);
            material.SetFloat("_Metallic", record.metallic);
            material.SetFloat("_SpecularLevel", record.specular);
            material.SetFloat("_AffectBaseColor", record.affectAlbedo ? 1.0f : 0.0f);
            material.SetFloat("_AffectNormal", record.affectNormal ? 1.0f : 0.0f);
            material.SetFloat("_AffectMaterial", record.affectMaterial ? 1.0f : 0.0f);
            applyTextureKeywords.Invoke(null, new object[] { material });
            applyDecalPassState.Invoke(null, new object[] { material });
            AssetDatabase.CreateAsset(material, path);
            report.changedAssets += 1;
            report.assets.Add(new AssetChange { path = path, changes = new List<string> { "created for clustered decals" } });
            return material;
        }

        // A name that only the look decides (FNV-1a of its values), so equal looks share one material.
        private static string LookName(ClusteredDecalRecord record)
        {
            CultureInfo invariant = CultureInfo.InvariantCulture;
            string values = string.Join(" ", record.color.r.ToString("R", invariant), record.color.g.ToString("R", invariant), record.color.b.ToString("R", invariant),
                record.color.a.ToString("R", invariant), record.roughness.ToString("R", invariant), record.metallic.ToString("R", invariant),
                record.specular.ToString("R", invariant), record.affectAlbedo ? "1" : "0", record.affectNormal ? "1" : "0", record.affectMaterial ? "1" : "0");
            ulong hash = 14695981039346656037UL;
            foreach (char character in values)
            {
                hash = (hash ^ character) * 1099511628211UL;
            }
            return "ClusteredDecal_" + hash.ToString("x16");
        }

        private static bool ApplyReference(ReferenceRecord record, AssetChange change)
        {
            UnityEngine.Object owner = AssetDatabase.LoadAllAssetsAtPath(record.assetPath).FirstOrDefault(asset =>
                asset != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string _, out long fileID) && fileID == record.objectFileID);
            if (owner == null)
            {
                change.warnings.Add($"{record.propertyPath}: the owning object no longer exists.");
                return false;
            }
            if (s_DeletedAssets.TryGetValue(record.target.guid, out string deleted))
            {
                change.warnings.Add($"{record.propertyPath}: references the deleted package asset {deleted}; assign a replacement or clear it.");
                return false;
            }
            string targetGuid = s_ReplacedShaders[record.target.guid].target;
            UnityEngine.Object target = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(targetGuid));
            var serialized = new SerializedObject(owner);
            SerializedProperty property = serialized.FindProperty(record.propertyPath);
            if (property == null || target == null)
            {
                change.warnings.Add($"{record.propertyPath}: {(property == null ? "the property no longer exists" : "the composed shader is missing")}.");
                return false;
            }
            if (property.objectReferenceValue == target)
            {
                return false;
            }
            property.objectReferenceValue = target;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            change.changes.Add($"{record.propertyPath}: {record.target.name} ({record.target.fileID}) -> {target.name}");
            return true;
        }

        private static void ApplyGlobalSettingsResources(ApplyReport report, HashSet<string> changedPaths)
        {
            Type gsType = Type.GetType("InfinityTech.Rendering.Pipeline.InfinityRenderPipelineGlobalSettings, Unity.RenderPipelines.Infinity.Runtime");
            MethodInfo reload = gsType?.GetMethod("ReloadMissingResourcePaths", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (reload == null)
            {
                return;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string guid in AssetDatabase.FindAssets("t:InfinityRenderPipelineGlobalSettings"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !seen.Add(path))
                {
                    continue;
                }
                UnityEngine.Object gs = AssetDatabase.LoadAssetAtPath(path, gsType);
                if (gs == null || !(bool)reload.Invoke(gs, null))
                {
                    continue;
                }
                AssetDatabase.SaveAssetIfDirty(gs);
                AssetChange change = report.assets.FirstOrDefault(a => a.path == path);
                if (change == null)
                {
                    change = new AssetChange { path = path };
                    report.assets.Add(change);
                }
                change.changes.Add("Reloaded missing [ResourcePath] resources");
                if (changedPaths.Add(path))
                {
                    report.changedAssets += 1;
                }
            }
        }

        // ------------------------------------------------------------------------------------------------------------
        // Material edits: each writes only a value that differs and records it.

        private static TextureValue Texture(MaterialRecord record, string name) => record.textures.FirstOrDefault(t => t.name == name);

        private static float Float(MaterialRecord record, string name, float fallback)
        {
            FloatValue value = record.floats.FirstOrDefault(f => f.name == name);
            return value != null ? value.value : fallback;
        }

        private static void SetTexture(Material material, string name, TextureValue value, AssetChange change)
        {
            Texture texture = HasAsset(value?.texture) ? AssetDatabase.LoadAssetAtPath<Texture>(AssetDatabase.GUIDToAssetPath(value.texture.guid)) : null;
            if (HasAsset(value?.texture) && texture == null)
            {
                change.warnings.Add($"{name}: texture {value.texture.name} ({value.texture.guid}) is missing.");
            }
            if (material.GetTexture(name) != texture)
            {
                material.SetTexture(name, texture);
                change.changes.Add($"{name} = {(texture != null ? texture.name : "None")}");
            }
        }

        private static void SetTextureTransform(Material material, string name, Vector2 scale, Vector2 offset, AssetChange change)
        {
            if (material.GetTextureScale(name) != scale || material.GetTextureOffset(name) != offset)
            {
                material.SetTextureScale(name, scale);
                material.SetTextureOffset(name, offset);
                change.changes.Add($"{name}_ST = ({scale.x}, {scale.y}, {offset.x}, {offset.y})");
            }
        }

        private static void SetFloat(Material material, string name, float value, AssetChange change)
        {
            if (!material.HasFloat(name) || material.GetFloat(name) != value)
            {
                material.SetFloat(name, value);
                change.changes.Add($"{name} = {value}");
            }
        }

        private static void SetColor(Material material, string name, Color value, AssetChange change)
        {
            if (!material.HasColor(name) || material.GetColor(name) != value)
            {
                material.SetColor(name, value);
                change.changes.Add($"{name} = {value}");
            }
        }

        private static void SetKeyword(Material material, string keyword, AssetChange change)
        {
            var local = new UnityEngine.Rendering.LocalKeyword(material.shader, keyword);
            if (!material.IsKeywordEnabled(local))
            {
                material.EnableKeyword(local);
                change.changes.Add("keyword " + keyword);
            }
        }

        private static void RemoveKeyword(Material material, string keyword, AssetChange change)
        {
            var serialized = new SerializedObject(material);
            bool removed = false;
            foreach (string arrayName in new[] { "m_ValidKeywords", "m_InvalidKeywords" })
            {
                SerializedProperty keywords = serialized.FindProperty(arrayName);
                for (int index = keywords != null ? keywords.arraySize - 1 : -1; index >= 0; --index)
                {
                    if (keywords.GetArrayElementAtIndex(index).stringValue == keyword)
                    {
                        keywords.DeleteArrayElementAtIndex(index);
                        removed = true;
                    }
                }
            }
            if (removed)
            {
                serialized.ApplyModifiedPropertiesWithoutUndo();
                change.changes.Add("removed keyword " + keyword);
            }
        }

        private static void RemoveRetired(Material material, string[] names, AssetChange change)
        {
            var serialized = new SerializedObject(material);
            bool removed = false;
            foreach (string arrayName in new[] { "m_SavedProperties.m_TexEnvs", "m_SavedProperties.m_Floats", "m_SavedProperties.m_Colors" })
            {
                SerializedProperty entries = serialized.FindProperty(arrayName);
                for (int index = entries.arraySize - 1; index >= 0; --index)
                {
                    string name = entries.GetArrayElementAtIndex(index).FindPropertyRelative("first").stringValue;
                    if (Array.IndexOf(names, name) >= 0)
                    {
                        entries.DeleteArrayElementAtIndex(index);
                        change.changes.Add("removed " + name);
                        removed = true;
                    }
                }
            }
            if (removed)
            {
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        // ------------------------------------------------------------------------------------------------------------
        // Lights

        // Every captured Light gets InfinityAdditionalLightData (a Light without it is not rendered by the new package) and
        // the component receives the captured values. Prefab assets come first, so an instance that follows its prefab
        // inherits instead of gaining overrides. A light added to a bare Light keeps the old look: no distance fade.
        private static void ApplyLights(List<LightRecord> lights, Type lightDataType, ApplyReport report)
        {
            var byId = new Dictionary<string, LightRecord>(StringComparer.Ordinal);
            foreach (LightRecord record in lights)
            {
                byId[record.globalObjectId] = record;
            }

            // A base or nested prefab comes before the variants and outer prefabs built on it (it has fewer prefab
            // dependencies), so those find the component already inherited instead of adding their own.
            foreach (IGrouping<string, LightRecord> prefab in lights.Where(r => r.path.EndsWith(".prefab", StringComparison.Ordinal)).GroupBy(r => r.path)
                .OrderBy(g => AssetDatabase.GetDependencies(g.Key, true).Count(d => d.EndsWith(".prefab", StringComparison.Ordinal)))
                .ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                GameObject contents = PrefabUtility.LoadPrefabContents(prefab.Key);
                try
                {
                    var change = new AssetChange { path = prefab.Key };
                    bool changed = false;
                    foreach (LightRecord record in prefab)
                    {
                        Transform transform = ResolvePrefabLight(contents.transform, record);
                        Light light = transform != null ? transform.GetComponent<Light>() : null;
                        if (light == null)
                        {
                            change.warnings.Add($"Light '{record.hierarchyPath}' is no longer in the prefab.");
                            continue;
                        }
                        changed |= ApplyLight(light, record, null, lightDataType, change);
                    }
                    if (changed)
                    {
                        PrefabUtility.SaveAsPrefabAsset(contents, prefab.Key);
                        report.changedAssets += 1;
                    }
                    if (change.changes.Count > 0 || change.warnings.Count > 0)
                    {
                        report.assets.Add(change);
                    }
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(contents);
                }
            }

            var changedScenes = new HashSet<Scene>();
            foreach (LightRecord record in lights.Where(r => !r.path.EndsWith(".prefab", StringComparison.Ordinal)))
            {
                var change = new AssetChange { path = record.path };
                var light = Load(record.globalObjectId) as Light;
                if (light == null)
                {
                    change.warnings.Add($"Light {record.globalObjectId} is not loaded: open {record.path} and run Apply again.");
                    report.assets.Add(change);
                    continue;
                }
                if (!light.gameObject.scene.IsValid())
                {
                    change.warnings.Add($"Light {light.name} in {record.path} is part of an imported asset and cannot take a component; its instances are upgraded where they are placed.");
                    report.assets.Add(change);
                    continue;
                }
                UnityEngine.Object source = PrefabUtility.GetCorrespondingObjectFromSource(light);
                LightRecord sourceRecord = source != null && byId.TryGetValue(GlobalObjectId.GetGlobalObjectIdSlow(source).ToString(), out LightRecord found) ? found : null;
                if (ApplyLight(light, record, sourceRecord, lightDataType, change))
                {
                    EditorSceneManager.MarkSceneDirty(light.gameObject.scene);
                    changedScenes.Add(light.gameObject.scene);
                    report.changedAssets += 1;
                }
                if (change.changes.Count > 0 || change.warnings.Count > 0)
                {
                    report.assets.Add(change);
                }
            }
            foreach (Scene scene in changedScenes)
            {
                EditorSceneManager.SaveScene(scene);
            }
        }

        // Writes one captured light into its component; returns true when anything changed. A property that follows its
        // prefab source, whose record carries the same value, is left to inherit.
        private static bool ApplyLight(Light light, LightRecord record, LightRecord source, Type lightDataType, AssetChange change)
        {
            UnityEngine.Component data = light.GetComponent(lightDataType);
            bool added = false;
            if (data == null)
            {
                data = light.gameObject.AddComponent(lightDataType);
                added = true;
                change.changes.Add($"{light.name}: added Infinity Light Data");
            }
            var serialized = new SerializedObject(data);
            string prefix = light.name + ": ";
            SetColor(serialized, "m_Color", record.color, source != null && source.color == record.color, prefix, change);
            SetFloat(serialized, "m_ColorTemperature", record.colorTemperature, source != null && source.colorTemperature == record.colorTemperature, prefix, change);
            SetBool(serialized, "m_UseColorTemperature", record.useColorTemperature, source != null && source.useColorTemperature == record.useColorTemperature, prefix, change);
            SetFloat(serialized, "m_Intensity", record.intensity, source != null && source.intensity == record.intensity, prefix, change);
            SetInt(serialized, "m_LightUnit", record.lightUnit, source != null && source.lightUnit == record.lightUnit, prefix, change);
            SetFloat(serialized, "m_LuxAtDistance", record.luxAtDistance, source != null && source.luxAtDistance == record.luxAtDistance, prefix, change);
            SetFloat(serialized, "m_Range", record.range, source != null && source.range == record.range, prefix, change);
            SetFloat(serialized, "m_SpotAngle", record.spotAngle, source != null && source.spotAngle == record.spotAngle, prefix, change);
            SetFloat(serialized, "m_InnerSpotAngle", record.innerSpotAngle, source != null && source.innerSpotAngle == record.innerSpotAngle, prefix, change);
            SetBool(serialized, "m_CastShadows", record.castShadows, source != null && source.castShadows == record.castShadows, prefix, change);
            SetFloat(serialized, "m_ShadowStrength", record.shadowStrength, source != null && source.shadowStrength == record.shadowStrength, prefix, change);
            SetFloat(serialized, "m_ShadowBias", record.shadowBias, source != null && source.shadowBias == record.shadowBias, prefix, change);
            SetFloat(serialized, "m_ShadowNormalBias", record.shadowNormalBias, source != null && source.shadowNormalBias == record.shadowNormalBias, prefix, change);
            SetFloat(serialized, "m_ShadowNearPlane", record.shadowNearPlane, source != null && source.shadowNearPlane == record.shadowNearPlane, prefix, change);
            Texture cookie = HasAsset(record.cookie) ? LoadTexture(record.cookie) : null;
            if (HasAsset(record.cookie) && cookie == null)
            {
                change.warnings.Add($"{prefix}cookie {record.cookie.name} ({record.cookie.guid}) is missing.");
            }
            SerializedProperty cookieProperty = serialized.FindProperty("m_Cookie");
            bool sourceCookie = source != null && HasAsset(source.cookie) == HasAsset(record.cookie) && (!HasAsset(record.cookie) || source.cookie.guid == record.cookie.guid);
            if (cookieProperty.objectReferenceValue != cookie && !Inherits(cookieProperty, sourceCookie))
            {
                cookieProperty.objectReferenceValue = cookie;
                change.changes.Add($"{prefix}m_Cookie = {(cookie != null ? cookie.name : "None")}");
            }
            SerializedProperty cookieSize = serialized.FindProperty("m_CookieSize");
            if (cookieSize.vector2Value != record.cookieSize && !Inherits(cookieSize, source != null && source.cookieSize == record.cookieSize))
            {
                cookieSize.vector2Value = record.cookieSize;
                change.changes.Add($"{prefix}m_CookieSize = {record.cookieSize}");
            }
            // The native mask may hold bits above the four channels; Clamp Light Channels reports those separately.
            SetInt(serialized, "m_ShadowLayer", record.renderingLayerMask & 0x0F, source != null && source.renderingLayerMask == record.renderingLayerMask, prefix, change);
            if (!record.shapeAuthored)
            {
                WriteNativeShape(serialized.FindProperty("m_Shape"), record, prefix, change);
            }
            if (added && !record.hadData)
            {
                serialized.FindProperty("maxDrawDistance").floatValue = 0.0f;
                change.changes.Add(prefix + "maxDrawDistance = 0 (a bare light had no distance fade)");
            }
            return serialized.ApplyModifiedPropertiesWithoutUndo() || added;
        }

        private static void SetFloat(SerializedObject serialized, string name, float value, bool sourceSame, string prefix, AssetChange change)
        {
            SerializedProperty property = serialized.FindProperty(name);
            if (property.floatValue != value && !Inherits(property, sourceSame))
            {
                property.floatValue = value;
                change.changes.Add($"{prefix}{name} = {value.ToString(CultureInfo.InvariantCulture)}");
            }
        }

        private static void SetInt(SerializedObject serialized, string name, int value, bool sourceSame, string prefix, AssetChange change)
        {
            SerializedProperty property = serialized.FindProperty(name);
            if (property.intValue != value && !Inherits(property, sourceSame))
            {
                property.intValue = value;
                change.changes.Add($"{prefix}{name} = {value}");
            }
        }

        private static void SetBool(SerializedObject serialized, string name, bool value, bool sourceSame, string prefix, AssetChange change)
        {
            SerializedProperty property = serialized.FindProperty(name);
            if (property.boolValue != value && !Inherits(property, sourceSame))
            {
                property.boolValue = value;
                change.changes.Add($"{prefix}{name} = {value}");
            }
        }

        private static void SetColor(SerializedObject serialized, string name, Color value, bool sourceSame, string prefix, AssetChange change)
        {
            SerializedProperty property = serialized.FindProperty(name);
            if (property.colorValue != value && !Inherits(property, sourceSame))
            {
                property.colorValue = value;
                change.changes.Add($"{prefix}{name} = {value}");
            }
        }

        // The shape the old package derived from an unauthored light's native type and extent (LightShapeUtility.FromUnityLight
        // in the Editor), written field by field: kind 0 directional / 1 local; emitter 0 round / 1 rectangle / 2 disk;
        // distribution 0 omni / 1 hemisphere / 2 cone / 3 pyramid / 4 box.
        private static void WriteNativeShape(SerializedProperty shape, LightRecord record, string prefix, AssetChange change)
        {
            var type = (LightType)record.nativeType;
            int kind = type == LightType.Directional ? 0 : 1;
            int emitter = type == LightType.Rectangle ? 1 : type == LightType.Disc ? 2 : 0;
            int distribution = type switch
            {
                LightType.Spot => 2,
                LightType.Pyramid => 3,
                LightType.Box => 4,
                LightType.Rectangle => 1,
                LightType.Disc => 1,
                _ => 0,
            };
            float sourceRadius = type switch
            {
                LightType.Disc => Mathf.Max(0, record.areaSize.x),
                LightType.Directional or LightType.Rectangle or LightType.Box => 0.0f,
                _ => Mathf.Max(0, record.shapeRadius),
            };
            float sourceLength = type == LightType.Tube ? Mathf.Max(0, record.areaSize.x) : 0.0f;
            float sourceWidth = type == LightType.Rectangle ? Mathf.Max(0, record.areaSize.x) : 1.0f;
            float sourceHeight = type == LightType.Rectangle ? Mathf.Max(0, record.areaSize.y) : 1.0f;
            float sourceAngle = type == LightType.Directional ? Mathf.Max(0, record.shadowAngle) : 0.0f;
            float pyramidAspect = type == LightType.Pyramid && record.areaSize.x > 0 ? record.areaSize.x : 1.0f;
            Vector2 boxSize = type == LightType.Box ? new Vector2(Mathf.Max(record.areaSize.x, 1e-3f), Mathf.Max(record.areaSize.y, 1e-3f)) : Vector2.one;

            bool changed = false;
            changed |= SetShapeInt(shape, "kind", kind);
            changed |= SetShapeInt(shape, "emitter", emitter);
            changed |= SetShapeInt(shape, "distribution", distribution);
            changed |= SetShapeFloat(shape, "sourceRadius", sourceRadius);
            changed |= SetShapeFloat(shape, "sourceLength", sourceLength);
            changed |= SetShapeFloat(shape, "sourceWidth", sourceWidth);
            changed |= SetShapeFloat(shape, "sourceHeight", sourceHeight);
            changed |= SetShapeFloat(shape, "barnDoorAngle", 90.0f);
            changed |= SetShapeFloat(shape, "barnDoorLength", 0.0f);
            changed |= SetShapeFloat(shape, "sourceAngle", sourceAngle);
            changed |= SetShapeFloat(shape, "pyramidAspect", pyramidAspect);
            SerializedProperty box = shape.FindPropertyRelative("boxSize");
            if (box.vector2Value != boxSize)
            {
                box.vector2Value = boxSize;
                changed = true;
            }
            if (changed)
            {
                change.changes.Add($"{prefix}m_Shape from the native {type} light");
            }
        }

        private static bool SetShapeInt(SerializedProperty shape, string name, int value)
        {
            SerializedProperty property = shape.FindPropertyRelative(name);
            if (property.intValue == value)
            {
                return false;
            }
            property.intValue = value;
            return true;
        }

        private static bool SetShapeFloat(SerializedProperty shape, string name, float value)
        {
            SerializedProperty property = shape.FindPropertyRelative(name);
            if (property.floatValue == value)
            {
                return false;
            }
            property.floatValue = value;
            return true;
        }

        // Native Light curve properties and the component fields that own them in the new package.
        private static readonly Dictionary<string, string> s_LightCurveTargets = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "m_Color.r", "m_Color.r" }, { "m_Color.g", "m_Color.g" }, { "m_Color.b", "m_Color.b" }, { "m_Color.a", "m_Color.a" },
            { "m_Intensity", "m_Intensity" },
            { "m_Range", "m_Range" },
            { "m_SpotAngle", "m_SpotAngle" },
            { "m_InnerSpotAngle", "m_InnerSpotAngle" },
            { "m_ColorTemperature", "m_ColorTemperature" },
            { "m_UseColorTemperature", "m_UseColorTemperature" },
            { "m_LuxAtDistance", "m_LuxAtDistance" },
            { "m_Shadows.m_Strength", "m_ShadowStrength" },
            { "m_Shadows.m_Bias", "m_ShadowBias" },
            { "m_Shadows.m_NormalBias", "m_ShadowNormalBias" },
            { "m_Shadows.m_NearPlane", "m_ShadowNearPlane" },
            { "m_CookieSize2D.x", "m_CookieSize.x" }, { "m_CookieSize2D.y", "m_CookieSize.y" },
        };

        // Animation curves on a Light's mirrored fields move to the component: animating the native mirror would no longer
        // change what renders. Curves on the fields the native Light keeps (enable, indirect multiplier) stay.
        private static void ApplyLightCurves(Type lightDataType, ApplyReport report, HashSet<string> changedPaths)
        {
            foreach (string guid in AssetDatabase.FindAssets("t:AnimationClip", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var change = new AssetChange { path = path };
                bool editable = path.EndsWith(".anim", StringComparison.Ordinal);
                bool changed = false;
                foreach (AnimationClip clip in AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>())
                {
                    foreach (EditorCurveBinding binding in AnimationUtility.GetObjectReferenceCurveBindings(clip))
                    {
                        if (binding.type == typeof(Light))
                        {
                            change.warnings.Add($"{clip.name}: Light object curve {binding.path}/{binding.propertyName} (a cookie) is not moved; retarget it by hand.");
                        }
                    }
                    foreach (EditorCurveBinding binding in AnimationUtility.GetCurveBindings(clip))
                    {
                        if (binding.type != typeof(Light) || !s_LightCurveTargets.TryGetValue(binding.propertyName, out string target))
                        {
                            if (binding.type == typeof(Light) && binding.propertyName != "m_Enabled" && binding.propertyName != "m_BounceIntensity")
                            {
                                change.warnings.Add($"{clip.name}: Light curve {binding.path}/{binding.propertyName} has no component field; retarget it by hand.");
                            }
                            continue;
                        }
                        if (!editable)
                        {
                            change.warnings.Add($"{clip.name}: Light curve {binding.path}/{binding.propertyName} is in an imported clip; retarget it in the source.");
                            continue;
                        }
                        AnimationCurve curve = AnimationUtility.GetEditorCurve(clip, binding);
                        EditorCurveBinding retarget = binding;
                        retarget.type = lightDataType;
                        retarget.propertyName = target;
                        AnimationUtility.SetEditorCurve(clip, binding, null);
                        AnimationUtility.SetEditorCurve(clip, retarget, curve);
                        change.changes.Add($"{clip.name}: {binding.path}/{binding.propertyName} -> InfinityAdditionalLightData.{target}");
                        changed = true;
                    }
                    if (changed)
                    {
                        EditorUtility.SetDirty(clip);
                        AssetDatabase.SaveAssetIfDirty(clip);
                    }
                }
                if (changed)
                {
                    if (changedPaths.Add(path))
                    {
                        report.changedAssets += 1;
                    }
                }
                if (change.changes.Count > 0 || change.warnings.Count > 0)
                {
                    report.assets.Add(change);
                }
            }
        }

        // A type of the new package's runtime, by full name: the tool names no package type.
        private static Type PackageType(string typeName)
        {
            return Type.GetType(typeName + ", Unity.RenderPipelines.Infinity.Runtime")
                ?? throw new InvalidOperationException($"{typeName} is missing: run Apply on the new package.");
        }

        // ------------------------------------------------------------------------------------------------------------

        // A public static (Material) method of the new package's runtime, by full type name: the tool names no package type.
        private static MethodInfo UtilityMethod(string typeName, string methodName)
        {
            Type type = Type.GetType(typeName + ", Unity.RenderPipelines.Infinity.Runtime");
            MethodInfo method = type?.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Material) }, null);
            if (method == null)
            {
                throw new InvalidOperationException($"{typeName}.{methodName}(Material) is missing: run Apply on the new package.");
            }
            return method;
        }

        private static string ProjectRoot() => Path.GetDirectoryName(Application.dataPath);
    }
}
