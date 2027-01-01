using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using InfinityTech.Core;
using InfinityTech.Core.Geometry;
using InfinityTech.Component;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.MeshPipeline;
using NVector3 = System.Numerics.Vector3;

namespace InfinityTech.Rendering.SceneModules
{
    /// <summary>
    /// The global illumination module of the scene world: the volume table, the residency directory built from the volumes'
    /// assets at the pipeline's profile, the resident pages around the frame's interest point and the light visibility runs
    /// of the transport pages.
    ///
    /// Frame order: <see cref="StageFrame"/> (frame scope, after the world light set is up to date) stages the residency,
    /// evaluates every run against the live light hashes and the static caster revision and builds the frame's GPU work; the
    /// frame-scope pass records exactly that work; <see cref="CommitFrame"/> publishes it and removes the runs of left pages.
    /// A frame that cannot run the solver (no committed sky, a configuration error) stages nothing, so nothing is published
    /// without its upload. A failed frame rolls the residency and this frame's productions back; an uncertain queue
    /// invalidates every produced run and uploads the resident pages again from their cooked data.
    /// </summary>
    internal sealed partial class GlobalIlluminationModule : IFrameTransaction, IDisposable
    {
        public readonly SceneTable<GlobalIlluminationComponent> table = new SceneTable<GlobalIlluminationComponent>();
        public readonly bool enabled;
        public readonly GlobalIlluminationSettings settings;
        public readonly GlobalIlluminationProfile profile;

        // Sized by the directory's capacity: replaced, with the pools' resources, when a new directory needs another.
        private GlobalIlluminationCapacity m_Capacity;
        private PageResidency m_Residency;
        private VisibilityRunTable m_Runs;
        // The viewers residency follows: every Game or Scene view camera seen within the last InterestLifetime frames. Each
        // view is its own Render call, so one call's cameras alone would move the residency back and forth between them.
        private const int MaxInterests = 8;
        private const int InterestLifetime = 8;
        private readonly ulong[] m_InterestViews = new ulong[MaxInterests];
        private readonly int[] m_InterestFrames = new int[MaxInterests];
        private readonly NVector3[] m_InterestPositions = new NVector3[MaxInterests];
        private int m_InterestCount;
        private readonly List<(int residency, int runs, ResourceReuseFence fence)> m_RetireTickets = new List<(int, int, ResourceReuseFence)>(4);
        private readonly Stack<List<int>> m_FreeRunLists = new Stack<List<int>>();
        private readonly HashSet<ulong> m_PresentLights = new HashSet<ulong>();
        // Runs whose cooked values match the live light: the upload pass writes them and stages them produced.
        private readonly List<(int run, int source, int valueFirst)> m_PendingCookedRuns = new List<(int, int, int)>();

        private GlobalIlluminationDirectory m_Directory = GlobalIlluminationDirectory.Empty;
        private List<int>[] m_PageRuns = Array.Empty<List<int>>();
        // Per directory page: the frame its runs were created (it then owes a relight with them before it is ready).
        private int[] m_RunsCreatedFrames = Array.Empty<int>();
        private int m_DirectoryRevision = -1;
        private int m_DirectoryContentRevision = -1;
        private bool m_Staged;
        // These cursors select work, just like PageWorkSchedule. Only a committed solve consumes a turn.
        private (int solve, int refresh, int shadow, int sweep) m_PreviousProgress;
        private bool m_ReseedPending;
        private int m_StaticCasterRevision;
        // The ray tracing scene was built this frame (it has instances): the Ray producer may trace.
        private bool m_RaySceneBuilt;
        // A committed frame uploaded the field: receivers may sample it. Cleared while the GPU content is unknown.
        private bool m_FieldPublished;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        private bool m_ConfigurationErrorReported;
#endif
        private EVisibilityBackend m_VisibilityBackend = EVisibilityBackend.ShadowMap;
        private GlobalIlluminationCounters m_Counters;
        private readonly ResourcePool m_ResourcePool;
        private GlobalIlluminationPools m_Pools;
        private string m_UnsupportedFormat;
        // Pending cooked runs this frame's upload wrote (the first ones of the list).
        private int m_UploadedCookedRuns;

