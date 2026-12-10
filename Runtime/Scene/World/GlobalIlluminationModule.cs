using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using InfinityTech.Core;
using InfinityTech.Component;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.MeshPipeline;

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

        readonly PageResidency m_Residency;
        readonly VisibilityRunTable m_Runs;
        readonly Vector3[] m_InterestPoints = new Vector3[1];
        readonly List<(int residency, int runs, ResourceReuseFence fence)> m_RetireTickets = new List<(int, int, ResourceReuseFence)>(4);
        readonly Stack<List<int>> m_FreeRunLists = new Stack<List<int>>();
        readonly HashSet<ulong> m_PresentLights = new HashSet<ulong>();
        // Runs whose cooked values match the live light: the upload pass writes them and stages them produced.
        readonly List<(int run, int source, int valueFirst)> m_PendingCookedRuns = new List<(int, int, int)>();

        GlobalIlluminationDirectory m_Directory = GlobalIlluminationDirectory.Empty;
        List<int>[] m_PageRuns = Array.Empty<List<int>>();
        int m_DirectoryRevision = -1;
        int m_DirectoryContentRevision = -1;
        bool m_Staged;
        bool m_ReseedPending;
        int m_StaticCasterRevision;
        // The ray tracing scene was built this frame (it has instances): the Ray producer may trace.
        bool m_RaySceneBuilt;
        // A committed frame uploaded the field: receivers may sample it. Cleared while the GPU content is unknown.
        bool m_FieldPublished;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        bool m_ConfigurationErrorReported;
