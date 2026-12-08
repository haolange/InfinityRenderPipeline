using System.Collections.Generic;
using UnityEngine;

namespace InfinityTech.Rendering.LightPipeline
{
    /// <summary>
    /// Per (light, camera) local shadow tiers, so one camera's view never moves another camera's tiers. Two layers:
    /// the desired tier follows projected size through a hysteresis deadband and a cooldown; the assigned tier is what the
    /// atlas granted last time, which ranks the light as an incumbent and caps upgrades for a cooldown after it changed.
    /// Cooldowns run on FrameContext.realtime, so they elapse in Edit mode; stale entries are pruned by frame.
    /// Zero steady-state managed heap allocation.
    /// </summary>
    internal sealed class ShadowResolutionHistory
    {
        public const double CooldownSeconds = 0.25;
        public const int PruneFrames = 120;
        public const float UpgradeHysteresis = 1.25f;
        public const float DowngradeHysteresis = 0.75f;
        // Sort-score factor of a light that holds a tile, so a newcomer must clearly outrank it to take its place.
        public const float IncumbentScoreBias = 1.25f;

        struct Entry
        {
            public int resolution;
            public double changeTime;
            // 0 when the light holds no tile: never assigned, or dropped by its last allocation.
            public int assignedResolution;
            public double assignedChangeTime;
            public int lastSeenFrame;
        }

        readonly Dictionary<(ulong, ulong), Entry> m_Entries = new Dictionary<(ulong, ulong), Entry>(64);
        readonly List<(ulong, ulong)> m_PruneScratch = new List<(ulong, ulong)>(64);
        int m_LastPrunedFrame = int.MinValue;

        public int EntryCount => m_Entries.Count;

        public void Clear()
        {
            m_Entries.Clear();
            m_PruneScratch.Clear();
            m_LastPrunedFrame = int.MinValue;
        }

        public static int CapResolutionForFaceCount(int maxTile, int minTile, int atlasResolution, int faceCount)
        {
            if (faceCount <= 1)
                return Mathf.Max(minTile, maxTile);
            int cubeCap = ShadowAtlasLayout.PreviousPowerOfTwo(Mathf.Max(minTile, atlasResolution / 4));
            return Mathf.Clamp(Mathf.Min(maxTile, cubeCap), minTile, Mathf.Max(minTile, maxTile));
        }

        public static int TargetTierFromProjectedPixels(float projectedPixels, int minTile, int maxTile)
        {
            minTile = ShadowAtlasLayout.PreviousPowerOfTwo(Mathf.Max(1, minTile));
            maxTile = ShadowAtlasLayout.PreviousPowerOfTwo(Mathf.Max(minTile, maxTile));
            if (!(projectedPixels > 0f) || float.IsNaN(projectedPixels))
                return minTile;

            int tier = minTile;
            while (tier < maxTile && projectedPixels >= tier * 1.5f)
                tier <<= 1;
            return Mathf.Clamp(tier, minTile, maxTile);
        }

        // The desired tier: the projected-size tier, changed only past the hysteresis deadband and once the cooldown since
        // the last change has elapsed.
        public int Resolve(
            ulong lightId,
            ulong cameraId,
            float projectedPixels,
            int faceCount,
            int minTile,
            int maxTile,
            int atlasResolution,
            double time,
            int frame)
        {
            minTile = ShadowAtlasLayout.PreviousPowerOfTwo(Mathf.Max(1, minTile));
            int effectiveMax = CapResolutionForFaceCount(maxTile, minTile, atlasResolution, faceCount);
            int target = TargetTierFromProjectedPixels(projectedPixels, minTile, effectiveMax);

            var key = (lightId, cameraId);
            if (!m_Entries.TryGetValue(key, out Entry entry))
            {
                m_Entries[key] = new Entry { resolution = target, changeTime = time, lastSeenFrame = frame };
                PruneIfDue(frame);
                return target;
            }

            // Clamp the stored tier into the current bounds if atlas settings changed.
            int current = Mathf.Clamp(ShadowAtlasLayout.PreviousPowerOfTwo(Mathf.Max(minTile, entry.resolution)), minTile, effectiveMax);
            entry.lastSeenFrame = frame;

            if (time - entry.changeTime >= CooldownSeconds && target != current)
            {
                bool crossed = target > current
                    ? projectedPixels >= current * 1.5f * UpgradeHysteresis
                    : projectedPixels <= current * 0.75f * DowngradeHysteresis;
                if (crossed)
                {
                    current = target;
                    entry.changeTime = time;
                }
            }

            entry.resolution = current;
            m_Entries[key] = entry;
            PruneIfDue(frame);
            return current;
        }

        // The tier the light may take this allocation: resolution, capped at its assigned tier while that tier is younger
        // than the cooldown. Downgrades pass at once; a light that holds no tile is not capped. incumbent is true when the
        // light holds a tile from this camera's last allocation.
        public int CapUpgrade(ulong lightId, ulong cameraId, int resolution, double time, out bool incumbent)
        {
            incumbent = false;
            if (!m_Entries.TryGetValue((lightId, cameraId), out Entry entry) || entry.assignedResolution <= 0)
                return resolution;

            incumbent = true;
            return time - entry.assignedChangeTime < CooldownSeconds ? Mathf.Min(resolution, entry.assignedResolution) : resolution;
        }

        // Records the tile the atlas granted (0 for a candidate that got none). The change time moves only when the tier does.
        public void CommitAssigned(ulong lightId, ulong cameraId, int resolution, double time, int frame)
        {
            var key = (lightId, cameraId);
            if (!m_Entries.TryGetValue(key, out Entry entry))
                entry = new Entry { resolution = resolution, changeTime = time };

            if (entry.assignedResolution != resolution)
            {
                entry.assignedResolution = resolution;
                entry.assignedChangeTime = time;
            }
            entry.lastSeenFrame = frame;
            m_Entries[key] = entry;
            PruneIfDue(frame);
        }

        void PruneIfDue(int frame)
        {
            if (frame == m_LastPrunedFrame || (m_LastPrunedFrame != int.MinValue && frame - m_LastPrunedFrame < PruneFrames))
                return;

            m_LastPrunedFrame = frame;
            if (m_Entries.Count == 0)
                return;

            m_PruneScratch.Clear();
            foreach (var pair in m_Entries)
            {
                if (frame - pair.Value.lastSeenFrame >= PruneFrames || frame < pair.Value.lastSeenFrame)
                    m_PruneScratch.Add(pair.Key);
            }
            for (int i = 0; i < m_PruneScratch.Count; ++i)
                m_Entries.Remove(m_PruneScratch[i]);
            m_PruneScratch.Clear();
        }
    }
}