        public GlobalIlluminationCounters counters => m_Counters;

        public GlobalIlluminationDirectory directory => m_Directory;

        public PageResidency residency => m_Residency;

        public GlobalIlluminationCapacity capacity => m_Capacity;

        // Null until the first staged frame of an enabled module on a device with every format.
        public GlobalIlluminationPools pools => m_Pools;

        public bool fieldPublished => m_FieldPublished;

        public VisibilityRunTable runs => m_Runs;

        public int staticCasterRevision => m_StaticCasterRevision;

        // The producer of light visibility resolved at the last StageFrame.
        public EVisibilityBackend visibilityBackend => m_VisibilityBackend;

        /// <param name="resourcePool">The pool the field's GPU resources come from; they are created at the first staged frame.</param>
        public GlobalIlluminationModule(in GlobalIlluminationSettings settings, bool enabled, ResourcePool resourcePool)
        {
            this.enabled = enabled;
            this.settings = settings.Normalize();
            profile = GlobalIlluminationProfile.Create(this.settings.profile);
            m_Capacity = GlobalIlluminationCapacity.Of(profile, ReadOnlySpan<ResidencyPage>.Empty);
            m_Residency = new PageResidency(m_Capacity);
            m_Runs = new VisibilityRunTable(m_Capacity.visibilityValues);
            m_ResourcePool = resourcePool;
            m_RuntimeTransport = this.settings.transportProbesPerFrame > 0 || this.settings.synthesizePages;
        }

        public void Prepare() => table.Prepare(GlobalIlluminationComponent.s_Registry);

        public void Commit() => table.Commit();

        public void Rollback() => table.Rollback();

        /// <summary>
        /// The producer of light visibility for these settings. An explicit Ray without a ready hardware ray tracing
        /// environment is a configuration error and never becomes another backend; StageFrame reports it once and keeps the
        /// module off before it asks here.
        /// </summary>
        public static EVisibilityBackend ResolveVisibilityBackend(EVisibilityBackend requested, bool rayReady)
        {
            switch (requested)
            {
                case EVisibilityBackend.Automatic:
                    return rayReady ? EVisibilityBackend.Ray : EVisibilityBackend.ShadowMap;
                case EVisibilityBackend.Ray:
                    if (!rayReady)
                    {
                        throw new InvalidOperationException("InfinityRP: the global illumination visibility backend is Ray, but the hardware ray tracing environment is not ready. Enable ray tracing on the pipeline asset or choose Automatic or Shadow Map.");
                    }
                    return EVisibilityBackend.Ray;
                default:
                    return EVisibilityBackend.ShadowMap;
            }
        }

        /// <summary>Whether a stale run keeps weight 1 while a backend refreshes it: either backend refreshes within the budget.</summary>
        public static bool ResolveRefreshing(EVisibilityBackend backend, in GlobalIlluminationSettings settings) =>
            (backend == EVisibilityBackend.Ray || backend == EVisibilityBackend.ShadowMap) && settings.visibilitySurfelsPerFrame > 0;

