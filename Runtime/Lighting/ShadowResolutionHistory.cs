using System.Collections.Generic;
using UnityEngine;

namespace InfinityTech.Rendering.LightPipeline
{
    /// <summary>
    /// Per (light, camera) local shadow tiers, so one camera's view never moves another camera's tiers. Two layers:
    /// the desired tier follows projected size through a hysteresis deadband and a cooldown; the assigned tier is what the
    /// camera's previous allocation granted, which ranks the light as an incumbent and caps upgrades for a cooldown after it
    /// changed. An assigned tier carries the serial of the allocation that granted it and reads as no tile unless that is
    /// the camera's previous allocation; serials are unique across cameras and never reused.
    /// Cooldowns run on FrameContext.realtime, so they elapse in Edit mode; stale entries and cameras are pruned by frame.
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

        private struct Entry
        {
            public int resolution;
            public double changeTime;
            // The tile granted by allocation assignedSerial, 0 for none; current only while assignedSerial is the camera's
            // previous allocation (CurrentAssigned).
            public int assignedResolution;
            public long assignedSerial;
            public double assignedChangeTime;
            public int lastSeenFrame;
        }

        private struct CameraAllocation
        {
            public long serial;
            public int lastSeenFrame;
        }

        // One allocation of a camera's local shadows: its own serial and the camera's previous allocation (0 for none).
        public readonly struct Allocation
        {
            public readonly long serial;
            public readonly long previousSerial;
            public bool readOnly => serial == 0;

            public Allocation(long serial, long previousSerial)
            {
                this.serial = serial;
                this.previousSerial = previousSerial;
            }
        }

        private readonly Dictionary<(ulong, ulong), Entry> m_Entries = new Dictionary<(ulong, ulong), Entry>(64);
        private readonly List<(ulong, ulong)> m_PruneScratch = new List<(ulong, ulong)>(64);
        private readonly Dictionary<ulong, CameraAllocation> m_Cameras = new Dictionary<ulong, CameraAllocation>(8);
        private readonly List<ulong> m_CameraPruneScratch = new List<ulong>(8);
        private long m_LastSerial;
        private int m_LastPrunedFrame = int.MinValue;

        public int EntryCount => m_Entries.Count;

        public void Clear()
        {
            m_Entries.Clear();
            m_PruneScratch.Clear();
            m_Cameras.Clear();
            m_CameraPruneScratch.Clear();
            m_LastSerial = 0;
            m_LastPrunedFrame = int.MinValue;
        }

        // Opens one allocation of the camera's local shadows, which CapUpgrade and CommitAssigned take. Every allocation opens
        // one, also one that grants no tile, so a tile from an earlier allocation never reads as held.
        public Allocation BeginAllocation(ulong cameraId, int frame, bool readOnly = false)
        {
            m_Cameras.TryGetValue(cameraId, out CameraAllocation camera);
            if (readOnly) return new Allocation(0, camera.serial);
            var allocation = new Allocation(++m_LastSerial, camera.serial);
            m_Cameras[cameraId] = new CameraAllocation { serial = allocation.serial, lastSeenFrame = frame };
            PruneIfDue(frame);
            return allocation;
        }

        private static int CurrentAssigned(in Entry entry, in Allocation allocation)
            => entry.assignedSerial != 0 && entry.assignedSerial == allocation.previousSerial ? entry.assignedResolution : 0;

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
            int frame,
            bool readOnly = false)
        {
            minTile = ShadowAtlasLayout.PreviousPowerOfTwo(Mathf.Max(1, minTile));
            int effectiveMax = CapResolutionForFaceCount(maxTile, minTile, atlasResolution, faceCount);
            int target = TargetTierFromProjectedPixels(projectedPixels, minTile, effectiveMax);

            var key = (lightId, cameraId);
            if (!m_Entries.TryGetValue(key, out Entry entry))
            {
                if (readOnly) return target;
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

            if (readOnly) return current;
            entry.resolution = current;
            m_Entries[key] = entry;
            PruneIfDue(frame);
            return current;
        }

        // The tier the light may take in this allocation: resolution, capped at its assigned tier while that tier is younger
        // than the cooldown. Downgrades pass at once; a light that holds no tile is not capped. incumbent is true when the
        // light holds a tile from this camera's previous allocation.
        public int CapUpgrade(ulong lightId, ulong cameraId, in Allocation allocation, int resolution, double time, out bool incumbent)
        {
            incumbent = false;
            if (!m_Entries.TryGetValue((lightId, cameraId), out Entry entry))
                return resolution;
            int assigned = CurrentAssigned(entry, allocation);
            if (assigned <= 0)
                return resolution;

            incumbent = true;
            return time - entry.assignedChangeTime < CooldownSeconds ? Mathf.Min(resolution, assigned) : resolution;
        }

        // Records the tile this allocation granted (0 for a candidate that got none). The change time moves only when the tier
        // differs from the one held, and a light that held no tile held 0.
        public void CommitAssigned(ulong lightId, ulong cameraId, in Allocation allocation, int resolution, double time, int frame)
        {
            if (allocation.readOnly) return;
            var key = (lightId, cameraId);
            if (!m_Entries.TryGetValue(key, out Entry entry))
                entry = new Entry { resolution = resolution, changeTime = time };

            if (CurrentAssigned(entry, allocation) != resolution)
            {
                entry.assignedChangeTime = time;
            }
            entry.assignedResolution = resolution;
            entry.assignedSerial = allocation.serial;
            entry.lastSeenFrame = frame;
            m_Entries[key] = entry;
            PruneIfDue(frame);
        }

        private void PruneIfDue(int frame)
        {
            if (frame == m_LastPrunedFrame || (m_LastPrunedFrame != int.MinValue && frame - m_LastPrunedFrame < PruneFrames))
                return;

            m_LastPrunedFrame = frame;
            m_PruneScratch.Clear();
            foreach (var pair in m_Entries)
            {
                if (frame - pair.Value.lastSeenFrame >= PruneFrames || frame < pair.Value.lastSeenFrame)
                    m_PruneScratch.Add(pair.Key);
            }
            for (int i = 0; i < m_PruneScratch.Count; ++i)
                m_Entries.Remove(m_PruneScratch[i]);
            m_PruneScratch.Clear();

            // A camera that returns after pruning has no previous allocation; serials are never reused, so its leftover
            // entries never read as held.
            m_CameraPruneScratch.Clear();
            foreach (var pair in m_Cameras)
            {
                if (frame - pair.Value.lastSeenFrame >= PruneFrames || frame < pair.Value.lastSeenFrame)
                    m_CameraPruneScratch.Add(pair.Key);
            }
            for (int i = 0; i < m_CameraPruneScratch.Count; ++i)
                m_Cameras.Remove(m_CameraPruneScratch[i]);
            m_CameraPruneScratch.Clear();
        }
    }
}
