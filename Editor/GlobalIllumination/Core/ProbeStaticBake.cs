using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The geometric probe data of every brick. Virtual offset: of 26 rays of length sqrt(3) spacing, when more than 25 % hit
    /// back faces the probe moves toward the farthest front-facing direction by min(distance - 0.1 spacing, spacing).
    /// Validity: of 64 rays, more than 25 % back-face hits make a probe invalid; an invalid probe takes the gather sources of
    /// the nearest valid probe (same brick first). Directional depth: 4x4 octahedral texels of 16 rays each, the mean hit
    /// distance clamped to 2 sqrt(3) spacing, stored over that range with its mean square. Cells: a cell is Boundary when any
    /// of its corners is invalid or moved by a virtual offset, or any of the 28 segments between two of its corners is blocked.
    /// </summary>
    public static class ProbeStaticBake
    {
        public const int DepthTexels = 4;

        public static void Bake(List<BakePage> pages, IRayCaster caster, in GlobalIlluminationProfile profile, in BakeSettings settings)
        {
            foreach (BakePage page in pages)
            {
                bool allFastPage = true;
                foreach (BakeBrick brick in page.bricks)
                {
                    float spacing = BrickLayout.Spacing(profile.finestSpacing, brick.level);
                    for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                    {
                        Vector3 position = brick.probePositions[p];
                        brick.virtualOffsets[p] = VirtualOffset(caster, position, spacing);
                        Vector3 offsetPosition = position + brick.virtualOffsets[p];
                        brick.valid[p] = Validity(caster, offsetPosition, spacing, settings.validityRayCount);
                        Depth(caster, offsetPosition, spacing, settings.depthRaysPerTexel, brick.depth, p);
                    }
                    brick.boundaryCells = ClassifyCells(caster, brick);
                    allFastPage &= brick.boundaryCells == 0;
                }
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

        private static Vector3 VirtualOffset(IRayCaster caster, Vector3 position, float spacing)
        {
            float length = MathF.Sqrt(3.0f) * spacing;
            int backFaces = 0;
            float farthest = -1.0f;
            Vector3 farthestDirection = Vector3.Zero;
            for (int i = 0; i < 26; ++i)
            {
                Vector3 direction = BakeSampling.Neighbour(i);
                float distance = length;
                if (caster.TraceClosest(position, direction, length, out RayHit hit))
                {
                    distance = hit.distance;
                    if (!hit.frontFace)
                    {
                        backFaces++;
                        continue;
                    }
                }
                if (distance > farthest)
                {
                    farthest = distance;
                    farthestDirection = direction;
                }
            }
            if (backFaces * 4 <= 26 || farthest < 0.0f)
            {
                return Vector3.Zero;
            }
            return farthestDirection * MathF.Min(MathF.Max(farthest - 0.1f * spacing, 0.0f), spacing);
        }

        private static bool Validity(IRayCaster caster, Vector3 position, float spacing, int rayCount)
        {
            int backFaces = 0;
            float length = 2.0f * MathF.Sqrt(3.0f) * spacing;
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
            float maxDistance = 2.0f * MathF.Sqrt(3.0f) * spacing;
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