        /// <summary>
        /// Stages this frame: the directory when the volume table changed, the residency around the recent viewers (kept when
        /// there is none), the state of every run and the frame's GPU work. Stages nothing, and so publishes nothing,
        /// when the solver cannot run this frame: the sky SH has not been committed yet, the visibility backend is Ray without a
        /// ready hardware environment (a configuration error, reported once; no other backend takes its place), or the device
        /// lacks a format.
        /// </summary>
        /// <param name="skyCommitted">The sky SH the solver reads has been committed (false in a pipeline's first frames).</param>
        /// <param name="hardwareRayTracingReady">The pipeline's ray tracing environment is ready on a hardware backend.</param>
        /// <param name="raySceneBuilt">That environment's scene was built this frame (it has instances).</param>
        /// <param name="materialEdits">The transport instances whose material constants that scene's sync changed this frame.</param>
        /// <param name="natives">The scene's native renderers (synced this frame): their occluders' changes restale runs.</param>
        public void StageFrame(int frame, List<ViewInterestPoint> views, LightModule lights, MeshWorld meshes, NativeRendererTable natives, bool skyCommitted,
            bool hardwareRayTracingReady, bool raySceneBuilt, List<(BoundingBox box, bool cookedGeometry, bool changesSources)> materialEdits)
        {
            if (!enabled)
            {
                return;
            }
            // Read whether or not this frame stages: the next sync drops them.
            CollectMaterialEdits(materialEdits);
            if (!skyCommitted)
            {
                return;
            }
            // An explicit Ray backend or runtime transport needs hardware ray tracing; synthesized pages need a transport budget.
            bool synthesisUnfed = settings.synthesizePages && settings.transportProbesPerFrame <= 0;
            if (((settings.visibilityBackend == EVisibilityBackend.Ray || m_RuntimeTransport) && !hardwareRayTracingReady) || synthesisUnfed)
            {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                if (!m_ConfigurationErrorReported)
                {
                    m_ConfigurationErrorReported = true;
                    Debug.LogError(synthesisUnfed
                        ? "InfinityRP: global illumination is off: Synthesize Pages is on, but Transport Probes Per Frame is 0, so no synthesized page would ever be traced. Raise the budget or turn synthesis off."
                        : "InfinityRP: global illumination is off: its visibility backend is Ray, or it traces transport at run time (Transport Probes Per Frame above 0 or Synthesize Pages), but the hardware ray tracing environment is not ready. Enable ray tracing on the pipeline asset, or choose Automatic or Shadow Map with no runtime transport.");
                }
#endif
                // Off means off for the receivers too; the next staged frame publishes again.
                m_FieldPublished = false;
                return;
            }
            if (!EnsurePools())
            {
                return;
            }
            m_RaySceneBuilt = raySceneBuilt;
            if (m_DirectoryRevision != table.revision || m_DirectoryContentRevision != GlobalIlluminationComponent.s_ContentRevision)
            {
                RebuildDirectory();
                m_DirectoryRevision = table.revision;
                m_DirectoryContentRevision = GlobalIlluminationComponent.s_ContentRevision;
            }
            // Static mesh entity edits restale every run; native renderers reach runs as occluder changes (CollectOccluderChanges).
            m_StaticCasterRevision = meshes.staticGridRevision;
            CollectChangedMaterials();
            TrackInterests(frame, views);
            if (settings.synthesizePages)
            {
                UpdateSynthesizedPages();
            }
            m_Counters.synthesizedPages = m_SynthesizedCoords.Count;
            m_Residency.Stage(new ReadOnlySpan<NVector3>(m_InterestPositions, 0, m_InterestCount));
            m_Staged = true;
            m_PreviousProgress = (m_SolveIndex, m_RefreshCursor, m_ShadowLightCursor, m_SweepCursor);
            ++m_SolveIndex;

            EVisibilityBackend backend = ResolveVisibilityBackend(settings.visibilityBackend, hardwareRayTracingReady);
            m_VisibilityBackend = backend;
            bool refreshing = ResolveRefreshing(backend, settings);
            m_Counters.shadingPages = 0;
            m_Counters.transportPages = 0;
            m_Counters.visibilityRunsValid = 0;
            m_Counters.visibilityRunsUnproduced = 0;
            m_Counters.visibilityRunsStaleRefreshing = 0;
            m_Counters.visibilityRunsStaleNoRefresh = 0;
            m_Counters.visibilityRunsDropped = 0;
            m_Counters.visibilityRunsOverPageLimit = 0;
            m_Counters.visibilityRunsRestaledByOccluders = 0;
            for (int page = 0; page < m_Directory.pageCount; ++page)
            {
                EPageResidency level = m_Residency.Level(page);
                if (level == EPageResidency.None)
                {
                    continue;
                }
                m_Counters.transportPages += 1;
                m_Counters.shadingPages += level == EPageResidency.Shading ? 1 : 0;
                ReconcileRuns(page, lights);
            }
            CollectOccluderChanges(meshes, natives);
            RestaleOccludedRuns(lights);
            RestaleTransportedBricks(meshes);
            for (int page = 0; page < m_Directory.pageCount; ++page)
            {
                if (m_Residency.Level(page) != EPageResidency.None)
                {
                    CountRuns(page, lights, refreshing);
                }
            }
            m_Counters.pagesWaitingDependencies = m_Residency.pagesWaitingDependencies;
            m_Counters.pagesMissingDependencies = m_Residency.pagesMissingDependencies;
            m_Counters.residencyAllocationFailures = m_Residency.allocationFailures;
            m_Counters.pagesOverBudget = m_Residency.pagesOverBudget;
            BuildFrame(lights, refreshing);
        }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        internal void PrepareReplay(UnityEngine.Rendering.CommandBuffer commands)
        {
            m_Pools.PrepareReplay(commands);
            foreach (int slot in m_ReflectionWorkSlots)
            {
                m_StagedSlotTexturesHandle[slot] = m_Pools.CopyReflection(commands, slot, m_StagedSlotTexturesHandle[slot]);
            }
        }
#endif

