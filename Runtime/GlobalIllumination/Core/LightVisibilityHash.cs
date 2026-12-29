using System;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The content version of a light's visibility: FNV-1a over every value that changes which surfels it reaches (position,
    /// rotation, shape, range, spot angles, cast shadows, culling mask, caster layers). Color and intensity are not part of it:
    /// they change the relight, not the visibility. A visibility run produced or cooked under another hash is stale.
    ///
    /// Continuous values enter quantized (<see cref="AddQuantized"/>): the baker and the runtime derive a light's pose through
    /// different engine paths, and a last-bit difference must not make every cooked run stale. The steps are powers of two, so
    /// values typed in decimal do not sit on a rounding boundary.
    /// </summary>
    public struct LightVisibilityHash
    {
        private const ulong OffsetBasis = 14695981039346656037ul;
        private const ulong Prime = 1099511628211ul;

        private ulong m_Value;

        public ulong value => m_Value;

        public static LightVisibilityHash Start()
        {
            var hash = new LightVisibilityHash();
            hash.m_Value = OffsetBasis;
            return hash;
        }

        public void Add(uint data)
        {
            for (int i = 0; i < 4; ++i)
            {
                m_Value ^= (data >> (8 * i)) & 0xFFu;
                m_Value = unchecked(m_Value * Prime);
            }
        }

        public void Add(float data) => Add(unchecked((uint)BitConverter.SingleToInt32Bits(data)));

        // Lengths and positions (meters): 1 / 1024. Unit directions, cosines and tangents: 1 / 8192.
        public const float LengthStep = 1.0f / 1024.0f;
        public const float DirectionStep = 1.0f / 8192.0f;

        public void AddQuantized(float data, float step)
        {
            long quantized = (long)Math.Round((double)data / step, MidpointRounding.ToEven);
            Add(unchecked((uint)quantized));
            Add(unchecked((uint)(quantized >> 32)));
        }

        public void Add(bool data) => Add(data ? 1u : 0u);
    }
}
