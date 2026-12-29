using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// Probe bricks: a brick of level k has 4 cells (5 probes) per axis spaced s0 * 2^k, so it spans 2^k finest bricks. A page
    /// holds an index of indexResolution^3 entries, one per finest brick, each naming the brick that covers it: bits 0-19
    /// brick slot + 1 (0: none), bits 20-22 level, bit 23 set when every cell of that brick is Fast. A brick's origin is the
    /// covered index cell rounded down to its level, so the record stores none. The pool atlas places brick slot s at texel
    /// 5 * (s % Bx, (s / Bx) % By, s / (Bx By)).
    /// </summary>
    public static class BrickLayout
    {
        public const int CellsPerAxis = 4;
        public const int ProbesPerAxis = 5;
        public const int ProbesPerBrick = ProbesPerAxis * ProbesPerAxis * ProbesPerAxis;
        public const int CellsPerBrick = CellsPerAxis * CellsPerAxis * CellsPerAxis;
        public const uint AllFastBit = 1u << 23;
        public const int MaxBrickSlot = (1 << 20) - 2;

        // Levels whose brick fits in one page: an index of r entries per axis allows levels 0..log2(r).
        public static int LevelCount(int indexResolution)
        {
            int levels = 0;
            while ((1 << levels) <= indexResolution)
            {
                levels++;
            }
            return levels;
        }

        public static float Spacing(float finestSpacing, int level) => finestSpacing * (1 << level);

        public static int IndexOf(int x, int y, int z, int indexResolution) => (z * indexResolution + y) * indexResolution + x;

        public static uint IndexEntry(int brickSlot, int level, bool allFast)
        {
            if ((uint)brickSlot > MaxBrickSlot || (uint)level > 7)
            {
                throw new ArgumentOutOfRangeException(nameof(brickSlot));
            }
            return (uint)(brickSlot + 1) | ((uint)level << 20) | (allFast ? AllFastBit : 0u);
        }

        public static bool TryDecodeIndexEntry(uint entry, out int brickSlot, out int level, out bool allFast)
        {
            brickSlot = (int)(entry & 0xFFFFFu) - 1;
            level = (int)((entry >> 20) & 7u);
            allFast = (entry & AllFastBit) != 0u;
            return brickSlot >= 0;
        }

        // The finest-brick index cell of a page-local position (meters from the page origin).
        public static (int x, int y, int z) IndexCell(Vector3 pageLocal, float finestBrickSize, int indexResolution)
        {
            int Cell(float value) => Math.Clamp((int)MathF.Floor(value / finestBrickSize), 0, indexResolution - 1);
            return (Cell(pageLocal.X), Cell(pageLocal.Y), Cell(pageLocal.Z));
        }

        // The page-local origin of the level-k brick covering an index cell.
        public static Vector3 BrickOrigin((int x, int y, int z) indexCell, int level, float finestBrickSize)
        {
            int mask = ~((1 << level) - 1);
            return new Vector3(indexCell.x & mask, indexCell.y & mask, indexCell.z & mask) * finestBrickSize;
        }

        public static (int x, int y, int z) AtlasOrigin(int brickSlot, int bricksX, int bricksY)
        {
            return (brickSlot % bricksX * ProbesPerAxis, brickSlot / bricksX % bricksY * ProbesPerAxis, brickSlot / (bricksX * bricksY) * ProbesPerAxis);
        }

        public static int ProbeIndex(int x, int y, int z) => (z * ProbesPerAxis + y) * ProbesPerAxis + x;
    }
}
