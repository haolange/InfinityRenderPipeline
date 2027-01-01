using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.Reflection;
using NVector3 = System.Numerics.Vector3;

namespace InfinityTech.Rendering.SceneModules
{
    // The relit reflection captures. A cooked capture of a published shading page holds one of MaxResidentReflections slots,
    // nearest the viewers first: its texel bindings are uploaded into the slot's region of the binding buffer and its unfiltered
    // cube (GlobalIlluminationPools.AcquireReflection) is relit face by face within the reflection face budget
    // (RelightReflection, after the gather), the slots taking turns like pages (PageWorkSchedule). A slot is published to the
    // reflection atlas (reflectionCubes) once a full pass committed after it took its capture, with the frame that pass ended
    // as the cube's version, so the atlas filters it again after every pass. A slot a capture left is free from the next frame
    // on: the cameras of the frame it left still filter its committed cube.
    internal sealed partial class GlobalIlluminationModule
    {
        private const int ReflectionSlots = GlobalIlluminationCapacity.MaxResidentReflections;
        private const int ReflectionFaces = 6;

        // Per slot, committed and staged: the directory capture it holds (-1: none), the content id of that holding (a new
        // one whenever the slot owes a fresh pass) and its cube.
        private int[] m_SlotCaptures = NewReflectionSlots(), m_StagedSlotCaptures = NewReflectionSlots();
        private ulong[] m_SlotContents = new ulong[ReflectionSlots], m_StagedSlotContents = new ulong[ReflectionSlots];
        private TextureHandle[] m_SlotTexturesHandle = new TextureHandle[ReflectionSlots], m_StagedSlotTexturesHandle = new TextureHandle[ReflectionSlots];
        // Per directory capture: its staged slot (-1: none).
        private int[] m_CaptureSlots = Array.Empty<int>();
        private ulong m_NextReflectionContent;
        private readonly PageWorkSchedule m_ReflectionSchedule = CreateReflectionSchedule();
        private readonly int[] m_ReflectionScheduleSlots = new int[ReflectionSlots];
        private readonly int[] m_ReflectionScheduleUnits = new int[ReflectionSlots];
        private readonly uint[] m_ReflectionFaceMasks = new uint[ReflectionSlots];
        // Captures of published pages without a slot this frame: (squared distance to the nearest viewer, capture).
        private readonly List<(float distance, int capture)> m_ReflectionCandidates = new List<(float, int)>(64);
        // A comparer object, not a Comparison: List.Sort(Comparison) wraps the delegate in a new comparer at every call.
        private static readonly IComparer<(float distance, int capture)> s_NearestFirst = Comparer<(float distance, int capture)>.Create((left, right) => left.distance.CompareTo(right.distance));
        private readonly List<ReflectionCubeSource> m_ReflectionCubes = new List<ReflectionCubeSource>(ReflectionSlots);

        private NativeList<ReflectionBinding> m_ReflectionBindingUploads;
        private NativeList<GlobalIlluminationUploadRange> m_ReflectionBindingRanges;
        // One entry per relit slot: first binding, the capture's page slot, the faces relit this frame and the face resolution.
        private NativeList<uint4> m_ReflectionWork;
        private readonly List<int> m_ReflectionWorkSlots = new List<int>(ReflectionSlots);

        /// <summary>The published relit captures, as of the last committed frame (ReflectionContext admits them per camera).</summary>
        public List<ReflectionCubeSource> reflectionCubes => m_ReflectionCubes;
        public NativeArray<ReflectionBinding> reflectionBindingUploads => m_ReflectionBindingUploads.AsArray();
        public NativeArray<GlobalIlluminationUploadRange> reflectionBindingRanges => m_ReflectionBindingRanges.AsArray();
        public NativeArray<uint4> reflectionWork => m_ReflectionWork.AsArray();

        /// <summary>The cube the reflection work entry relights.</summary>
        public TextureHandle ReadReflectionTarget(int entry) => m_StagedSlotTexturesHandle[m_ReflectionWorkSlots[entry]];

        private static int[] NewReflectionSlots()
        {
            var slots = new int[ReflectionSlots];
            Array.Fill(slots, -1);
            return slots;
        }

        private static PageWorkSchedule CreateReflectionSchedule()
        {
            var schedule = new PageWorkSchedule();
            schedule.Resize(ReflectionSlots);
            return schedule;
        }

