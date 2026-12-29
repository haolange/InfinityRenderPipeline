using System;

namespace InfinityTech.Rendering.GlobalIllumination
{
    // The integer coordinate of a 32 m world page (PageAddress).
    public readonly struct PageCoord : IEquatable<PageCoord>
    {
        public readonly int x, y, z;

        public PageCoord(int x, int y, int z)
        {
            this.x = x;
            this.y = y;
            this.z = z;
        }

        public bool Equals(PageCoord other) => x == other.x && y == other.y && z == other.z;
        public override bool Equals(object obj) => obj is PageCoord other && Equals(other);
        public override int GetHashCode() => unchecked((x * 73856093) ^ (y * 19349663) ^ (z * 83492791));
        public override string ToString() => $"({x}, {y}, {z})";
    }
}
