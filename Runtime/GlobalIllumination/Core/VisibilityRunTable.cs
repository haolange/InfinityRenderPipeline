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
        // Produced for an earlier hash or caster revision: weight 1 (lagging) while a producer refreshes it, else 0.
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
    }

    /// <summary>
    /// The visibility cache's runs. One fact, V(surfel, light), one representation; producers (cooked load, ray or shadow-map
    /// backend) only stage "this run now holds values for (hash, revision)". A run's state is a function of what it was
    /// produced for and the light's live hash and the static caster revision; any static caster change restales every run
    /// (no caster journal). A run produced in a frame that rolls back becomes Unproduced: the GPU may have written part of it.
    /// Removed runs return their value range after the reuse fence (<see cref="CloseRetireBatch"/>).
    /// </summary>
    public sealed class VisibilityRunTable
    {
        public const int MaxRunsPerPage = 64;

        readonly RangeAllocator m_Values;
        readonly List<VisibilityRun> m_Runs = new List<VisibilityRun>();
        readonly Stack<int> m_FreeRuns = new Stack<int>();
        readonly List<bool> m_Alive = new List<bool>();
        readonly List<(int run, ulong hash, uint revision)> m_StagedProduced = new List<(int, ulong, uint)>();
        readonly RetireQueue<(int start, int length)> m_Retired = new RetireQueue<(int, int)>();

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
            return record.producedHash == liveHash && record.producedRevision == casterRevision ? EVisibilityRunState.Valid : EVisibilityRunState.Stale;
        }

        /// <summary>Whether the relight uses the run's values (the weight bit of SurfelVisibilityRun).</summary>
        public static bool Weight(EVisibilityRunState state, bool refreshing) => state switch
        {
            EVisibilityRunState.Valid => true,
            EVisibilityRunState.Constant => true,
            EVisibilityRunState.Stale => refreshing,
            _ => false,
        };

        /// <summary>Stages that this frame's work writes the run's values for (hash, revision).</summary>
        public void StageProduced(int run, ulong hash, uint revision)
        {
            if (!IsAlive(run) || m_Runs[run].valueBase < 0)
            {
                throw new InvalidOperationException($"Visibility run {run} has no values to produce.");
            }
            m_StagedProduced.Add((run, hash, revision));
        }

        public void Commit()
        {
            foreach ((int run, ulong hash, uint revision) in m_StagedProduced)
            {
                if (!IsAlive(run))
                {
                    continue;
                }
                VisibilityRun record = m_Runs[run];
                record.produced = true;
                record.producedHash = hash;
                record.producedRevision = revision;
                m_Runs[run] = record;
            }
            m_StagedProduced.Clear();
        }

        // The GPU may have written part of a staged run: it is Unproduced until a producer writes it again.
        public void Rollback()
        {
            foreach ((int run, _, _) in m_StagedProduced)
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
                    m_Runs[run] = record;
                }
            }
            m_StagedProduced.Clear();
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
