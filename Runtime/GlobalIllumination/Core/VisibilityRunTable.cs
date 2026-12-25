using System;
using System.Collections.Generic;

namespace InfinityTech.Rendering.GlobalIllumination
{
    public enum EVisibilityRunState : byte
    {
        // No producer has written the run's values (and no cooked value matched): weight 0.
        Unproduced = 0,
        // Produced for the light's current visibility hash and the current static caster revision: weight 1.
        Valid = 1,
        // The light casts no shadow: V = 1 without reading the cache, weight 1.
        Constant = 2,
        // Produced for an earlier hash or caster revision, or by a sweep whose target moved while it ran: weight 1 (lagging)
        // while a producer refreshes it, else 0.
        Stale = 3,
        // The cache had no room for the run: weight 0.
        Dropped = 4,
    }

    /// <summary>One run: the visibility of one light at the surfels of one page, VisibilityCache[valueBase + surfel].</summary>
    public struct VisibilityRun
    {
        public int page;
        public ulong lightKey;
        public int surfelCount;
        // -1 when the run was dropped.
        public int valueBase;
        public bool castsShadow;
        public bool produced;
        public ulong producedHash;
        public uint producedRevision;
        // Every value of the last completed production was written for (producedHash, producedRevision).
        public bool producedClean;
        // The refresh in progress: the next surfel, the target of its latest segment, and whether every segment so far had
        // that target.
        public int sweepCursor;
        public ulong sweepHash;
        public uint sweepRevision;
        public bool sweepClean;
    }

    /// <summary>
    /// The visibility cache's runs. One fact, V(surfel, light), one representation; producers (cooked load, ray or shadow-map
    /// backend) only stage what they write. A cooked upload produces a whole run at once; a runtime producer sweeps it in
    /// segments within its per-frame surfel budget, continuing where the last committed segment stopped. A sweep that
    /// reaches the run's end produces it for its latest target, clean when every segment had that target; a segment that
    /// writes a produced run for another target leaves its production unclean (Stale whatever the light does next). A run's state is a
    /// function of what it was produced for and the light's live hash and the static caster revision; any static caster
    /// change restales every run (no caster journal). A whole-run production in a frame that rolls back becomes Unproduced
    /// (the GPU may have written part of it); a rolled-back segment leaves the run as it was, its values written for a newer
    /// target, which a lagging stale run tolerates and an unproduced run does not weigh. Removed runs return their value
    /// range after the reuse fence (<see cref="CloseRetireBatch"/>).
    /// </summary>
    public sealed class VisibilityRunTable
    {
        public const int MaxRunsPerPage = 64;

        private readonly RangeAllocator m_Values;
        private readonly List<VisibilityRun> m_Runs = new List<VisibilityRun>();
        private readonly Stack<int> m_FreeRuns = new Stack<int>();
        private readonly List<bool> m_Alive = new List<bool>();
        private readonly List<(int run, ulong hash, uint revision, bool clean)> m_StagedProduced = new List<(int, ulong, uint, bool)>();
        private readonly List<(int run, ulong hash, uint revision, int count)> m_StagedSegments = new List<(int, ulong, uint, int)>();
        private readonly RetireQueue<(int start, int length)> m_Retired = new RetireQueue<(int, int)>();
        // Runs restaled this frame: a production staged in the same frame (before the change was seen) is not clean.
        private readonly HashSet<int> m_RestaledThisFrame = new HashSet<int>();

        public VisibilityRunTable(int valueCapacity)
        {
            m_Values = new RangeAllocator(valueCapacity);
        }

        public int runCapacity => m_Runs.Count;

        public bool IsAlive(int run) => run < m_Alive.Count && m_Alive[run];

        public VisibilityRun Run(int run) => m_Runs[run];

        /// <summary>Creates an unproduced run; a light that casts no shadow needs no values.</summary>
        public int Add(int page, ulong lightKey, int surfelCount, bool castsShadow)
        {
            int valueBase = -1;
            if (castsShadow && !m_Values.TryAllocate(surfelCount, out valueBase))
            {
                valueBase = -1;
            }
            var record = new VisibilityRun { page = page, lightKey = lightKey, surfelCount = surfelCount, valueBase = valueBase, castsShadow = castsShadow };
            int run;
            if (m_FreeRuns.Count > 0)
            {
                run = m_FreeRuns.Pop();
                m_Runs[run] = record;
                m_Alive[run] = true;
            }
            else
            {
                run = m_Runs.Count;
                m_Runs.Add(record);
                m_Alive.Add(true);
            }
            return run;
        }

