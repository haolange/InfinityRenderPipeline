using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// Places probe bricks page by page inside the volume. Each page starts as one brick of the coarsest level (one page); a
    /// brick of level k > 0 splits into its 8 children when a surfel lies within its bounds grown by one of its cells, down to
    /// level 0, so probes are dense near surfaces and sparse in open space. Face neighbours, across page faces too, then differ
    /// by at most one level. The page index maps every finest-brick cell to the brick covering it. A page holds its surfels in
    /// index-cell order with their cell ranges.
    /// </summary>
    public static class ProbePlacement
    {
        public static List<BakePage> Place(BakeScene scene, List<BakeSurfel> surfels, in GlobalIlluminationProfile profile)
        {
            PageCoord min = PageAddress.CoordOf(scene.volumeMin);
            PageCoord max = PageAddress.CoordOf(scene.volumeMax - new Vector3(1e-4f));
            var pagesByCoord = new Dictionary<PageCoord, BakePage>();
            var pages = new List<BakePage>();
            for (int z = min.z; z <= max.z; ++z)
                for (int y = min.y; y <= max.y; ++y)
                    for (int x = min.x; x <= max.x; ++x)
                    {
                        var coord = new PageCoord(x, y, z);
                        if (!PageAddress.IsRepresentable(coord))
                        {
                            throw new InvalidOperationException($"Page {coord} is outside the representable range of +-16 km.");
                        }
                        var page = new BakePage { coord = coord };
                        pagesByCoord.Add(coord, page);
                        pages.Add(page);
                    }

            foreach (BakeSurfel surfel in surfels)
            {
                if (pagesByCoord.TryGetValue(surfel.page, out BakePage page))
                {
                    page.surfels.Add(surfel);
                }
            }

            int resolution = profile.indexResolution;
            float finestBrick = profile.finestBrickSize;
            var levelsByPage = new Dictionary<PageCoord, int[]>(pages.Count);
            foreach (BakePage page in pages)
            {
                var levels = new int[resolution * resolution * resolution];
                Split(page, PageAddress.OriginOf(page.coord), profile.levelCount - 1, 0, 0, 0, profile, finestBrick, levels);
                levelsByPage.Add(page.coord, levels);
            }
            Balance(pages, levelsByPage, resolution);
            foreach (BakePage page in pages)
            {
                Vector3 origin = PageAddress.OriginOf(page.coord);
                page.index = new uint[resolution * resolution * resolution];
                EmitBricks(page, origin, levelsByPage[page.coord], profile, finestBrick);
                SortSurfelsByCell(page, origin, finestBrick, resolution);
            }
            return pages;
        }

        // Face neighbours differ by at most one level, within a page and across a face into another cooked page: a brick two
        // or more levels coarser than a neighbour is split until they do. A fine face probe then lies on its coarser
        // neighbour's half-cell lattice, which is what a seam record stores. levels holds the leaf level of every finest index
        // cell of each page.
        private static void Balance(List<BakePage> pages, Dictionary<PageCoord, int[]> levelsByPage, int resolution)
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (BakePage page in pages)
                {
                    int[] levels = levelsByPage[page.coord];
                    for (int z = 0; z < resolution; ++z)
                        for (int y = 0; y < resolution; ++y)
                            for (int x = 0; x < resolution; ++x)
                            {
                                int level = levels[BrickLayout.IndexOf(x, y, z, resolution)];
                                for (int face = 0; face < 6; ++face)
                                {
                                    int nx = x + (face == 0 ? 1 : face == 1 ? -1 : 0), ny = y + (face == 2 ? 1 : face == 3 ? -1 : 0), nz = z + (face == 4 ? 1 : face == 5 ? -1 : 0);
                                    if (!TryResolveCell(page.coord, ref nx, ref ny, ref nz, resolution, levelsByPage, out int[] neighbourLevels))
                                    {
                                        continue;
                                    }
                                    int neighbour = neighbourLevels[BrickLayout.IndexOf(nx, ny, nz, resolution)];
                                    if (neighbour <= level + 1)
                                    {
                                        continue;
                                    }
                                    // Split the neighbour's leaf once: its cells drop one level (eight children).
                                    int span = 1 << neighbour;
                                    int ox = nx & ~(span - 1), oy = ny & ~(span - 1), oz = nz & ~(span - 1);
                                    for (int cz = oz; cz < oz + span; ++cz)
                                        for (int cy = oy; cy < oy + span; ++cy)
                                            for (int cx = ox; cx < ox + span; ++cx)
                                            {
                                                neighbourLevels[BrickLayout.IndexOf(cx, cy, cz, resolution)] = neighbour - 1;
                                            }
                                    changed = true;
                                }
                            }
                }
            }
        }

        /// <summary>
        /// The page holding an index cell given relative to `page` (one cell beyond a face at most): the cell is wrapped into
        /// that page and its data returned, or false when the page is not cooked.
        /// </summary>
        internal static bool TryResolveCell<T>(PageCoord page, ref int x, ref int y, ref int z, int resolution, Dictionary<PageCoord, T> pages, out T data)
        {
            int dx = x < 0 ? -1 : x >= resolution ? 1 : 0, dy = y < 0 ? -1 : y >= resolution ? 1 : 0, dz = z < 0 ? -1 : z >= resolution ? 1 : 0;
            x -= dx * resolution;
            y -= dy * resolution;
            z -= dz * resolution;
            return pages.TryGetValue(new PageCoord(page.x + dx, page.y + dy, page.z + dz), out data);
        }

        // One brick per leaf, in index order of its origin cell.
        private static void EmitBricks(BakePage page, Vector3 pageOrigin, int[] levels, in GlobalIlluminationProfile profile, float finestBrick)
        {
            int resolution = profile.indexResolution;
            for (int cellZ = 0; cellZ < resolution; ++cellZ)
                for (int cellY = 0; cellY < resolution; ++cellY)
                    for (int cellX = 0; cellX < resolution; ++cellX)
                    {
                        int level = levels[BrickLayout.IndexOf(cellX, cellY, cellZ, resolution)];
                        int span = 1 << level;
                        if ((cellX & (span - 1)) != 0 || (cellY & (span - 1)) != 0 || (cellZ & (span - 1)) != 0)
                        {
                            continue;
                        }
                        float spacing = BrickLayout.Spacing(profile.finestSpacing, level);
                        var brick = new BakeBrick { level = level, originX = cellX, originY = cellY, originZ = cellZ };
                        Vector3 brickOrigin = pageOrigin + new Vector3(cellX, cellY, cellZ) * finestBrick;
                        for (int z = 0; z < BrickLayout.ProbesPerAxis; ++z)
                            for (int y = 0; y < BrickLayout.ProbesPerAxis; ++y)
                                for (int x = 0; x < BrickLayout.ProbesPerAxis; ++x)
                                {
                                    brick.probePositions[BrickLayout.ProbeIndex(x, y, z)] = brickOrigin + new Vector3(x, y, z) * spacing;
                                }
                        int brickIndex = page.bricks.Count;
                        page.bricks.Add(brick);
                        for (int z = cellZ; z < cellZ + span; ++z)
                            for (int y = cellY; y < cellY + span; ++y)
                                for (int x = cellX; x < cellX + span; ++x)
                                {
                                    // The All-Fast bit is written once the cells are classified.
                                    page.index[BrickLayout.IndexOf(x, y, z, resolution)] = BrickLayout.IndexEntry(brickIndex, level, false);
                                }
                    }
        }

        // Writes the leaf level of every finest index cell below (cell, level): a brick above level 0 splits when a surfel
        // lies within its bounds grown by one cell.
        private static void Split(BakePage page, Vector3 pageOrigin, int level, int cellX, int cellY, int cellZ, in GlobalIlluminationProfile profile, float finestBrick,
            int[] levels)
        {
            float size = finestBrick * (1 << level);
            float spacing = BrickLayout.Spacing(profile.finestSpacing, level);
            Vector3 min = pageOrigin + new Vector3(cellX, cellY, cellZ) * finestBrick - new Vector3(spacing);
            Vector3 max = min + new Vector3(size + 2.0f * spacing);
            bool near = false;
            if (level > 0)
            {
                foreach (BakeSurfel surfel in page.surfels)
                {
                    Vector3 p = surfel.position;
                    if (p.X >= min.X && p.Y >= min.Y && p.Z >= min.Z && p.X <= max.X && p.Y <= max.Y && p.Z <= max.Z)
                    {
                        near = true;
                        break;
                    }
                }
            }
            if (near)
            {
                int half = 1 << (level - 1);
                for (int i = 0; i < 8; ++i)
                {
                    Split(page, pageOrigin, level - 1, cellX + ((i & 1) != 0 ? half : 0), cellY + ((i & 2) != 0 ? half : 0), cellZ + ((i & 4) != 0 ? half : 0), profile, finestBrick, levels);
                }
                return;
            }
            int span = 1 << level;
            int resolution = profile.indexResolution;
            for (int z = cellZ; z < cellZ + span; ++z)
                for (int y = cellY; y < cellY + span; ++y)
                    for (int x = cellX; x < cellX + span; ++x)
                    {
                        levels[BrickLayout.IndexOf(x, y, z, resolution)] = level;
                    }
        }

        private static void SortSurfelsByCell(BakePage page, Vector3 pageOrigin, float finestBrick, int resolution)
        {
            int Cell(BakeSurfel surfel)
            {
                var c = BrickLayout.IndexCell(surfel.position + surfel.normal * PageAddress.SurfaceBias - pageOrigin, finestBrick, resolution);
                return BrickLayout.IndexOf(c.x, c.y, c.z, resolution);
            }
            page.surfels.Sort((l, r) => Cell(l).CompareTo(Cell(r)));
            page.cellRanges = new uint[resolution * resolution * resolution];
            for (int i = 0; i < page.surfels.Count;)
            {
                int cell = Cell(page.surfels[i]);
                int first = i;
                while (i < page.surfels.Count && Cell(page.surfels[i]) == cell)
                {
                    BakeSurfel surfel = page.surfels[i];
                    surfel.pageIndex = i;
                    page.surfels[i] = surfel;
                    i++;
                }
                page.cellRanges[cell] = SurfelGrid.CellRange(first, i - first);
            }
        }
    }
}
