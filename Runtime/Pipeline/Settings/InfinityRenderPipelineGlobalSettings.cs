using System;
using System.Collections.Generic;
using System.ComponentModel;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.Rendering;
#endif

namespace InfinityTech.Rendering.Pipeline
{
#if UNITY_EDITOR
    // CoreRP 17.6 Create() rewrites any non-Assets path to Assets/<path>.
    // GraphicsSettings stores an AssetDatabase GUID, so this cannot live in ProjectSettings/.
    [FilePath("Assets/InfinityRenderPipelineGlobalSettings.asset", FilePathAttribute.Location.ProjectFolder)]
#endif
    [SupportedOnRenderPipeline(typeof(InfinityRenderPipelineAsset))]
    [DisplayName("Infinity RP")]
    [HelpURL(InfinityTech.Core.InfinityDocumentation.BaseUrl + "global-settings.md")]
    public sealed class InfinityRenderPipelineGlobalSettings : RenderPipelineGlobalSettings<InfinityRenderPipelineGlobalSettings, InfinityRenderPipeline>
    {
        public const string PackagePath = InfinityRenderPipelineRuntimeShaders.PackagePath;

        [SerializeField]
        private RenderPipelineGraphicsSettingsContainer m_Settings = new();

        protected override List<IRenderPipelineGraphicsSettings> settingsList => m_Settings.settingsList;

        public static InfinityRenderPipelineGlobalSettings Require()
        {
            var settings = GraphicsSettings.GetSettingsForRenderPipeline<InfinityRenderPipeline>() as InfinityRenderPipelineGlobalSettings;
            if (settings == null)
                throw new InvalidOperationException("InfinityRP: GlobalSettings is missing. Create or assign it explicitly in Graphics Settings.");
            RequireContainer<InfinityRenderPipelineRuntimeShaders>(settings);
            RequireContainer<InfinityRenderPipelineRuntimeTextures>(settings);
            RequireContainer<InfinityRenderPipelineRuntimeMaterials>(settings);
            RequireContainer<InfinityDefaultVolumeProfileSettings>(settings);
            return settings;
        }

        private static T RequireContainer<T>(InfinityRenderPipelineGlobalSettings settings)
            where T : class, IRenderPipelineGraphicsSettings
        {
            if (!settings.TryGet(typeof(T), out IRenderPipelineGraphicsSettings value) || value is not T typed)
                throw new InvalidOperationException($"InfinityRP: GlobalSettings is missing {typeof(T).Name}. Loading will not repair or save the asset.");
            return typed;
        }

        public static VolumeProfile ResolveDefaultVolumeProfile()
        {
            if (GraphicsSettings.TryGetRenderPipelineSettings(out InfinityDefaultVolumeProfileSettings profileSettings) &&
                profileSettings != null &&
                profileSettings.volumeProfile != null)
            {
                return profileSettings.volumeProfile;
            }

            throw new InvalidOperationException("InfinityRP: default Volume profile is required on GlobalSettings.");
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (GraphicsSettings.GetSettingsForRenderPipeline<InfinityRenderPipeline>() == this &&
                GraphicsSettings.currentRenderPipeline is InfinityRenderPipelineAsset asset)
                asset.RequestEditorRecreation();
        }

        // Explicit Editor action (Wizard fix). Unity does not add a container type introduced after the asset was created,
        // and loading never repairs the asset. Marks the asset dirty; the user saves it.
        internal bool AddMissingCaptureShaders()
        {
            if (TryGet(typeof(InfinityRenderPipelineCaptureShaders), out _))
                return false;
            var capture = new InfinityRenderPipelineCaptureShaders
            {
                captureTextureShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(PackagePath + "/" + InfinityRenderPipelineCaptureShaders.CaptureTexturePath),
                captureDepthShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(PackagePath + "/" + InfinityRenderPipelineCaptureShaders.CaptureDepthPath),
            };
            if (capture.captureTextureShader == null || capture.captureDepthShader == null)
                throw new InvalidOperationException("InfinityRP: the package capture shaders are missing; reimport the package.");
            Undo.RecordObject(this, "Add Infinity Capture Shaders");
            m_Settings.settingsList.Add(capture);
            // Rebuild the type lookup that TryGet reads, as deserialization would.
            if (this is ISerializationCallbackReceiver receiver)
                receiver.OnAfterDeserialize();
            EditorUtility.SetDirty(this);
            return true;
        }

