using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.MeshPipeline;
using NVector3 = System.Numerics.Vector3;

namespace InfinityTech.Rendering.SceneModules
{
    // The runtime transport producer: the gather sources, probe statics and depth moments of shading bricks traced at run time
    // (GlobalIlluminationTransport.urtshader), the same facts a bake cooks. It runs when the transport budget is above 0 or
    // pages are synthesized, on hardware ray tracing only. A cooked page's bricks enter Valid and a transport geometry or
    // material change within the reach makes them Stale; a synthesized page's bricks enter Unproduced and the page publishes
    // only after a gather that followed their first trace. A hit on cooked geometry in a cooked page resolves to its cooked surfel; any
    // other hit finds or allocates a runtime surfel in the hit page's runtime slots (a hash of its cell, facing axis and
    // instance), which the transport lights with the instance's material constants, its direct light and a traced sky
    // transfer, read again whenever a brick that hits it is traced. A gather that reads a runtime surfel marks it used; slots unused for a few gather cycles are swept free and
    // advance their generation, so a source that still names them reads as absorbed.
    internal sealed partial class GlobalIlluminationModule
    {
        // Resident pages whose runtime slots the sweep visits per frame, and the least age (frames) of a surfel it frees.
        private const int SweepPagesPerFrame = 4;
        private const int MinRuntimeSurfelAge = 240;

        private readonly BrickTransportTable m_Transport = new BrickTransportTable();
        // The runtime transport producer runs (a transport budget or synthesized pages, with hardware ray tracing).
        private readonly bool m_RuntimeTransport;
        private readonly HashSet<PageCoord> m_CookedCoords = new HashSet<PageCoord>();
        private readonly HashSet<PageCoord> m_SynthesizedCoords = new HashSet<PageCoord>();
        private readonly HashSet<PageCoord> m_SynthesisScratch = new HashSet<PageCoord>();
        // The shared layout of a synthesized page (PageSynthesis).
        private uint[] m_SynthesizedIndex = Array.Empty<uint>();
        private PayloadBrick[] m_SynthesizedBricks = Array.Empty<PayloadBrick>();
        // Per directory page: its runtime slots may hold surfels (traced into since it entered transport).
        private bool[] m_RuntimeSurfelsTouched = Array.Empty<bool>();
        // The changed boxes of transport geometry since bricks were last restaled (mesh entities that affect indirect lighting,
        // native static shadow casters; moved, changed or with another material), merged like the occluder boxes; and those
        // of cooked geometry whose color changed, which only synthesized pages read from the instance (a cooked page reads its
        // cooked surfels, which the material capture evaluates again). Emission turned on or off is a change to every page: its
        // sources name emissive surfaces apart (GatherSamples).
        private readonly List<(NVector3 min, NVector3 max)> m_ChangedTransport = new List<(NVector3, NVector3)>(MaxChangedOccluders);
        private readonly List<(NVector3 min, NVector3 max)> m_ChangedCookedMaterials = new List<(NVector3, NVector3)>(MaxChangedOccluders);
        // Cooked geometry whose material changed its kind of source since the module began: a page that starts shading uploads the
        // sources the bake traced, which know nothing of it.
        private readonly List<(NVector3 min, NVector3 max)> m_EditedSources = new List<(NVector3, NVector3)>(MaxChangedOccluders);
        private readonly List<(NVector3 min, NVector3 max)> m_DynamicTransportBoxes = new List<(NVector3, NVector3)>(64);
        private int m_SeenStaticGridRevision = -1;
        // This frame's shading pages in transport priority (nearest viewer first) and their keys.
        private int[] m_TransportPages = Array.Empty<int>();
        private float[] m_TransportKeys = Array.Empty<float>();
        private int m_TransportPageCount;
        private readonly HashSet<int> m_TracedPages = new HashSet<int>();
        private int m_SweepCursor;

        private NativeList<uint4> m_TransportWork;
        // Per traced probe (entry * 125 + probe): a cooked brick's statics words (its relocation stays), zero for a synthesized one.
        private NativeList<uint> m_TransportStatics;
        // GatherSamples' rays, uploaded with the frames that trace.
        private NativeArray<uint> m_TransportRays;
        private NativeList<uint4> m_SweepWork;
        private NativeList<uint> m_CellRangeUploads;
        private NativeList<GlobalIlluminationUploadRange> m_CellRangeRanges, m_RuntimeSlotRanges;
        private NativeArray<uint2> m_RuntimeSlotZeros;

