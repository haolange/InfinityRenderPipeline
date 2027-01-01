using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using InfinityTech.Component;
using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Rendering.SceneModules
{
    /// <summary>A contiguous upload: count elements from sourceStart of a staging list to destinationStart of a pool buffer.</summary>
    internal struct GlobalIlluminationUploadRange
    {
        public int sourceStart;
        public int destinationStart;
        public int count;
    }

    // The frame's GPU work, built at StageFrame from the staged residency and runs: the records every frame rewrites (pages,
    // dependencies, runs), the uploads of pages that entered transport or shading (payload translated to resident slots and
    // atlas texels), the scatter streams of the pool textures, and the work lists of the relight, gather, seam and visibility
    // passes. Every list is a persistent owner cleared by count (P4).
    internal sealed partial class GlobalIlluminationModule
    {
        private NativeArray<ProbePageRecord> m_PageRecords;
        private NativeArray<uint> m_DependencySlots;
        private NativeArray<SurfelVisibilityRun> m_RunRecords;
        private NativeList<LightRecord> m_LightRecords;

        private NativeList<SurfelRecord> m_SurfelUploads;
        private NativeList<uint> m_IndexUploads;
        private NativeList<ProbeBrickRecord> m_BrickUploads;
        private NativeList<ProbeSourceRecord> m_SourceUploads;
        private NativeList<CellWallRecord> m_CellWallUploads;
        private NativeList<SurfelClusterRecord> m_ClusterUploads;
        private NativeList<ProbeSeamRecord> m_SeamUploads;
        private NativeList<GlobalIlluminationUploadRange> m_SurfelRanges, m_IndexRanges, m_BrickRanges, m_SourceRanges, m_CellWallRanges, m_ClusterRanges, m_SeamRanges;

        private NativeList<uint2> m_PageTablePairs;
        private NativeList<uint> m_BrickUploadSlots;
        private NativeList<uint> m_ProbeStaticWords;
        private NativeList<uint4> m_ProbeDepthQuads;
        private NativeList<uint4> m_SurfelStateQuads;
        private NativeList<uint4> m_VisibilityQuads;

        // Relight work: one entry per 64-surfel chunk, page slot in bits 0-11 and chunk in bits 12-31.
        private NativeList<uint> m_RelightChunks;
        // The clusters of the pages with a relit chunk: one entry per 64 clusters, packed alike.
        private NativeList<uint> m_ClusterChunks;
        private NativeList<uint> m_GatherBricks;
        private NativeList<uint> m_SeamIndices;
        private NativeList<uint4> m_VisibilityWork;
        private readonly HashSet<int> m_CookedThisFrame = new HashSet<int>();
        // The budgets' schedules (directory pages) and their per-frame inputs and output.
        private readonly PageWorkSchedule m_RelightSchedule = new PageWorkSchedule();
        private readonly PageWorkSchedule m_GatherSchedule = new PageWorkSchedule();
        // Sized by the directory (RebuildDirectory): the resident pages and their relight chunks, the shading pages and their bricks.
        private int[] m_ScheduledPages = Array.Empty<int>(), m_ScheduledUnits = Array.Empty<int>();
        private int[] m_ShadingPages = Array.Empty<int>(), m_ShadingBrickCounts = Array.Empty<int>();
        private int m_ScheduledCount, m_ShadingCount;
        private readonly List<(int page, int unit)> m_ScheduledWork = new List<(int, int)>(4096);
        private readonly HashSet<int> m_RelitPagesThisFrame = new HashSet<int>();
        private readonly HashSet<int> m_SeamPagesThisFrame = new HashSet<int>();
        private int m_MaxVisibilitySurfels, m_VisibilitySurfelsUsed, m_RefreshCursor;
        // The number of the frame being staged, which every schedule, stamp and version of the module compares: it advances with
        // each committed solve, because several Render calls share Time.frameCount, which stands still in Edit mode.
        private int m_SolveIndex;
        private bool m_RefreshRefused;
        private bool m_FrameBuilt;

        public bool frameBuilt => m_FrameBuilt;
        public NativeArray<ProbePageRecord> pageRecords => m_PageRecords;
        public NativeArray<uint> dependencySlots => m_DependencySlots;
        public NativeArray<SurfelVisibilityRun> runRecords => m_RunRecords;
        public NativeArray<LightRecord> lightRecords => m_LightRecords.AsArray();
        public NativeArray<SurfelRecord> surfelUploads => m_SurfelUploads.AsArray();
        public NativeArray<uint> indexUploads => m_IndexUploads.AsArray();
        public NativeArray<ProbeBrickRecord> brickUploads => m_BrickUploads.AsArray();
        public NativeArray<ProbeSourceRecord> sourceUploads => m_SourceUploads.AsArray();
        public NativeArray<CellWallRecord> cellWallUploads => m_CellWallUploads.AsArray();
        public NativeArray<SurfelClusterRecord> clusterUploads => m_ClusterUploads.AsArray();
        public NativeArray<ProbeSeamRecord> seamUploads => m_SeamUploads.AsArray();
        public NativeArray<GlobalIlluminationUploadRange> surfelRanges => m_SurfelRanges.AsArray();
        public NativeArray<GlobalIlluminationUploadRange> indexRanges => m_IndexRanges.AsArray();
        public NativeArray<GlobalIlluminationUploadRange> brickRanges => m_BrickRanges.AsArray();
        public NativeArray<GlobalIlluminationUploadRange> sourceRanges => m_SourceRanges.AsArray();
        public NativeArray<GlobalIlluminationUploadRange> cellWallRanges => m_CellWallRanges.AsArray();
        public NativeArray<GlobalIlluminationUploadRange> clusterRanges => m_ClusterRanges.AsArray();
        public NativeArray<GlobalIlluminationUploadRange> seamRanges => m_SeamRanges.AsArray();
        public NativeArray<uint2> pageTablePairs => m_PageTablePairs.AsArray();
        public NativeArray<uint> brickUploadSlots => m_BrickUploadSlots.AsArray();
        public NativeArray<uint> probeStaticWords => m_ProbeStaticWords.AsArray();
        public NativeArray<uint4> probeDepthQuads => m_ProbeDepthQuads.AsArray();
        public NativeArray<uint4> surfelStateQuads => m_SurfelStateQuads.AsArray();
        public NativeArray<uint4> visibilityQuads => m_VisibilityQuads.AsArray();
        public NativeArray<uint> relightChunks => m_RelightChunks.AsArray();
        public NativeArray<uint> clusterChunks => m_ClusterChunks.AsArray();
        public NativeArray<uint> gatherBricks => m_GatherBricks.AsArray();
        public NativeArray<uint> seamIndices => m_SeamIndices.AsArray();
        public NativeArray<uint4> visibilityWork => m_VisibilityWork.AsArray();
        public int maxVisibilitySurfels => m_MaxVisibilitySurfels;

        private void CreateFrame()
        {
            int transport = m_Capacity.transportPages;
            m_PageRecords = new NativeArray<ProbePageRecord>(transport, Allocator.Persistent);
            m_DependencySlots = new NativeArray<uint>(transport * (PayloadFormat.MaxDependencies + 1), Allocator.Persistent);
            m_RunRecords = new NativeArray<SurfelVisibilityRun>(transport * VisibilityRunTable.MaxRunsPerPage, Allocator.Persistent);
            m_LightRecords = new NativeList<LightRecord>(64, Allocator.Persistent);
            m_SurfelUploads = new NativeList<SurfelRecord>(1024, Allocator.Persistent);
            m_IndexUploads = new NativeList<uint>(1024, Allocator.Persistent);
            m_BrickUploads = new NativeList<ProbeBrickRecord>(256, Allocator.Persistent);
            m_SourceUploads = new NativeList<ProbeSourceRecord>(4096, Allocator.Persistent);
            m_CellWallUploads = new NativeList<CellWallRecord>(1024, Allocator.Persistent);
            m_ClusterUploads = new NativeList<SurfelClusterRecord>(1024, Allocator.Persistent);
            m_SeamUploads = new NativeList<ProbeSeamRecord>(256, Allocator.Persistent);
            m_SurfelRanges = new NativeList<GlobalIlluminationUploadRange>(16, Allocator.Persistent);
            m_IndexRanges = new NativeList<GlobalIlluminationUploadRange>(16, Allocator.Persistent);
            m_BrickRanges = new NativeList<GlobalIlluminationUploadRange>(16, Allocator.Persistent);
            m_SourceRanges = new NativeList<GlobalIlluminationUploadRange>(16, Allocator.Persistent);
            m_CellWallRanges = new NativeList<GlobalIlluminationUploadRange>(16, Allocator.Persistent);
            m_ClusterRanges = new NativeList<GlobalIlluminationUploadRange>(16, Allocator.Persistent);
            m_SeamRanges = new NativeList<GlobalIlluminationUploadRange>(16, Allocator.Persistent);
            m_PageTablePairs = new NativeList<uint2>(64, Allocator.Persistent);
            m_BrickUploadSlots = new NativeList<uint>(256, Allocator.Persistent);
            m_ProbeStaticWords = new NativeList<uint>(4096, Allocator.Persistent);
            m_ProbeDepthQuads = new NativeList<uint4>(4096, Allocator.Persistent);
            m_SurfelStateQuads = new NativeList<uint4>(1024, Allocator.Persistent);
            m_VisibilityQuads = new NativeList<uint4>(1024, Allocator.Persistent);
            m_RelightChunks = new NativeList<uint>(4096, Allocator.Persistent);
            m_ClusterChunks = new NativeList<uint>(1024, Allocator.Persistent);
            m_GatherBricks = new NativeList<uint>(1024, Allocator.Persistent);
            m_SeamIndices = new NativeList<uint>(1024, Allocator.Persistent);
            m_VisibilityWork = new NativeList<uint4>(256, Allocator.Persistent);
            CreateShadowFrame();
            m_CapturePoints = new NativeList<uint4>(256, Allocator.Persistent);
            CreateReflectionFrame();
            CreateTransportFrame();
        }

        private void DisposeFrame()
        {
            if (!m_PageRecords.IsCreated)
            {
                return;
            }
            m_PageRecords.Dispose();
            m_DependencySlots.Dispose();
            m_RunRecords.Dispose();
            m_LightRecords.Dispose();
            m_SurfelUploads.Dispose();
            m_IndexUploads.Dispose();
            m_BrickUploads.Dispose();
            m_SourceUploads.Dispose();
            m_CellWallUploads.Dispose();
            m_ClusterUploads.Dispose();
            m_SeamUploads.Dispose();
            m_SurfelRanges.Dispose();
            m_IndexRanges.Dispose();
            m_BrickRanges.Dispose();
            m_SourceRanges.Dispose();
            m_CellWallRanges.Dispose();
            m_ClusterRanges.Dispose();
            m_SeamRanges.Dispose();
            m_PageTablePairs.Dispose();
            m_BrickUploadSlots.Dispose();
            m_ProbeStaticWords.Dispose();
            m_ProbeDepthQuads.Dispose();
            m_SurfelStateQuads.Dispose();
            m_VisibilityQuads.Dispose();
            m_RelightChunks.Dispose();
            m_ClusterChunks.Dispose();
            m_GatherBricks.Dispose();
            m_SeamIndices.Dispose();
            m_VisibilityWork.Dispose();
            DisposeShadowFrame();
            m_CapturePoints.Dispose();
            DisposeReflectionFrame();
            DisposeTransportFrame();
        }

        private void ClearFrame()
        {
            m_LightRecords.Clear();
            m_SurfelUploads.Clear();
            m_IndexUploads.Clear();
            m_BrickUploads.Clear();
            m_SourceUploads.Clear();
            m_CellWallUploads.Clear();
            m_ClusterUploads.Clear();
            m_SeamUploads.Clear();
            m_SurfelRanges.Clear();
            m_IndexRanges.Clear();
            m_BrickRanges.Clear();
            m_SourceRanges.Clear();
            m_CellWallRanges.Clear();
            m_ClusterRanges.Clear();
            m_SeamRanges.Clear();
            m_PageTablePairs.Clear();
            m_BrickUploadSlots.Clear();
            m_ProbeStaticWords.Clear();
            m_ProbeDepthQuads.Clear();
            m_SurfelStateQuads.Clear();
            m_VisibilityQuads.Clear();
            m_RelightChunks.Clear();
            m_ClusterChunks.Clear();
            m_GatherBricks.Clear();
            m_SeamIndices.Clear();
            m_VisibilityWork.Clear();
            m_ScheduledCount = 0;
            m_ShadingCount = 0;
            m_SeamPagesThisFrame.Clear();
            m_RelitPagesThisFrame.Clear();
            m_CookedThisFrame.Clear();
            m_MaxVisibilitySurfels = 0;
            m_VisibilitySurfelsUsed = 0;
            ClearTransportFrame();
        }

        // reseed: every resident page is uploaded again from its cooked data (a pool texture was created, or the queue
        // became uncertain). Runs keep their values' ranges; they are unproduced and their cooked values are queued again.
        private void BuildFrame(LightModule lights, bool refreshing)
        {
            // The latch stays set until a frame that carries the upload commits (a rolled-back one must upload again).
            bool reseed = m_ReseedPending;
            if (!m_PageRecords.IsCreated)
            {
                CreateFrame();
            }
            ClearFrame();
            for (int i = 0; i < (int)EGlobalIlluminationTexture.VisibilityCache + 1; ++i)
            {
                m_Pools.AcquireTexture((EGlobalIlluminationTexture)i, out bool created);
                reseed |= created;
            }
            m_ReseedPending = reseed;
            if (reseed)
            {
                m_Runs.InvalidateAll();
                m_PendingCookedRuns.Clear();
                for (int page = 0; page < m_PageRuns.Length; ++page)
                {
                    if (m_PageRuns[page] != null && !m_Directory.IsSynthesized(page))
                    {
                        QueueCookedRuns(page, lights);
                    }
                }
            }
            m_LightRecords.AddRange(lights.worldRecords);
            UploadCookedRuns(lights);
            BeginShadowFrame(lights);
            for (int i = 0; i < m_PageRecords.Length; ++i)
            {
                m_PageRecords[i] = default;
            }

            int indexCells = profile.indexResolution * profile.indexResolution * profile.indexResolution;
            m_RelightSchedule.Begin();
            m_GatherSchedule.Begin();
            m_Transport.Begin();
            BeginCaptureFrame();
            // Pages are visited from a cursor that moves to the first page whose refresh the visibility budget cut short, so a
            // light that restales every run each frame (a moving sun) still refreshes every page in turn.
            int pageCount = m_Directory.pageCount;
            int firstRefused = -1;
            if (m_RefreshCursor >= pageCount)
            {
                m_RefreshCursor = 0;
            }
            for (int visit = 0; visit < pageCount; ++visit)
            {
                int page = (m_RefreshCursor + visit) % pageCount;
                m_RefreshRefused = false;
                EPageResidency level = m_Residency.StagedLevel(page);
                if (level == EPageResidency.None)
                {
                    continue;
                }
                PageAllocation allocation = m_Residency.StagedAllocation(page);
                bool shading = level == EPageResidency.Shading;
                bool enteredTransport = reseed || m_Residency.Level(page) == EPageResidency.None;
                bool enteredShading = shading && (reseed || m_Residency.Level(page) != EPageResidency.Shading);
                bool published = IsPublished(page, reseed);
                ResidencyPage entry = m_Directory.pages[page];
                bool synthesized = m_Directory.IsSynthesized(page);
                // A page owes a complete relight when it enters and again when its runs are created (the frame after it entered).
                if (enteredTransport || m_RunsCreatedFrames[page] == m_SolveIndex)
                {
                    m_RelightSchedule.Enter(page, RelightChunks(entry.surfelCount));
                }
                if (enteredTransport)
                {
                    EnterCapture(page);
                }
                if (enteredShading)
                {
                    m_GatherSchedule.Enter(page, entry.brickCount);
                    if (m_RuntimeTransport)
                    {
                        // A cooked page's bricks hold their cooked transport, except within the reach of what the bake did not
                        // see: moving transport geometry and materials that emit since, or no longer; a synthesized page's are
                        // traced first.
                        m_Transport.Enter(page, entry.brickCount, !synthesized, m_SolveIndex);
                        if (!synthesized)
                        {
                            RestaleBricksNearDynamicTransport(page);
                            RestaleBricksNear(page, m_EditedSources);
                        }
                    }
                }

                // A page that entered now has no runs yet (they are created at the next StageFrame), so this frame relights
                // it without direct light.
                List<int> pageRuns = m_PageRuns[page];
                int runCount = pageRuns?.Count ?? 0;
                m_PageRecords[allocation.slot] = new ProbePageRecord
                {
                    coordPacked = PageAddress.Pack(entry.coord),
                    indexBase = (uint)(allocation.slot * indexCells),
                    surfelBase = (uint)allocation.surfelBase,
                    surfelCount = (uint)entry.surfelCount,
                    runBase = (uint)(allocation.slot * VisibilityRunTable.MaxRunsPerPage),
                    runCount = (uint)runCount,
                    cellRangeBase = (uint)(allocation.slot * indexCells),
                    dependencyBase = (uint)(allocation.slot * (PayloadFormat.MaxDependencies + 1)),
                    seamBase = shading ? (uint)allocation.seamBase : 0u,
                    seamCount = shading ? (uint)entry.seamCount : 0u,
                    brickBase = shading ? (uint)allocation.brickBase : 0u,
                    flags = ProbePageRecord.TransportResident | (published ? ProbePageRecord.ShadingResident : 0u),
                    runtimeSurfelFirst = RuntimeSurfelFirst(page),
                    clusterCount = (uint)entry.clusterCount,
                };
                int dependencyBase = allocation.slot * (PayloadFormat.MaxDependencies + 1);
                m_DependencySlots[dependencyBase] = (uint)allocation.slot;
                for (int d = 0; d < entry.dependencyCount; ++d)
                {
                    int dependency = m_Directory.dependencies[entry.dependencyFirst + d];
                    // A shading page's dependencies are transport resident (PageResidency); a transport page reads none.
                    // A dependency that is not resident names no page (a shading page's are resident; PageResidency).
                    m_DependencySlots[dependencyBase + 1 + d] = dependency >= 0 && m_Residency.StagedLevel(dependency) != EPageResidency.None
                        ? (uint)m_Residency.StagedAllocation(dependency).slot : uint.MaxValue;
                }
                // Unused slots name no page: the transport producer searches the whole list for a hit's page.
                for (int d = entry.dependencyCount; d < PayloadFormat.MaxDependencies; ++d)
                {
                    m_DependencySlots[dependencyBase + 1 + d] = uint.MaxValue;
                }
                if (WriteRuns(allocation.slot, page, pageRuns, lights, refreshing))
                {
                    m_RelightSchedule.MarkDirty(page);
                }
                if (m_RefreshRefused && firstRefused < 0)
                {
                    firstRefused = page;
                }
                if (enteredTransport || enteredShading)
                {
                    UploadPage(page, allocation, shading, enteredTransport, enteredShading, indexCells);
                }
                m_ScheduledPages[m_ScheduledCount] = page;
                m_ScheduledUnits[m_ScheduledCount++] = RelightChunks(entry.surfelCount);
                // A synthesized page gathers once its bricks were all traced (none reads a source no trace wrote).
                if (shading && (!synthesized || m_Transport.IsStagedProduced(page)))
                {
                    m_ShadingPages[m_ShadingCount] = page;
                    m_ShadingBrickCounts[m_ShadingCount++] = entry.brickCount;
                }
                if (shading && m_RuntimeTransport)
                {
                    AddTransportPage(page);
                }
            }
            if (m_RuntimeTransport)
            {
                for (int page = 0; page < pageCount; ++page)
                {
                    if (m_Residency.Level(page) == EPageResidency.Shading && m_Residency.StagedLevel(page) != EPageResidency.Shading)
                    {
                        m_Transport.Leave(page);
                    }
                }
                ScheduleTransport();
            }
            if (firstRefused >= 0)
            {
                m_RefreshCursor = firstRefused;
            }
            ScheduleCapture();

            // Relight: 64-surfel chunks within the budget (owed passes of entered pages first, then the longest unrelit).
            m_ScheduledWork.Clear();
            m_RelightSchedule.Schedule(new ReadOnlySpan<int>(m_ScheduledPages, 0, m_ScheduledCount), new ReadOnlySpan<int>(m_ScheduledUnits, 0, m_ScheduledCount),
                Math.Max(1, settings.relightSurfelsPerFrame / RelightChunkSize), m_SolveIndex, m_ScheduledWork);
            foreach ((int page, int chunk) in m_ScheduledWork)
            {
                uint slot = (uint)m_Residency.StagedAllocation(page).slot;
                m_RelightChunks.Add(slot | (uint)chunk << 12);
                if (!m_RelitPagesThisFrame.Add(page))
                {
                    continue;
                }
                for (int first = 0; first < m_Directory.pages[page].clusterCount; first += ClusterChunkSize)
                {
                    m_ClusterChunks.Add(slot | (uint)(first / ClusterChunkSize) << 12);
                }
            }

            // Gather: bricks within the budget, and the seams of every page a gathered brick belongs to.
            m_ScheduledWork.Clear();
            m_GatherSchedule.Schedule(new ReadOnlySpan<int>(m_ShadingPages, 0, m_ShadingCount), new ReadOnlySpan<int>(m_ShadingBrickCounts, 0, m_ShadingCount),
                Math.Max(1, settings.gatherBricksPerFrame), m_SolveIndex, m_ScheduledWork);
            int lastSeamPage = -1;
            foreach ((int page, int brick) in m_ScheduledWork)
            {
                PageAllocation allocation = m_Residency.StagedAllocation(page);
                m_GatherBricks.Add((uint)(allocation.brickBase + brick));
                if (page != lastSeamPage && m_SeamPagesThisFrame.Add(page))
                {
                    for (int s = 0; s < m_Directory.pages[page].seamCount; ++s)
                    {
                        m_SeamIndices.Add((uint)(allocation.seamBase + s));
                    }
                }
                lastSeamPage = page;
            }
            BuildReflections(reseed);
            int shadingBricks = 0;
            for (int i = 0; i < m_ShadingCount; ++i)
            {
                shadingBricks += m_ShadingBrickCounts[i];
            }
            ScheduleSweep(shadingBricks);
            m_FrameBuilt = true;
        }

        // A shading page publishes its probes once every brick was gathered after it entered (in an earlier frame), never its
        // cleared ones; until then receivers skip it and its surfels relight from their sky transfer.
        // A synthesized page also needs a gather that ended after its last first trace.
        private bool IsPublished(int page, bool reseed) => m_Residency.StagedLevel(page) == EPageResidency.Shading && !reseed
            && m_Residency.Level(page) == EPageResidency.Shading && m_GatherSchedule.IsComplete(page)
            && (!m_Directory.IsSynthesized(page) || (m_Transport.IsProduced(page) && m_GatherSchedule.LastCompleted(page) > m_Transport.ProducedFrame(page)));

        private const int RelightChunkSize = 64;
        private const int ClusterChunkSize = 64;

        private static int RelightChunks(int surfelCount) => (surfelCount + RelightChunkSize - 1) / RelightChunkSize;

        // The page's run records: world light index, cache offset, count and the weight of its state this frame (a run this
        // frame produces, cooked or refreshed to its end, is written before the relight in the same queue). True when any
        // run of the page was written this frame.
        private bool WriteRuns(int slot, int page, List<int> pageRuns, LightModule lights, bool refreshing)
        {
            int runBase = slot * VisibilityRunTable.MaxRunsPerPage;
            int count = pageRuns?.Count ?? 0;
            bool written = false;
            for (int i = 0; i < count; ++i)
            {
                int run = pageRuns[i];
                VisibilityRun record = m_Runs.Run(run);
                int worldIndex = lights.ResolveWorldIndex(record.lightKey);
                EVisibilityRunState state = m_Runs.Evaluate(run, lights.worldVisibilityHashes[worldIndex], (uint)m_StaticCasterRevision);
                bool cooked = m_CookedThisFrame.Contains(run);
                bool refreshed = false, completed = false;
                if (!cooked && (state == EVisibilityRunState.Stale || state == EVisibilityRunState.Unproduced))
                {
                    refreshed = TryRefreshRun(slot, page, run, record, worldIndex, lights, out completed);
                }
                written |= cooked || refreshed;
                bool weight = cooked || completed || VisibilityRunTable.Weight(state, refreshing);
                m_RunRecords[runBase + i] = new SurfelVisibilityRun
                {
                    lightIndex = (uint)worldIndex,
                    // A dropped run has no values: all ones, which no reader indexes (its weight is 0).
                    offset = record.valueBase >= 0 ? (uint)record.valueBase : uint.MaxValue,
                    countState = (uint)record.surfelCount | (weight ? SurfelVisibilityRun.WeightBit : 0u) | (state == EVisibilityRunState.Constant ? SurfelVisibilityRun.ConstantBit : 0u),
                    pageSlot = (uint)slot,
                };
            }
            return written;
        }

        // A runtime producer refreshes stale and unproduced runs within the visibility budget, in segments that continue the
        // run's sweep (VisibilityRunTable): the budget holds exactly, a large page refreshes over several frames. The Ray
        // producer takes any light's runs; the ShadowMap producer this frame's shadow light's (BeginShadowFrame).
        private bool TryRefreshRun(int slot, int page, int run, in VisibilityRun record, int worldIndex, LightModule lights, out bool completed)
        {
            completed = false;
            bool ray = m_VisibilityBackend == EVisibilityBackend.Ray && m_RaySceneBuilt;
            bool shadowMap = m_VisibilityBackend == EVisibilityBackend.ShadowMap && worldIndex == m_ShadowLight;
            if ((!ray && !shadowMap) || record.valueBase < 0 || record.surfelCount == 0)
            {
                return false;
            }
            int left = settings.visibilitySurfelsPerFrame - m_VisibilitySurfelsUsed;
            int count = Math.Min(record.surfelCount - record.sweepCursor, left);
            if (count <= 0 || (shadowMap && !TryShadowSegment(slot, page, record, worldIndex, lights, count)))
            {
                m_RefreshRefused = true;
                return false;
            }
            m_RefreshRefused |= count < record.surfelCount - record.sweepCursor;
            m_VisibilitySurfelsUsed += count;
            if (shadowMap)
            {
                completed = m_Runs.StageSegment(run, lights.worldVisibilityHashes[worldIndex], (uint)m_StaticCasterRevision, count);
                return true;
            }
            LightRecord light = lights.worldRecords[worldIndex];
            // An emitter with a size (a planar or round source, a sun with an angular radius) takes more samples for its
            // penumbra; the shader spreads them over the source.
            bool extended = (light.flags & LightRecordFlags.Planar) != 0 || light.shape.x > 0.0f || (light.IsDirectional && light.shape.w > 0.0f);
            int samples = extended ? 8 : 1;
            InfinityAdditionalLightData data = lights.worldLights[worldIndex];
            m_VisibilityWork.Add(new uint4((uint)slot, (uint)record.valueBase, (uint)worldIndex, unchecked((uint)lights.worldCullingMasks[worldIndex])));
            m_VisibilityWork.Add(new uint4((uint)data.shadowLayer, (uint)samples, (uint)record.sweepCursor, (uint)count));
            m_MaxVisibilitySurfels = Math.Max(m_MaxVisibilitySurfels, count);
            completed = m_Runs.StageSegment(run, lights.worldVisibilityHashes[worldIndex], (uint)m_StaticCasterRevision, count);
            return true;
        }

        // The payload of a page that entered transport or shading, translated to its resident slots.
        private void UploadPage(int page, in PageAllocation allocation, bool shading, bool enteredTransport, bool enteredShading, int indexCells)
        {
            if (enteredTransport)
            {
                PageCoord coord = m_Directory.pages[page].coord;
                (int x, int y, int z) texel = PageAddress.TableTexel(coord);
                m_PageTablePairs.Add(new uint2((uint)(texel.x | texel.y << 10 | texel.z << 20), PageAddress.TableEntry(coord, allocation.slot)));
                if (m_RuntimeTransport)
                {
                    UploadRuntimeSlots(page, allocation);
                    UploadCellRanges(page, allocation, indexCells);
                }
            }
            if (m_Directory.IsSynthesized(page))
            {
                if (enteredShading)
                {
                    UploadSynthesizedShading(allocation, indexCells);
                }
                return;
            }
            GlobalIlluminationDirectory.PageOrigin origin = m_Directory.origins[page];
            var reader = new PayloadReader(m_Directory.sources[origin.source].payload.AsReadOnlySpan());
            PayloadPage payloadPage = m_Directory.payloadPages[page];
            // Surfel records carry the probe references, which change when the page starts shading; the surfel state (cooked
            // albedo and emission, no incoming light) is written only when the page enters transport.
            UploadSurfels(reader, payloadPage, m_Directory.sources[origin.source].surfelOwners, allocation, shading, enteredTransport);
            if (enteredTransport)
            {
                UploadClusters(reader, payloadPage, allocation, m_Directory.pages[page].surfelCount);
            }
            if (enteredShading)
            {
                UploadShading(reader, payloadPage, allocation, indexCells);
            }
        }

        // A synthesized page's index and bricks (PageSynthesis): its sources, statics and depth moments are traced, its probes
        // gathered after that, and it has no seams.
        private void UploadSynthesizedShading(in PageAllocation allocation, int indexCells)
        {
            m_IndexRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_IndexUploads.Length, destinationStart = allocation.slot * indexCells, count = indexCells });
            foreach (uint entry in m_SynthesizedIndex)
            {
                BrickLayout.TryDecodeIndexEntry(entry, out int brick, out int level, out bool allFast);
                m_IndexUploads.Add(BrickLayout.IndexEntry(allocation.brickBase + brick, level, allFast));
            }
            int probesPerBrickSources = BrickLayout.ProbesPerBrick * profile.sourcesPerProbe;
            m_BrickRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_BrickUploads.Length, destinationStart = allocation.brickBase, count = m_SynthesizedBricks.Length });
            for (int b = 0; b < m_SynthesizedBricks.Length; ++b)
            {
                m_BrickUploads.Add(new ProbeBrickRecord
                {
                    sourceBase = (uint)((allocation.brickBase + b) * probesPerBrickSources),
                    packed = m_SynthesizedBricks[b].levelOrigin | ((uint)allocation.slot & 0xFFFu),
                    boundaryLow = m_SynthesizedBricks[b].boundaryLow,
                    boundaryHigh = m_SynthesizedBricks[b].boundaryHigh,
                });
            }
        }

        private void UploadSurfels(PayloadReader reader, in PayloadPage payloadPage, uint[] surfelOwners, in PageAllocation allocation, bool shading, bool uploadState)
        {
            ReadOnlySpan<SurfelRecord> surfels = reader.Read<SurfelRecord>(EPayloadSection.Surfels).Slice((int)payloadPage.surfelFirst, (int)payloadPage.surfelCount);
            ReadOnlySpan<uint> albedo = reader.Read<uint>(EPayloadSection.SurfelAlbedo).Slice((int)payloadPage.surfelFirst, (int)payloadPage.surfelCount);
            ReadOnlySpan<uint> emission = reader.Read<uint>(EPayloadSection.SurfelEmission).Slice((int)payloadPage.surfelFirst, (int)payloadPage.surfelCount);
            m_SurfelRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_SurfelUploads.Length, destinationStart = allocation.surfelBase, count = surfels.Length });
            for (int i = 0; i < surfels.Length; ++i)
            {
                SurfelRecord surfel = surfels[i];
                uint cookedOwner = surfel.ownerFlags & SurfelRecord.OwnerMask;
                uint owner = cookedOwner > 0u && cookedOwner <= surfelOwners.Length ? surfelOwners[cookedOwner - 1u] : SurfelOwner.None;
                surfel.ownerFlags = (surfel.ownerFlags & ~SurfelRecord.OwnerMask) | owner;
                if (shading)
                {
                    surfel.probeRef0 = ResidentProbeReference(surfel.probeRef0, allocation.brickBase);
                    surfel.probeRef1 = ResidentProbeReference(surfel.probeRef1, allocation.brickBase);
                    surfel.probeRef2 = ResidentProbeReference(surfel.probeRef2, allocation.brickBase);
                    surfel.probeRef3 = ResidentProbeReference(surfel.probeRef3, allocation.brickBase);
                }
                m_SurfelUploads.Add(surfel);
                if (uploadState)
                {
                    m_SurfelStateQuads.Add(new uint4((uint)(allocation.surfelBase + i), albedo[i], emission[i], 0u));
                }
            }
        }

        // The page's cluster records: its cooked surfels' beside them, its clusters' after its runtime slots. A cluster's radiance
        // starts black, as the surfels' incoming light does.
        private void UploadClusters(PayloadReader reader, in PayloadPage payloadPage, in PageAllocation allocation, int surfelCount)
        {
            int cooked = (int)payloadPage.surfelCount, clusters = (int)payloadPage.clusterCount;
            ReadOnlySpan<SurfelClusterRecord> records = reader.Read<SurfelClusterRecord>(EPayloadSection.SurfelClusters).Slice((int)payloadPage.clusterFirst, cooked + clusters);
            m_ClusterRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_ClusterUploads.Length, destinationStart = allocation.surfelBase, count = cooked });
            m_ClusterRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_ClusterUploads.Length + cooked, destinationStart = allocation.surfelBase + surfelCount, count = clusters });
            foreach (SurfelClusterRecord record in records)
            {
                m_ClusterUploads.Add(record);
            }
        }

        // A payload probe reference (page-local brick * 125 + probe) as the probe's atlas texel with the resident bit.
        private uint ResidentProbeReference(uint payloadReference, int brickBase)
        {
            int brick = (int)payloadReference / BrickLayout.ProbesPerBrick;
            int probe = (int)payloadReference % BrickLayout.ProbesPerBrick;
            (int x, int y, int z) atlas = BrickLayout.AtlasOrigin(brickBase + brick, m_Capacity.atlasBricksX, m_Capacity.atlasBricksY);
            uint texel = (uint)(atlas.x + probe % 5) | (uint)(atlas.y + probe / 5 % 5) << 10 | (uint)(atlas.z + probe / 25) << 20;
            return texel | SurfelRecord.ResidentProbeRef;
        }

        private void UploadShading(PayloadReader reader, in PayloadPage payloadPage, in PageAllocation allocation, int indexCells)
        {
            ReadOnlySpan<uint> index = reader.Read<uint>(EPayloadSection.Index).Slice((int)payloadPage.indexFirst, indexCells);
            m_IndexRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_IndexUploads.Length, destinationStart = allocation.slot * indexCells, count = indexCells });
            foreach (uint entry in index)
            {
                m_IndexUploads.Add(BrickLayout.TryDecodeIndexEntry(entry, out int brick, out int level, out bool allFast)
                    ? BrickLayout.IndexEntry(allocation.brickBase + brick, level, allFast) : 0u);
            }

            int brickCount = (int)payloadPage.brickCount;
            int probesPerBrickSources = BrickLayout.ProbesPerBrick * profile.sourcesPerProbe;
            ReadOnlySpan<PayloadBrick> bricks = reader.Read<PayloadBrick>(EPayloadSection.Bricks).Slice((int)payloadPage.brickFirst, brickCount);
            m_BrickRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_BrickUploads.Length, destinationStart = allocation.brickBase, count = brickCount });
            for (int b = 0; b < brickCount; ++b)
            {
                m_BrickUploads.Add(new ProbeBrickRecord
                {
                    sourceBase = (uint)((allocation.brickBase + b) * probesPerBrickSources),
                    packed = bricks[b].levelOrigin | ((uint)allocation.slot & 0xFFFu),
                    boundaryLow = bricks[b].boundaryLow,
                    boundaryHigh = bricks[b].boundaryHigh,
                });
                m_BrickUploadSlots.Add((uint)(allocation.brickBase + b));
            }

            ReadOnlySpan<ProbeSourceRecord> sources = reader.Read<ProbeSourceRecord>(EPayloadSection.ProbeSources).Slice((int)payloadPage.brickFirst * probesPerBrickSources, brickCount * probesPerBrickSources);
            m_SourceRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_SourceUploads.Length, destinationStart = allocation.brickBase * probesPerBrickSources, count = sources.Length });
            foreach (ProbeSourceRecord source in sources)
            {
                m_SourceUploads.Add(source);
            }

            ReadOnlySpan<CellWallRecord> walls = reader.Read<CellWallRecord>(EPayloadSection.CellWalls).Slice((int)payloadPage.brickFirst * BrickLayout.CellsPerBrick, brickCount * BrickLayout.CellsPerBrick);
            m_CellWallRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_CellWallUploads.Length, destinationStart = allocation.brickBase * BrickLayout.CellsPerBrick, count = walls.Length });
            foreach (CellWallRecord wall in walls)
            {
                m_CellWallUploads.Add(wall);
            }

            int probeFirst = (int)payloadPage.brickFirst * BrickLayout.ProbesPerBrick;
            int probeCount = brickCount * BrickLayout.ProbesPerBrick;
            ReadOnlySpan<uint> statics = reader.Read<uint>(EPayloadSection.ProbeStatic).Slice(probeFirst, probeCount);
            // Two quads per probe: its 16 depth moment texels (ushort each), two per uint in row order.
            ReadOnlySpan<ushort> depth = reader.Read<ushort>(EPayloadSection.ProbeDepth).Slice(probeFirst * 16, probeCount * 16);
            for (int p = 0; p < probeCount; ++p)
            {
                m_ProbeStaticWords.Add(statics[p]);
                ReadOnlySpan<ushort> probeDepth = depth.Slice(p * 16, 16);
                m_ProbeDepthQuads.Add(new uint4(PackTexels(probeDepth, 0), PackTexels(probeDepth, 2), PackTexels(probeDepth, 4), PackTexels(probeDepth, 6)));
                m_ProbeDepthQuads.Add(new uint4(PackTexels(probeDepth, 8), PackTexels(probeDepth, 10), PackTexels(probeDepth, 12), PackTexels(probeDepth, 14)));
            }

            ReadOnlySpan<ProbeSeamRecord> seams = reader.Read<ProbeSeamRecord>(EPayloadSection.Seams).Slice((int)payloadPage.seamFirst, (int)payloadPage.seamCount);
            m_SeamRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_SeamUploads.Length, destinationStart = allocation.seamBase, count = seams.Length });
            foreach (ProbeSeamRecord seam in seams)
            {
                int brick = (int)seam.destinationTexel / BrickLayout.ProbesPerBrick;
                int probe = (int)seam.destinationTexel % BrickLayout.ProbesPerBrick;
                (int x, int y, int z) atlas = BrickLayout.AtlasOrigin(allocation.brickBase + brick, m_Capacity.atlasBricksX, m_Capacity.atlasBricksY);
                m_SeamUploads.Add(new ProbeSeamRecord
                {
                    destinationTexel = (uint)(atlas.x + probe % 5) | (uint)(atlas.y + probe / 5 % 5) << 10 | (uint)(atlas.z + probe / 25) << 20,
                    source = seam.source,
                });
            }
        }

        private static uint PackTexels(ReadOnlySpan<ushort> texels, int start) => texels[start] | (uint)texels[start + 1] << 16;

        // Cooked values of runs whose light still has its cooked hash: written into the cache before the relight and staged
        // produced for the light's hash and the current static caster revision; unclean (Stale, refreshed by the producers)
        // when an occluder the bake did not see may shadow the light there.
        private void UploadCookedRuns(LightModule lights)
        {
            m_UploadedCookedRuns = m_PendingCookedRuns.Count;
            foreach ((int run, int source, int valueFirst) in m_PendingCookedRuns)
            {
                if (!m_Runs.IsAlive(run))
                {
                    continue;
                }
                VisibilityRun record = m_Runs.Run(run);
                int worldIndex = lights.ResolveWorldIndex(record.lightKey);
                if (worldIndex < 0 || record.valueBase < 0)
                {
                    continue;
                }
                var reader = new PayloadReader(m_Directory.sources[source].payload.AsReadOnlySpan());
                // The cooked values cover the cooked surfels; the runtime slots after them hold no surfel until a trace
                // touches the page, which restales the run.
                ReadOnlySpan<byte> values = reader.Read<byte>(EPayloadSection.VisibilityValues).Slice(valueFirst, (int)m_Directory.payloadPages[record.page].surfelCount);
                for (int i = 0; i < values.Length; i += 4)
                {
                    int count = Math.Min(4, values.Length - i);
                    uint packed = 0;
                    for (int k = 0; k < count; ++k)
                    {
                        packed |= (uint)values[i + k] << (8 * k);
                    }
                    m_VisibilityQuads.Add(new uint4((uint)(record.valueBase + i), packed, (uint)count, 0u));
                }
                bool clean = !RuntimeOccludersAffect(record.page, lights.worldRecords[worldIndex]) && !m_RuntimeSurfelsTouched[record.page];
                m_Runs.StageProduced(run, lights.worldVisibilityHashes[worldIndex], (uint)m_StaticCasterRevision, clean);
                m_CookedThisFrame.Add(run);
            }
        }

        // Receivers sample once a committed frame uploaded the field; a position outside the shading pages is a miss.
        public GlobalIlluminationUniform ResolveUniform() => GlobalIlluminationUniform.Create(profile, m_Capacity, m_FieldPublished, m_SolveIndex);

        // The staged frame's number as the ray producers read it.
        public int solveIndex => m_SolveIndex;
    }
}
