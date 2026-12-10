using System;
using UnityEngine;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The pipeline asset's global illumination choices: the cook profile the scene assets are read at, the probe order, the
    /// visibility backend and the per-frame refresh budgets. Every budget 0 is pure cook: lights may change color, intensity
    /// and enable state and the sky may change, while moved lights and changed static geometry keep their cooked data.
    /// </summary>
    [Serializable]
    public struct GlobalIlluminationSettings
    {
        [Tooltip("The cook profile scene assets are read at: probe spacing, gather directions and resident capacities.")]
        public EGlobalIlluminationProfile profile;
        [Tooltip("Second-order probes (L2) in addition to first order (L1).")]
        public bool secondOrder;
        [Tooltip("The producer of light visibility: shadow rays (hardware ray tracing) or transient shadow maps.")]
        public EVisibilityBackend visibilityBackend;
        [Tooltip("Shadow map faces rendered per frame to refresh light visibility (0, or at least 6 so a point light refreshes in one frame).")]
        [Min(0)] public int visibilityMapFacesPerFrame;
        [Tooltip("Face resolution of a visibility shadow map.")]
        [Min(64)] public int visibilityMapResolution;
        [Tooltip("Shadow rays per frame to refresh light visibility.")]
        [Min(0)] public int visibilityRaysPerFrame;
        [Tooltip("Probes whose gather sources are traced again per frame after static geometry changed (needs ray tracing).")]
        [Min(0)] public int transportProbesPerFrame;
        [Tooltip("Bricks gathered per frame.")]
        [Min(0)] public int gatherBricksPerFrame;
        [Tooltip("Material capture ranges evaluated per frame.")]
        [Min(0)] public int captureRangesPerFrame;

        public static GlobalIlluminationSettings Defaults(EGlobalIlluminationProfile profile) => profile switch
        {
            EGlobalIlluminationProfile.Mobile => new GlobalIlluminationSettings
            {
                profile = profile, visibilityBackend = EVisibilityBackend.Automatic, visibilityMapFacesPerFrame = 6, visibilityMapResolution = 512,
                visibilityRaysPerFrame = 0, transportProbesPerFrame = 0, gatherBricksPerFrame = 512, captureRangesPerFrame = 4,
            },
            EGlobalIlluminationProfile.Standard => new GlobalIlluminationSettings
            {
                profile = profile, visibilityBackend = EVisibilityBackend.Automatic, visibilityMapFacesPerFrame = 12, visibilityMapResolution = 1024,
                visibilityRaysPerFrame = 0, transportProbesPerFrame = 256, gatherBricksPerFrame = 4096, captureRangesPerFrame = 16,
            },
            EGlobalIlluminationProfile.High => new GlobalIlluminationSettings
            {
                profile = profile, visibilityBackend = EVisibilityBackend.Automatic, visibilityMapFacesPerFrame = 12, visibilityMapResolution = 1024,
                visibilityRaysPerFrame = 262144, transportProbesPerFrame = 2048, gatherBricksPerFrame = 16384, captureRangesPerFrame = 64,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown global illumination profile."),
        };

        /// <summary>The values the pipeline reads: budgets clamped to what one frame can use.</summary>
        public GlobalIlluminationSettings Normalize()
        {
            GlobalIlluminationSettings normalized = this;
            normalized.visibilityMapFacesPerFrame = visibilityMapFacesPerFrame == 0 ? 0 : Math.Max(6, visibilityMapFacesPerFrame);
            normalized.visibilityMapResolution = Mathf.ClosestPowerOfTwo(Mathf.Clamp(visibilityMapResolution, 64, 4096));
            normalized.visibilityRaysPerFrame = Math.Max(0, visibilityRaysPerFrame);
            normalized.transportProbesPerFrame = Math.Max(0, transportProbesPerFrame);
            normalized.gatherBricksPerFrame = Math.Max(0, gatherBricksPerFrame);
            normalized.captureRangesPerFrame = Math.Max(0, captureRangesPerFrame);
            return normalized;
        }
    }
}