        public bool runtimeTransport => m_RuntimeTransport;
        // One entry per traced brick: brick slot, reach (float bits), flags (bit 0: synthesized, its statics are traced too).
        public NativeArray<uint4> transportWork => m_TransportWork.AsArray();
        public NativeArray<uint> transportStatics => m_TransportStatics.AsArray();
        public NativeArray<uint> transportRays => m_TransportRays;
        // One entry per swept page: page slot, least age of a freed surfel, frame.
        public NativeArray<uint4> sweepWork => m_SweepWork.AsArray();
        public NativeArray<uint> cellRangeUploads => m_CellRangeUploads.AsArray();
        public NativeArray<GlobalIlluminationUploadRange> cellRangeRanges => m_CellRangeRanges.AsArray();
        // Ranges of the runtime slot table to clear (each reads m_RuntimeSlotZeros from 0).
        public NativeArray<GlobalIlluminationUploadRange> runtimeSlotRanges => m_RuntimeSlotRanges.AsArray();
        public NativeArray<uint2> runtimeSlotZeros => m_RuntimeSlotZeros;

        private void CreateTransportFrame()
        {
            m_TransportWork = new NativeList<uint4>(64, Allocator.Persistent);
            m_TransportStatics = new NativeList<uint>(64 * BrickLayout.ProbesPerBrick, Allocator.Persistent);
            m_TransportRays = new NativeArray<uint>(GatherSamples.CreateRayTable(profile.gatherDirectionCount), Allocator.Persistent);
            m_SweepWork = new NativeList<uint4>(SweepPagesPerFrame, Allocator.Persistent);
            m_CellRangeUploads = new NativeList<uint>(4096, Allocator.Persistent);
            m_CellRangeRanges = new NativeList<GlobalIlluminationUploadRange>(16, Allocator.Persistent);
            m_RuntimeSlotRanges = new NativeList<GlobalIlluminationUploadRange>(16, Allocator.Persistent);
            m_RuntimeSlotZeros = new NativeArray<uint2>(Math.Max(1, profile.runtimeSurfelsPerPage), Allocator.Persistent);
        }

        private void DisposeTransportFrame()
        {
            m_TransportWork.Dispose();
            m_TransportStatics.Dispose();
            m_TransportRays.Dispose();
            m_SweepWork.Dispose();
            m_CellRangeUploads.Dispose();
            m_CellRangeRanges.Dispose();
            m_RuntimeSlotRanges.Dispose();
            m_RuntimeSlotZeros.Dispose();
        }

        private void ClearTransportFrame()
        {
            m_TransportWork.Clear();
            m_TransportStatics.Clear();
            m_SweepWork.Clear();
            m_CellRangeUploads.Clear();
            m_CellRangeRanges.Clear();
            m_RuntimeSlotRanges.Clear();
            m_TransportPageCount = 0;
            m_TracedPages.Clear();
        }

        // A new directory (RebuildDirectory): its cooked coordinates and no synthesized page yet.
        private void ResizeTransport(int pageCount)
        {
            m_Transport.Resize(pageCount);
            m_RuntimeSurfelsTouched = new bool[pageCount];
            m_TransportPages = new int[pageCount];
            m_TransportKeys = new float[pageCount];
            m_CookedCoords.Clear();
            for (int page = 0; page < m_Directory.cookedPageCount; ++page)
            {
                m_CookedCoords.Add(m_Directory.pages[page].coord);
            }
            m_SynthesizedCoords.Clear();
            if (m_SynthesizedIndex.Length == 0 && settings.synthesizePages)
            {
                m_SynthesizedIndex = PageSynthesis.CreateIndex(profile);
                m_SynthesizedBricks = PageSynthesis.CreateBricks(profile);
            }
        }

