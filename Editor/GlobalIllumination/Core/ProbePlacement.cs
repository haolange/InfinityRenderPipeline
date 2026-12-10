using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// Places probe bricks page by page inside the volume. Each page starts as one brick of the coarsest level (one page); a
    /// brick of level k > 0 splits into its 8 children when a surfel lies within its bounds grown by one of its cells, down to
    /// level 0, so probes are dense near surfaces and sparse in open space. The page index maps every finest-brick cell to the
    /// brick covering it. A page holds its surfels in index-cell order with their cell ranges.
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
            foreach (BakePage page in pages)
            {
                Vector3 origin = PageAddress.OriginOf(page.coord);
                page.index = new uint[resolution * resolution * resolution];
                Split(page, origin, profile.levelCount - 1, 0, 0, 0, profile, finestBrick);
                SortSurfelsByCell(page, origin, finestBrick, resolution);
            }
            return pages;
        }

        static void Split(BakePage page, Vector3 pageOrigin, int level, int cellX, int cellY, int cellZ, in GlobalIlluminationProfile profile, float finestBrick)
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
                    Split(page, pageOrigin, level - 1, cellX + ((i & 1) != 0 ? half : 0), cellY + ((i & 2) != 0 ? half : 0), cellZ + ((i & 4) != 0 ? half : 0), profile, finestBrick);
                }
                return;
            }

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
            int span = 1 << level;
            int resolution = profile.indexResolution;
            for (int z = cellZ; z < cellZ + span; ++z)
                for (int y = cellY; y < cellY + span; ++y)
                    for (int x = cellX; x < cellX + span; ++x)
                    {
                        // The All-Fast bit is written once the cells are classified.
                        page.index[BrickLayout.IndexOf(x, y, z, resolution)] = BrickLayout.IndexEntry(brickIndex, level, false);
                    }
        }

        static void SortSurfelsByCell(BakePage page, Vector3 pageOrigin, float finestBrick, int resolution)
        {
            int Cell(BakeSurfel surfel)
            {
                var c = BrickLayout.IndexCell(surfel.position - pageOrigin, finestBrick, resolution);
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