        /// <summary>Removes a run; its values stay reserved until the open retire batch is released.</summary>
        public void Remove(int run)
        {
            if (!IsAlive(run))
            {
                throw new InvalidOperationException($"Visibility run {run} is not alive.");
            }
            VisibilityRun record = m_Runs[run];
            if (record.valueBase >= 0)
            {
                m_Retired.Add((record.valueBase, record.surfelCount));
            }
            m_Alive[run] = false;
            m_FreeRuns.Push(run);
        }

        /// <summary>The light's shadow setting changed: the run keeps its key and reallocates or frees its values.</summary>
        public void SetCastsShadow(int run, bool castsShadow)
        {
            VisibilityRun record = m_Runs[run];
            if (record.castsShadow == castsShadow)
            {
                return;
            }
            if (record.valueBase >= 0)
            {
                m_Retired.Add((record.valueBase, record.surfelCount));
                record.valueBase = -1;
            }
            if (castsShadow && !m_Values.TryAllocate(record.surfelCount, out record.valueBase))
            {
                record.valueBase = -1;
            }
            record.castsShadow = castsShadow;
            record.produced = false;
            record.sweepCursor = 0;
            m_Runs[run] = record;
        }

        /// <summary>
        /// Gives a dropped run its values once the cache has room again (ranges come back after the reuse fence). True when
        /// the run has values after the call; a run that gains them is unproduced.
        /// </summary>
        public bool TryAllocateValues(int run)
        {
            VisibilityRun record = m_Runs[run];
            if (!record.castsShadow || record.valueBase >= 0)
            {
                return record.valueBase >= 0;
            }
            if (!m_Values.TryAllocate(record.surfelCount, out record.valueBase))
            {
                return false;
            }
            record.produced = false;
            record.sweepCursor = 0;
            m_Runs[run] = record;
            return true;
        }

        public EVisibilityRunState Evaluate(int run, ulong liveHash, uint casterRevision)
        {
            VisibilityRun record = m_Runs[run];
            if (!record.castsShadow)
            {
                return EVisibilityRunState.Constant;
            }
            if (record.valueBase < 0)
            {
                return EVisibilityRunState.Dropped;
            }
            if (!record.produced)
            {
                return EVisibilityRunState.Unproduced;
            }
            return record.producedClean && record.producedHash == liveHash && record.producedRevision == casterRevision ? EVisibilityRunState.Valid : EVisibilityRunState.Stale;
        }

        /// <summary>Whether the relight uses the run's values (the weight bit of SurfelVisibilityRun).</summary>
        public static bool Weight(EVisibilityRunState state, bool refreshing) => state switch
        {
            EVisibilityRunState.Valid => true,
            EVisibilityRunState.Constant => true,
            EVisibilityRunState.Stale => refreshing,
            _ => false,
        };

        /// <summary>
        /// Stages that this frame's work writes the next count values of the run's sweep (from <see cref="VisibilityRun.sweepCursor"/>)
        /// for (hash, revision). True when the segment reaches the run's end, so the run is produced once the frame commits.
        /// One segment per run and frame.
        /// </summary>
        public bool StageSegment(int run, ulong hash, uint revision, int count)
        {
            VisibilityRun record = m_Runs[run];
            if (!IsAlive(run) || record.valueBase < 0 || count <= 0 || record.sweepCursor + count > record.surfelCount)
            {
                throw new InvalidOperationException($"Visibility run {run} has no such segment to produce.");
            }
            m_StagedSegments.Add((run, hash, revision, count));
            return record.sweepCursor + count == record.surfelCount;
        }

        /// <summary>
        /// Stages that this frame's work writes the run's values for (hash, revision). Not clean when the producer did not see
        /// every occluder (cooked values under an occluder only the runtime knows): the run is then Stale once produced.
        /// </summary>
        public void StageProduced(int run, ulong hash, uint revision, bool clean)
        {
            if (!IsAlive(run) || m_Runs[run].valueBase < 0)
            {
                throw new InvalidOperationException($"Visibility run {run} has no values to produce.");
            }
            m_StagedProduced.Add((run, hash, revision, clean));
        }