        public void BeginFrame()
        {
            // A stage the previous Render call never completed (its completion was skipped by an exception) is abandoned.
            Unstage();
            m_Pools?.BeginFrame();
        }

        // Abandons the staged frame: the residency and this frame's productions roll back and nothing of it is published.
        private void Unstage()
        {
            if (m_Staged)
            {
                (m_SolveIndex, m_RefreshCursor, m_ShadowLightCursor, m_SweepCursor) = m_PreviousProgress;
                m_Residency.Rollback();
                m_Runs.Rollback();
                m_Transport.Rollback();
                m_UploadedCookedRuns = 0;
            }
            m_Staged = false;
            m_FrameBuilt = false;
        }

        // A graph of this Render call failed. If it was the frame-scope graph, the staged uploads did not run; if it was a
        // camera's, they did, and abandoning the stage is still right: page, dependency and run records are rewritten whole
        // every frame, and a page the CPU forgets is uploaded again when it enters. Either way nothing is committed.
        public void GraphFailed(bool queueUncertain)
        {
            m_Pools?.GraphFailed(queueUncertain);
            Unstage();
            if (!queueUncertain)
            {
                return;
            }
            // Accepted work may still write any resident surfel, probe or visibility value: their dynamic content is unknown.
            m_Runs.InvalidateAll();
            m_FieldPublished = false;
            m_ReseedPending = true;
            ++m_Counters.reseedCount;
        }

        public void CommitFrame()
        {
            if (!m_Staged)
            {
                return;
            }
            m_Staged = false;
            // The upload wrote every cooked run that was pending when the frame was built; none was queued since.
            m_PendingCookedRuns.RemoveRange(0, m_UploadedCookedRuns);
            m_UploadedCookedRuns = 0;
            for (int page = 0; page < m_Directory.pageCount; ++page)
            {
                if (m_Residency.StagedLevel(page) == EPageResidency.None && m_PageRuns[page] != null)
                {
                    ReleasePageRuns(page);
                }
            }
            m_Residency.Commit();
            m_Runs.Commit();
            // An upload from cooked data reset every resident surfel's incoming light: nothing is ready until relit again.
            if (m_ReseedPending)
            {
                m_Residency.ClearReady();
            }
            m_RelightSchedule.Commit();
            m_GatherSchedule.Commit();
            m_Transport.Commit();
            CommitCapture();
            CommitReflections();
            m_Pools?.CommitFrame();
            // A transport page whose every surfel was relit since it entered (after its upload in the same queue), by a pass
            // that started once its runs existed (an entering page's runs come a frame later), may feed shading.
            for (int page = 0; page < m_Directory.pageCount; ++page)
            {
                if (m_Residency.Level(page) != EPageResidency.None && m_RelightSchedule.IsComplete(page) && RelitWithRuns(page))
                {
                    m_Residency.MarkReady(page);
                }
            }
            // The upload from cooked data (if this frame carried one) is now on the queue with the rest.
            m_ReseedPending = false;
            m_FieldPublished = true;
        }

