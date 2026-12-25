using System;
using System.Collections.Generic;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The pages runtime transport synthesizes: every page within <see cref="Radius"/> + 1 (Chebyshev, in pages) of a viewer's
    /// page that no cooked volume holds; the outer ring gives every page within the radius its whole neighbourhood, so such a
    /// page may shade, and its dependencies (one per direction) never change while it stays. A page leaves half a page later
    /// than it entered, so a viewer that sways across a page face changes nothing. Every synthesized page has the same layout:
    /// bricks of <see cref="Level"/> (twice the finest spacing) tile the page, every cell Boundary (no bake classified it, so receivers weigh each corner by its
    /// validity and depth moments), and no seams (neighbouring synthesized pages share the level; seams to a cooked volume are
    /// not generated, as between two volumes). Its surfels are all runtime surfels and its probes are traced at run time, so
    /// a synthesized page never changes content: a viewer that moves only adds and removes pages.
    /// </summary>
    public static class PageSynthesis
    {
        public const int Radius = 1;
        public const int Level = 1;
        // How much farther than a page's entry distance a viewer moves before the page leaves (meters).
        private const float LeaveMargin = 0.5f * PageAddress.PageSize;

        /// <summary>
        /// The coordinates to synthesize around the viewers: within radius of each viewer's page (the module passes
        /// <see cref="Radius"/> + 1), representable and not cooked, and the previous frame's pages that a viewer has not yet
        /// left by the margin. previous is another set than output.
        /// </summary>
        public static void Collect(ReadOnlySpan<Vector3> viewers, int radius, HashSet<PageCoord> cooked, HashSet<PageCoord> previous, HashSet<PageCoord> output)
        {
            output.Clear();
            foreach (Vector3 viewer in viewers)
            {
                PageCoord center = PageAddress.CoordOf(viewer);
                for (int z = -radius; z <= radius; ++z)
                    for (int y = -radius; y <= radius; ++y)
                        for (int x = -radius; x <= radius; ++x)
                        {
                            var coord = new PageCoord(center.x + x, center.y + y, center.z + z);
                            if (PageAddress.IsRepresentable(coord) && !cooked.Contains(coord))
                            {
                                output.Add(coord);
                            }
                        }
            }
            // A page enters when a viewer comes within radius pages of it along every axis.
            float leaveDistance = radius * PageAddress.PageSize + LeaveMargin;
            foreach (PageCoord coord in previous)
            {
                if (cooked.Contains(coord))
                {
                    continue;
                }
                Vector3 pageMin = PageAddress.OriginOf(coord), pageMax = pageMin + new Vector3(PageAddress.PageSize);
                foreach (Vector3 viewer in viewers)
                {
                    Vector3 distance = Vector3.Max(pageMin - viewer, viewer - pageMax);
                    if (MathF.Max(distance.X, MathF.Max(distance.Y, distance.Z)) <= leaveDistance)
                    {
                        output.Add(coord);
                        break;
                    }
                }
            }
        }

        /// <summary>Bricks per axis of a synthesized page.</summary>
        public static int BricksPerAxis(in GlobalIlluminationProfile profile) => profile.indexResolution >> Level;

        public static int BrickCount(in GlobalIlluminationProfile profile)
        {
            int perAxis = BricksPerAxis(profile);
            return perAxis * perAxis * perAxis;
        }

        /// <summary>The index of a synthesized page: every finest index cell names the level-1 brick covering it (page-local slots).</summary>
        public static uint[] CreateIndex(in GlobalIlluminationProfile profile)
        {
            int resolution = profile.indexResolution;
            int perAxis = BricksPerAxis(profile);
            var index = new uint[resolution * resolution * resolution];
            for (int z = 0; z < resolution; ++z)
                for (int y = 0; y < resolution; ++y)
                    for (int x = 0; x < resolution; ++x)
                    {
                        int brick = ((z >> Level) * perAxis + (y >> Level)) * perAxis + (x >> Level);
                        index[BrickLayout.IndexOf(x, y, z, resolution)] = BrickLayout.IndexEntry(brick, Level, false);
                    }
            return index;
        }

        /// <summary>The bricks of a synthesized page in index order, each with every cell Boundary.</summary>
        public static PayloadBrick[] CreateBricks(in GlobalIlluminationProfile profile)
        {
            int perAxis = BricksPerAxis(profile);
            var bricks = new PayloadBrick[perAxis * perAxis * perAxis];
            for (int z = 0; z < perAxis; ++z)
                for (int y = 0; y < perAxis; ++y)
                    for (int x = 0; x < perAxis; ++x)
                    {
                        bricks[(z * perAxis + y) * perAxis + x] = new PayloadBrick
                        {
                            levelOrigin = ProbeBrickRecord.Pack(0, Level, x << Level, y << Level, z << Level),
                            boundaryLow = uint.MaxValue,
                            boundaryHigh = uint.MaxValue,
                        };
                    }
            return bricks;
        }
    }
}
