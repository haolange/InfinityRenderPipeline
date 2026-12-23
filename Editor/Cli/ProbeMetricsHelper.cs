using System;
using System.Collections.Generic;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.Editor
{
    [Serializable]
    internal sealed class ProbeMarkerSummary
    {
        public string name;
        public double mainThreadMeanMs;
        public double mainThreadCallsPerFrame;
        public double workerTotalMeanMs;
        public double workerSamplesPerFrame;
    }

    [Serializable]
    internal sealed class ProbeListDrawSummary
    {
        public string passToken;
        public string backend;
        public int viewIndex;
        public int drawCount;
        public int instanceCount;
        public long indirectArgsBytes;
        public long instanceToEntityBytes;
        public long instanceFadeBytes;
    }

    [Serializable]
    internal sealed class ProbePassMemorySummary
    {
        public string passName;
        public string passToken;
        public int memberEntityCount;
        public int maxInstanceCount;
        public int maxFadingInstanceCount;
        public int commandCount;
        public int commandHighWater;
        public int setElementLength;
        public long cpuTotalBytes;
        public long gpuTotalBytes;
        public long estimatedGpuListPayloadBytes;
        public long estimatedCpuListInstanceBytes;
    }

    [Serializable]
    internal sealed class ProbeMeshSnapshotSummary
    {
        public int entityCount;
        public int entityHighWater;
        public int elementSetCount;
        public int elementSetHighWater;
        public int setElementCount;
        public int setElementHighWater;
        public int sectionCount;
        public int materialCount;
        public int dynamicCount;
        public int viewProductions;
        public int viewUploadPasses;
        public int drawListProductions;
        public int drawListKernelDispatches;
        public int viewCullingJobs;
        public long lodEvaluations;
        public long planeTests;
        public long lightPlaneTests;
        public int totalSubmittedDrawLists;
        public int totalSubmittedDraws;
        public long worldCpuTotalBytes;
        public long elementSetsCpuBytes;
        public long setElementsCpuBytes;
        public long entitiesCpuBytes;
        public long worldGpuColumnsBytes;
        public long passCpuTotalBytes;
        public long passGpuTotalBytes;
        public long worldAndPassCpuTotalBytes;
        public long worldAndPassGpuTotalBytes;
        public List<ProbePassMemorySummary> passes = new List<ProbePassMemorySummary>();
        public List<ProbeListDrawSummary> listDraws = new List<ProbeListDrawSummary>();
    }

    internal sealed class SceneShadowOverrideScope : IDisposable
    {
        private readonly List<(MeshComponent component, ECastShadowMethod original)> m_Saved = new List<(MeshComponent, ECastShadowMethod)>();

        internal SceneShadowOverrideScope(bool enable)
        {
            if (!enable) return;
            MeshComponent[] components = UnityEngine.Object.FindObjectsByType<MeshComponent>();
            foreach (MeshComponent c in components)
            {
                if (c != null && c.CastShadow != ECastShadowMethod.Dynamic)
                {
                    m_Saved.Add((c, c.CastShadow));
                    c.CastShadow = ECastShadowMethod.Dynamic;
                }
            }
        }

        public void Dispose()
        {
            for (int i = m_Saved.Count - 1; i >= 0; --i)
            {
                (MeshComponent c, ECastShadowMethod original) = m_Saved[i];
                if (c != null)
                {
                    c.CastShadow = original;
                }
            }
            m_Saved.Clear();
        }
    }

    internal sealed class FrameTimingCollector
    {
        private readonly FrameTiming[] m_Buffer = new FrameTiming[16];
        private readonly List<double> m_GpuMs = new List<double>(256);
        private readonly List<double> m_CpuMs = new List<double>(256);
        private readonly double[] m_Scratch = new double[256];
        private int m_Capacity = 256;

        internal void Sample()
        {
            FrameTimingManager.CaptureFrameTimings();
            uint count = FrameTimingManager.GetLatestTimings((uint)m_Buffer.Length, m_Buffer);
            for (uint i = 0; i < count; ++i)
            {
                double gpu = m_Buffer[i].gpuFrameTime;
                double cpu = m_Buffer[i].cpuFrameTime;
                if (gpu > 0.0 && double.IsFinite(gpu) && m_GpuMs.Count < m_Capacity)
                {
                    m_GpuMs.Add(gpu);
                }
                if (cpu > 0.0 && double.IsFinite(cpu) && m_CpuMs.Count < m_Capacity)
                {
                    m_CpuMs.Add(cpu);
                }
            }
        }

        internal RuntimeProbeStat GpuStat() => ComputeStat(m_GpuMs);
        internal RuntimeProbeStat CpuStat() => ComputeStat(m_CpuMs);

        private RuntimeProbeStat ComputeStat(List<double> list)
        {
            int n = list.Count;
            if (n == 0) return new RuntimeProbeStat();
            for (int i = 0; i < n; ++i) m_Scratch[i] = list[i];
            Array.Sort(m_Scratch, 0, n);
            double sum = 0;
            for (int i = 0; i < n; ++i) sum += m_Scratch[i];
            return new RuntimeProbeStat
            {
                p50 = m_Scratch[(n - 1) / 2],
                p95 = m_Scratch[Mathf.Min(n - 1, (int)Math.Ceiling(n * 0.95) - 1)],
                min = m_Scratch[0],
                max = m_Scratch[n - 1],
                mean = sum / n
            };
        }
    }

    internal static class ProbeMetricsHelper
    {
        private static readonly string[] s_TrackedPrefixes =
        {
            "MeshCellCullingJob",
            "MeshClearCullingArraysJob",
            "MeshBuildGridJob",
            "MeshDrawSortJob",
            "MeshDrawMergeJob",
            "MeshStateCountJob",
            "MeshStateCPUAllocateJob",
            "MeshStateGPUAllocateJob",
            "MeshStateCPUWriteJob",
            "MeshTranslucentGatherJob",
            "MeshCPU.",
            "Mesh.",
            "RG.Execute.Submit",
            "Shadow.CasterQuery",
            "Shadows.DrawMesh",
            "RenderLoop.DrawMesh",
            "UpdateMeshWorldGPU"
        };

        internal static ProbeMeshSnapshotSummary CaptureMeshSnapshot(InfinityRenderPipelineBase pipeline)
        {
            MeshWorld world = pipeline.renderContext.sceneWorld.meshes;
            MeshWorldMemorySnapshot mem = world.ReadMemorySnapshot();
            var summary = new ProbeMeshSnapshotSummary
            {
                entityCount = mem.entityCount,
                entityHighWater = mem.entityHighWater,
                elementSetCount = mem.elementSetCount,
                elementSetHighWater = mem.elementSetHighWater,
                setElementCount = mem.setElementCount,
                setElementHighWater = mem.setElementHighWater,
                sectionCount = mem.sectionCount,
                materialCount = mem.materialCount,
                dynamicCount = mem.dynamicCount,
                viewProductions = world.stats.viewProductions,
                viewUploadPasses = world.stats.viewUploadPasses,
                drawListProductions = world.stats.drawListProductions,
                drawListKernelDispatches = world.stats.drawListKernelDispatches,
                viewCullingJobs = world.stats.viewCullingJobs,
                lodEvaluations = world.stats.lodEvaluations,
                planeTests = world.stats.planeTests,
                lightPlaneTests = world.stats.lightPlaneTests,
                worldCpuTotalBytes = mem.worldCpuTotalBytes,
                elementSetsCpuBytes = mem.elementSetsCpuBytes,
                setElementsCpuBytes = mem.setElementsCpuBytes,
                entitiesCpuBytes = mem.entitiesCpuBytes,
                worldGpuColumnsBytes = mem.worldGpuColumnsBytes,
                passCpuTotalBytes = mem.passCpuTotalBytes,
                passGpuTotalBytes = mem.passGpuTotalBytes,
                worldAndPassCpuTotalBytes = mem.worldAndPassCpuTotalBytes,
                worldAndPassGpuTotalBytes = mem.worldAndPassGpuTotalBytes
            };
            foreach (MeshPassMemorySnapshot p in mem.passes)
            {
                summary.passes.Add(new ProbePassMemorySummary
                {
                    passName = p.passName,
                    passToken = p.passToken,
                    memberEntityCount = p.memberEntityCount,
                    maxInstanceCount = p.maxInstanceCount,
                    maxFadingInstanceCount = p.maxFadingInstanceCount,
                    commandCount = p.commandCount,
                    commandHighWater = p.commandHighWater,
                    setElementLength = p.setElementLength,
                    cpuTotalBytes = p.cpuTotalBytes,
                    gpuTotalBytes = p.gpuTotalBytes,
                    estimatedGpuListPayloadBytes = p.estimatedGpuListPayloadBytes,
                    estimatedCpuListInstanceBytes = p.estimatedCpuListInstanceBytes
                });
            }
            foreach (MeshListDrawStat d in world.stats.listDrawStats)
            {
                summary.totalSubmittedDrawLists++;
                summary.totalSubmittedDraws += d.drawCount;
                summary.listDraws.Add(new ProbeListDrawSummary
                {
                    passToken = d.passToken,
                    backend = d.backend,
                    viewIndex = d.viewIndex,
                    drawCount = d.drawCount,
                    instanceCount = d.instanceCount,
                    indirectArgsBytes = d.indirectArgsBytes,
                    instanceToEntityBytes = d.instanceToEntityBytes,
                    instanceFadeBytes = d.instanceFadeBytes
                });
            }
            return summary;
        }

        internal static List<ProbeMarkerSummary> CollectProfilerJobMarkers(int firstFrame, int lastFrame, out int validFrames)
        {
            validFrames = 0;
            var totals = new Dictionary<string, (double mainMs, long mainCalls, double workerMs, long workerCalls)>(32);
            var children = new List<int>(64);
            for (int frame = firstFrame; frame <= lastFrame; ++frame)
            {
                bool frameCounted = false;
                for (int thread = 0; thread < 64; ++thread)
                {
                    using (HierarchyFrameDataView view = ProfilerDriver.GetHierarchyFrameDataView(frame, thread, HierarchyFrameDataView.ViewModes.Default, HierarchyFrameDataView.columnTotalTime, false))
                    {
                        if (view == null || !view.valid)
                        {
                            if (thread == 0) break;
                            continue;
                        }
                        if (!frameCounted)
                        {
                            validFrames++;
                            frameCounted = true;
                        }
                        bool isMain = thread == 0 || string.Equals(view.threadName, "Main Thread", StringComparison.Ordinal);
                        WalkMarkers(view, view.GetRootItemID(), isMain, children, totals);
                    }
                }
            }
            var result = new List<ProbeMarkerSummary>(totals.Count);
            if (validFrames > 0)
            {
                foreach (KeyValuePair<string, (double mainMs, long mainCalls, double workerMs, long workerCalls)> kv in totals)
                {
                    result.Add(new ProbeMarkerSummary
                    {
                        name = kv.Key,
                        mainThreadMeanMs = kv.Value.mainMs / validFrames,
                        mainThreadCallsPerFrame = (double)kv.Value.mainCalls / validFrames,
                        workerTotalMeanMs = kv.Value.workerMs / validFrames,
                        workerSamplesPerFrame = (double)kv.Value.workerCalls / validFrames
                    });
                }
                result.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.Ordinal));
            }
            return result;
        }

        private static bool IsTracked(string name)
        {
            for (int i = 0; i < s_TrackedPrefixes.Length; ++i)
            {
                if (name.StartsWith(s_TrackedPrefixes[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static void WalkMarkers(HierarchyFrameDataView view, int id, bool isMain, List<int> children,
            Dictionary<string, (double mainMs, long mainCalls, double workerMs, long workerCalls)> totals)
        {
            string name = view.GetItemName(id);
            if (name != null && IsTracked(name))
            {
                float ms = view.GetItemColumnDataAsFloat(id, HierarchyFrameDataView.columnTotalTime);
                totals.TryGetValue(name, out var acc);
                if (isMain)
                {
                    acc.mainMs += ms;
                    acc.mainCalls += 1;
                }
                else
                {
                    acc.workerMs += ms;
                    acc.workerCalls += 1;
                }
                totals[name] = acc;
            }
            children.Clear();
            view.GetItemChildren(id, children);
            if (children.Count == 0) return;
            int[] ids = children.ToArray();
            for (int i = 0; i < ids.Length; ++i)
            {
                WalkMarkers(view, ids[i], isMain, children, totals);
            }
        }
    }
}