        private bool RelitWithRuns(int page) => m_Directory.pages[page].surfelCount == 0
            || (m_PageRuns[page] != null && m_RelightSchedule.LastCompleted(page) >= m_RunsCreatedFrames[page]);

        public void RollbackPending()
        {
            if (!m_Staged)
            {
                return;
            }
            Unstage();
            m_Pools?.RollbackPending();
        }

        public void FlushRetired(ResourceReuseFence fence)
        {
            for (int i = m_RetireTickets.Count - 1; i >= 0; --i)
            {
                if (m_RetireTickets[i].fence.passed)
                {
                    m_Residency.ReleaseRetireBatch(m_RetireTickets[i].residency);
                    m_Runs.ReleaseRetireBatch(m_RetireTickets[i].runs);
                    m_RetireTickets.RemoveAt(i);
                }
            }
            m_RetireTickets.Add((m_Residency.CloseRetireBatch(), m_Runs.CloseRetireBatch(), fence));
            m_Pools?.FlushRetired(fence);
        }

        public void Dispose()
        {
            m_PendingCookedRuns.Clear();
            DisposeFrame();
            m_Pools?.Dispose();
        }

        // The field's GPU resources, created at the first staged frame on a device with every format. A missing format
        // keeps the feature off (FetchBakedLighting goes on in its order), reported once.
        private bool EnsurePools()
        {
            if (m_Pools != null)
            {
                return true;
            }
            if (m_UnsupportedFormat == null)
            {
                m_UnsupportedFormat = GlobalIlluminationPools.ResolveUnsupportedFormat() ?? string.Empty;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                if (m_UnsupportedFormat.Length > 0)
                {
                    Debug.LogError($"InfinityRP: global illumination is off: the device does not sample and write {m_UnsupportedFormat} in compute.");
                }
#endif
            }
            if (m_UnsupportedFormat.Length > 0)
            {
                return false;
            }
            m_Pools = new GlobalIlluminationPools(m_ResourcePool, profile, m_Capacity, m_RuntimeTransport);
            return true;
        }

        private void RebuildDirectory()
        {
            for (int page = 0; page < m_PageRuns.Length; ++page)
            {
                if (m_PageRuns[page] != null)
                {
                    ReleasePageRuns(page);
                }
            }
            m_Directory = GlobalIlluminationDirectory.Create(table.components, profile, m_RuntimeTransport ? profile.runtimeSurfelsPerPage : 0);
            GlobalIlluminationCapacity capacity = ResolveCapacity();
            if (!capacity.Equals(m_Capacity))
            {
                // Every allocation of the old residency and run table goes with them: their GPU resources retire whole, and
                // the new pools' textures report created, so the frame reseeds from cooked data.
                m_Capacity = capacity;
                m_Residency = new PageResidency(capacity);
                m_Runs = new VisibilityRunTable(capacity.visibilityValues);
                m_RetireTickets.Clear();
                m_PendingCookedRuns.Clear();
                m_Pools?.SetCapacity(capacity);
                // The frame's page, dependency and run records follow the transport capacity.
                DisposeFrame();
            }
            m_Residency.SetDirectory(m_Directory.pages, m_Directory.pageCount, m_Directory.dependencies);
            m_PageRuns = new List<int>[m_Directory.pageCount];
            m_RunsCreatedFrames = new int[m_Directory.pageCount];
            m_RelightSchedule.Resize(m_Directory.pageCount);
            ResizeCapture(m_Directory.pageCount);
            m_GatherSchedule.Resize(m_Directory.pageCount);
            ResizeReflections(m_Directory.reflections.Length);
            ResizeTransport(m_Directory.pageCount);
            m_ScheduledPages = new int[m_Directory.pageCount];
            m_ScheduledUnits = new int[m_Directory.pageCount];
            m_ShadingPages = new int[m_Directory.pageCount];
            m_ShadingBrickCounts = new int[m_Directory.pageCount];
            m_Counters.componentsWithoutAsset = m_Directory.componentsWithoutAsset;
            m_Counters.componentsRejected = m_Directory.componentsRejected;
        }

