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
    //                          deleted package asset, and every raster reflection volume and clustered decal of the open
    //                          scenes and the prefab assets into <project>/intermediate/infinity-asset-upgrade/<run>/manifest.json.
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
            Debug.Log($"Infinity asset upgrade: captured {manifest.materials.Count} material(s), {manifest.references.Count} reference(s), {manifest.volumes.Count} raster reflection volume(s) and {manifest.clusteredDecals.Count} clustered decal(s) into {manifestPath}.");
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
                throw new InvalidOperationException("Open these scenes (additively is enough) and run Capture again; they hold raster reflection volumes, clustered decals or instances of prefabs with a volume or decal, or cannot be read as text: "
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
                }
            }
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (prefab != null)
                {
                    CaptureComponents(prefab, path, manifest);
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
                if (!text.StartsWith("%YAML", StringComparison.Ordinal) || volumes || clusteredDecals || prefabInstances)
                {
                    result.Add(path);
                }
            }
            return result;
        }

        // Prefab assets that hold a volume or a decal, nested and variant prefabs included (their components list the
        // inherited ones). Any decal counts: an instance may override its execution mode to clustered.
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

        private static bool HasAsset(AssetReference reference) => reference != null && !string.IsNullOrEmpty(reference.guid);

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
