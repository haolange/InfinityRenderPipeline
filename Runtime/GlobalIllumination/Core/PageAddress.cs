using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// World pages of 32 m: a page's integer coordinate is floor(position / 32) per axis, a signed 10-bit value (+-16 km).
    /// Resident pages are found through a toroidal 64x32x64 table indexed by coord & (63, 31, 63); each entry holds slot + 1
    /// (0: none) in bits 0-11 and the exact tag of the coordinate's high bits in bits 12-24, so an entry answers only for the
    /// page it was written for.
    /// </summary>
    public static class PageAddress
    {
        public const float PageSize = 32.0f;
        public const int TableSizeX = 64, TableSizeY = 32, TableSizeZ = 64;
        public const int CoordinateMin = -512, CoordinateMax = 511;
        public const int MaxSlots = 4095;
        // How far a surface point, a surfel or a ray's hit, moves along its surface's normal before its page and cell are chosen
        // (meters; GI_SURFACE_BIAS in the shaders). A surface that lies on a page face, a floor at height 0 above all, then
        // has its surfels and its hits in one page whichever way its hits round. The height whose hits still round to either
        // side is this far behind a face, a distance nobody authors.
        public const float SurfaceBias = 0.0137f;

        public static PageCoord CoordOf(Vector3 position)
        {
            return new PageCoord((int)MathF.Floor(position.X / PageSize), (int)MathF.Floor(position.Y / PageSize), (int)MathF.Floor(position.Z / PageSize));
        }

        public static Vector3 OriginOf(PageCoord coord) => new Vector3(coord.x, coord.y, coord.z) * PageSize;

        // The table texel of a coordinate (x, y, z within the table dimensions).
        public static (int x, int y, int z) TableTexel(PageCoord coord) => (coord.x & (TableSizeX - 1), coord.y & (TableSizeY - 1), coord.z & (TableSizeZ - 1));

        public static uint Tag(PageCoord coord)
        {
            return (uint)((coord.x >> 6) & 15) | ((uint)((coord.y >> 5) & 31) << 4) | ((uint)((coord.z >> 6) & 15) << 9);
        }

        public static uint TableEntry(PageCoord coord, int slot)
        {
            if ((uint)slot >= MaxSlots)
            {
                throw new ArgumentOutOfRangeException(nameof(slot), slot, "A page slot is 0..4094.");
            }
            return (uint)(slot + 1) | (Tag(coord) << 12);
        }

        // The slot an entry holds for this coordinate, or -1 when it holds none or holds another page.
        public static int SlotOf(uint entry, PageCoord coord)
        {
            uint slotPlusOne = entry & 0xFFFu;
            return slotPlusOne != 0u && (entry >> 12) == Tag(coord) ? (int)slotPlusOne - 1 : -1;
        }

        public static uint Pack(PageCoord coord) => (uint)(coord.x & 1023) | ((uint)(coord.y & 1023) << 10) | ((uint)(coord.z & 1023) << 20);

        public static PageCoord Unpack(uint packed) => new PageCoord(SignExtend10(packed & 1023u), SignExtend10((packed >> 10) & 1023u), SignExtend10((packed >> 20) & 1023u));

        private static int SignExtend10(uint value) => (int)(value << 22) >> 22;

        public static bool IsRepresentable(PageCoord coord)
            => coord.x >= CoordinateMin && coord.x <= CoordinateMax && coord.y >= CoordinateMin && coord.y <= CoordinateMax
               && coord.z >= CoordinateMin && coord.z <= CoordinateMax;
    }
}
