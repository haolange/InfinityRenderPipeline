using System;
using System.Numerics;

namespace InfinityTech.Rendering.GlobalIllumination
{
    /// <summary>
    /// Makes one gather source of all rays of a probe that name the same surfel, cluster or sky direction, with the number of
    /// those rays and their mean direction, so every source weighs its exact solid angle. When there are more than the probe's
    /// list holds, the clusters that fewest rays meet take the place of the surfaces they hold until it fits; surfaces without one join the kept source of the same kind nearest in direction, never a lamp or the
    /// sky, whose light must not be lost or multiplied. GlobalIlluminationTransport.urtshader
    /// merges alike. One instance serves many probes, one at a time.
    /// </summary>
    public sealed class ProbeSourceMerge
    {
        public enum EKind : byte { Sky, Surface, Emissive }

        // More than any probe keeps (GlobalIlluminationProfile.sourcesPerProbe), so that the choice sees nearly all. Surfaces that
        // do not emit leave the last entries to lamps, and both leave room for every sky direction.
        public const int Capacity = EmissiveCapacity + GatherSamples.SkyDirectionCount;
        public const int EmissiveCapacity = 144;
        public const int SurfaceCapacity = 128;
        // What a full table shrinks to while rays still come.
        private const int ShrunkCount = 64;

        private readonly uint[] m_Keys = new uint[Capacity];
        private readonly EKind[] m_Kinds = new EKind[Capacity];
        private readonly int[] m_Counts = new int[Capacity];
        private readonly Vector3[] m_Directions = new Vector3[Capacity];
        private readonly bool[] m_Kept = new bool[Capacity];
        // While the list shrinks: the next larger cluster around each entry, and how many rays name it or what it directly holds.
        private readonly uint[] m_Parents = new uint[Capacity];
        private readonly int[] m_ClusterCounts = new int[Capacity];
        private int m_Count;
        private bool m_Shrunk;
        private Func<uint, uint> m_ParentOf;

        /// <param name="parentOf">The next larger cluster around a surface source, ProbeSourceReference.Absorb for none.</param>
        public void Begin(Func<uint, uint> parentOf)
        {
            m_ParentOf = parentOf;
            m_Count = 0;
            m_Shrunk = false;
        }

        /// <summary>An open ray.</summary>
        public void AddSky(Vector3 direction) => Add(ProbeSourceReference.Absorb | (uint)GatherSamples.SkyDirection(direction), EKind.Sky, direction);

        /// <summary>A ray that names a surface. A ray that names nothing is not added: it absorbs.</summary>
        public void AddSurface(uint reference, bool emissive, Vector3 direction) => Add(reference, emissive ? EKind.Emissive : EKind.Surface, direction);

        private void Add(uint key, EKind kind, Vector3 direction)
        {
            int entry = Find(key, kind);
            if (entry < 0 && m_Count >= (kind == EKind.Surface ? SurfaceCapacity : kind == EKind.Emissive ? EmissiveCapacity : Capacity))
            {
                Shrink(ShrunkCount);
                m_Shrunk = true;
                entry = Find(key, kind);
                if (entry < 0 && m_Count >= SurfaceCapacity)
                {
                    // Surfaces without clusters fill the table.
                    entry = Nearest(kind, direction, false);
                    if (entry < 0)
                    {
                        return;
                    }
                }
            }
            if (entry < 0)
            {
                entry = m_Count++;
                m_Keys[entry] = key;
                m_Kinds[entry] = kind;
                m_Counts[entry] = 0;
                m_Directions[entry] = Vector3.Zero;
                m_Kept[entry] = false;
            }
            m_Counts[entry]++;
            m_Directions[entry] += direction;
        }

        // The entry a ray's key belongs to: its own, or once the table shrank that of a cluster around it. -1 for none.
        private int Find(uint key, EKind kind)
        {
            while (key != ProbeSourceReference.Absorb || kind == EKind.Sky)
            {
                for (int i = 0; i < m_Count; ++i)
                {
                    if (m_Keys[i] == key)
                    {
                        return i;
                    }
                }
                if (!m_Shrunk || kind == EKind.Sky)
                {
                    break;
                }
                key = m_ParentOf(key);
            }
            return -1;
        }

