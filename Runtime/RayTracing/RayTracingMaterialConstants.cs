using Unity.Mathematics;
using UnityEngine;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.Pipeline
{
    /// <summary>
    /// The material constants a ray hit reads from its instance record: the linear diffuse reflectance, the linear emission
    /// and whether the section's material draws both sides (MaterialSurfaceConstants, the rules the global illumination bake
    /// reads too), packed.
    /// </summary>
    internal readonly struct RayTracingMaterialConstants
    {
        // The largest finite half float: a larger emission component is stored as this.
        private const float HalfMax = 65504.0f;

        // Linear diffuse reflectance as RGBA8 UNorm: red in bits 0-7, green 8-15, blue 16-23, alpha (unused) 255 in 24-31.
        public readonly uint albedo;
        // Linear emission as IEEE half floats: red in bits 0-15 and green in bits 16-31 of emissionRG, blue in bits 0-15 of
        // emissionB, whose bits 16-31 are zero.
        public readonly uint emissionRG;
        public readonly uint emissionB;
        public readonly bool twoSided;

        private RayTracingMaterialConstants(uint albedo, uint emissionRG, uint emissionB, bool twoSided)
        {
            this.albedo = albedo;
            this.emissionRG = emissionRG;
            this.emissionB = emissionB;
            this.twoSided = twoSided;
        }

        /// <summary>The constants of a material; null (or destroyed) is a section without a material.</summary>
        public static RayTracingMaterialConstants Resolve(Material material)
        {
            MaterialSurfaceConstants.Resolve(material, out Color albedo, out Color emission);
            return Pack(albedo, emission, MaterialSurfaceConstants.IsTwoSided(material));
        }

        internal static RayTracingMaterialConstants Pack(Color linearAlbedo, Color linearEmission, bool twoSided)
        {
            uint albedo = UNorm8(linearAlbedo.r) | UNorm8(linearAlbedo.g) << 8 | UNorm8(linearAlbedo.b) << 16 | 0xFFu << 24;
            uint emissionRG = Half(linearEmission.r) | Half(linearEmission.g) << 16;
            return new RayTracingMaterialConstants(albedo, emissionRG, Half(linearEmission.b), twoSided);
        }

        private static uint UNorm8(float value) => (uint)math.round(math.saturate(value) * 255.0f);

        private static uint Half(float value) => math.f32tof16(math.clamp(value, -HalfMax, HalfMax));
    }
}
