using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    // A placed reflection capture: its page, center, projection box and per-texel bindings (6 faces x
    // resolution^2).
    public sealed class BakeReflectionCapture
    {
        public PageCoord page;
        public Vector3 center;
        public Vector3 boxMin, boxMax;
        public ReflectionBinding[] bindings;
    }

    /// <summary>
    /// Places relit reflection captures greedily: candidates are the valid probes of the finest bricks; each step takes the
    /// candidate whose view adds the most weight not seen yet, a surfel weighing its area times the cosine it faces the
    /// candidate with, fading to zero at the influence radius (a nearby surface fills more of the reflection), until the gain
    /// falls below a tenth of the first capture's (what one capture can see bounds the measure, not the size of the volume) or
    /// the count limit. A capture's box is the room around it: per axis direction, the nearest surface within the influence
    /// radius. It binds each texel to the surfel its ray hits (SurfelLookup), a ray that meets none within four radii to the
    /// sky, or to nothing when a caster stands farther along it (TransportBake's rule), with the ratio of the hit triangle's albedo to the surfel's (UNorm8 of half that ratio; both the material constants,
    /// so the runtime applies the ratio to the surfel's evaluated albedo) and the texel's sky fraction.
    /// </summary>
    public static class ReflectionPlacement
    {
        public const float InfluenceRadius = ReflectionCaptureRecord.RayLimit;
        private const float TexelReach = 4.0f * InfluenceRadius;
        private const double MinimumGain = 0.1;

        public static List<BakeReflectionCapture> Place(BakeScene scene, List<BakePage> pages, IRayCaster caster, in GlobalIlluminationProfile profile, int maxCaptures)
        {
            var captures = new List<BakeReflectionCapture>();
            // Surfels number through the pages in order.
            var firstSurfel = new int[pages.Count];
            int surfelCount = 0;
            for (int p = 0; p < pages.Count; ++p)
            {
                firstSurfel[p] = surfelCount;
                surfelCount += pages[p].surfels.Count;
            }
            if (surfelCount == 0 || maxCaptures <= 0)
            {
                return captures;
            }

            var candidates = new List<Vector3>();
            foreach (BakePage page in pages)
            {
                foreach (BakeBrick brick in page.bricks)
                {
                    if (brick.level != 0)
                    {
                        continue;
                    }
                    // The brick center's probe stands for the brick.
                    int center = BrickLayout.ProbeIndex(2, 2, 2);
                    if (brick.valid[center])
                    {
                        candidates.Add(brick.probePositions[center] + brick.virtualOffsets[center]);
                    }
                }
            }

            // What each candidate sees never changes: candidate c's surfels and weights are views[viewFirst[c]..viewFirst[c + 1]].
            var views = new List<(int surfel, float weight)>();
            var viewFirst = new int[candidates.Count + 1];
            for (int c = 0; c < candidates.Count; ++c)
            {
                viewFirst[c] = views.Count;
                for (int p = 0; p < pages.Count; ++p)
                {
                    Vector3 pageMin = PageAddress.OriginOf(pages[p].coord);
                    Vector3 nearest = Vector3.Clamp(candidates[c], pageMin, pageMin + new Vector3(PageAddress.PageSize));
                    if (Vector3.Distance(nearest, candidates[c]) >= InfluenceRadius)
                    {
                        continue;
                    }
                    List<BakeSurfel> surfels = pages[p].surfels;
                    for (int s = 0; s < surfels.Count; ++s)
                    {
                        float weight = Weight(caster, candidates[c], surfels[s]);
                        if (weight > 0.0f)
                        {
                            views.Add((firstSurfel[p] + s, weight));
                        }
                    }
                }
            }
            viewFirst[candidates.Count] = views.Count;

            var seen = new bool[surfelCount];
            var lookup = new SurfelLookup(pages, profile);
            double firstGain = 0.0;
            while (captures.Count < maxCaptures)
            {
                int bestCandidate = -1;
                double bestGain = 0.0;
                for (int c = 0; c < candidates.Count; ++c)
                {
                    double gain = 0.0;
                    for (int v = viewFirst[c]; v < viewFirst[c + 1]; ++v)
                    {
                        gain += seen[views[v].surfel] ? 0.0 : views[v].weight;
                    }
                    if (gain > bestGain)
                    {
                        bestGain = gain;
                        bestCandidate = c;
                    }
                }
                // A chosen candidate sees nothing new again, so it is never chosen twice.
                if (bestCandidate < 0 || bestGain < MinimumGain * firstGain)
                {
                    break;
                }
                firstGain = captures.Count == 0 ? bestGain : firstGain;
                for (int v = viewFirst[bestCandidate]; v < viewFirst[bestCandidate + 1]; ++v)
                {
                    seen[views[v].surfel] = true;
                }
                captures.Add(Bind(scene, candidates[bestCandidate], lookup, caster, profile));
            }
            return captures;
        }

        // The surfel's share of a capture at position: area x cosine toward it x (1 - distance / influence radius); 0 when the
        // surfel faces away, lies beyond the radius or is occluded.
        private static float Weight(IRayCaster caster, Vector3 position, in BakeSurfel surfel)
        {
            Vector3 toSurfel = surfel.position + surfel.normal * 1e-3f - position;
            float distance = toSurfel.Length();
            if (distance >= InfluenceRadius || distance <= 1e-4f)
            {
                return 0.0f;
            }
            float cosine = Vector3.Dot(surfel.normal, -toSurfel) / distance;
            if (cosine <= 0.0f || caster.TraceAny(position, toSurfel / distance, distance - 2e-3f))
            {
                return 0.0f;
            }
            return surfel.radius * surfel.radius * cosine * (1.0f - distance / InfluenceRadius);
        }

        // Per axis direction, the distance to the nearest surface, at most the influence radius.
        private static (Vector3 min, Vector3 max) RoomBox(IRayCaster caster, Vector3 center)
        {
            float Reach(Vector3 direction) => caster.TraceClosest(center, direction, InfluenceRadius, out RayHit hit) ? hit.distance : InfluenceRadius;
            var low = new Vector3(Reach(-Vector3.UnitX), Reach(-Vector3.UnitY), Reach(-Vector3.UnitZ));
            var high = new Vector3(Reach(Vector3.UnitX), Reach(Vector3.UnitY), Reach(Vector3.UnitZ));
            return (center - low, center + high);
        }

        private static BakeReflectionCapture Bind(BakeScene scene, Vector3 center, SurfelLookup surfels, IRayCaster caster, in GlobalIlluminationProfile profile)
        {
            PageCoord capturePage = PageAddress.CoordOf(center);
            surfels.TryGetPage(capturePage, out BakePage owner);
            int resolution = profile.reflectionResolution;
            (Vector3 boxMin, Vector3 boxMax) = RoomBox(caster, center);
            var capture = new BakeReflectionCapture
            {
                page = capturePage,
                center = center,
                boxMin = boxMin,
                boxMax = boxMax,
                bindings = new ReflectionBinding[6 * resolution * resolution],
            };
            for (int face = 0; face < 6; ++face)
                for (int y = 0; y < resolution; ++y)
                    for (int x = 0; x < resolution; ++x)
                    {
                        Vector3 direction = FaceDirection(face, (x + 0.5f) / resolution, (y + 0.5f) / resolution);
                        bool found = caster.TraceClosest(center, direction, TexelReach, out RayHit hit);
                        bool sky = !found && !TransportBake.OccludedBeyond(caster, center, direction, TexelReach);
                        var binding = new ReflectionBinding
                        {
                            surfelReference = sky ? ProbeSourceReference.Sky : ProbeSourceReference.Absorb,
                            detail = PackDetail(Vector3.One, sky ? 1.0f : 0.0f),
                        };
                        PageCoord hitPage = SurfelLookup.PageOf(hit);
                        if (found && hit.frontFace && surfels.TryGetPage(hitPage, out BakePage target))
                        {
                            int surfel = surfels.Select(hitPage, hit, direction);
                            if (surfel != SurfelGrid.NoSurfel)
                            {
                                binding.surfelReference = ProbeSourceReference.Surfel(surfel, owner.ResolveDependency(hitPage));
                                // The texel's own surface over the surfel's average: detail the surfel's area average loses.
                                Vector3 texelAlbedo = scene.surfaces[hit.triangle].albedo;
                                Vector3 surfelAlbedo = Vector3.Max(target.surfels[surfel].albedo, new Vector3(1e-3f));
                                binding.detail = PackDetail(Vector3.Clamp(texelAlbedo / surfelAlbedo, Vector3.Zero, new Vector3(2.0f)), 0.0f);
                            }
                        }
                        capture.bindings[(face * resolution + y) * resolution + x] = binding;
                    }
            return capture;
        }

        // rgb: albedo ratio in [0, 2] stored as UNorm8 of half the ratio; a: sky fraction.
        private static uint PackDetail(Vector3 albedoRatio, float skyFraction)
        {
            uint Channel(float value) => (uint)Math.Clamp((int)MathF.Round(value * 255.0f), 0, 255);
            return Channel(albedoRatio.X * 0.5f) | Channel(albedoRatio.Y * 0.5f) << 8 | Channel(albedoRatio.Z * 0.5f) << 16 | Channel(skyFraction) << 24;
        }

        // AtmosphereCommon.hlsl CubemapFaceDirection.
        private static Vector3 FaceDirection(int face, float u, float v)
        {
            float s = u * 2 - 1, t = v * 2 - 1;
            Vector3 d = face switch
            {
                0 => new Vector3(1, -t, -s),
                1 => new Vector3(-1, -t, s),
                2 => new Vector3(s, 1, t),
                3 => new Vector3(s, -1, -t),
                4 => new Vector3(s, -t, 1),
                _ => new Vector3(-s, -t, -1),
            };
            return Vector3.Normalize(d);
        }
    }
}
