using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// Binds each surfel to the probes it reads its indirect irradiance from: of the 8 corners of the cell around it, in the
    /// brick covering it, the 4 with the largest trilinear x max(0, dot(direction to corner, normal) + 0.2) x visibility (a ray
    /// from the surfel to the corner), normalized to sum 1. A surfel that sees no corner keeps no binding and relights
    /// without probe feedback.
    /// </summary>
    public static class SurfelBinding
    {
        public static void Bind(List<BakePage> pages, IRayCaster caster, in GlobalIlluminationProfile profile)
        {
            Span<int> probes = stackalloc int[8];
            Span<float> weights = stackalloc float[8];
            foreach (BakePage page in pages)
            {
                Vector3 pageOrigin = PageAddress.OriginOf(page.coord);
                for (int s = 0; s < page.surfels.Count; ++s)
                {
                    BakeSurfel surfel = page.surfels[s];
                    // The cell on the surfel's front side: a surface on the probe lattice would otherwise bind the probes behind it.
                    Vector3 front = surfel.position + surfel.normal * PageAddress.SurfaceBias;
                    var cell = BrickLayout.IndexCell(front - pageOrigin, profile.finestBrickSize, profile.indexResolution);
                    BrickLayout.TryDecodeIndexEntry(page.index[BrickLayout.IndexOf(cell.x, cell.y, cell.z, profile.indexResolution)], out int brickIndex, out int level, out _);
                    BakeBrick brick = page.bricks[brickIndex];
                    float spacing = BrickLayout.Spacing(profile.finestSpacing, level);
                    Vector3 brickOrigin = pageOrigin + new Vector3(brick.originX, brick.originY, brick.originZ) * profile.finestBrickSize;
                    Vector3 uvw = (surfel.position - brickOrigin) / spacing;
                    Vector3 frontCell = (front - brickOrigin) / spacing;
                    int ix = Math.Clamp((int)MathF.Floor(frontCell.X), 0, BrickLayout.CellsPerAxis - 1);
                    int iy = Math.Clamp((int)MathF.Floor(frontCell.Y), 0, BrickLayout.CellsPerAxis - 1);
                    int iz = Math.Clamp((int)MathF.Floor(frontCell.Z), 0, BrickLayout.CellsPerAxis - 1);
                    Vector3 f = uvw - new Vector3(ix, iy, iz);
                    Vector3 origin = surfel.position + surfel.normal * (0.05f * spacing);
                    for (int c = 0; c < 8; ++c)
                    {
                        int cx = c & 1, cy = (c >> 1) & 1, cz = c >> 2;
                        int probe = BrickLayout.ProbeIndex(ix + cx, iy + cy, iz + cz);
                        Vector3 corner = brick.probePositions[probe] + brick.virtualOffsets[probe];
                        float trilinear = (cx == 1 ? f.X : 1 - f.X) * (cy == 1 ? f.Y : 1 - f.Y) * (cz == 1 ? f.Z : 1 - f.Z);
                        Vector3 toCorner = corner - origin;
                        float distance = toCorner.Length();
                        float facing = distance > 1e-5f ? MathF.Max(0.0f, Vector3.Dot(toCorner / distance, surfel.normal) + 0.2f) : 1.0f;
                        bool visible = brick.valid[probe] && (distance <= 1e-5f || !caster.TraceAny(origin, toCorner / distance, distance));
                        probes[c] = brickIndex * BrickLayout.ProbesPerBrick + probe;
                        weights[c] = visible ? MathF.Max(trilinear, 1e-4f) * facing : 0.0f;
                    }
                    // Keep the best four.
                    var chosen = new (int probe, float weight)[4];
                    for (int k = 0; k < 4; ++k)
                    {
                        int best = -1;
                        for (int c = 0; c < 8; ++c)
                        {
                            if (weights[c] > 0.0f && (best < 0 || weights[c] > weights[best]))
                            {
                                best = c;
                            }
                        }
                        chosen[k] = best >= 0 ? (probes[best], weights[best]) : (-1, 0.0f);
                        if (best >= 0)
                        {
                            weights[best] = 0.0f;
                        }
                    }
                    float sum = chosen[0].weight + chosen[1].weight + chosen[2].weight + chosen[3].weight;
                    float scale = sum > 0.0f ? 1.0f / sum : 0.0f;
                    surfel.probe0 = chosen[0].probe;
                    surfel.probe1 = chosen[1].probe;
                    surfel.probe2 = chosen[2].probe;
                    surfel.probe3 = chosen[3].probe;
                    surfel.probeWeights = new Vector4(chosen[0].weight, chosen[1].weight, chosen[2].weight, chosen[3].weight) * scale;
                    page.surfels[s] = surfel;
                }
            }
        }
    }
}
