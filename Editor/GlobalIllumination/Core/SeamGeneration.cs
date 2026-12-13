using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// A probe on the face of a fine brick that borders a coarser brick, in its own page or across a page face, and does not
    /// lie on the coarser lattice, takes its value from the coarser brick after every gather, so the field is continuous
    /// across the level change. A payload seam record holds the destination as a page-local probe (brick * 125 + probe) and
    /// the source as SeamSource packs it: the coarse brick's index in its own page, the offset of that page from the
    /// destination's, and the destination's position in the coarse brick in half coarse cells. The runtime replaces the
    /// destination by its atlas texel and resolves the source page through the page table when it fixes the seam; a source
    /// page that does not shade leaves the destination's own gather.
    /// </summary>
    public static class SeamGeneration
    {
        public static void Generate(List<BakePage> pages, in GlobalIlluminationProfile profile)
        {
            int resolution = profile.indexResolution;
            var pagesByCoord = new Dictionary<PageCoord, BakePage>(pages.Count);
            foreach (BakePage page in pages)
            {
                pagesByCoord.Add(page.coord, page);
            }
            foreach (BakePage page in pages)
            {
                page.seams.Clear();
                for (int b = 0; b < page.bricks.Count; ++b)
                {
                    BakeBrick brick = page.bricks[b];
                    int span = 1 << brick.level;
                    for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                    {
                        int x = p % 5, y = p / 5 % 5, z = p / 25;
                        if (x != 0 && x != 4 && y != 0 && y != 4 && z != 0 && z != 4)
                        {
                            continue;
                        }
                        // The index cell just outside the face the probe lies on (the first face that borders a coarser brick).
                        for (int axis = 0; axis < 3; ++axis)
                        {
                            int coordinate = axis == 0 ? x : axis == 1 ? y : z;
                            if (coordinate != 0 && coordinate != 4)
                            {
                                continue;
                            }
                            int step = coordinate == 0 ? -1 : span;
                            int cx = brick.originX + (axis == 0 ? step : 0) + (axis != 0 ? Math.Min(x * span / 4, span - 1) : 0);
                            int cy = brick.originY + (axis == 1 ? step : 0) + (axis != 1 ? Math.Min(y * span / 4, span - 1) : 0);
                            int cz = brick.originZ + (axis == 2 ? step : 0) + (axis != 2 ? Math.Min(z * span / 4, span - 1) : 0);
                            int ux = cx, uy = cy, uz = cz;
                            if (!ProbePlacement.TryResolveCell(page.coord, ref ux, ref uy, ref uz, resolution, pagesByCoord, out BakePage sourcePage))
                            {
                                continue;
                            }
                            BrickLayout.TryDecodeIndexEntry(sourcePage.index[BrickLayout.IndexOf(ux, uy, uz, resolution)], out int coarseIndex, out int coarseLevel, out _);
                            if (coarseLevel <= brick.level)
                            {
                                continue;
                            }
                            BakeBrick coarse = sourcePage.bricks[coarseIndex];
                            float coarseSpacing = BrickLayout.Spacing(profile.finestSpacing, coarseLevel);
                            Vector3 coarseOrigin = PageAddress.OriginOf(sourcePage.coord) + new Vector3(coarse.originX, coarse.originY, coarse.originZ) * profile.finestBrickSize;
                            Vector3 halfCells = (brick.probePositions[p] - coarseOrigin) / (0.5f * coarseSpacing);
                            int hx = Math.Clamp((int)MathF.Round(halfCells.X), 0, 8);
                            int hy = Math.Clamp((int)MathF.Round(halfCells.Y), 0, 8);
                            int hz = Math.Clamp((int)MathF.Round(halfCells.Z), 0, 8);
                            if (hx % 2 == 0 && hy % 2 == 0 && hz % 2 == 0)
                            {
                                // On the coarse lattice: both bricks gather the same position alike.
                                break;
                            }
                            page.seams.Add(new ProbeSeamRecord
                            {
                                destinationTexel = (uint)(b * BrickLayout.ProbesPerBrick + p),
                                source = SeamSource.Pack(coarseIndex, sourcePage.coord.x - page.coord.x, sourcePage.coord.y - page.coord.y, sourcePage.coord.z - page.coord.z, hx, hy, hz),
                            });
                            break;
                        }
                    }
                }
            }
        }
    }
}