        // The capacity a directory needs, with the synthesized pages counted at their most: a transport capacity's worth, so
        // pages synthesized as the viewers move never change it.
        private GlobalIlluminationCapacity ResolveCapacity()
        {
            var pages = new ReadOnlySpan<ResidencyPage>(m_Directory.pages, 0, m_Directory.cookedPageCount);
            if (!settings.synthesizePages)
            {
                return GlobalIlluminationCapacity.Of(profile, pages);
            }
            var withSynthesized = new ResidencyPage[pages.Length + profile.transportPageCapacity];
            pages.CopyTo(withSynthesized);
            for (int i = pages.Length; i < withSynthesized.Length; ++i)
            {
                withSynthesized[i] = new ResidencyPage { surfelCount = profile.runtimeSurfelsPerPage, brickCount = PageSynthesis.BrickCount(profile) };
            }
            return GlobalIlluminationCapacity.Of(profile, withSynthesized);
        }

        // ---- Synthesized pages ---------------------------------------------------------------------------------------

        // The pages to synthesize around the viewers; a changed set replaces the directory, keeping what the pages that stay
        // hold (their residency, runs, schedules and brick states).
        private void UpdateSynthesizedPages()
        {
            // Without a viewer the residency keeps what it holds; so do the synthesized pages.
            if (m_InterestCount == 0)
            {
                return;
            }
            PageSynthesis.Collect(new ReadOnlySpan<NVector3>(m_InterestPositions, 0, m_InterestCount), PageSynthesis.Radius + 1, m_CookedCoords, m_SynthesizedCoords, m_SynthesisScratch);
            if (m_SynthesisScratch.SetEquals(m_SynthesizedCoords))
            {
                return;
            }
            GlobalIlluminationDirectory directory = m_Directory.Synthesize(m_SynthesisScratch, profile, out int[] previousOf);
            var newOf = new int[m_Directory.pageCount];
            Array.Fill(newOf, -1);
            for (int page = 0; page < previousOf.Length; ++page)
            {
                if (previousOf[page] >= 0)
                {
                    newOf[previousOf[page]] = page;
                }
            }
            for (int page = 0; page < newOf.Length; ++page)
            {
                if (newOf[page] < 0 && m_PageRuns[page] != null)
                {
                    ReleasePageRuns(page);
                }
            }
            m_Runs.RemapPages(newOf);
            m_Residency.ReplaceDirectory(directory.pages, directory.pageCount, directory.dependencies, previousOf);
            m_PageRuns = Remap(m_PageRuns, previousOf);
            m_RunsCreatedFrames = Remap(m_RunsCreatedFrames, previousOf);
            m_RuntimeSurfelsTouched = Remap(m_RuntimeSurfelsTouched, previousOf);
            m_RelightSchedule.Remap(previousOf);
            m_GatherSchedule.Remap(previousOf);
            m_Transport.Remap(previousOf);
            RemapCapture(previousOf);
            m_Directory = directory;
            m_ScheduledPages = new int[directory.pageCount];
            m_ScheduledUnits = new int[directory.pageCount];
            m_ShadingPages = new int[directory.pageCount];
            m_ShadingBrickCounts = new int[directory.pageCount];
            m_TransportPages = new int[directory.pageCount];
            m_TransportKeys = new float[directory.pageCount];
            m_SynthesizedCoords.Clear();
            m_SynthesizedCoords.UnionWith(m_SynthesisScratch);
        }

        private static T[] Remap<T>(T[] values, ReadOnlySpan<int> previousOf)
        {
            var remapped = new T[previousOf.Length];
            for (int page = 0; page < previousOf.Length; ++page)
            {
                if (previousOf[page] >= 0)
                {
                    remapped[page] = values[previousOf[page]];
                }
            }
            return remapped;
        }

        // ---- Transport geometry changes ------------------------------------------------------------------------------

        private void AddChangedTransport(NVector3 min, NVector3 max)
        {
            m_ChangedTransport.Add((min, max));
        }