        private void CreateReflectionFrame()
        {
            m_ReflectionBindingUploads = new NativeList<ReflectionBinding>(4096, Allocator.Persistent);
            m_ReflectionBindingRanges = new NativeList<GlobalIlluminationUploadRange>(4, Allocator.Persistent);
            m_ReflectionWork = new NativeList<uint4>(ReflectionSlots, Allocator.Persistent);
        }

        private void DisposeReflectionFrame()
        {
            m_ReflectionBindingUploads.Dispose();
            m_ReflectionBindingRanges.Dispose();
            m_ReflectionWork.Dispose();
        }

        // A new directory: no capture holds a slot, nothing is published.
        private void ResizeReflections(int captureCount)
        {
            m_CaptureSlots = new int[captureCount];
            Array.Fill(m_SlotCaptures, -1);
            Array.Fill(m_StagedSlotCaptures, -1);
            m_ReflectionSchedule.Resize(ReflectionSlots);
            m_ReflectionCubes.Clear();
        }

        // After the page loop: slots of captures whose page is no longer published are released, free slots go to the nearest
        // captures of published pages, a slot that took a capture (or lost its cube) uploads the capture's bindings and owes a
        // pass, and the face budget is shared among the held slots.
        private void BuildReflections(bool reseed)
        {
            Array.Copy(m_SlotCaptures, m_StagedSlotCaptures, ReflectionSlots);
            Array.Copy(m_SlotContents, m_StagedSlotContents, ReflectionSlots);
            Array.Copy(m_SlotTexturesHandle, m_StagedSlotTexturesHandle, ReflectionSlots);
            m_ReflectionSchedule.Begin();
            m_ReflectionBindingUploads.Clear();
            m_ReflectionBindingRanges.Clear();
            m_ReflectionWork.Clear();
            m_ReflectionWorkSlots.Clear();
            m_ReflectionCandidates.Clear();

            GlobalIlluminationDirectory.ReflectionOrigin[] reflections = m_Directory.reflections;
            Array.Fill(m_CaptureSlots, -1);
            for (int slot = 0; slot < ReflectionSlots; ++slot)
            {
                int capture = m_StagedSlotCaptures[slot];
                if (capture < 0)
                {
                    continue;
                }
                if (IsPublished(reflections[capture].page, reseed))
                {
                    m_CaptureSlots[capture] = slot;
                }
                else
                {
                    m_StagedSlotCaptures[slot] = -1;
                }
            }

            for (int capture = 0; capture < reflections.Length; ++capture)
            {
                if (m_CaptureSlots[capture] < 0 && IsPublished(reflections[capture].page, reseed))
                {
                    m_ReflectionCandidates.Add((NearestViewerDistance(ReadCaptureRecord(capture)), capture));
                }
            }
            m_ReflectionCandidates.Sort(s_NearestFirst);
            int taken = 0;
            for (int slot = 0; slot < ReflectionSlots && taken < m_ReflectionCandidates.Count; ++slot)
            {
                // A slot released this frame stays out until the frame commits: cameras still filter its committed cube.
                if (m_SlotCaptures[slot] >= 0 || m_StagedSlotCaptures[slot] >= 0)
                {
                    continue;
                }
                int capture = m_ReflectionCandidates[taken++].capture;
                m_StagedSlotCaptures[slot] = capture;
                m_CaptureSlots[capture] = slot;
            }
            m_Counters.reflectionCapturesOverSlots = m_ReflectionCandidates.Count - taken;

            int resolution = profile.reflectionResolution;
            int texelsPerCapture = ReflectionFaces * resolution * resolution;
            int heldCount = 0;
            for (int slot = 0; slot < ReflectionSlots; ++slot)
            {
                int capture = m_StagedSlotCaptures[slot];
                if (capture < 0)
                {
                    continue;
                }
                m_StagedSlotTexturesHandle[slot] = m_Pools.AcquireReflection(slot, out bool created);
                if (created || capture != m_SlotCaptures[slot])
                {
                    m_StagedSlotContents[slot] = ++m_NextReflectionContent;
                    m_ReflectionSchedule.Enter(slot, ReflectionFaces);
                    UploadReflectionBindings(capture, slot * texelsPerCapture, texelsPerCapture);
                }
                m_ReflectionScheduleSlots[heldCount] = slot;
                m_ReflectionScheduleUnits[heldCount++] = ReflectionFaces;
            }
            m_Counters.reflectionCapturesResident = heldCount;

            m_ScheduledWork.Clear();
            m_ReflectionSchedule.Schedule(new ReadOnlySpan<int>(m_ReflectionScheduleSlots, 0, heldCount), new ReadOnlySpan<int>(m_ReflectionScheduleUnits, 0, heldCount),
                settings.reflectionFacesPerFrame, m_SolveIndex, m_ScheduledWork);
            Array.Clear(m_ReflectionFaceMasks, 0, ReflectionSlots);
            foreach ((int slot, int face) in m_ScheduledWork)
            {
                m_ReflectionFaceMasks[slot] |= 1u << face;
            }
            for (int slot = 0; slot < ReflectionSlots; ++slot)
            {
                if (m_ReflectionFaceMasks[slot] == 0u)
                {
                    continue;
                }
                int page = reflections[m_StagedSlotCaptures[slot]].page;
                m_ReflectionWork.Add(new uint4((uint)(slot * texelsPerCapture), (uint)m_Residency.StagedAllocation(page).slot, m_ReflectionFaceMasks[slot], (uint)resolution));
                m_ReflectionWorkSlots.Add(slot);
            }
        }

