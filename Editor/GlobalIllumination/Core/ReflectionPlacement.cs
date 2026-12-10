using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    // A placed reflection capture: its page, center, influence, box and per-texel bindings (6 faces x resolution^2).
    public sealed class BakeReflectionCapture
    {
        public PageCoord page;
        public Vector3 center;
        public float influenceRadius;
        public Vector3 boxMin, boxMax;
        public ReflectionBinding[] bindings;
    }

    /// <summary>
    /// Places relit reflection captures greedily: candidates are the valid probes of the finest bricks; each step takes the
    /// candidate that sees the most surfel area not seen yet within its influence radius, until the gain falls below 2 % of the
    /// surfel area or the count limit. A capture binds each of its texels to the surfel its ray hits (the sky when it misses),
    /// with the ratio of the hit surface's albedo to the surfel's (UNorm8 of half that ratio) and the texel's sky fraction.
    /// </summary>
    public static class ReflectionPlacement
    {
        public const float InfluenceRadius = 8.0f;

        public static List<BakeReflectionCapture> Place(BakeScene scene, List<BakePage> pages, IRayCaster caster, in GlobalIlluminationProfile profile, int maxCaptures)
        {
            var captures = new List<BakeReflectionCapture>();
            var allSurfels = new List<(BakePage page, int index)>();
            double totalArea = 0.0;
            foreach (BakePage page in pages)
            {
                for (int i = 0; i < page.surfels.Count; ++i)
                {
                    allSurfels.Add((page, i));
                    totalArea += page.surfels[i].radius * page.surfels[i].radius;
                }
            }
            if (allSurfels.Count == 0 || maxCaptures <= 0)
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

            var seen = new bool[allSurfels.Count];
            while (captures.Count < maxCaptures && candidates.Count > 0)
            {
                int bestCandidate = -1;
                double bestGain = 0.0;
                for (int c = 0; c < candidates.Count; ++c)
                {
                    double gain = 0.0;
                    for (int s = 0; s < allSurfels.Count; ++s)
                    {
                        if (!seen[s] && Sees(caster, candidates[c], allSurfels[s].page.surfels[allSurfels[s].index]))
                        {
                            BakeSurfel surfel = allSurfels[s].page.surfels[allSurfels[s].index];
                            gain += surfel.radius * surfel.radius;
                        }
                    }
                    if (gain > bestGain)
                    {
                        bestGain = gain;
                        bestCandidate = c;
                    }
                }
                if (bestCandidate < 0 || bestGain < 0.02 * totalArea)
                {
                    break;
                }
                Vector3 position = candidates[bestCandidate];
                candidates.RemoveAt(bestCandidate);
                for (int s = 0; s < allSurfels.Count; ++s)
                {
                    seen[s] |= Sees(caster, position, allSurfels[s].page.surfels[allSurfels[s].index]);
                }
                captures.Add(Bind(scene, position, pages, caster, profile));
            }
            return captures;
        }

        static bool Sees(IRayCaster caster, Vector3 position, in BakeSurfel surfel)
        {
            Vector3 toSurfel = surfel.position + surfel.normal * 1e-3f - position;
            float distance = toSurfel.Length();
            return distance < InfluenceRadius && distance > 1e-4f && Vector3.Dot(surfel.normal, -toSurfel) > 0.0f
                   && !caster.TraceAny(position, toSurfel / distance, distance - 2e-3f);
        }

        static BakeReflectionCapture Bind(BakeScene scene, Vector3 center, List<BakePage> pages, IRayCaster caster, in GlobalIlluminationProfile profile)
        {
            var pagesByCoord = new Dictionary<PageCoord, BakePage>();
            foreach (BakePage page in pages)
            {
                pagesByCoord[page.coord] = page;
            }
            PageCoord capturePage = PageAddress.CoordOf(center);
            BakePage owner = pagesByCoord[capturePage];
            int resolution = profile.reflectionResolution;
            var capture = new BakeReflectionCapture
            {
                page = capturePage,
                center = center,
                influenceRadius = InfluenceRadius,
                boxMin = center - new Vector3(InfluenceRadius),
                boxMax = center + new Vector3(InfluenceRadius),
                bindings = new ReflectionBinding[6 * resolution * resolution],
            };
            for (int face = 0; face < 6; ++face)
                for (int y = 0; y < resolution; ++y)
                    for (int x = 0; x < resolution; ++x)
                    {
                        Vector3 direction = FaceDirection(face, (x + 0.5f) / resolution, (y + 0.5f) / resolution);
                        var binding = new ReflectionBinding { surfelReference = ProbeSourceReference.Sky, detail = PackDetail(Vector3.One, 1.0f) };
                        if (caster.TraceClosest(center, direction, 4.0f * InfluenceRadius, out RayHit hit))
                        {
                            binding.surfelReference = ProbeSourceReference.Absorb;
                            binding.detail = PackDetail(Vector3.One, 0.0f);
                            PageCoord hitPage = PageAddress.CoordOf(hit.position);
                            if (hit.frontFace && pagesByCoord.TryGetValue(hitPage, out BakePage target))
                            {
                                var points = new SurfelPoint[target.surfels.Count];
                                Vector3 origin = PageAddress.OriginOf(hitPage);
                                for (int i = 0; i < points.Length; ++i)
                                {
                                    points[i] = new SurfelPoint { position = target.surfels[i].position - origin, normal = target.surfels[i].normal, owner = target.surfels[i].owner };
                                }
                                int surfel = SurfelGrid.Select(hit.position - origin, direction, hit.owner, target.cellRanges, points,
                                    profile.surfelSpacing, profile.finestBrickSize, profile.indexResolution);
                                if (surfel != SurfelGrid.NoSurfel)
                                {
                                    binding.surfelReference = ProbeSourceReference.Surfel(surfel, owner.ResolveDependency(hitPage));
                                    // The texel's own surface over the surfel's average: detail the surfel's area average loses.
                                    Vector3 texelAlbedo = scene.surfaces[hit.triangle].albedo;
                                    Vector3 surfelAlbedo = Vector3.Max(target.surfels[surfel].albedo, new Vector3(1e-3f));
                                    binding.detail = PackDetail(Vector3.Clamp(texelAlbedo / surfelAlbedo, Vector3.Zero, new Vector3(2.0f)), 0.0f);
                                }
                            }
                        }
                        capture.bindings[(face * resolution + y) * resolution + x] = binding;
                    }
            return capture;
        }

        // rgb: albedo ratio in [0, 2] stored as UNorm8 of half the ratio; a: sky fraction.
        static uint PackDetail(Vector3 albedoRatio, float skyFraction)
        {
            uint Channel(float value) => (uint)Math.Clamp((int)MathF.Round(value * 255.0f), 0, 255);
            return Channel(albedoRatio.X * 0.5f) | Channel(albedoRatio.Y * 0.5f) << 8 | Channel(albedoRatio.Z * 0.5f) << 16 | Channel(skyFraction) << 24;
        }

        // AtmosphereCommon.hlsl CubemapFaceDirection.
        static Vector3 FaceDirection(int face, float u, float v)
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
