using Unity.Mathematics;
using UnityEngine;

namespace InfinityTech.Rendering.Pipeline
{
    /// <summary>
    /// The material constants a ray hit reads from its instance record: the linear diffuse reflectance and the linear
    /// emission of the section's material, read by the rule the global illumination bake extracts its surfaces with
    /// (GlobalIlluminationSceneExtraction.ResolveSurface): the base color is <c>_BaseColor</c>, else <c>_Color</c>, converted
    /// from sRGB to linear, times one minus <c>_Metallic</c> clamped to [0, 1] when the material has it; the emission is
    /// <c>_EmissionColor</c> as stored (an HDR color is linear). A section without a material, or a material without either
    /// base color property, reflects mid gray (0.5); a material without <c>_EmissionColor</c> emits nothing. These are
    /// constants: textures and vertex colors are not read.
    /// </summary>
    internal readonly struct RayTracingMaterialConstants
    {
        static readonly int s_BaseColorID = Shader.PropertyToID("_BaseColor");
        static readonly int s_ColorID = Shader.PropertyToID("_Color");
        static readonly int s_MetallicID = Shader.PropertyToID("_Metallic");
        static readonly int s_EmissionColorID = Shader.PropertyToID("_EmissionColor");

        // The largest finite half float: a larger emission component is stored as this.
        const float HalfMax = 65504.0f;

        // Linear diffuse reflectance as RGBA8 UNorm: red in bits 0-7, green 8-15, blue 16-23, alpha (unused) 255 in 24-31.
        public readonly uint albedo;
        // Linear emission as IEEE half floats: red in bits 0-15 and green in bits 16-31 of emissionRG, blue in bits 0-15 of
        // emissionB, whose bits 16-31 are zero.
        public readonly uint emissionRG;
        public readonly uint emissionB;

        RayTracingMaterialConstants(uint albedo, uint emissionRG, uint emissionB)
        {
            this.albedo = albedo;
            this.emissionRG = emissionRG;
            this.emissionB = emissionB;
        }

        /// <summary>The constants of a material; null (or destroyed) is a section without a material.</summary>
        public static RayTracingMaterialConstants Resolve(Material material)
        {
            Color albedo = new Color(0.5f, 0.5f, 0.5f);
            Color emission = Color.black;
            if (material != null)
            {
                if (material.HasProperty(s_BaseColorID))
                {
                    albedo = material.GetColor(s_BaseColorID).linear;
                }
                else if (material.HasProperty(s_ColorID))
                {
                    albedo = material.GetColor(s_ColorID).linear;
                }
                if (material.HasProperty(s_MetallicID))
                {
                    albedo *= 1.0f - Mathf.Clamp01(material.GetFloat(s_MetallicID));
                }
                if (material.HasProperty(s_EmissionColorID))
                {
                    emission = material.GetColor(s_EmissionColorID);
                }
            }
            return Pack(albedo, emission);
        }

        internal static RayTracingMaterialConstants Pack(Color linearAlbedo, Color linearEmission)
        {
            uint albedo = UNorm8(linearAlbedo.r) | UNorm8(linearAlbedo.g) << 8 | UNorm8(linearAlbedo.b) << 16 | 0xFFu << 24;
            uint emissionRG = Half(linearEmission.r) | Half(linearEmission.g) << 16;
            return new RayTracingMaterialConstants(albedo, emissionRG, Half(linearEmission.b));
        }

        static uint UNorm8(float value) => (uint)math.round(math.saturate(value) * 255.0f);

        static uint Half(float value) => math.f32tof16(math.clamp(value, -HalfMax, HalfMax));
    }
}