        internal bool AddMissingRayTracingShaders()
        {
            if (TryGet(typeof(InfinityRenderPipelineRayTracingShaders), out _))
                return false;
            string assetPath = PackagePath + "/" + InfinityRenderPipelineRayTracingShaders.VisibilityRTAOPath;
            var rtShaders = new InfinityRenderPipelineRayTracingShaders
            {
                visibilityRTAOComputeShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(assetPath),
                visibilityRTAORayTracingShader = AssetDatabase.LoadAssetAtPath<RayTracingShader>(assetPath),
            };
            if (rtShaders.visibilityRTAOComputeShader == null && rtShaders.visibilityRTAORayTracingShader == null)
                throw new InvalidOperationException("InfinityRP: the package ray tracing shaders are missing; reimport the package.");
            Undo.RecordObject(this, "Add Infinity Ray Tracing Shaders");
            m_Settings.settingsList.Add(rtShaders);
            if (this is ISerializationCallbackReceiver receiver)
                receiver.OnAfterDeserialize();
            EditorUtility.SetDirty(this);
            return true;
        }

        internal bool HasMissingResourcePaths()
        {
            foreach ((IRenderPipelineGraphicsSettings _, System.Reflection.FieldInfo _, ResourcePathAttribute _) in EnumerateMissingResourceFields())
                return true;
            return false;
        }

        internal bool ReloadMissingResourcePaths()
        {
            if (!HasMissingResourcePaths())
                return false;
            Undo.RecordObject(this, "Reload Infinity Global Settings Resources");
            foreach ((IRenderPipelineGraphicsSettings setting, System.Reflection.FieldInfo field, ResourcePathAttribute attr) in EnumerateMissingResourceFields())
            {
                string fullPath = PackagePath + "/" + attr.paths[0];
                UnityEngine.Object loaded = AssetDatabase.LoadAssetAtPath(fullPath, field.FieldType);
                if (loaded == null)
                    throw new InvalidOperationException($"InfinityRP: missing package resource '{fullPath}' for {setting.GetType().Name}.{field.Name}; reimport the package.");
                field.SetValue(setting, loaded);
            }
            EditorUtility.SetDirty(this);
            return true;
        }

        private IEnumerable<(IRenderPipelineGraphicsSettings setting, System.Reflection.FieldInfo field, ResourcePathAttribute attr)> EnumerateMissingResourceFields()
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            foreach (IRenderPipelineGraphicsSettings setting in m_Settings.settingsList)
            {
                if (setting == null)
                    continue;
                foreach (System.Reflection.FieldInfo field in setting.GetType().GetFields(flags))
                {
                    if (!typeof(UnityEngine.Object).IsAssignableFrom(field.FieldType))
                        continue;
                    var attr = (ResourcePathAttribute)Attribute.GetCustomAttribute(field, typeof(ResourcePathAttribute));
                    if (attr?.paths == null || attr.paths.Length != 1)
                        continue;
                    if ((field.GetValue(setting) as UnityEngine.Object) == null)
                        yield return (setting, field, attr);
                }
            }
        }

        public override void Initialize(RenderPipelineGlobalSettings source = null)
        {
            // Unity calls Initialize from its explicit asset creation flow, after populating resources.
            // Do not mutate a copied profile or silently repair an existing settings asset.
            if (source != null)
                return;
            if (TryGet(typeof(InfinityDefaultVolumeProfileSettings), out IRenderPipelineGraphicsSettings value) &&
                value is InfinityDefaultVolumeProfileSettings profileSettings && profileSettings.volumeProfile == null)
            {
                var packaged = AssetDatabase.LoadAssetAtPath<VolumeProfile>(DefaultVolumeProfileFactory.AssetPath);
                if (packaged == null || !DefaultVolumeProfileFactory.HasRequiredDefaultComponents(packaged))
                    throw new InvalidOperationException("InfinityRP: packaged default Volume profile is missing or incomplete.");
                profileSettings.volumeProfile = packaged;
            }
        }
#endif
    }
}
