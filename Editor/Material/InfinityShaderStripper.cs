using System;
using System.Collections.Generic;
using InfinityTech.Rendering.Pipeline;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Editor.Build
{
    public sealed class InfinityBuildPreprocessor : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;
        public void OnPreprocessBuild(BuildReport report)
        {
            if (!InfinityShaderStripper.IsInfinityActive)
            {
                return;
            }
            ValidateResources();
            ValidatePipelineConfigurations();
            InfinityShaderStripper.ResetCounts();
            InfinityComputeShaderStripper.ResetCounts();
        }

        private static void ValidatePipelineConfigurations()
        {
            var assets = InfinityShaderStripper.CollectInfinityAssets();
            foreach (InfinityRenderPipelineAsset asset in assets)
            {
                InfinityRenderPipelineAsset.Settings settings = asset.ResolveSettings();
                if (settings.config.hasBlockingConflict)
                {
                    throw new BuildFailedException($"InfinityRP: '{asset.name}' has an unresolved configuration conflict: {settings.config.blockingConflict} Fix the asset inspector warning before building.");
                }
            }
        }

        public static void ValidateResources()
        {
            // This is also callable from Editor validation without starting a build. The asset builds InfinityRenderPipeline.
            var resources = new InfinityRenderPipelineResources(InfinityRenderPipeline.s_Capabilities.requiredProducers);
            ValidateContainer(resources.shaders);
            ValidateContainer(resources.textures);
            ValidateContainer(resources.materials);
        }

        private static void ValidateContainer(IRenderPipelineResources resources)
        {
            foreach (var field in resources.GetType().GetFields())
            {
                if (!typeof(UnityEngine.Object).IsAssignableFrom(field.FieldType))
                {
                    continue;
                }
                if ((UnityEngine.Object)field.GetValue(resources) == null)
                    throw new BuildFailedException($"InfinityRP: missing resource {resources.GetType().Name}.{field.Name}. Assign the GlobalSettings resource before building.");
            }
        }
    }

    public sealed class InfinityBuildPostprocessor : IPostprocessBuildWithReport
    {
        public int callbackOrder => 0;
        public void OnPostprocessBuild(BuildReport report)
        {
            if (!InfinityShaderStripper.IsInfinityActive)
            {
                return;
            }
            Debug.Log($"InfinityRP shader stripping: kept {InfinityShaderStripper.Kept}, stripped foreign-pipeline {InfinityShaderStripper.StrippedForeignTag}, " +
                $"stripped unused LightMode {InfinityShaderStripper.StrippedLightMode}; compute variants kept {InfinityComputeShaderStripper.Kept}.");
        }
    }

    public sealed class InfinityShaderStripper : IPreprocessShaders
    {
        private static readonly ShaderTagId s_RenderPipelineTag = new ShaderTagId("RenderPipeline");
        private static readonly ShaderTagId s_LightModeTag = new ShaderTagId("LightMode");
        private static readonly ShaderTagId s_InfinityPipelineTag = new ShaderTagId("InfinityRenderPipeline");
        // LightModes the pipeline actually draws. An empty LightMode is SRPDefaultUnlit. ShadowCaster, MotionVectors
        // and Meta are Unity-recognized passes drawn by shadow/motion RendererLists or the lightmapper.
        private static readonly HashSet<ShaderTagId> s_UsedLightModes = new HashSet<ShaderTagId>
        {
            ShaderTagId.none, new ShaderTagId("SRPDefaultUnlit"), new ShaderTagId("ShadowCaster"), new ShaderTagId("MotionVectors"), new ShaderTagId("Meta"),
            InfinityPassIDs.RasterDepthPass, InfinityPassIDs.RasterDBufferPass, InfinityPassIDs.RasterDirectDecalPass,
            InfinityPassIDs.RasterDirectDecalReplaceAPass, InfinityPassIDs.RasterDirectDecalReplaceBPass,
            InfinityPassIDs.RasterGBufferPass, InfinityPassIDs.RasterShadowPass,
            InfinityPassIDs.RasterEmissivePass, InfinityPassIDs.RasterForwardPass, InfinityPassIDs.RasterReflectionPass,
            InfinityPassIDs.RasterTranslucentDepthPass, InfinityPassIDs.RasterTranslucentT0Pass,
            InfinityPassIDs.RasterTranslucentT1Pass, InfinityPassIDs.RasterTranslucentT2Pass,
        };
        private static int s_Kept;
        private static int s_StrippedForeignTag;
        private static int s_StrippedLightMode;
        private static int s_StrippedProbeVolume;
        public int callbackOrder => 0;
        public static bool IsInfinityActive => GraphicsSettings.currentRenderPipeline is InfinityRenderPipelineAsset;
        public static int Kept => s_Kept;
        public static int StrippedForeignTag => s_StrippedForeignTag;
        public static int StrippedLightMode => s_StrippedLightMode;

        public static int StrippedProbeVolume => s_StrippedProbeVolume;

        public static void ResetCounts()
        {
            s_Kept = 0;
            s_StrippedForeignTag = 0;
            s_StrippedLightMode = 0;
            s_StrippedProbeVolume = 0;
        }

        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
        {
            if (!IsInfinityActive || data == null || data.Count == 0)
            {
                return;
            }
            if (shader == null)
            {
                throw new ArgumentNullException(nameof(shader));
            }
            // URP/HDRP package shaders carry their own RenderPipeline tag and are removed here.
            if (!HasCompatibleSubShader(shader))
            {
                s_StrippedForeignTag += data.Count;
                data.Clear();
                return;
            }

            // Inside an Infinity-tagged SubShader, a pass whose LightMode the pipeline never draws (for example a
            // Built-in ForwardBase/ForwardAdd pass) is dead weight. Untagged SubShaders (system blits, UI, terrain
            // details, material previews) keep every pass.
            if (IsUnusedInfinityPass(shader, snippet))
            {
                s_StrippedLightMode += data.Count;
                data.Clear();
                return;
            }

            StripUnusedProbeVolumeVariants(shader, data);
            s_Kept += data.Count;
        }

        // PROBE_VOLUMES_L1 / L2 variants exist for Adaptive Probe Volumes and GLOBAL_ILLUMINATION_L1 for the pipeline's light
        // field; a build keeps one only when an Infinity asset of the build (Graphics default or any Quality level) uses that
        // light probe system (with that band for Adaptive Probe Volumes).
        private static void StripUnusedProbeVolumeVariants(Shader shader, IList<ShaderCompilerData> data)
        {
            bool hasL1 = shader.keywordSpace.FindKeyword("PROBE_VOLUMES_L1").isValid;
            bool hasL2 = shader.keywordSpace.FindKeyword("PROBE_VOLUMES_L2").isValid;
            bool hasField = shader.keywordSpace.FindKeyword("GLOBAL_ILLUMINATION_L1").isValid;
            // System and unlit shaders without these declarations have no light field variants to strip.
            if (!hasL1 && !hasL2 && !hasField)
            {
                return;
            }
            UsedProbeVolumeBands(out bool l1, out bool l2);
            bool field = UsesGlobalIllumination();
            // These multi_compile keywords are global, matching ProbeVolumeIntegration's and GlobalIlluminationInputs' bindings.
            var keywordL1 = new ShaderKeyword("PROBE_VOLUMES_L1");
            var keywordL2 = new ShaderKeyword("PROBE_VOLUMES_L2");
            var keywordField = new ShaderKeyword("GLOBAL_ILLUMINATION_L1");
            for (int i = data.Count - 1; i >= 0; --i)
            {
                ShaderKeywordSet keywords = data[i].shaderKeywordSet;
                if ((hasL1 && !l1 && keywords.IsEnabled(keywordL1)) || (hasL2 && !l2 && keywords.IsEnabled(keywordL2))
                    || (hasField && !field && keywords.IsEnabled(keywordField)))
                {
                    data.RemoveAt(i);
                    s_StrippedProbeVolume++;
                }
            }
        }

        private static bool UsesGlobalIllumination()
        {
            foreach (InfinityRenderPipelineAsset asset in CollectInfinityAssets())
            {
                if (asset.supportGlobalIllumination)
                {
                    return true;
                }
            }
            return false;
        }

        internal static List<InfinityRenderPipelineAsset> CollectInfinityAssets()
        {
            var assets = new List<InfinityRenderPipelineAsset>();
            if (GraphicsSettings.defaultRenderPipeline is InfinityRenderPipelineAsset defaultAsset)
            {
                assets.Add(defaultAsset);
            }
            for (int level = 0; level < QualitySettings.count; ++level)
            {
                if (QualitySettings.GetRenderPipelineAssetAt(level) is InfinityRenderPipelineAsset qualityAsset)
                {
                    assets.Add(qualityAsset);
                }
            }
            return assets;
        }

        internal static void UsedProbeVolumeBands(out bool l1, out bool l2)
        {
            l1 = false;
            l2 = false;
            var assets = CollectInfinityAssets();
            foreach (InfinityRenderPipelineAsset asset in assets)
            {
                if (!asset.supportProbeVolume)
                {
                    continue;
                }
                if (asset.maxSHBands == ProbeVolumeSHBands.SphericalHarmonicsL2)
                {
                    l2 = true;
                }
                else
                {
                    l1 = true;
                }
            }
        }

        internal static bool IsUnusedInfinityPass(Shader shader, in ShaderSnippetData snippet)
        {
            int subshader = (int)snippet.pass.SubshaderIndex;
            if (subshader < 0 || subshader >= shader.subshaderCount)
            {
                return false;
            }
            if (shader.FindSubshaderTagValue(subshader, s_RenderPipelineTag) != s_InfinityPipelineTag)
            {
                return false;
            }
            ShaderTagId lightMode = shader.FindPassTagValue(subshader, (int)snippet.pass.PassIndex, s_LightModeTag);
            // Global illumination's material capture is drawn only when an asset of the build selects it.
            if (lightMode == InfinityPassIDs.RasterSurfelCapturePass)
            {
                return !UsesGlobalIllumination();
            }
            return !s_UsedLightModes.Contains(lightMode);
        }

        internal static bool HasCompatibleSubShader(Shader shader)
        {
            for (int index = 0; index < shader.subshaderCount; index++)
            {
                ShaderTagId tag = shader.FindSubshaderTagValue(index, s_RenderPipelineTag);
                if (tag == ShaderTagId.none || tag == s_InfinityPipelineTag)
                {
                    return true;
                }
            }
            return false;
        }
    }

    public sealed class InfinityComputeShaderStripper : IPreprocessComputeShaders
    {
        private static int s_Kept;
        public int callbackOrder => 0;
        public static int Kept => s_Kept;
        public static void ResetCounts()
        {
            s_Kept = 0;
        }
        public void OnProcessComputeShader(ComputeShader shader, string kernelName, IList<ShaderCompilerData> data)
        {
            if (!InfinityShaderStripper.IsInfinityActive || data == null || data.Count == 0)
            {
                return;
            }
            if (shader == null)
            {
                throw new ArgumentNullException(nameof(shader));
            }
            // Compute shaders have no RenderPipeline/LightMode contract. Preserve kernels
            // selected by Unity's dependency collection, including CoreRP UnifiedRayTracing.
            s_Kept += data.Count;
        }
    }
}
