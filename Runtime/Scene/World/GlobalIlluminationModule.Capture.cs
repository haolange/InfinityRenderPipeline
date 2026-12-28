using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using InfinityTech.Component;
using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.SceneModules
{
    // The material capture: a surfel's albedo and emission are cooked; a material that changes after the bake (an Editor edit,
    // a script calling MaterialChanges.Notify) makes every surfel of the owners that use it capture
    // again. The capture pass
    // draws one point per surfel with the owner's material (GlobalIlluminationPass), within the capture surfel budget, page by
    // page from a cursor; a page that enters again starts from its cooked values and captures its changed owners again.
    internal sealed partial class GlobalIlluminationModule
    {
        // Per (directory source, owner): the material revision of its latest change and the material that now draws it.
        private readonly Dictionary<(int source, uint owner), (int revision, Material material)> m_ChangedOwners = new Dictionary<(int, uint), (int, Material)>();
        private int m_MaterialRevision;
        // This module's cursor into MaterialChanges, and the materials read at it.
        private int m_MaterialChangeCursor;
        private readonly HashSet<Material> m_ChangedMaterials = new HashSet<Material>();
        // Per directory page, committed and staged: the material revision its surfels are captured at and where its capture
        // stopped (the next surfel).
        private int[] m_CaptureRevisions = Array.Empty<int>(), m_StagedCaptureRevisions = Array.Empty<int>();
        private int[] m_CaptureCursors = Array.Empty<int>(), m_StagedCaptureCursors = Array.Empty<int>();
        private NativeList<uint4> m_CapturePoints;
        // One draw per (material, run of points): the capture pass draws them in this order.
        private readonly List<(Material material, int first, int count)> m_CaptureDraws = new List<(Material, int, int)>(16);
        private struct CapturePoint
        {
            public uint surfel, page;
            public float u, v, footprint;
            public uint vertexColor;
        }

        private readonly Dictionary<Material, List<CapturePoint>> m_CaptureByMaterial = new Dictionary<Material, List<CapturePoint>>();
        private readonly Stack<List<CapturePoint>> m_FreeCaptureLists = new Stack<List<CapturePoint>>();

        public NativeArray<uint4> capturePoints => m_CapturePoints.AsArray();
        public IReadOnlyList<(Material material, int first, int count)> captureDraws => m_CaptureDraws;

        private void ResizeCapture(int pageCount)
        {
            m_CaptureRevisions = new int[pageCount];
            m_StagedCaptureRevisions = new int[pageCount];
            m_CaptureCursors = new int[pageCount];
            m_StagedCaptureCursors = new int[pageCount];
            m_ChangedOwners.Clear();
            m_MaterialRevision = 0;
            // The new directory starts from cooked values: every change so far is read again (MaterialChanges keeps each
            // material's latest revision).
            m_MaterialChangeCursor = 0;
        }

        // A directory whose pages moved (synthesized pages added or removed; cooked pages keep their index).
        private void RemapCapture(ReadOnlySpan<int> previousOf)
        {
            m_CaptureRevisions = Remap(m_CaptureRevisions, previousOf);
            m_CaptureCursors = Remap(m_CaptureCursors, previousOf);
            m_StagedCaptureRevisions = new int[previousOf.Length];
            m_StagedCaptureCursors = new int[previousOf.Length];
        }

        // The owners each changed material draws, in every source of the directory (MaterialChanges, read from this module's
        // own cursor).
        private void CollectChangedMaterials()
        {
            if (MaterialChanges.revision == m_MaterialChangeCursor)
            {
                return;
            }
            m_ChangedMaterials.Clear();
            MaterialChanges.Read(ref m_MaterialChangeCursor, m_ChangedMaterials);
            ++m_MaterialRevision;
            for (int source = 0; source < m_Directory.sources.Count; ++source)
            {
                GlobalIlluminationComponent.CookedOwner[] owners = m_Directory.sources[source].component.ResolveCookedOwners(profile.profile);
                for (int i = 0; i < owners.Length; ++i)
                {
                    Material material = owners[i].ResolveMaterial();
                    if (material != null && m_ChangedMaterials.Contains(material))
                    {
                        m_ChangedOwners[(source, (uint)(i + 1))] = (m_MaterialRevision, material);
                    }
                }
            }
        }

        private void BeginCaptureFrame()
        {
            Array.Copy(m_CaptureRevisions, m_StagedCaptureRevisions, m_CaptureRevisions.Length);
            Array.Copy(m_CaptureCursors, m_StagedCaptureCursors, m_CaptureCursors.Length);
            m_CapturePoints.Clear();
            m_CaptureDraws.Clear();
        }

        private void EnterCapture(int page)
        {
            // The upload wrote the cooked values: every owner changed since the bake captures again.
            m_StagedCaptureRevisions[page] = 0;
            m_StagedCaptureCursors[page] = 0;
        }

        // The capture points of the transport-resident pages behind their changed owners, within the budget. A page whose
        // capture took points is relit with priority.
        private void ScheduleCapture()
        {
            if (m_ChangedOwners.Count == 0 || settings.captureSurfelsPerFrame <= 0)
            {
                return;
            }
            int left = settings.captureSurfelsPerFrame;
            for (int k = 0; k < m_ScheduledCount && left > 0; ++k)
            {
                int page = m_ScheduledPages[k];
                // A synthesized page has no cooked surfels to capture.
                if (m_StagedCaptureRevisions[page] == m_MaterialRevision || m_Directory.IsSynthesized(page))
                {
                    continue;
                }
                GlobalIlluminationDirectory.PageOrigin origin = m_Directory.origins[page];
                var reader = new PayloadReader(m_Directory.sources[origin.source].payload.AsReadOnlySpan());
                PayloadPage payloadPage = m_Directory.payloadPages[page];
                ReadOnlySpan<SurfelRecord> surfels = reader.Read<SurfelRecord>(EPayloadSection.Surfels).Slice((int)payloadPage.surfelFirst, (int)payloadPage.surfelCount);
                ReadOnlySpan<SurfelCaptureRecord> captures = reader.Read<SurfelCaptureRecord>(EPayloadSection.SurfelCaptures).Slice((int)payloadPage.surfelFirst, (int)payloadPage.surfelCount);
                int since = m_StagedCaptureRevisions[page];
                int surfelBase = m_Residency.StagedAllocation(page).surfelBase;
                int cursor = m_StagedCaptureCursors[page];
                bool took = false;
                for (; cursor < surfels.Length && left > 0; ++cursor)
                {
                    uint owner = surfels[cursor].ownerFlags & SurfelRecord.OwnerMask;
                    if (!m_ChangedOwners.TryGetValue((origin.source, owner), out (int revision, Material material) change) || change.revision <= since)
                    {
                        continue;
                    }
                    SurfelCaptureRecord capture = captures[cursor];
                    float radius = (surfels[cursor].positionZRadius >> 16) / 65535.0f * SurfelRecord.RadiusRange;
                    if (!m_CaptureByMaterial.TryGetValue(change.material, out List<CapturePoint> points))
                    {
                        points = m_FreeCaptureLists.Count > 0 ? m_FreeCaptureLists.Pop() : new List<CapturePoint>(256);
                        m_CaptureByMaterial.Add(change.material, points);
                    }
                    points.Add(new CapturePoint
                    {
                        surfel = (uint)(surfelBase + cursor),
                        page = PageAddress.Pack(m_Directory.pages[page].coord),
                        u = capture.u,
                        v = capture.v,
                        footprint = capture.uvDensity * radius,
                        vertexColor = capture.vertexColor,
                    });
                    --left;
                    took = true;
                }
                if (cursor >= surfels.Length)
                {
                    m_StagedCaptureRevisions[page] = m_MaterialRevision;
                    cursor = 0;
                }
                m_StagedCaptureCursors[page] = cursor;
                if (took)
                {
                    m_RelightSchedule.MarkDirty(page);
                }
            }
            foreach (KeyValuePair<Material, List<CapturePoint>> pair in m_CaptureByMaterial)
            {
                m_CaptureDraws.Add((pair.Key, m_CapturePoints.Length / 2, pair.Value.Count));
                foreach (CapturePoint point in pair.Value)
                {
                    m_CapturePoints.Add(new uint4(point.surfel, point.page, math.asuint(point.u), math.asuint(point.v)));
                    m_CapturePoints.Add(new uint4(math.asuint(point.footprint), point.vertexColor, 0u, 0u));
                }
                pair.Value.Clear();
                m_FreeCaptureLists.Push(pair.Value);
            }
            m_CaptureByMaterial.Clear();
        }

        private void CommitCapture()
        {
            (m_CaptureRevisions, m_StagedCaptureRevisions) = (m_StagedCaptureRevisions, m_CaptureRevisions);
            (m_CaptureCursors, m_StagedCaptureCursors) = (m_StagedCaptureCursors, m_CaptureCursors);
        }
    }
}
