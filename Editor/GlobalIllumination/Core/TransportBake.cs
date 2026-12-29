using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The gather sources of every probe: the rays of <see cref="GatherSamples"/> from the probe (plus its virtual offset),
    /// turned by its lattice rotation, up to the transport distance. A ray that leaves the transport distance sees the sky only
    /// when nothing occludes it farther away (a hall larger than the transport distance is not open to the sky); a back-face
    /// hit, a hit beyond the reach, or a hit with no surfel of its owner within two spacings in the hit's page absorbs;
    /// otherwise the ray names the hit's surfel (SurfelLookup) or, farther away, a cluster around it, through the probe page's
    /// dependency list when it lies in another page. <see cref="ProbeSourceMerge"/> makes the probe's sources of them. The
    /// runtime's transport refresh traces the same rays.
    /// </summary>
    public static class TransportBake
    {
        // Beyond every bake scene: the far occlusion test of a ray that left the transport distance.
        public const float FarDistance = 1e5f;
        // While bricks are traced in parallel a source names its hit page by its position among the 27 pages around the
        // probe's; the page's dependency list then takes them in brick order, so a bake is reproducible.
        private const int NeighbourCount = 27;

        // Why rays of one brick absorbed.
        private struct Absorptions
        {
            public long backFace, noSurfel, outsideVolume, farOcclusion;
        }

        public static void Bake(BakeScene scene, List<BakePage> pages, IRayCaster caster, in GlobalIlluminationProfile profile, in BakeSettings settings, BakeReport report)
        {
            var surfels = new SurfelLookup(pages, profile);
            int count = profile.sourcesPerProbe;
            float finestSpacing = profile.finestSpacing, transportDistance = settings.transportDistance;
            float clusterDistance = GatherSamples.ClusterDistance(profile.surfelSpacing, count);
            foreach (BakePage page in pages)
            {
                Parallel.For(0, page.bricks.Count, () => new ProbeSourceMerge(), (b, _, merge) =>
                {
                    BakeBrick brick = page.bricks[b];
                    brick.sources = new ProbeSourceRecord[BrickLayout.ProbesPerBrick * count];
                    var absorptions = new Absorptions();
                    for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                    {
                        // The reach counts from the probe, not from its offset origin: a source then lies within the first ring
                        // of pages, which is what a resident page's dependency slots hold.
                        float reach = MathF.Max(transportDistance - brick.virtualOffsets[p].Length(), 0.0f);
                        TraceProbe(scene, page, brick.probePositions[p] + brick.virtualOffsets[p], LatticeRotation(brick.probePositions[p], finestSpacing),
                            caster, surfels, reach, clusterDistance, merge, brick.sources.AsSpan(p * count, count), ref absorptions);
                    }
                    Interlocked.Add(ref report.backFaceAbsorptions, absorptions.backFace);
                    Interlocked.Add(ref report.noSurfelAbsorptions, absorptions.noSurfel);
                    Interlocked.Add(ref report.outsideVolumeAbsorptions, absorptions.outsideVolume);
                    Interlocked.Add(ref report.farOcclusionAbsorptions, absorptions.farOcclusion);
                    return merge;
                }, _ => { });
                ResolveDependencies(page);
                ProbeStaticBake.RepairInvalidProbes(page, count);
            }
        }

        // One probe's sources by the rules of GatherSamples and ProbeSourceMerge.
        private static void TraceProbe(BakeScene scene, BakePage page, Vector3 origin, int rotation, IRayCaster caster, SurfelLookup surfels, float reach,
            float clusterDistance, ProbeSourceMerge merge, Span<ProbeSourceRecord> sources, ref Absorptions absorptions)
        {
            merge.Begin(reference => ParentOf(page, surfels, reference));
            int rayCount = GatherSamples.RayCount(sources.Length);
            for (int i = 0; i < rayCount; ++i)
            {
                Vector3 direction = ProbeDirections.Direction(GatherSamples.Ray(i, rayCount), rayCount, rotation);
                uint source = Trace(scene, page, origin, direction, caster, surfels, reach, clusterDistance, ref absorptions, out bool emissive);
                if (source == ProbeSourceReference.Sky)
                {
                    merge.AddSky(direction);
                }
                else if (source != ProbeSourceReference.Absorb)
                {
                    merge.AddSurface(source, emissive, direction);
                }
            }
            merge.Resolve(sources);
        }

        // Names every surface source's page by the page's dependency list instead of its place around the page.
        private static void ResolveDependencies(BakePage page)
        {
            Span<int> dependencies = stackalloc int[NeighbourCount];
            dependencies.Fill(-1);
            foreach (BakeBrick brick in page.bricks)
            {
                for (int i = 0; i < brick.sources.Length; ++i)
                {
                    uint source = brick.sources[i].reference;
                    if (!ProbeSourceReference.IsSurface(source))
                    {
                        continue;
                    }
                    int neighbour = ProbeSourceReference.Dependency(source);
                    if (dependencies[neighbour] < 0)
                    {
                        dependencies[neighbour] = page.ResolveDependency(NeighbourPage(page, neighbour));
                    }
                    brick.sources[i].reference = ProbeSourceReference.WithDependency(source, dependencies[neighbour]);
                }
            }
        }

        // The rotation of a probe from its finest-lattice coordinate, so every copy of a shared probe gathers alike.
        public static int LatticeRotation(Vector3 position, float finestSpacing)
        {
            return ProbeDirections.RotationOf((int)MathF.Round(position.X / finestSpacing), (int)MathF.Round(position.Y / finestSpacing), (int)MathF.Round(position.Z / finestSpacing));
        }

        // True when a caster stands beyond the first `distance` meters of the ray: what lies there is a surface, not the sky.
        internal static bool OccludedBeyond(IRayCaster caster, Vector3 origin, Vector3 direction, float distance)
            => caster.TraceAny(origin + direction * distance, direction, FarDistance);

        // What one ray names, its dependency the hit page's place around the page; emissive when the ray met the
        // front of a surface whose material emits.
        private static uint Trace(BakeScene scene, BakePage page, Vector3 origin, Vector3 direction, IRayCaster caster, SurfelLookup surfels, float reach,
            float clusterDistance, ref Absorptions absorptions, out bool emissive)
        {
            emissive = false;
            if (!caster.TraceClosest(origin, direction, reach, out RayHit hit))
            {
                if (OccludedBeyond(caster, origin, direction, reach))
                {
                    absorptions.farOcclusion++;
                    return ProbeSourceReference.Absorb;
                }
                return ProbeSourceReference.Sky;
            }
            if (!hit.frontFace)
            {
                absorptions.backFace++;
                return ProbeSourceReference.Absorb;
            }
            emissive = scene.surfaces[hit.triangle].emission != Vector3.Zero;
            PageCoord hitPage = SurfelLookup.PageOf(hit);
            int dx = hitPage.x - page.coord.x, dy = hitPage.y - page.coord.y, dz = hitPage.z - page.coord.z;
            if (Math.Abs(dx) > 1 || Math.Abs(dy) > 1 || Math.Abs(dz) > 1)
            {
                // A hit exactly at the reach of a probe on the page's far face: beyond the first ring, which a resident page's
                // dependency slots hold. A surface is there, so it is not sky.
                absorptions.farOcclusion++;
                return ProbeSourceReference.Absorb;
            }
            if (!surfels.TryGetPage(hitPage, out BakePage target))
            {
                absorptions.outsideVolume++;
                return ProbeSourceReference.Absorb;
            }
            int surfel = surfels.Select(hitPage, hit, direction);
            if (surfel == SurfelGrid.NoSurfel)
            {
                absorptions.noSurfel++;
                return ProbeSourceReference.Absorb;
            }
            int neighbour = (dz + 1) * 9 + (dy + 1) * 3 + dx + 1;
            int cluster = ClusterOf(target, surfel, GatherSamples.ClusterLevel(hit.distance, clusterDistance));
            return cluster >= 0 ? ProbeSourceReference.Cluster(cluster, neighbour) : ProbeSourceReference.Surfel(surfel, neighbour);
        }

        // The next larger cluster around a source, whose dependency is still the hit page's place around the page.
        private static uint ParentOf(BakePage page, SurfelLookup surfels, uint reference)
        {
            int neighbour = ProbeSourceReference.Dependency(reference);
            surfels.TryGetPage(NeighbourPage(page, neighbour), out BakePage target);
            uint parent = target.clusters[(ProbeSourceReference.IsCluster(reference) ? target.surfels.Count : 0) + ProbeSourceReference.Index(reference)].parent;
            return parent != 0u ? ProbeSourceReference.Cluster(SurfelClusterRecord.ParentCluster(parent), neighbour) : ProbeSourceReference.Absorb;
        }

        private static PageCoord NeighbourPage(BakePage page, int neighbour)
            => new PageCoord(page.coord.x + neighbour % 3 - 1, page.coord.y + neighbour / 3 % 3 - 1, page.coord.z + neighbour / 9 - 1);

        // The largest cluster around a surfel at most at the level, -1 for none.
        private static int ClusterOf(BakePage page, int surfel, int level)
        {
            int cluster = -1;
            uint parent = page.clusters[surfel].parent;
            while (parent != 0u && SurfelClusterRecord.ParentLevel(parent) <= level)
            {
                cluster = SurfelClusterRecord.ParentCluster(parent);
                parent = page.clusters[page.surfels.Count + cluster].parent;
            }
            return cluster;
        }
    }
}