        // The transport instances whose material constants changed this frame wait for the next frame that restales bricks.
        private void CollectMaterialEdits(List<(BoundingBox box, bool cookedGeometry, bool changesSources)> edits)
        {
            if (!m_RuntimeTransport)
            {
                return;
            }
            foreach ((BoundingBox box, bool cookedGeometry, bool changesSources) in edits)
            {
                (NVector3 min, NVector3 max) edit = (ToNumerics(box.center - box.extents), ToNumerics(box.center + box.extents));
                (cookedGeometry && !changesSources ? m_ChangedCookedMaterials : m_ChangedTransport).Add(edit);
                if (cookedGeometry && changesSources && !m_EditedSources.Contains(edit))
                {
                    m_EditedSources.Add(edit);
                }
            }
            MergeBoxes(m_EditedSources);
            MergeBoxes(m_ChangedTransport);
            MergeBoxes(m_ChangedCookedMaterials);
        }

        // Every Valid brick of a staged shading page within the reach of a changed transport box becomes Stale; an edited static
        // mesh entity restales every brick.
        private void RestaleTransportedBricks(MeshWorld meshes)
        {
            if (!m_RuntimeTransport)
            {
                m_ChangedTransport.Clear();
                return;
            }
            bool staticEdit = meshes.staticGridRevision != m_SeenStaticGridRevision && m_SeenStaticGridRevision >= 0;
            m_SeenStaticGridRevision = meshes.staticGridRevision;
            if (m_ChangedTransport.Count == 0 && m_ChangedCookedMaterials.Count == 0 && !staticEdit)
            {
                return;
            }
            MergeBoxes(m_ChangedTransport);
            for (int page = 0; page < m_Directory.pageCount; ++page)
            {
                if (m_Residency.Level(page) != EPageResidency.Shading)
                {
                    continue;
                }
                if (staticEdit)
                {
                    for (int brick = 0; brick < m_Directory.pages[page].brickCount; ++brick)
                    {
                        m_Transport.MarkStale(page, brick);
                    }
                    continue;
                }
                RestaleBricksNear(page, m_ChangedTransport);
                if (m_Directory.IsSynthesized(page))
                {
                    RestaleBricksNear(page, m_ChangedCookedMaterials);
                }
            }
            m_ChangedTransport.Clear();
            m_ChangedCookedMaterials.Clear();
        }

        // A cooked page that starts shading: the bake did not see the moving transport geometry standing within its reach.
        private void RestaleBricksNearDynamicTransport(int page)
        {
            m_DynamicTransportBoxes.Clear();
            foreach ((BoundingBox box, bool _) in m_DynamicOccluders.Values)
            {
                m_DynamicTransportBoxes.Add((ToNumerics(box.center - box.extents), ToNumerics(box.center + box.extents)));
            }
            RestaleBricksNear(page, m_DynamicTransportBoxes);
        }

        // Every brick of the page whose box grown by the reach overlaps a box becomes Stale (the page's bricks read once).
        private void RestaleBricksNear(int page, List<(NVector3 min, NVector3 max)> boxes)
        {
            if (boxes.Count == 0)
            {
                return;
            }
            float reach = TransportReach(page);
            NVector3 pageOrigin = PageAddress.OriginOf(m_Directory.pages[page].coord);
            ReadOnlySpan<PayloadBrick> bricks = PageBricks(page);
            for (int brick = 0; brick < bricks.Length; ++brick)
            {
                uint levelOrigin = bricks[brick].levelOrigin;
                int level = (int)((levelOrigin >> 12) & 7u);
                NVector3 brickMin = pageOrigin + new NVector3((levelOrigin >> 15) & 31u, (levelOrigin >> 20) & 31u, (levelOrigin >> 25) & 31u) * profile.finestBrickSize;
                NVector3 brickMax = brickMin + new NVector3(BrickLayout.CellsPerAxis * BrickLayout.Spacing(profile.finestSpacing, level) + reach);
                brickMin -= new NVector3(reach);
                foreach ((NVector3 min, NVector3 max) in boxes)
                {
                    if (brickMin.X <= max.X && brickMax.X >= min.X && brickMin.Y <= max.Y && brickMax.Y >= min.Y && brickMin.Z <= max.Z && brickMax.Z >= min.Z)
                    {
                        m_Transport.MarkStale(page, brick);
                        break;
                    }
                }
            }
        }