#endif
        EVisibilityBackend m_VisibilityBackend = EVisibilityBackend.ShadowMap;
        GlobalIlluminationCounters m_Counters;
        readonly ResourcePool m_ResourcePool;
        GlobalIlluminationPools m_Pools;
        string m_UnsupportedFormat;
        // Pending cooked runs this frame's upload wrote (the first ones of the list).
        int m_UploadedCookedRuns;

        // Editor edits of static native casters (GlobalIlluminationCasterWatcher); the mesh world counts its own static edits.
        static int s_StaticCasterEditRevision;

        public static void NotifyStaticCastersChanged() => ++s_StaticCasterEditRevision;

        public GlobalIlluminationCounters counters => m_Counters;

        public GlobalIlluminationDirectory directory => m_Directory;

        public PageResidency residency => m_Residency;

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
            m_Residency = new PageResidency(profile);
            m_Runs = new VisibilityRunTable(profile.visibilityValueCapacity);
            m_ResourcePool = resourcePool;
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

        /// <summary>Whether a stale run keeps weight 1 while the backend refreshes it.</summary>
        // TODO: the ShadowMap producer is not implemented (GlobalIlluminationModule.Frame.cs TryRefreshRun); until it is, the
        // ShadowMap backend refreshes nothing and its stale runs weigh 0.
        public static bool ResolveRefreshing(EVisibilityBackend backend, in GlobalIlluminationSettings settings) =>
            backend == EVisibilityBackend.Ray && settings.visibilityRaysPerFrame > 0;

        /// <summary>
        /// Stages this frame: the directory when the volume table changed, the residency around the interest point (kept when
        /// the frame has no camera), the state of every run and the frame's GPU work. Stages nothing, and so publishes nothing,
        /// when the solver cannot run this frame: the sky SH has not been committed yet, the visibility backend is Ray without a
        /// ready hardware environment (a configuration error, reported once; no other backend takes its place), or the device
        /// lacks a format.
        /// </summary>
        /// <param name="skyCommitted">The sky SH the solver reads has been committed (false in a pipeline's first frames).</param>
        /// <param name="hardwareRayTracingReady">The pipeline's ray tracing environment is ready on a hardware backend.</param>
        /// <param name="raySceneBuilt">That environment's scene was built this frame (it has instances).</param>
        public void StageFrame(bool hasInterestPoint, Vector3 interestPoint, LightModule lights, MeshWorld meshes, bool skyCommitted,
            bool hardwareRayTracingReady, bool raySceneBuilt)
        {
            if (!enabled || !skyCommitted)
            {
                return;
            }
            if (settings.visibilityBackend == EVisibilityBackend.Ray && !hardwareRayTracingReady)
            {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                if (!m_ConfigurationErrorReported)
                {
                    m_ConfigurationErrorReported = true;
                    Debug.LogError("InfinityRP: global illumination is off: its visibility backend is Ray, but the hardware ray tracing environment is not ready. Enable ray tracing on the pipeline asset or choose Automatic or Shadow Map.");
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
            m_StaticCasterRevision = meshes.staticGridRevision + s_StaticCasterEditRevision;
            m_InterestPoints[0] = interestPoint;
            m_Residency.Stage(new ReadOnlySpan<Vector3>(m_InterestPoints, 0, hasInterestPoint ? 1 : 0));
            m_Staged = true;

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
                CountRuns(page, lights, refreshing);
            }
            m_Counters.pagesWaitingDependencies = m_Residency.pagesWaitingDependencies;
            m_Counters.pagesMissingDependencies = m_Residency.pagesMissingDependencies;
            m_Counters.residencyAllocationFailures = m_Residency.allocationFailures;
            BuildFrame(lights, refreshing, ConsumeReseed());
        }

        public void BeginFrame()
        {
            m_Staged = false;
            m_FrameBuilt = false;
            m_Pools?.BeginFrame();
        }

        public void GraphFailed(bool queueUncertain)
        {
            m_Pools?.GraphFailed(queueUncertain);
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

        /// <summary>Whether the resident pages' dynamic content must be written again from their cooked data.</summary>
        public bool ConsumeReseed()
        {
            bool reseed = m_ReseedPending;
            m_ReseedPending = false;
            return reseed;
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
            m_Pools?.CommitFrame();
            // Every transport page relit this frame (entered ones after their upload in the same queue) may feed shading.
            for (int page = 0; page < m_Directory.pageCount; ++page)
            {
                if (m_Residency.Level(page) != EPageResidency.None)
                {
                    m_Residency.MarkReady(page);
                }
            }
            m_FieldPublished = true;
        }

        public void RollbackPending()
        {
            if (!m_Staged)
            {
                return;
            }
            m_Staged = false;
            m_Residency.Rollback();
            m_Runs.Rollback();
            m_Pools?.RollbackPending();
            m_UploadedCookedRuns = 0;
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
        bool EnsurePools()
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
            m_Pools = new GlobalIlluminationPools(m_ResourcePool, profile);
            return true;
        }

        void RebuildDirectory()
        {
            for (int page = 0; page < m_PageRuns.Length; ++page)
            {
                if (m_PageRuns[page] != null)
                {
                    ReleasePageRuns(page);
                }
            }
            m_Directory = GlobalIlluminationDirectory.Create(table.components, profile);
            m_Residency.SetDirectory(m_Directory.pages, m_Directory.pageCount, m_Directory.dependencies);
            m_PageRuns = new List<int>[m_Directory.pageCount];
            m_Counters.componentsWithoutAsset = m_Directory.componentsWithoutAsset;
            m_Counters.componentsRejected = m_Directory.componentsRejected;
        }

        // The page's runs follow the world light set: cooked runs when the page first becomes resident, then one run per
        // influencing light, at most MaxRunsPerPage. A dropped run asks for its values again every frame.
        void ReconcileRuns(int page, LightModule lights)
        {
            List<int> pageRuns = m_PageRuns[page];
            bool queueCooked = false;
            if (pageRuns == null)
            {
                pageRuns = m_FreeRunLists.Count > 0 ? m_FreeRunLists.Pop() : new List<int>(VisibilityRunTable.MaxRunsPerPage);
                m_PageRuns[page] = pageRuns;
                AddCookedRuns(page, pageRuns, lights);
                queueCooked = true;
            }
            ResidencyPage entry = m_Directory.pages[page];
            Vector3 pageMin = PageAddress.OriginOf(entry.coord);
            Vector3 pageMax = pageMin + new Vector3(PageAddress.PageSize);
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
                    m_Runs.Remove(run);
                    pageRuns.RemoveAt(i);
                    continue;
                }
                m_Runs.SetCastsShadow(run, worldLights[worldIndex].castShadows);
                VisibilityRun current = m_Runs.Run(run);
                if (current.castsShadow && current.valueBase < 0)
                {
                    queueCooked |= m_Runs.TryAllocateValues(run);
                }
                m_PresentLights.Add(record.lightKey);
            }
            for (int worldIndex = 0; worldIndex < worldLights.Count; ++worldIndex)
            {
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
            }
            if (queueCooked)
            {
                QueueCookedRuns(page, lights);
            }
        }

        // One run per cooked run of the page whose light is in the world light set.
        void AddCookedRuns(int page, List<int> pageRuns, LightModule lights)
        {
            GlobalIlluminationDirectory.PageOrigin origin = m_Directory.origins[page];
            GlobalIlluminationDirectory.Source source = m_Directory.sources[origin.source];
            var reader = new PayloadReader(source.payload.AsReadOnlySpan());
            PayloadPage payloadPage = m_Directory.payloadPages[page];
            ReadOnlySpan<PayloadVisibilityRun> cookedRuns = reader.Read<PayloadVisibilityRun>(EPayloadSection.VisibilityRuns);
            InfinityAdditionalLightData[] cookedLights = source.component.cookedLights;
            for (int i = 0; i < payloadPage.runCount && pageRuns.Count < VisibilityRunTable.MaxRunsPerPage; ++i)
            {
                PayloadVisibilityRun cooked = cookedRuns[(int)payloadPage.runFirst + i];
                InfinityAdditionalLightData light = cooked.cookedLight < cookedLights.Length ? cookedLights[cooked.cookedLight] : null;
                if (light && lights.ResolveWorldIndex(light.lightId) >= 0)
                {
                    pageRuns.Add(m_Runs.Add(page, light.lightId, (int)cooked.surfelCount, light.castShadows));
                }
            }
        }

        // Queues the cooked values of the page's unproduced runs whose light still has its cooked hash: the next upload
        // writes them and stages them produced. Called when the page's runs are created, when a dropped run gains its values
        // and when the resident content is uploaded again.
        void QueueCookedRuns(int page, LightModule lights)
        {
            List<int> pageRuns = m_PageRuns[page];
            GlobalIlluminationDirectory.PageOrigin origin = m_Directory.origins[page];
            GlobalIlluminationDirectory.Source source = m_Directory.sources[origin.source];
            var reader = new PayloadReader(source.payload.AsReadOnlySpan());
            PayloadPage payloadPage = m_Directory.payloadPages[page];
            ReadOnlySpan<PayloadVisibilityRun> cookedRuns = reader.Read<PayloadVisibilityRun>(EPayloadSection.VisibilityRuns);
            ReadOnlySpan<ulong> cookedHashes = reader.Read<ulong>(EPayloadSection.CookedLightHashes);
            InfinityAdditionalLightData[] cookedLights = source.component.cookedLights;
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

        int FindRun(List<int> pageRuns, ulong lightKey)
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

        bool IsCookedPending(int run)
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

        void CountRuns(int page, LightModule lights, bool refreshing)
        {
            List<int> pageRuns = m_PageRuns[page];
            for (int i = 0; i < pageRuns.Count; ++i)
            {
                int run = pageRuns[i];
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

        void ReleasePageRuns(int page)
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
        static bool Influences(in LightRecord record, Vector3 pageMin, Vector3 pageMax)
        {
            if (record.IsDirectional)
            {
                return true;
            }
            var center = new Vector3(record.positionRange.x, record.positionRange.y, record.positionRange.z);
            Vector3 outside = Vector3.Max(Vector3.Max(pageMin - center, center - pageMax), Vector3.zero);
            return outside.sqrMagnitude <= record.positionRange.w * record.positionRange.w;
        }
    }
}