        // The page's runs follow the world light set: cooked runs when the page first becomes resident, then one run per
        // influencing light, at most MaxRunsPerPage. A dropped run asks for its values again every frame.
        private void ReconcileRuns(int page, LightModule lights)
        {
            // A page without surfels has nothing a light could reach: it has no runs.
            if (m_Directory.pages[page].surfelCount == 0)
            {
                return;
            }
            List<int> pageRuns = m_PageRuns[page];
            bool queueCooked = false;
            bool synthesized = m_Directory.IsSynthesized(page);
            if (pageRuns == null)
            {
                pageRuns = m_FreeRunLists.Count > 0 ? m_FreeRunLists.Pop() : new List<int>(VisibilityRunTable.MaxRunsPerPage);
                m_PageRuns[page] = pageRuns;
                m_RunsCreatedFrames[page] = m_SolveIndex;
                if (!synthesized)
                {
                    AddCookedRuns(page, pageRuns, lights);
                }
                queueCooked = !synthesized;
            }
            ResidencyPage entry = m_Directory.pages[page];
            NVector3 pageMin = PageAddress.OriginOf(entry.coord);
            NVector3 pageMax = pageMin + new NVector3(PageAddress.PageSize);
            NativeArray<LightRecord> records = lights.worldRecords;
            IReadOnlyList<InfinityAdditionalLightData> worldLights = lights.worldLights;

            m_PresentLights.Clear();
            for (int i = pageRuns.Count - 1; i >= 0; --i)
            {
                int run = pageRuns[i];
                VisibilityRun record = m_Runs.Run(run);
                int worldIndex = lights.ResolveWorldIndex(record.lightKey);
                if (worldIndex < 0 || !Influences(records[worldIndex], pageMin, pageMax))
                {
                    // The run id may be reused at once: no pending cooked upload may still name it.
                    RemoveCookedPending(run);
                    m_Runs.Remove(run);
                    pageRuns.RemoveAt(i);
                    continue;
                }
                bool castShadows = worldLights[worldIndex].castShadows;
                if (castShadows != record.castsShadow)
                {
                    RemoveCookedPending(run);
                    m_Runs.SetCastsShadow(run, castShadows);
                    queueCooked = !synthesized;
                }
                VisibilityRun current = m_Runs.Run(run);
                if (current.castsShadow && current.valueBase < 0)
                {
                    queueCooked |= m_Runs.TryAllocateValues(run) && !synthesized;
                }
                m_PresentLights.Add(record.lightKey);
            }
            for (int worldIndex = 0; worldIndex < worldLights.Count; ++worldIndex)
            {
                // A member without a usable record (an invalid shape, a destroyed light) reaches nothing.
                if (!lights.worldValid[worldIndex])
                {
                    continue;
                }
                InfinityAdditionalLightData light = worldLights[worldIndex];
                if (m_PresentLights.Contains(light.lightId) || !Influences(records[worldIndex], pageMin, pageMax))
                {
                    continue;
                }
                if (pageRuns.Count >= VisibilityRunTable.MaxRunsPerPage)
                {
                    ++m_Counters.visibilityRunsOverPageLimit;
                    continue;
                }
                pageRuns.Add(m_Runs.Add(page, light.lightId, entry.surfelCount, light.castShadows));
                // A light that comes back (re-enabled, shadows switched on again) takes its cooked values like a new page's.
                queueCooked = !synthesized;
            }
            if (queueCooked)
            {
                QueueCookedRuns(page, lights);
            }
        }