        // A page's bricks in brick order: its payload entries, or the synthesized layout.
        private ReadOnlySpan<PayloadBrick> PageBricks(int page)
        {
            if (m_Directory.IsSynthesized(page))
            {
                return m_SynthesizedBricks;
            }
            GlobalIlluminationDirectory.PageOrigin origin = m_Directory.origins[page];
            var reader = new PayloadReader(m_Directory.sources[origin.source].payload.AsReadOnlySpan());
            return reader.Read<PayloadBrick>(EPayloadSection.Bricks).Slice((int)m_Directory.payloadPages[page].brickFirst, m_Directory.pages[page].brickCount);
        }

        // How far a page's probes trace: the reach its bricks were cooked with, or the synthesized pages' setting.
        private float TransportReach(int page) => m_Directory.IsSynthesized(page)
            ? settings.synthesizedTransportDistance
            : m_Directory.sources[m_Directory.origins[page].source].transportDistance;

        // ---- Frame -----------------------------------------------------------------------------------------------------

        // A shading page joins the transport producer's list with its distance to the nearest viewer.
        private void AddTransportPage(int page)
        {
            NVector3 center = PageAddress.OriginOf(m_Directory.pages[page].coord) + new NVector3(0.5f * PageAddress.PageSize);
            float nearest = float.MaxValue;
            for (int i = 0; i < m_InterestCount; ++i)
            {
                nearest = Math.Min(nearest, NVector3.DistanceSquared(center, m_InterestPositions[i]));
            }
            m_TransportPages[m_TransportPageCount] = page;
            m_TransportKeys[m_TransportPageCount++] = nearest;
        }

        // The traced bricks of this frame within the transport budget (BrickTransportTable's order over the pages, nearest
        // first): their gathers and the runs of the pages whose runtime slots they may fill are due again.
        private void ScheduleTransport()
        {
            // Like the Ray visibility producer, transport traces only a ray tracing scene built this frame (it has instances).
            if (!m_RuntimeTransport || settings.transportProbesPerFrame <= 0 || !m_RaySceneBuilt)
            {
                return;
            }
            Array.Sort(m_TransportKeys, m_TransportPages, 0, m_TransportPageCount);
            m_ScheduledWork.Clear();
            m_Transport.Schedule(new ReadOnlySpan<int>(m_TransportPages, 0, m_TransportPageCount), Math.Max(1, settings.transportProbesPerFrame / BrickLayout.ProbesPerBrick),
                m_SolveIndex, m_ScheduledWork);
            foreach ((int page, int brick) in m_ScheduledWork)
            {
                PageAllocation allocation = m_Residency.StagedAllocation(page);
                bool synthesized = m_Directory.IsSynthesized(page);
                m_TransportWork.Add(new uint4((uint)(allocation.brickBase + brick), math.asuint(TransportReach(page)), synthesized ? 1u : 0u, 0u));
                AddTransportStatics(page, brick, synthesized);
                m_GatherSchedule.MarkDirty(page);
                m_TracedPages.Add(page);
            }
            foreach (int page in m_TracedPages)
            {
                TouchRuntimeSurfels(page);
                ResidencyPage entry = m_Directory.pages[page];
                for (int d = 0; d < entry.dependencyCount; ++d)
                {
                    int dependency = m_Directory.dependencies[entry.dependencyFirst + d];
                    if (dependency >= 0)
                    {
                        TouchRuntimeSurfels(dependency);
                    }
                }
            }
            m_Counters.transportBricksTraced = m_TransportWork.Length;
        }

        private void AddTransportStatics(int page, int brick, bool synthesized)
        {
            if (synthesized)
            {
                for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                {
                    m_TransportStatics.Add(0u);
                }
                return;
            }
            GlobalIlluminationDirectory.PageOrigin origin = m_Directory.origins[page];
            var reader = new PayloadReader(m_Directory.sources[origin.source].payload.AsReadOnlySpan());
            int first = ((int)m_Directory.payloadPages[page].brickFirst + brick) * BrickLayout.ProbesPerBrick;
            foreach (uint word in reader.Read<uint>(EPayloadSection.ProbeStatic).Slice(first, BrickLayout.ProbesPerBrick))
            {
                m_TransportStatics.Add(word);
            }
        }

