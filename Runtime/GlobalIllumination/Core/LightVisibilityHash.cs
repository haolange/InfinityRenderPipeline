using System;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// The content version of a light's visibility: FNV-1a over every value that changes which surfels it reaches (position,
    /// rotation, shape, range, spot angles, cast shadows, culling mask, caster layers). Color and intensity are not part of it:
    /// they change the relight, not the visibility. A visibility run produced or cooked under another hash is stale.
    /// </summary>
    public struct LightVisibilityHash
    {
        const ulong OffsetBasis = 14695981039346656037ul;
        const ulong Prime = 1099511628211ul;

        ulong m_Value;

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

        public void Add(bool data) => Add(data ? 1u : 0u);
    }
}
