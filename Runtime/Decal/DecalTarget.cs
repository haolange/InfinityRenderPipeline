using System;
using UnityEngine;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.Decal
{
    public enum EDecalTarget
    {
        DBuffer = 0,
        GBuffer = 1,
    }

    // The material property _DecalTarget is the authority for which decal pass draws; _DecalReplaceNormal adds the
    // GBuffer clip-replace. Clustered decals are not a pass: DecalContext reads their material's look.
    public static class DecalTargetUtility
    {
        public const string DBufferPass = "RasterDBufferPass";
        public const string GBufferPass = "RasterDirectDecalPass";
        public const string NormalPass = "RasterDirectDecalNormalPass";

        public static void ApplyPassState(Material material)
        {
            bool gBuffer = Read(material) == EDecalTarget.GBuffer;
            bool replaceNormal = gBuffer && ReplacesNormal(material);
            MaterialRouteUtility.SetNamedPass(material, DBufferPass, !gBuffer);
            MaterialRouteUtility.SetNamedPass(material, GBufferPass, gBuffer);
            MaterialRouteUtility.SetNamedPass(material, NormalPass, replaceNormal);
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

        // A GBuffer decal whose material also clip-replaces the whole GBuffer sample.
        public static bool ReplacesNormal(Material material)
            => material.HasProperty(DecalMaterialShaderIDs.DecalReplaceNormal) && material.GetFloat(DecalMaterialShaderIDs.DecalReplaceNormal) != 0.0f;
    }
}
