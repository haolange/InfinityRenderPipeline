using System.Collections.Generic;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.Pipeline;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.Editor
{
    /// <summary>
    /// Material upgraders to InfinityPipeline/Surface and InfinityPipeline/Unlit, registered with CoreRP's MaterialUpgrader
    /// registry (so Edit/Rendering/Materials/Convert ... to Current SRP uses them) and listed by the Material Conversion
    /// Wizard. Surface is metallic / roughness: smoothness becomes 1 - roughness; base, normal, occlusion and emission maps
    /// keep their slot and the base map's scale and offset; alpha clipping becomes the Alpha Clip option. Packed maps whose
    /// channels differ from Surface's mask map (metallic-gloss, HDRP mask) and detail, height and parallax maps are dropped
    /// (the wizard reports them). The texture keywords follow the assigned maps (MaterialKeywordUtility).
    /// </summary>
    [SupportedOnRenderPipeline(typeof(InfinityRenderPipelineAsset))]
    internal sealed class InfinityMaterialUpgradersProvider : IMaterialUpgradersProvider
    {
        public IEnumerable<MaterialUpgrader> GetUpgraders() => InfinityMaterialUpgraders.All;
    }

    internal static class InfinityMaterialUpgraders
    {
        public const string SurfaceShader = "InfinityPipeline/Surface";
        public const string UnlitShader = "InfinityPipeline/Unlit";

        private static List<MaterialUpgrader> s_All;

        public static List<MaterialUpgrader> All => s_All ??= Create();

        private static List<MaterialUpgrader> Create()
        {
            return new List<MaterialUpgrader>
            {
                new InfinitySurfaceUpgrader(InfinitySurfaceUpgrader.ESource.BuiltinStandard, "Standard"),
                new InfinitySurfaceUpgrader(InfinitySurfaceUpgrader.ESource.BuiltinSpecular, "Standard (Specular setup)"),
                new InfinitySurfaceUpgrader(InfinitySurfaceUpgrader.ESource.BuiltinLegacy, "Legacy Shaders/Diffuse"),
                new InfinitySurfaceUpgrader(InfinitySurfaceUpgrader.ESource.BuiltinLegacy, "Legacy Shaders/Bumped Diffuse"),
                new InfinitySurfaceUpgrader(InfinitySurfaceUpgrader.ESource.BuiltinLegacy, "Legacy Shaders/Specular"),
                new InfinitySurfaceUpgrader(InfinitySurfaceUpgrader.ESource.BuiltinLegacy, "Legacy Shaders/Bumped Specular"),
                new InfinitySurfaceUpgrader(InfinitySurfaceUpgrader.ESource.UniversalLit, "Universal Render Pipeline/Lit"),
                new InfinitySurfaceUpgrader(InfinitySurfaceUpgrader.ESource.UniversalLit, "Universal Render Pipeline/Complex Lit"),
                new InfinitySurfaceUpgrader(InfinitySurfaceUpgrader.ESource.UniversalSimpleLit, "Universal Render Pipeline/Simple Lit"),
                new InfinitySurfaceUpgrader(InfinitySurfaceUpgrader.ESource.HighDefinitionLit, "HDRP/Lit"),
                new InfinitySurfaceUpgrader(InfinitySurfaceUpgrader.ESource.HighDefinitionLit, "HDRP/LitTessellation"),
                new InfinityUnlitUpgrader("Unlit/Texture", "_MainTex", "_Color"),
                new InfinityUnlitUpgrader("Unlit/Color", "_MainTex", "_Color"),
                new InfinityUnlitUpgrader("Unlit/Transparent", "_MainTex", "_Color"),
                new InfinityUnlitUpgrader("Unlit/Transparent Cutout", "_MainTex", "_Color"),
                new InfinityUnlitUpgrader("Universal Render Pipeline/Unlit", "_BaseMap", "_BaseColor"),
                new InfinityUnlitUpgrader("HDRP/Unlit", "_UnlitColorMap", "_UnlitColor"),
            };
        }

        public static MaterialUpgrader Find(Material material)
        {
            if (material == null || material.shader == null)
            {
                return null;
            }
            string name = material.shader.name;
            foreach (MaterialUpgrader upgrader in All)
            {
                if (upgrader.OldShaderPath == name)
                {
                    return upgrader;
                }
            }
            return null;
        }

        // Inputs of the source material Surface cannot represent (reported by the wizard, not converted).
        public static List<string> DroppedInputs(Material material)
        {
            var dropped = new List<string>();
            string[] maps =
            {
                "_MetallicGlossMap", "_SpecGlossMap", "_ParallaxMap", "_DetailAlbedoMap", "_DetailNormalMap",
                "_DetailMask", "_MaskMap", "_HeightMap", "_DetailMap", "_CoatMaskMap"
            };
            foreach (string map in maps)
            {
                if (material.HasTexture(map) && material.GetTexture(map) != null)
                {
                    dropped.Add(map);
                }
            }
            return dropped;
        }

        // Cutout sources: Built-in _Mode 1, URP _AlphaClip, HDRP _AlphaCutoffEnable, or the keyword itself.
        internal static bool IsAlphaClipped(Material material)
        {
            return (material.HasProperty("_Mode") && Mathf.Approximately(material.GetFloat("_Mode"), 1.0f))
                || (material.HasProperty("_AlphaClip") && material.GetFloat("_AlphaClip") > 0.5f)
                || (material.HasProperty("_AlphaCutoffEnable") && material.GetFloat("_AlphaCutoffEnable") > 0.5f)
                || material.IsKeywordEnabled("_ALPHATEST_ON");
        }

        // Transparent sources draw as translucent stage T0 (lit, before the refraction pyramid); opaque ones stay deferred.
        internal static bool IsTransparent(Material material)
        {
            if (material.HasProperty("_Surface") && material.GetFloat("_Surface") > 0.5f)
            {
                return true;
                // URP
            }
            if (material.HasProperty("_SurfaceType") && material.GetFloat("_SurfaceType") > 0.5f)
            {
                return true;
                // HDRP
            }
            if (material.HasProperty("_Mode") && material.GetFloat("_Mode") >= 2.0f)
            {
                return true;
                // Built-in Fade / Transparent
            }
            return material.renderQueue >= (int)RenderQueue.Transparent;
        }
    }

    internal sealed class InfinitySurfaceUpgrader : MaterialUpgrader
    {
        public enum ESource
        {
            BuiltinStandard,
            BuiltinSpecular,
            BuiltinLegacy,
            UniversalLit,
            UniversalSimpleLit,
            HighDefinitionLit,
        }

        private readonly ESource m_Source;

        public InfinitySurfaceUpgrader(ESource source, string oldShader)
        {
            m_Source = source;
            RenameShader(oldShader, InfinityMaterialUpgraders.SurfaceShader, Finalize);
            switch (source)
            {
                case ESource.BuiltinStandard:
                case ESource.BuiltinSpecular:
                case ESource.BuiltinLegacy:
                    RenameTexture("_MainTex", "_BaseMap");
                    RenameColor("_Color", "_BaseColor");
                    RenameTexture("_BumpMap", "_NormalMap");
                    RenameFloat("_BumpScale", "_NormalScale");
                    RenameFloat("_Cutoff", "_AlphaCutoff");
                    break;
                case ESource.UniversalLit:
                case ESource.UniversalSimpleLit:
                    RenameTexture("_BumpMap", "_NormalMap");
                    RenameFloat("_BumpScale", "_NormalScale");
                    RenameFloat("_Cutoff", "_AlphaCutoff");
                    break;
                case ESource.HighDefinitionLit:
                    RenameTexture("_BaseColorMap", "_BaseMap");
                    RenameTexture("_EmissiveColorMap", "_EmissionMap");
                    RenameColor("_EmissiveColor", "_EmissionColor");
                    break;
            }
        }

        public override void Convert(Material source, Material destination)
        {
            base.Convert(source, destination);
            destination.SetFloat("_Roughness", 1.0f - Smoothness(source));
            if (m_Source == ESource.BuiltinSpecular || m_Source == ESource.BuiltinLegacy || m_Source == ESource.UniversalSimpleLit)
            {
                // Specular color workflow: dielectric, with the specular level from the F0 luminance (0.5 = 4%).
                destination.SetFloat("_Metallic", 0.0f);
                Color specular = source.HasProperty("_SpecColor") ? source.GetColor("_SpecColor") : new Color(0.2f, 0.2f, 0.2f);
                destination.SetFloat("_SpecularLevel", Mathf.Clamp01(specular.grayscale / 0.08f));
            }
            else
            {
                destination.SetFloat("_SpecularLevel", 0.5f);
            }

            // The upgrader keeps same-named properties of the source; an HDRP mask map (A smoothness, B detail mask) has
            // another layout than Surface's (A roughness), so it is dropped like the wizard reports.
            if (m_Source == ESource.HighDefinitionLit)
            {
                destination.SetTexture("_MaskMap", null);
            }

            bool emissive = m_Source == ESource.HighDefinitionLit || source.IsKeywordEnabled("_EMISSION");
            if (!emissive)
            {
                destination.SetColor("_EmissionColor", Color.black);
                destination.SetTexture("_EmissionMap", null);
            }

            destination.SetFloat("_SurfaceRoute", 0.0f);
            destination.SetFloat("_TranslucentStage", InfinityMaterialUpgraders.IsTransparent(source) ? 1.0f : 0.0f);
            destination.SetKeyword(new LocalKeyword(destination.shader, "_ALPHATEST_ON"), InfinityMaterialUpgraders.IsAlphaClipped(source));
        }

        private float Smoothness(Material source)
        {
            switch (m_Source)
            {
                case ESource.BuiltinStandard:
                case ESource.BuiltinSpecular:
                    return source.HasProperty("_Glossiness") ? source.GetFloat("_Glossiness") : 0.5f;
                case ESource.BuiltinLegacy:
                    return source.HasProperty("_Shininess") ? Mathf.Clamp01(source.GetFloat("_Shininess")) : 0.3f;
                default:
                    return source.HasProperty("_Smoothness") ? source.GetFloat("_Smoothness") : 0.5f;
            }
        }

        // Runs on the upgraded material: the texture keywords and the route pass state.
        private static void Finalize(Material material)
        {
            material.renderQueue = -1;
            MaterialKeywordUtility.ApplyTextureKeywords(material);
            MaterialRouteUtility.ApplyPassState(material);
        }
    }

    internal sealed class InfinityUnlitUpgrader : MaterialUpgrader
    {
        public InfinityUnlitUpgrader(string oldShader, string baseMap, string baseColor)
        {
            RenameShader(oldShader, InfinityMaterialUpgraders.UnlitShader);
            if (baseMap != "_BaseMap")
            {
                RenameTexture(baseMap, "_BaseMap");
            }
            if (baseColor != "_BaseColor")
            {
                RenameColor(baseColor, "_BaseColor");
            }
        }
    }
}