        public void Commit()
        {
            foreach ((int run, ulong hash, uint revision, bool clean) in m_StagedProduced)
            {
                if (!IsAlive(run))
                {
                    continue;
                }
                VisibilityRun record = m_Runs[run];
                record.produced = true;
                record.producedHash = hash;
                record.producedRevision = revision;
                record.producedClean = clean && !m_RestaledThisFrame.Contains(run);
                record.sweepCursor = 0;
                m_Runs[run] = record;
            }
            m_StagedProduced.Clear();
            foreach ((int run, ulong hash, uint revision, int count) in m_StagedSegments)
            {
                if (!IsAlive(run))
                {
                    continue;
                }
                VisibilityRun record = m_Runs[run];
                if (record.sweepCursor == 0)
                {
                    record.sweepClean = true;
                }
                else if (record.sweepHash != hash || record.sweepRevision != revision)
                {
                    record.sweepClean = false;
                }
                record.sweepHash = hash;
                record.sweepRevision = revision;
                record.sweepCursor += count;
                // The run's values now mix targets: it may not become Valid again before a sweep completes.
                record.producedClean &= !WritesAnotherTarget(record, hash, revision);
                if (record.sweepCursor >= record.surfelCount)
                {
                    record.produced = true;
                    record.producedHash = hash;
                    record.producedRevision = revision;
                    record.producedClean = record.sweepClean;
                    record.sweepCursor = 0;
                }
                m_Runs[run] = record;
            }
            m_StagedSegments.Clear();
            m_RestaledThisFrame.Clear();
        }

        // The GPU may have written part of a staged run: it is Unproduced until a producer writes it again. A rolled-back
        // segment may have written its surfels for its target, so a produced run with another target is no longer clean.
        public void Rollback()
        {
            foreach ((int run, _, _, _) in m_StagedProduced)
            {
                if (!IsAlive(run))
                {
                    continue;
                }
                VisibilityRun record = m_Runs[run];
                record.produced = false;
                m_Runs[run] = record;
            }
            m_StagedProduced.Clear();
            foreach ((int run, ulong hash, uint revision, _) in m_StagedSegments)
            {
                if (!IsAlive(run))
                {
                    continue;
                }
                VisibilityRun record = m_Runs[run];
                record.producedClean &= !WritesAnotherTarget(record, hash, revision);
                m_Runs[run] = record;
            }
            m_StagedSegments.Clear();
            m_RestaledThisFrame.Clear();
        }

        private static bool WritesAnotherTarget(in VisibilityRun record, ulong hash, uint revision) =>
            record.produced && (record.producedHash != hash || record.producedRevision != revision);

        /// <summary>
        /// An input of the run's values changed outside its target: an occluder where it can shadow the run's light on its page
        /// (VisibilityDirty), or the page's runtime surfels. A produced run turns Stale (weighed with lag while a producer
        /// refreshes it), and a sweep in progress can no longer complete clean.
        /// </summary>
        public void Restale(int run)
        {
            m_RestaledThisFrame.Add(run);
            VisibilityRun record = m_Runs[run];
            record.producedClean = false;
            record.sweepClean = false;
            m_Runs[run] = record;
        }

        /// <summary>A directory whose pages moved: every alive run's page becomes newOf[page] (its runs were kept with it).</summary>
        public void RemapPages(ReadOnlySpan<int> newOf)
        {
            for (int run = 0; run < m_Runs.Count; ++run)
            {
                if (m_Alive[run])
                {
                    VisibilityRun record = m_Runs[run];
                    record.page = newOf[record.page];
                    m_Runs[run] = record;
                }
            }
        }

        /// <summary>The queue may have written any run: every produced run becomes Unproduced.</summary>
        public void InvalidateAll()
        {
            for (int run = 0; run < m_Runs.Count; ++run)
            {
                if (m_Alive[run])
                {
                    VisibilityRun record = m_Runs[run];
                    record.produced = false;
                    record.sweepCursor = 0;
                    m_Runs[run] = record;
                }
            }
            m_StagedProduced.Clear();
            m_StagedSegments.Clear();
        }

        public int CloseRetireBatch() => m_Retired.Close();

        public void ReleaseRetireBatch(int ticket)
        {
            List<(int start, int length)> batch = m_Retired.Take(ticket);
            foreach ((int start, int length) in batch)
            {
                m_Values.Release(start, length);
            }
            m_Retired.Recycle(batch);
        }
    }
}