        // One run per cooked run of the page whose light is in the world light set.
        private void AddCookedRuns(int page, List<int> pageRuns, LightModule lights)
        {
            GlobalIlluminationDirectory.PageOrigin origin = m_Directory.origins[page];
            GlobalIlluminationDirectory.Source source = m_Directory.sources[origin.source];
            var reader = new PayloadReader(source.payload.AsReadOnlySpan());
            PayloadPage payloadPage = m_Directory.payloadPages[page];
            ReadOnlySpan<PayloadVisibilityRun> cookedRuns = reader.Read<PayloadVisibilityRun>(EPayloadSection.VisibilityRuns);
            InfinityAdditionalLightData[] cookedLights = source.component.ResolveCookedLights(profile.profile);
            for (int i = 0; i < payloadPage.runCount && pageRuns.Count < VisibilityRunTable.MaxRunsPerPage; ++i)
            {
                PayloadVisibilityRun cooked = cookedRuns[(int)payloadPage.runFirst + i];
                InfinityAdditionalLightData light = cooked.cookedLight < cookedLights.Length ? cookedLights[cooked.cookedLight] : null;
                if (light && lights.ResolveWorldIndex(light.lightId) >= 0)
                {
                    // A run covers the page's runtime slots too; the cooked values cover its cooked surfels.
                    pageRuns.Add(m_Runs.Add(page, light.lightId, m_Directory.pages[page].surfelCount, light.castShadows));
                }
            }
        }

        // Queues the cooked values of the page's unproduced runs whose light still has its cooked hash: the next upload
        // writes them and stages them produced. Called when the page's runs are created, when a dropped run gains its values
        // and when the resident content is uploaded again.
        private void QueueCookedRuns(int page, LightModule lights)
        {
            List<int> pageRuns = m_PageRuns[page];
            GlobalIlluminationDirectory.PageOrigin origin = m_Directory.origins[page];
            GlobalIlluminationDirectory.Source source = m_Directory.sources[origin.source];
            var reader = new PayloadReader(source.payload.AsReadOnlySpan());
            PayloadPage payloadPage = m_Directory.payloadPages[page];
            ReadOnlySpan<PayloadVisibilityRun> cookedRuns = reader.Read<PayloadVisibilityRun>(EPayloadSection.VisibilityRuns);
            ReadOnlySpan<ulong> cookedHashes = reader.Read<ulong>(EPayloadSection.CookedLightHashes);
            InfinityAdditionalLightData[] cookedLights = source.component.ResolveCookedLights(profile.profile);
            for (int i = 0; i < payloadPage.runCount; ++i)
            {
                PayloadVisibilityRun cooked = cookedRuns[(int)payloadPage.runFirst + i];
                InfinityAdditionalLightData light = cooked.cookedLight < cookedLights.Length ? cookedLights[cooked.cookedLight] : null;
                int worldIndex = light ? lights.ResolveWorldIndex(light.lightId) : -1;
                if (worldIndex < 0 || cooked.constant != 0 || cookedHashes[(int)cooked.cookedLight] != lights.worldVisibilityHashes[worldIndex])
                {
                    continue;
                }
                int run = FindRun(pageRuns, light.lightId);
                if (run < 0 || IsCookedPending(run))
                {
                    continue;
                }
                VisibilityRun record = m_Runs.Run(run);
                if (record.valueBase >= 0 && !record.produced)
                {
                    m_PendingCookedRuns.Add((run, origin.source, (int)cooked.valueFirst));
                }
            }
        }

        private int FindRun(List<int> pageRuns, ulong lightKey)
        {
            for (int i = 0; i < pageRuns.Count; ++i)
            {
                if (m_Runs.Run(pageRuns[i]).lightKey == lightKey)
                {
                    return pageRuns[i];
                }
            }
            return -1;
        }

        private void RemoveCookedPending(int run)
        {
            for (int i = m_PendingCookedRuns.Count - 1; i >= 0; --i)
            {
                if (m_PendingCookedRuns[i].run == run)
                {
                    m_PendingCookedRuns.RemoveAt(i);
                }
            }
        }

        private bool IsCookedPending(int run)
        {
            for (int i = 0; i < m_PendingCookedRuns.Count; ++i)
            {
                if (m_PendingCookedRuns[i].run == run)
                {
                    return true;
                }
            }
            return false;
        }