        /// <summary>Writes the probe's sources to the front of the list and absorbed ones after them.</summary>
        public void Resolve(Span<ProbeSourceRecord> sources)
        {
            Shrink(sources.Length);
            int kept = 0;
            for (; kept < sources.Length; ++kept)
            {
                int best = -1;
                for (int i = 0; i < m_Count; ++i)
                {
                    if (!m_Kept[i] && (best < 0 || Rank(i) > Rank(best)))
                    {
                        best = i;
                    }
                }
                if (best < 0)
                {
                    break;
                }
                m_Kept[best] = true;
            }
            for (int i = 0; i < m_Count; ++i)
            {
                int target = m_Kept[i] ? -1 : Nearest(m_Kinds[i], m_Directions[i], true);
                if (target >= 0)
                {
                    m_Counts[target] += m_Counts[i];
                    m_Directions[target] += m_Directions[i];
                }
            }
            int written = 0;
            for (int i = 0; i < m_Count; ++i)
            {
                if (m_Kept[i])
                {
                    sources[written++] = ProbeSourceRecord.Create(m_Kinds[i] == EKind.Sky ? ProbeSourceReference.Sky : m_Keys[i], m_Counts[i], m_Directions[i]);
                }
            }
            sources.Slice(written).Fill(new ProbeSourceRecord { reference = ProbeSourceReference.Absorb });
        }

        // Puts the clusters that fewest rays meet in the place of what they hold until at most count entries are left, or none has
        // a cluster around it.
        private void Shrink(int count)
        {
            if (m_Count > count)
            {
                for (int i = 0; i < m_Count; ++i)
                {
                    m_Parents[i] = m_Kinds[i] == EKind.Sky ? ProbeSourceReference.Absorb : m_ParentOf(m_Keys[i]);
                }
                for (int i = 0; i < m_Count; ++i)
                {
                    m_ClusterCounts[i] = ClusterCount(m_Parents[i]);
                }
            }
            while (m_Count > count)
            {
                int least = -1;
                for (int i = 0; i < m_Count; ++i)
                {
                    if (m_Parents[i] != ProbeSourceReference.Absorb && (least < 0 || m_ClusterCounts[i] < m_ClusterCounts[least]))
                    {
                        least = i;
                    }
                }
                if (least < 0)
                {
                    break;
                }
                MergeCluster(m_Parents[least], m_Kinds[least], m_ParentOf(m_Parents[least]));
            }
        }

        // How many rays name a cluster or what it directly holds.
        private int ClusterCount(uint cluster)
        {
            int count = 0;
            for (int i = 0; i < m_Count; ++i)
            {
                count += cluster != ProbeSourceReference.Absorb && (m_Keys[i] == cluster || m_Parents[i] == cluster) ? m_Counts[i] : 0;
            }
            return count;
        }

        // One entry for the cluster in place of every entry that is it or that it directly holds: their rays then read one mean,
        // not a mean beside some of its parts. A cluster holds emissive surfaces or others, never both.
        private void MergeCluster(uint cluster, EKind kind, uint parent)
        {
            int count = 0, remaining = 0;
            Vector3 direction = Vector3.Zero;
            for (int i = 0; i < m_Count; ++i)
            {
                if (m_Keys[i] == cluster || m_Parents[i] == cluster)
                {
                    count += m_Counts[i];
                    direction += m_Directions[i];
                    continue;
                }
                m_Keys[remaining] = m_Keys[i];
                m_Kinds[remaining] = m_Kinds[i];
                m_Counts[remaining] = m_Counts[i];
                m_Directions[remaining] = m_Directions[i];
                m_Parents[remaining] = m_Parents[i];
                m_ClusterCounts[remaining] = m_ClusterCounts[i];
                remaining++;
            }
            m_Keys[remaining] = cluster;
            m_Kinds[remaining] = kind;
            m_Counts[remaining] = count;
            m_Directions[remaining] = direction;
            m_Parents[remaining] = parent;
            m_Count = remaining + 1;
            // Only the next cluster's rays changed.
            int parentCount = ClusterCount(parent);
            for (int i = 0; i < m_Count; ++i)
            {
                m_ClusterCounts[i] = i == remaining || m_Parents[i] == parent ? parentCount : m_ClusterCounts[i];
            }
        }

        private int Rank(int entry) => m_Counts[entry] + (m_Kinds[entry] == EKind.Surface ? 0 : 1 << 16);

        // The entry of the kind (kept ones only, or any) whose mean direction is nearest, -1 when there is none.
        private int Nearest(EKind kind, Vector3 direction, bool keptOnly)
        {
            int nearest = -1;
            float best = float.MinValue;
            for (int i = 0; i < m_Count; ++i)
            {
                if (m_Kinds[i] != kind || (keptOnly && !m_Kept[i]))
                {
                    continue;
                }
                float alignment = Vector3.Dot(m_Directions[i], direction) / MathF.Max(m_Directions[i].Length(), 1e-6f);
                if (alignment > best)
                {
                    best = alignment;
                    nearest = i;
                }
            }
            return nearest;
        }
    }
}
