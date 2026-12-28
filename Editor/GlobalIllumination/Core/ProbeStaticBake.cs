using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The geometric probe data of every brick. Validity: of 64 rays, more than 25 % back-face hits make a position invalid.
    /// Virtual offset: a probe whose lattice point lies on a surface moves off it to the valid side, one inside geometry out
    /// through its nearest wall, neither farther than <see cref="MaxOffset"/> of the spacing, so a probe stays by its lattice
    /// point. Where neither helps it keeps the lattice point and is invalid, and takes the gather sources of the nearest valid
    /// probe (same brick first). Directional depth: 4x4 octahedral texels of 16 rays
    /// each, the mean hit distance clamped to 2 sqrt(3) spacing, stored over that range with its mean square. Cells: a cell is
    /// Boundary when any of its corners is invalid or moved by a virtual offset, or any of the 28 segments between two of its
    /// corners is blocked.
    /// </summary>
    public static class ProbeStaticBake
    {
        public const int DepthTexels = 4;
        // In probe spacings: how far a moved probe keeps from a surface, and how far it may move.
        private const float OffsetClearance = 0.15f;
        public const float MaxOffset = 0.45f;
        // In probe spacings: a surface this close passes through the probe.
        private const float OnSurfaceDistance = 0.01f;

        public static void Bake(List<BakePage> pages, IRayCaster caster, in GlobalIlluminationProfile profile, in BakeSettings settings)
        {
            float finestSpacing = profile.finestSpacing;
            int validityRays = settings.validityRayCount, depthRays = settings.depthRaysPerTexel;
            foreach (BakePage page in pages)
            {
                Parallel.For(0, page.bricks.Count, b =>
                {
                    BakeBrick brick = page.bricks[b];
                    float spacing = BrickLayout.Spacing(finestSpacing, brick.level);
                    for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                    {
                        Vector3 position = brick.probePositions[p];
                        brick.valid[p] = Relocate(caster, position, spacing, validityRays, out brick.virtualOffsets[p]);
                        Depth(caster, position + brick.virtualOffsets[p], spacing, depthRays, brick.depth, p);
                    }
                    brick.boundaryCells = ClassifyCells(caster, brick);
                });
                // The index's All-Fast bit lets the sampler skip the Boundary test for a whole brick.
                for (int i = 0; i < page.index.Length; ++i)
                {
                    if (BrickLayout.TryDecodeIndexEntry(page.index[i], out int brickIndex, out int level, out _))
                    {
                        page.index[i] = BrickLayout.IndexEntry(brickIndex, level, page.bricks[brickIndex].boundaryCells == 0);
                    }
                }
            }
        }

        /// <summary>
        /// The offset that takes a probe off a surface or out of geometry (zero where the lattice point is in the open), or
        /// false and no offset where the probe stays invalid.
        /// </summary>
        internal static bool Relocate(IRayCaster caster, Vector3 position, float spacing, int validityRays, out Vector3 offset)
        {
            offset = Vector3.Zero;
            if (OnSurface(caster, position, spacing) && TryLeaveSurface(caster, position, spacing, validityRays, out offset))
            {
                return true;
            }
            return Validity(caster, position, spacing, validityRays) || TryLeaveGeometry(caster, position, spacing, validityRays, out offset);
        }

        // Whether a surface passes through the point: any plane through it crosses one of three short segments along the axes. A
        // ray from the point itself would not meet it.
        private static bool OnSurface(IRayCaster caster, Vector3 position, float spacing)
        {
            float half = OnSurfaceDistance * spacing;
            return caster.TraceAny(position - Vector3.UnitX * half, Vector3.UnitX, 2.0f * half)
                || caster.TraceAny(position - Vector3.UnitY * half, Vector3.UnitY, 2.0f * half)
                || caster.TraceAny(position - Vector3.UnitZ * half, Vector3.UnitZ, 2.0f * half);
        }

        // Off every surface through the point, to the clearance of the 26 neighbour directions that leaves a valid probe with the
        // most geometry around it: the inside of a room, whose walls may be two-sided planes or touching solids. Among equals the
        // one farthest from the surfaces. Validity alone would keep the probe where it is on a surface that has no back within
        // reach, and half of its rays would look out of the other side.
        private static bool TryLeaveSurface(IRayCaster caster, Vector3 position, float spacing, int validityRays, out Vector3 offset)
        {
            offset = Vector3.Zero;
            int mostHits = -1;
            float farthest = 0.0f;
            for (int candidate = 0; candidate < 26; ++candidate)
            {
                Vector3 direction = BakeSampling.Neighbour(candidate);
                Vector3 moved = direction * Clearance(caster, position, direction, spacing);
                if (OnSurface(caster, position + moved, spacing) || !Validity(caster, position + moved, spacing, validityRays))
                {
                    continue;
                }
                int hits = 0;
                float nearest = Reach(spacing);
                for (int i = 0; i < 26; ++i)
                {
                    if (caster.TraceClosest(position + moved, BakeSampling.Neighbour(i), Reach(spacing), out RayHit hit))
                    {
                        hits++;
                        nearest = MathF.Min(nearest, hit.distance);
                    }
                }
                if (hits > mostHits || (hits == mostHits && nearest > farthest))
                {
                    mostHits = hits;
                    farthest = nearest;
                    offset = moved;
                }
            }
            return mostHits >= 0;
        }

        // Out of the geometry around the point through its nearest wall.
        private static bool TryLeaveGeometry(IRayCaster caster, Vector3 position, float spacing, int validityRays, out Vector3 offset)
        {
            offset = Vector3.Zero;
            Vector3 exit = Vector3.Zero;
            float distance = MaxOffset * spacing;
            for (int i = 0; i < 26; ++i)
            {
                Vector3 direction = BakeSampling.Neighbour(i);
                if (caster.TraceClosest(position, direction, distance, out RayHit hit) && !hit.frontFace)
                {
                    distance = hit.distance;
                    exit = direction;
                }
            }
            if (exit == Vector3.Zero)
            {
                return false;
            }
            float clearance = MathF.Min(Clearance(caster, position + exit * distance, exit, spacing), MaxOffset * spacing - distance);
            Vector3 moved = exit * (distance + clearance);
            if (!Validity(caster, position + moved, spacing, validityRays))
            {
                return false;
            }
            offset = moved;
            return true;
        }

        // The distance a probe keeps from the surface it leaves: half of the way when another surface is close.
        private static float Clearance(IRayCaster caster, Vector3 origin, Vector3 direction, float spacing)
        {
            float clearance = OffsetClearance * spacing;
            return caster.TraceClosest(origin, direction, 2.0f * clearance, out RayHit hit) ? 0.5f * hit.distance : clearance;
        }

        // How far a probe's own rays look: the range of its depth moments. Validity and relocation judge by the same surfaces.
        private static float Reach(float spacing) => 2.0f * MathF.Sqrt(3.0f) * spacing;

        private static bool Validity(IRayCaster caster, Vector3 position, float spacing, int rayCount)
        {
            int backFaces = 0;
            float length = Reach(spacing);
            for (int i = 0; i < rayCount; ++i)
            {
                if (caster.TraceClosest(position, ProbeDirections.Fibonacci(i, rayCount), length, out RayHit hit) && !hit.frontFace)
                {
                    backFaces++;
                }
            }
            return backFaces * 4 <= rayCount;
        }

        // The mean and mean square of the normalized hit distance per texel: a receiver's Chebyshev test reads the spread, so a
        // texel whose rays split between a near occluder and a far surface does not pass as clear at the mean.
        private static void Depth(IRayCaster caster, Vector3 position, float spacing, int raysPerTexel, ushort[] depth, int probe)
        {
            float maxDistance = Reach(spacing);
            for (int y = 0; y < DepthTexels; ++y)
                for (int x = 0; x < DepthTexels; ++x)
                {
                    float sum = 0.0f, sumSquares = 0.0f;
                    for (int s = 0; s < raysPerTexel; ++s)
                    {
                        Vector3 direction = BakeSampling.OctahedralSample(x, y, DepthTexels, s, raysPerTexel);
                        float distance = caster.TraceClosest(position, direction, maxDistance, out RayHit hit) ? hit.distance / maxDistance : 1.0f;
                        sum += distance;
                        sumSquares += distance * distance;
                    }
                    depth[probe * 16 + y * DepthTexels + x] = PackDepthMoments(sum / raysPerTexel, sumSquares / raysPerTexel);
                }
        }

        public static ushort PackDepthMoments(float mean, float meanSquare)
        {
            int first = Math.Clamp((int)MathF.Round(mean * 255.0f), 0, 255);
            int second = Math.Clamp((int)MathF.Round(meanSquare * 255.0f), 0, 255);
            return (ushort)(first | (second << 8));
        }

        private static ulong ClassifyCells(IRayCaster caster, BakeBrick brick)
        {
            ulong boundary = 0;
            Span<int> corners = stackalloc int[8];
            for (int cz = 0; cz < BrickLayout.CellsPerAxis; ++cz)
                for (int cy = 0; cy < BrickLayout.CellsPerAxis; ++cy)
                    for (int cx = 0; cx < BrickLayout.CellsPerAxis; ++cx)
                    {
                        for (int c = 0; c < 8; ++c)
                        {
                            corners[c] = BrickLayout.ProbeIndex(cx + (c & 1), cy + ((c >> 1) & 1), cz + (c >> 2));
                        }
                        // A corner the hardware filter would read but that is invalid, or that sits elsewhere than its lattice
                        // point, makes plain trilinear wrong: the receiver must weigh the corners.
                        bool blocked = false;
                        for (int c = 0; c < 8 && !blocked; ++c)
                        {
                            blocked = !brick.valid[corners[c]] || brick.virtualOffsets[corners[c]] != Vector3.Zero;
                        }
                        for (int i = 0; i < 8 && !blocked; ++i)
                            for (int j = i + 1; j < 8 && !blocked; ++j)
                            {
                                Vector3 a = brick.probePositions[corners[i]] + brick.virtualOffsets[corners[i]];
                                Vector3 b = brick.probePositions[corners[j]] + brick.virtualOffsets[corners[j]];
                                Vector3 delta = b - a;
                                float length = delta.Length();
                                blocked = length > 1e-5f && caster.TraceAny(a, delta / length, length);
                            }
                        if (blocked)
                        {
                            boundary |= 1ul << ((cz * BrickLayout.CellsPerAxis + cy) * BrickLayout.CellsPerAxis + cx);
                        }
                    }
            return boundary;
        }

        // Invalid probes take the gather sources of the nearest valid probe of their page (same brick first). The gather pairs
        // source i with direction i of the probe's own lattice rotation, so each direction of the invalid probe takes the
        // source the valid probe traced along its nearest direction.
        public static void RepairInvalidProbes(BakePage page, int gatherDirectionCount, float finestSpacing)
        {
            // One remap per (own rotation, source rotation): 64 pairs at most.
            var remaps = new int[ProbeDirections.RotationCount * ProbeDirections.RotationCount][];
            foreach (BakeBrick brick in page.bricks)
            {
                for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                {
                    if (brick.valid[p])
                    {
                        continue;
                    }
                    BakeBrick sourceBrick = null;
                    int sourceProbe = -1;
                    float best = float.MaxValue;
                    foreach (BakeBrick candidate in page.bricks)
                    {
                        float penalty = ReferenceEquals(candidate, brick) ? 0.0f : 1e6f;
                        for (int q = 0; q < BrickLayout.ProbesPerBrick; ++q)
                        {
                            if (!candidate.valid[q])
                            {
                                continue;
                            }
                            float distance = Vector3.DistanceSquared(candidate.probePositions[q], brick.probePositions[p]) + penalty;
                            if (distance < best)
                            {
                                best = distance;
                                sourceBrick = candidate;
                                sourceProbe = q;
                            }
                        }
                    }
                    if (sourceBrick != null)
                    {
                        int rotation = TransportBake.LatticeRotation(brick.probePositions[p], finestSpacing);
                        int sourceRotation = TransportBake.LatticeRotation(sourceBrick.probePositions[sourceProbe], finestSpacing);
                        ref int[] remap = ref remaps[rotation * ProbeDirections.RotationCount + sourceRotation];
                        if (remap == null)
                        {
                            remap = new int[gatherDirectionCount];
                            for (int i = 0; i < gatherDirectionCount; ++i)
                            {
                                Vector3 direction = ProbeDirections.Direction(i, gatherDirectionCount, rotation);
                                float nearest = float.MinValue;
                                for (int j = 0; j < gatherDirectionCount; ++j)
                                {
                                    float alignment = Vector3.Dot(direction, ProbeDirections.Direction(j, gatherDirectionCount, sourceRotation));
                                    if (alignment > nearest)
                                    {
                                        nearest = alignment;
                                        remap[i] = j;
                                    }
                                }
                            }
                        }
                        // The source probe is valid, so this pass never rewrites the entries it reads.
                        for (int i = 0; i < gatherDirectionCount; ++i)
                        {
                            brick.sources[p * gatherDirectionCount + i] = sourceBrick.sources[sourceProbe * gatherDirectionCount + remap[i]];
                        }
                    }
                }
            }
        }
    }
}
