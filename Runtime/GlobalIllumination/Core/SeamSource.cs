using System;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// ProbeSeamRecord.source: bits 0-14 the coarse brick's index in its page, bits 15-19 the page's offset from the
    /// destination's page ((dx + 1) + 3 (dy + 1) + 9 (dz + 1), 13 for the same page), bits 20-31 the destination's position in
    /// the coarse brick in half coarse cells (3 x 4 bits, 0-8 each).
    /// </summary>
    public static class SeamSource
    {
        public const int MaxBricksPerPage = 1 << 15;
        public const int SamePage = 13;

        public static uint Pack(int brick, int dx, int dy, int dz, int halfX, int halfY, int halfZ)
        {
            if ((uint)brick >= MaxBricksPerPage || Math.Abs(dx) > 1 || Math.Abs(dy) > 1 || Math.Abs(dz) > 1)
            {
                throw new ArgumentOutOfRangeException(nameof(brick));
            }
            uint neighbour = (uint)((dx + 1) + 3 * (dy + 1) + 9 * (dz + 1));
            return (uint)brick | neighbour << 15 | (uint)halfX << 20 | (uint)halfY << 24 | (uint)halfZ << 28;
        }

        public static int Brick(uint source) => (int)(source & 0x7FFFu);

        public static int Neighbour(uint source) => (int)((source >> 15) & 31u);

        public static (int x, int y, int z) Offset(uint source)
        {
            int neighbour = Neighbour(source);
            return (neighbour % 3 - 1, neighbour / 3 % 3 - 1, neighbour / 9 - 1);
        }
    }
}