        // The page's runtime slots may receive surfels this frame: its runs' values for them are no longer current, and its
        // relight is due.
        private void TouchRuntimeSurfels(int page)
        {
            m_RuntimeSurfelsTouched[page] = true;
            m_RelightSchedule.MarkDirty(page);
            List<int> pageRuns = m_PageRuns[page];
            if (pageRuns == null)
            {
                return;
            }
            foreach (int run in pageRuns)
            {
                m_Runs.Restale(run);
            }
        }

        // A page that enters transport starts with empty runtime slots: disabled records and cleared slot keys.
        private void UploadRuntimeSlots(int page, in PageAllocation allocation)
        {
            int runtimeFirst = (int)RuntimeSurfelFirst(page);
            int count = m_Directory.runtimeSurfels;
            if (count == 0)
            {
                return;
            }
            m_SurfelRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_SurfelUploads.Length, destinationStart = allocation.surfelBase + runtimeFirst, count = count });
            for (int i = 0; i < count; ++i)
            {
                m_SurfelUploads.Add(new SurfelRecord { ownerFlags = SurfelRecord.DisabledFlag });
            }
            m_RuntimeSlotRanges.Add(new GlobalIlluminationUploadRange { sourceStart = 0, destinationStart = allocation.surfelBase + runtimeFirst, count = count });
            m_RuntimeSurfelsTouched[page] = false;
        }

        // A page's surfel cell ranges (SurfelGrid) for the transport's cooked-surfel lookup: none in a synthesized page.
        private void UploadCellRanges(int page, in PageAllocation allocation, int indexCells)
        {
            m_CellRangeRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_CellRangeUploads.Length, destinationStart = allocation.slot * indexCells, count = indexCells });
            if (m_Directory.IsSynthesized(page))
            {
                for (int i = 0; i < indexCells; ++i)
                {
                    m_CellRangeUploads.Add(0u);
                }
                return;
            }
            GlobalIlluminationDirectory.PageOrigin origin = m_Directory.origins[page];
            var reader = new PayloadReader(m_Directory.sources[origin.source].payload.AsReadOnlySpan());
            foreach (uint range in reader.Read<uint>(EPayloadSection.SurfelCellRanges).Slice((int)m_Directory.payloadPages[page].indexFirst, indexCells))
            {
                m_CellRangeUploads.Add(range);
            }
        }

        // The page's cooked surfel count: its runtime slots follow.
        private uint RuntimeSurfelFirst(int page) => m_Directory.IsSynthesized(page) ? 0u : m_Directory.payloadPages[page].surfelCount;

        // A few transport-resident pages per frame in turn: their runtime slots unused for longer than a few gather cycles are
        // freed (a gather that reads a runtime surfel marks it used).
        private void ScheduleSweep(int shadingBricks)
        {
            if (!m_RuntimeTransport || m_Directory.runtimeSurfels == 0 || m_Directory.pageCount == 0)
            {
                return;
            }
            // A surfel lives at least four gather cycles, plus twice the frames the transport takes to trace every shading brick
            // (a synthesized page gathers only after its last brick, so its first bricks' surfels wait that long unread).
            int gatherCycle = (shadingBricks + settings.gatherBricksPerFrame - 1) / settings.gatherBricksPerFrame;
            int transportBricksPerFrame = Math.Max(1, settings.transportProbesPerFrame / BrickLayout.ProbesPerBrick);
            int transportCycle = (shadingBricks + transportBricksPerFrame - 1) / transportBricksPerFrame;
            uint minAge = (uint)Math.Max(MinRuntimeSurfelAge, 4 * gatherCycle + 2 * transportCycle);
            int pageCount = m_Directory.pageCount;
            int start = m_SweepCursor % pageCount;
            for (int visit = 0; visit < pageCount && m_SweepWork.Length < SweepPagesPerFrame; ++visit)
            {
                int page = (start + visit) % pageCount;
                // A page that entered this frame has fresh slots; one not resident has none.
                if (m_Residency.StagedLevel(page) == EPageResidency.None || m_Residency.Level(page) == EPageResidency.None || !m_RuntimeSurfelsTouched[page])
                {
                    continue;
                }
                m_SweepWork.Add(new uint4((uint)m_Residency.StagedAllocation(page).slot, minAge, (uint)m_SolveIndex, 0u));
                m_SweepCursor = (page + 1) % pageCount;
            }
        }
    }
}
