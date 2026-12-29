using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.MaterialPipeline
{
    /// <summary>
    /// The constant surface of a material, read one way by everything that needs a material's color without rendering it
    /// (the global illumination bake's surfaces, the ray tracing instance records): the diffuse reflectance is <c>_BaseColor</c>,
    /// else <c>_Color</c>, from sRGB to linear, times one minus <c>_Metallic</c> clamped to [0, 1] when the material has it;
    /// the emission is <c>_EmissionColor</c> as stored (an HDR color is linear). No material, or a material without either base
    /// color property, reflects mid gray (0.5); a material without <c>_EmissionColor</c> emits nothing. Textures and vertex
    /// colors are not read. A material draws both sides when <c>_CullMode</c>, else <c>_Cull</c>, is Off.
    /// </summary>
    internal static class MaterialSurfaceConstants
    {
        private static readonly int s_BaseColorID = Shader.PropertyToID("_BaseColor");
        private static readonly int s_ColorID = Shader.PropertyToID("_Color");
        private static readonly int s_MetallicID = Shader.PropertyToID("_Metallic");
        private static readonly int s_EmissionColorID = Shader.PropertyToID("_EmissionColor");
        private static readonly int s_CullModeID = Shader.PropertyToID("_CullMode");
        private static readonly int s_CullID = Shader.PropertyToID("_Cull");

        public static void Resolve(Material material, out Color linearAlbedo, out Color linearEmission)
        {
            linearAlbedo = new Color(0.5f, 0.5f, 0.5f);
            linearEmission = Color.black;
            if (material == null)
            {
                return;
            }
            if (material.HasProperty(s_BaseColorID))
            {
                linearAlbedo = material.GetColor(s_BaseColorID).linear;
            }
            else if (material.HasProperty(s_ColorID))
            {
                linearAlbedo = material.GetColor(s_ColorID).linear;
            }
            if (material.HasProperty(s_MetallicID))
            {
                linearAlbedo *= 1.0f - Mathf.Clamp01(material.GetFloat(s_MetallicID));
            }
            if (material.HasProperty(s_EmissionColorID))
            {
                linearEmission = material.GetColor(s_EmissionColorID);
            }
        }

        // Both faces of the material's surfaces draw. No material, or one without a cull property, draws front faces only.
        public static bool IsTwoSided(Material material)
        {
            if (material == null)
            {
                return false;
            }
            int cullID = material.HasProperty(s_CullModeID) ? s_CullModeID : s_CullID;
            return material.HasProperty(cullID) && material.GetFloat(cullID) == (float)CullMode.Off;
        }
    }
}
