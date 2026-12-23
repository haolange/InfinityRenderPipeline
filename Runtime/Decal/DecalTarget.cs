using System;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.Decal
{
    public enum EDecalTarget
    {
        DBuffer = 0,
        GBuffer = 1,
    }

    // The material property _DecalTarget is the authority for which decal pass draws; _DecalReplaceNormal adds the
    // GBuffer clip-replace of the channels the affect choices name. Clustered decals are not a pass: DecalContext reads
    // their material's look.
    public static class DecalTargetUtility
    {
        public const string DBufferPass = "RasterDBufferPass";
        public const string GBufferPass = "RasterDirectDecalPass";
        public const string ReplaceAPass = "RasterDirectDecalReplaceAPass";
        public const string ReplaceBPass = "RasterDirectDecalReplaceBPass";

        public static void ApplyPassState(Material material)
        {
            bool gBuffer = Read(material) == EDecalTarget.GBuffer;
            bool replace = gBuffer && ClipReplaces(material);
            ReplaceMasks(material, out int maskA, out int maskB);
            if (material.HasProperty(DecalMaterialShaderIDs.DecalReplaceMaskA) && material.HasProperty(DecalMaterialShaderIDs.DecalReplaceMaskB))
            {
                if (material.GetFloat(DecalMaterialShaderIDs.DecalReplaceMaskA) != maskA)
                {
                    material.SetFloat(DecalMaterialShaderIDs.DecalReplaceMaskA, maskA);
                }
                if (material.GetFloat(DecalMaterialShaderIDs.DecalReplaceMaskB) != maskB)
                {
                    material.SetFloat(DecalMaterialShaderIDs.DecalReplaceMaskB, maskB);
                }
            }
            MaterialRouteUtility.SetNamedPass(material, DBufferPass, !gBuffer);
            MaterialRouteUtility.SetNamedPass(material, GBufferPass, gBuffer);
            MaterialRouteUtility.SetNamedPass(material, ReplaceAPass, replace && maskA != 0);
            MaterialRouteUtility.SetNamedPass(material, ReplaceBPass, replace && maskB != 0);
        }

        public static EDecalTarget Read(Material material)
        {
            if (material == null)
            {
                throw new ArgumentNullException(nameof(material));
            }
            if (!material.HasProperty(DecalMaterialShaderIDs.DecalTarget))
            {
                throw new InvalidOperationException($"Material '{material.name}' must declare _DecalTarget.");
            }
            float raw = material.GetFloat(DecalMaterialShaderIDs.DecalTarget);
            if (raw == 0.0f)
            {
                return EDecalTarget.DBuffer;
            }
            if (raw == 1.0f)
            {
                return EDecalTarget.GBuffer;
            }
            throw new InvalidOperationException($"Material '{material.name}' _DecalTarget must be 0 (DBuffer) or 1 (GBuffer).");
        }

        // A GBuffer decal whose material clip-replaces GBuffer channels: Replace Normal, and at least one affect choice.
        public static bool ClipReplaces(Material material)
        {
            if (!material.HasProperty(DecalMaterialShaderIDs.DecalReplaceNormal) || material.GetFloat(DecalMaterialShaderIDs.DecalReplaceNormal) == 0.0f)
            {
                return false;
            }
            ReplaceMasks(material, out int maskA, out int maskB);
            return (maskA | maskB) != 0;
        }

        // The GBuffer channels the clip-replace writes (ColorWriteMask): A holds base color (RGB) and roughness (A), B the
        // octahedral normal (RG), metallic (B) and specular level (A). A Shader Graph decal has no affect choices and
        // replaces everything.
        private static void ReplaceMasks(Material material, out int maskA, out int maskB)
        {
            bool baseColor = Affects(material, DecalMaterialShaderIDs.AffectBaseColor);
            bool normal = Affects(material, DecalMaterialShaderIDs.AffectNormal);
            bool attributes = Affects(material, DecalMaterialShaderIDs.AffectMaterial);
            maskA = (baseColor ? (int)(ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue) : 0) | (attributes ? (int)ColorWriteMask.Alpha : 0);
            maskB = (normal ? (int)(ColorWriteMask.Red | ColorWriteMask.Green) : 0) | (attributes ? (int)(ColorWriteMask.Blue | ColorWriteMask.Alpha) : 0);
        }

        private static bool Affects(Material material, int choice) => !material.HasProperty(choice) || material.GetFloat(choice) > 0.5f;
    }
}