        private void CountRuns(int page, LightModule lights, bool refreshing)
        {
            List<int> pageRuns = m_PageRuns[page];
            for (int i = 0; pageRuns != null && i < pageRuns.Count; ++i)
            {
                int run = pageRuns[i];
                // ReconcileRuns just kept only runs of lights with a usable world record.
                int worldIndex = lights.ResolveWorldIndex(m_Runs.Run(run).lightKey);
                switch (m_Runs.Evaluate(run, lights.worldVisibilityHashes[worldIndex], (uint)m_StaticCasterRevision))
                {
                    case EVisibilityRunState.Valid:
                    case EVisibilityRunState.Constant:
                        ++m_Counters.visibilityRunsValid;
                        break;
                    case EVisibilityRunState.Unproduced:
                        ++m_Counters.visibilityRunsUnproduced;
                        break;
                    case EVisibilityRunState.Stale:
                        if (refreshing)
                        {
                            ++m_Counters.visibilityRunsStaleRefreshing;
                        }
                        else
                        {
                            ++m_Counters.visibilityRunsStaleNoRefresh;
                        }
                        break;
                    case EVisibilityRunState.Dropped:
                        ++m_Counters.visibilityRunsDropped;
                        break;
                }
            }
        }

        private void ReleasePageRuns(int page)
        {
            List<int> pageRuns = m_PageRuns[page];
            foreach (int run in pageRuns)
            {
                m_Runs.Remove(run);
            }
            for (int i = m_PendingCookedRuns.Count - 1; i >= 0; --i)
            {
                if (!m_Runs.IsAlive(m_PendingCookedRuns[i].run))
                {
                    m_PendingCookedRuns.RemoveAt(i);
                }
            }
            pageRuns.Clear();
            m_FreeRunLists.Push(pageRuns);
            m_PageRuns[page] = null;
        }

        // A directional light reaches every page; a local light the pages its range sphere touches.
        private static bool Influences(in LightRecord record, NVector3 pageMin, NVector3 pageMax)
        {
            if (record.IsDirectional)
            {
                return true;
            }
            var center = new NVector3(record.positionRange.x, record.positionRange.y, record.positionRange.z);
            NVector3 outside = NVector3.Max(NVector3.Max(pageMin - center, center - pageMax), NVector3.Zero);
            return outside.LengthSquared() <= record.positionRange.w * record.positionRange.w;
        }

        // Updates the tracked viewers with this call's and forgets those not seen for InterestLifetime frames. A new viewer
        // beyond MaxInterests replaces the one seen longest ago.
        private void TrackInterests(int frame, List<ViewInterestPoint> views)
        {
            for (int i = m_InterestCount - 1; i >= 0; --i)
            {
                if (frame - m_InterestFrames[i] > InterestLifetime || frame < m_InterestFrames[i])
                {
                    int last = --m_InterestCount;
                    m_InterestViews[i] = m_InterestViews[last];
                    m_InterestFrames[i] = m_InterestFrames[last];
                    m_InterestPositions[i] = m_InterestPositions[last];
                }
            }
            for (int v = 0; v < views.Count; ++v)
            {
                ViewInterestPoint view = views[v];
                int slot = -1;
                for (int i = 0; i < m_InterestCount; ++i)
                {
                    if (m_InterestViews[i] == view.viewId)
                    {
                        slot = i;
                        break;
                    }
                }
                if (slot < 0 && m_InterestCount < MaxInterests)
                {
                    slot = m_InterestCount++;
                }
                if (slot < 0)
                {
                    slot = 0;
                    for (int i = 1; i < MaxInterests; ++i)
                    {
                        if (m_InterestFrames[i] < m_InterestFrames[slot])
                        {
                            slot = i;
                        }
                    }
                }
                m_InterestViews[slot] = view.viewId;
                m_InterestFrames[slot] = frame;
                m_InterestPositions[slot] = new NVector3(view.position.x, view.position.y, view.position.z);
            }
        }
    }
}
