using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The gather sources of every probe: N rays from the probe (plus its virtual offset) along its rotated Fibonacci
    /// directions up to the transport distance. A ray that leaves the transport distance sees the sky only when nothing
    /// occludes it farther away (a hall larger than the transport distance is not open to the sky); a back-face hit, a hit
    /// beyond the reach, or a hit with no surfel within two spacings in the hit's page absorbs; otherwise the hit's surfel
    /// (SurfelGrid) is the source, referenced through the probe page's dependency list when it lies in another page. The
    /// runtime's transport refresh traces the same rays.
    /// </summary>
    public static class TransportBake
    {
        // Beyond every bake scene: the far occlusion test of a ray that left the transport distance.
        public const float FarDistance = 1e5f;

        public static void Bake(List<BakePage> pages, IRayCaster caster, in GlobalIlluminationProfile profile, in BakeSettings settings, BakeReport report)
        {
            var pagesByCoord = new Dictionary<PageCoord, BakePage>();
            var surfelPoints = new Dictionary<PageCoord, SurfelPoint[]>();
            foreach (BakePage page in pages)
            {
                pagesByCoord.Add(page.coord, page);
                Vector3 origin = PageAddress.OriginOf(page.coord);
                var points = new SurfelPoint[page.surfels.Count];
                for (int i = 0; i < points.Length; ++i)
                {
                    BakeSurfel surfel = page.surfels[i];
                    points[i] = new SurfelPoint { position = surfel.position - origin, normal = surfel.normal, owner = surfel.owner };
                }
                surfelPoints.Add(page.coord, points);
            }

            int count = profile.gatherDirectionCount;
            foreach (BakePage page in pages)
            {
                foreach (BakeBrick brick in page.bricks)
                {
                    brick.sources = new uint[BrickLayout.ProbesPerBrick * count];
                    for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                    {
                        Vector3 position = brick.probePositions[p];
                        int rotation = LatticeRotation(position, profile.finestSpacing);
                        Vector3 origin = position + brick.virtualOffsets[p];
                        for (int i = 0; i < count; ++i)
                        {
                            Vector3 direction = ProbeDirections.Direction(i, count, rotation);
                            // The reach counts from the probe, not from its offset origin: a source then lies within the
                            // first ring of pages, which is what a resident page's dependency slots hold.
                            float reach = MathF.Max(settings.transportDistance - brick.virtualOffsets[p].Length(), 0.0f);
                            brick.sources[p * count + i] = Trace(page, origin, direction, caster, pagesByCoord, surfelPoints, profile, reach, report);
                        }
                    }
                }
                ProbeStaticBake.RepairInvalidProbes(page, count, profile.finestSpacing);
            }
        }

        // The rotation of a probe from its finest-lattice coordinate, so every copy of a shared probe gathers alike.
        public static int LatticeRotation(Vector3 position, float finestSpacing)
        {
            return ProbeDirections.RotationOf((int)MathF.Round(position.X / finestSpacing), (int)MathF.Round(position.Y / finestSpacing), (int)MathF.Round(position.Z / finestSpacing));
        }

        static uint Trace(BakePage page, Vector3 origin, Vector3 direction, IRayCaster caster, Dictionary<PageCoord, BakePage> pagesByCoord,
            Dictionary<PageCoord, SurfelPoint[]> surfelPoints, in GlobalIlluminationProfile profile, float transportDistance, BakeReport report)
        {
            if (!caster.TraceClosest(origin, direction, transportDistance, out RayHit hit))
            {
                if (caster.TraceAny(origin + direction * transportDistance, direction, FarDistance))
                {
                    report.farOcclusionAbsorptions++;
                    return ProbeSourceReference.Absorb;
                }
                return ProbeSourceReference.Sky;
            }
            if (!hit.frontFace)
            {
                report.backFaceAbsorptions++;
                return ProbeSourceReference.Absorb;
            }
            PageCoord hitPage = PageAddress.CoordOf(hit.position);
            if (Math.Abs(hitPage.x - page.coord.x) > 1 || Math.Abs(hitPage.y - page.coord.y) > 1 || Math.Abs(hitPage.z - page.coord.z) > 1)
            {
                // A hit exactly at the reach of a probe on the page's far face: beyond the first ring, which a resident page's
                // dependency slots hold. A surface is there, so it is not sky.
                report.farOcclusionAbsorptions++;
                return ProbeSourceReference.Absorb;
            }
            if (!pagesByCoord.TryGetValue(hitPage, out BakePage target))
            {
                report.outsideVolumeAbsorptions++;
                return ProbeSourceReference.Absorb;
            }
            int surfel = SurfelGrid.Select(hit.position - PageAddress.OriginOf(hitPage), direction, hit.owner, target.cellRanges, surfelPoints[hitPage],
                profile.surfelSpacing, profile.finestBrickSize, profile.indexResolution);
            if (surfel == SurfelGrid.NoSurfel)
            {
                report.noSurfelAbsorptions++;
                return ProbeSourceReference.Absorb;
            }
            int dependency = page.ResolveDependency(hitPage);
            if (dependency > ProbeSourceReference.MaxDependencies)
            {
                throw new InvalidOperationException($"Page {page.coord} references more than {ProbeSourceReference.MaxDependencies} pages; shorten the transport distance.");
            }
            return ProbeSourceReference.Surfel(surfel, dependency);
        }
    }
}
