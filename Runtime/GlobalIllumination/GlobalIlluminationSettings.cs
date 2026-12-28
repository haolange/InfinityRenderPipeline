using System;
using UnityEngine;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The pipeline asset's global illumination choices: the cook profile scene assets are read at, the visibility backend,
    /// whether pages without a cooked volume are synthesized around the viewers, and the per-frame budgets of every runtime
    /// producer and of the solver, in the units of the work they bound (surfels, bricks, probes, faces) whichever backend does
    /// it. The relight and gather budgets are at least one unit: the solver always converges. Every producer budget 0 is pure
    /// cook: lights may change color, intensity and enable state and the sky may change, while moved lights, moved occluders
    /// and changed materials keep their cooked data.
    /// </summary>
    [Serializable]
    public struct GlobalIlluminationSettings
    {
        [Tooltip("The cook profile scene assets are read at: probe spacing, gather directions and resident capacities.")]
        public EGlobalIlluminationProfile profile;
        [Tooltip("The producer of light visibility: shadow rays (hardware ray tracing) or transient shadow maps. Automatic takes rays when the device traces them.")]
        public EVisibilityBackend visibilityBackend;
        [Tooltip("Surfels whose light visibility is refreshed per frame, by either backend.")]
        [Min(0)] public int visibilitySurfelsPerFrame;
        [Tooltip("Face resolution of a transient visibility shadow map (Shadow Map backend).")]
        [Min(64)] public int visibilityMapResolution;
        [Tooltip("Surfels relit per frame (the solver's own work, at least one chunk of 64); entering pages first, then the longest unrelit.")]
        [Min(64)] public int relightSurfelsPerFrame;
        [Tooltip("Bricks gathered per frame (the solver's own work, at least one); entering pages first, then the longest ungathered.")]
        [Min(1)] public int gatherBricksPerFrame;
        [Tooltip("Probes whose gather sources are traced again per frame after geometry changed, or traced for synthesized pages; each probe takes 16 rays per gather direction. Above 0 it needs hardware ray tracing.")]
        [Min(0)] public int transportProbesPerFrame;
        [Tooltip("Surfels whose material is captured again per frame after a material changed.")]
        [Min(0)] public int captureSurfelsPerFrame;
        [Tooltip("Reflection capture faces relit and filtered per frame.")]
        [Min(0)] public int reflectionFacesPerFrame;
        [Tooltip("Synthesize pages around the viewers where no cooked volume covers them, traced at run time (needs hardware ray tracing and a transport budget).")]
        public bool synthesizePages;
        [Tooltip("How far a synthesized page's probes trace their gather sources (meters).")]
        [Range(2.0f, 32.0f)] public float synthesizedTransportDistance;

        public static GlobalIlluminationSettings Defaults(EGlobalIlluminationProfile profile) => profile switch
        {
            EGlobalIlluminationProfile.Mobile => new GlobalIlluminationSettings
            {
                profile = profile, visibilityBackend = EVisibilityBackend.Automatic, visibilitySurfelsPerFrame = 16384, visibilityMapResolution = 512,
                relightSurfelsPerFrame = 65536, gatherBricksPerFrame = 512, transportProbesPerFrame = 0, captureSurfelsPerFrame = 2048,
                reflectionFacesPerFrame = 6, synthesizePages = false, synthesizedTransportDistance = 8.0f,
            },
            EGlobalIlluminationProfile.Standard => new GlobalIlluminationSettings
            {
                profile = profile, visibilityBackend = EVisibilityBackend.Automatic, visibilitySurfelsPerFrame = 65536, visibilityMapResolution = 1024,
                relightSurfelsPerFrame = 262144, gatherBricksPerFrame = 4096, transportProbesPerFrame = 0, captureSurfelsPerFrame = 8192,
                reflectionFacesPerFrame = 12, synthesizePages = false, synthesizedTransportDistance = 16.0f,
            },
            EGlobalIlluminationProfile.High => new GlobalIlluminationSettings
            {
                profile = profile, visibilityBackend = EVisibilityBackend.Automatic, visibilitySurfelsPerFrame = 262144, visibilityMapResolution = 1024,
                relightSurfelsPerFrame = 1048576, gatherBricksPerFrame = 16384, transportProbesPerFrame = 0, captureSurfelsPerFrame = 32768,
                reflectionFacesPerFrame = 24, synthesizePages = false, synthesizedTransportDistance = 16.0f,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown global illumination profile."),
        };

        /// <summary>The values the pipeline reads: budgets clamped to what one frame can use.</summary>
        public GlobalIlluminationSettings Normalize()
        {
            GlobalIlluminationSettings normalized = this;
            normalized.visibilitySurfelsPerFrame = Math.Max(0, visibilitySurfelsPerFrame);
            normalized.visibilityMapResolution = Mathf.ClosestPowerOfTwo(Mathf.Clamp(visibilityMapResolution, 64, 4096));
            normalized.relightSurfelsPerFrame = Math.Max(64, relightSurfelsPerFrame);
            normalized.gatherBricksPerFrame = Math.Max(1, gatherBricksPerFrame);
            normalized.transportProbesPerFrame = Math.Max(0, transportProbesPerFrame);
            normalized.captureSurfelsPerFrame = Math.Max(0, captureSurfelsPerFrame);
            normalized.reflectionFacesPerFrame = Math.Max(0, reflectionFacesPerFrame);
            normalized.synthesizedTransportDistance = Mathf.Clamp(synthesizedTransportDistance, 2.0f, PageAddress.PageSize);
            return normalized;
        }
    }
}