        private void UploadReflectionBindings(int capture, int destination, int count)
        {
            GlobalIlluminationDirectory.ReflectionOrigin origin = m_Directory.reflections[capture];
            var reader = new PayloadReader(m_Directory.sources[origin.source].payload.AsReadOnlySpan());
            ReflectionCaptureRecord record = reader.Read<ReflectionCaptureRecord>(EPayloadSection.ReflectionCaptures)[origin.capture];
            ReadOnlySpan<ReflectionBinding> bindings = reader.Read<ReflectionBinding>(EPayloadSection.ReflectionBindings).Slice((int)record.bindingBase, count);
            m_ReflectionBindingRanges.Add(new GlobalIlluminationUploadRange { sourceStart = m_ReflectionBindingUploads.Length, destinationStart = destination, count = count });
            foreach (ReflectionBinding binding in bindings)
            {
                m_ReflectionBindingUploads.Add(binding);
            }
        }

        private ReflectionCaptureRecord ReadCaptureRecord(int capture)
        {
            GlobalIlluminationDirectory.ReflectionOrigin origin = m_Directory.reflections[capture];
            var reader = new PayloadReader(m_Directory.sources[origin.source].payload.AsReadOnlySpan());
            return reader.Read<ReflectionCaptureRecord>(EPayloadSection.ReflectionCaptures)[origin.capture];
        }

        private float NearestViewerDistance(in ReflectionCaptureRecord record)
        {
            var center = new NVector3(record.centerX, record.centerY, record.centerZ);
            float nearest = float.MaxValue;
            for (int i = 0; i < m_InterestCount; ++i)
            {
                nearest = Math.Min(nearest, NVector3.DistanceSquared(center, m_InterestPositions[i]));
            }
            return nearest;
        }

        // The committed slots that completed a pass since they took their capture, as the atlas's produced cubes.
        private void CommitReflections()
        {
            (m_SlotCaptures, m_StagedSlotCaptures) = (m_StagedSlotCaptures, m_SlotCaptures);
            (m_SlotContents, m_StagedSlotContents) = (m_StagedSlotContents, m_SlotContents);
            (m_SlotTexturesHandle, m_StagedSlotTexturesHandle) = (m_StagedSlotTexturesHandle, m_SlotTexturesHandle);
            m_ReflectionSchedule.Commit();
            m_ReflectionCubes.Clear();
            for (int slot = 0; slot < ReflectionSlots; ++slot)
            {
                int capture = m_SlotCaptures[slot];
                if (capture < 0 || !m_ReflectionSchedule.IsComplete(slot))
                {
                    continue;
                }
                ReflectionCaptureRecord record = ReadCaptureRecord(capture);
                Bounds room = default;
                room.SetMinMax(new Vector3(record.boxMinX, record.boxMinY, record.boxMinZ),
                    new Vector3(record.boxMaxX, record.boxMaxY, record.boxMaxZ));
                m_ReflectionCubes.Add(new ReflectionCubeSource
                {
                    contentId = m_SlotContents[slot],
                    cubeArrayHandle = m_SlotTexturesHandle[slot].texture,
                    version = (uint)m_ReflectionSchedule.LastCompleted(slot),
                    capturePosition = new Vector3(record.centerX, record.centerY, record.centerZ),
                    projectionExtents = room.extents,
                    influence = ReflectionInfluence.CreateRoomBox(room, ReflectionCaptureRecord.RayLimit),
                });
            }
            m_Counters.reflectionCapturesPublished = m_ReflectionCubes.Count;
        }
    }
}
