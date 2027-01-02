#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace InfinityTech.Rendering.RenderGraph
{
    internal struct RGScopeSnapshot
    {
        public EntityId target;
        public int id;
        public int parentScopeId;
        public string label;
        public ERGSchedulingBoundary boundary;
        public bool discarded;
    }

    internal struct RGDependencyEdgeSnapshot
    {
        public int fromPass;
        public int toPass;
        public ERGDependencyKind kind;
        public int resource;
    }

    // One pass of a compiled graph as the RenderGraph Viewer shows it. Resource lists hold RGGraphSnapshot.resources
    // indices.
    internal struct RGPassSnapshot
    {
        public int declarationIndex;
        public int scopeId;
        public string scopeLabel;
        public string localName;
        public string name;
        public EPassType type;
        public bool asyncCompute;
        public bool culled;
        public bool allowCulling;
        // Pass index this pass waits for (-1 none) and the first pass waiting for it (-1 none).
        public int waitsForPass;
        public int signalsToPass;
        public bool graphicsFence;
        public int segment;
        public int mergeGroup;
        public int subpass;
        public string cullReason;
        public ArraySegment<int> reads;
        public ArraySegment<int> inputAttachments;
        public bool nativeInputAttachments;
        public ArraySegment<int> writes;
        public ArraySegment<int> creates;
        public ArraySegment<int> releases;

        public readonly bool Reads(int resource) => reads.AsSpan().IndexOf(resource) >= 0;
        public readonly bool Writes(int resource) => writes.AsSpan().IndexOf(resource) >= 0;
        public readonly bool UsesInputAttachment(int resource) => inputAttachments.AsSpan().IndexOf(resource) >= 0;
    }

    internal struct RGResourceSnapshot
    {
        public ERGResourceType type;
        public int index;
        public string name;
        public bool imported;
        // Imported views sharing the same texture use its first graph-local index. No inference from descriptors.
        public int physicalTextureIndex;
        public int width;
        public int height;
        public int slices;
        public int capacityWidth;
        public int capacityHeight;
        public GraphicsFormat format;
        public string Describe()
        {
            if (type == ERGResourceType.Buffer)
            {
                return $"{width} × {height} B";
            }
            if (width == 0)
            {
                return "No descriptor";
            }
            string depth = slices > 1 ? $"x{slices}" : "";
            return $"{width}x{height}{depth} capacity {capacityWidth}x{capacityHeight} {format}";
        }
        // First and last live (not culled) pass that reads or writes it; -1 when unused.
        public int firstUse;
        public int lastUse;
        // Pass that allocates it from the pool and pass after which it returns there (-1: imported or never live).
        public int createPass;
        public int releasePass;
        public long estimatedBytes;
        public bool memoryless;
    }

    // A compiled graph: passes in compiled execution order, scope list, record order, dependency edges, then resources.
    internal sealed class RGGraphSnapshot
    {
        public long revision;
        public double capturedAt;
        internal bool displayed;
        internal readonly int[] offsets = new int[(int)ERGResourceType.Max];
        private int[] m_Access = Array.Empty<int>();
        private int m_AccessCount;

        internal void Reset()
        {
            scopes.Clear();
            passes.Clear();
            edges.Clear();
            resources.Clear();
            recordOrder.Clear();
            segmentCount = 0;
            m_AccessCount = 0;
        }

        // Pass positions move when visibility changes. Size the snapshot by its total reference count.
        internal void ReserveAccess(int count)
        {
            if (count > m_Access.Length)
                m_Access = new int[Mathf.NextPowerOfTwo(count)];
        }

        internal ArraySegment<int> TakeAccess(int count)
        {
            var range = new ArraySegment<int>(m_Access, m_AccessCount, count);
            m_AccessCount += count;
            return range;
        }

        internal int FindScope(EntityId target)
        {
            for (int i = 1; i < scopes.Count; ++i)
            {
                if (scopes[i].target == target && !scopes[i].discarded)
                {
                    return i;
                }
            }
            return -1;
        }
        public string label;
        public int frame;
        public int segmentCount;
        public long peakLiveBytes;
        public string[] compileMarkers = Array.Empty<string>();
        public readonly List<RGScopeSnapshot> scopes = new List<RGScopeSnapshot>();
        public readonly List<int> recordOrder = new List<int>();
        public readonly List<RGDependencyEdgeSnapshot> edges = new List<RGDependencyEdgeSnapshot>();
        public readonly List<RGPassSnapshot> passes = new List<RGPassSnapshot>();
        public readonly List<RGResourceSnapshot> resources = new List<RGResourceSnapshot>();

        public int CountCulled()
        {
            int count = 0;
            foreach (RGPassSnapshot pass in passes)
            {
                if (pass.culled)
                {
                    count++;
                }
            }
            return count;
        }

        public int CountAsync()
        {
            int count = 0;
            foreach (RGPassSnapshot pass in passes)
            {
                if (pass.asyncCompute && !pass.culled)
                {
                    count++;
                }
            }
            return count;
        }

        public int CountReordered()
        {
            int count = 0;
            for (int i = 0; i < passes.Count; i++)
            {
                if (passes[i].declarationIndex != i)
                {
                    count++;
                }
            }
            return count;
        }

        public string ToText()
        {
            var text = new StringBuilder();
            text.Append("graph ").Append(label).Append(" frame ").Append(frame).Append(" revision ").Append(revision)
                .Append(" scopes ").Append(scopes.Count);
            if (compileMarkers != null && compileMarkers.Length > 0)
            {
                text.Append(" compile ").Append(string.Join(",", compileMarkers));
            }
            text.AppendLine();
            for (int s = 0; s < scopes.Count; s++)
            {
                RGScopeSnapshot scope = scopes[s];
                text.Append("scope ").Append(scope.id).Append(' ').Append(scope.label)
                    .Append(" target ").Append(scope.target.ToString())
                    .Append(" [parent ").Append(scope.parentScopeId)
                    .Append(", ").Append(scope.boundary)
                    .Append(scope.discarded ? ", discarded" : "")
                    .Append(']').AppendLine();
            }
            for (int i = 0; i < passes.Count; i++)
            {
                RGPassSnapshot pass = passes[i];
                text.Append(i).Append(" (decl=").Append(pass.declarationIndex)
                    .Append(" scope=").Append(pass.scopeId).Append(':').Append(pass.scopeLabel).Append(") ")
                    .Append(pass.name).Append(" [").Append(pass.type).Append(pass.asyncCompute ? ", async" : "")
                    .Append(pass.culled ? ", culled" : "").Append(" segment ").Append(pass.segment);
                if (pass.mergeGroup >= 0)
                {
                    text.Append(" merge ").Append(pass.mergeGroup).Append('.').Append(pass.subpass);
                }
                text.Append(']');
                if (pass.culled && !string.IsNullOrEmpty(pass.cullReason))
                {
                    text.Append(" (").Append(pass.cullReason).Append(')');
                }
                if (pass.waitsForPass >= 0)
                {
                    text.Append(" waits ").Append(pass.waitsForPass);
                }
                text.AppendLine();
                AppendIncomingDependencies(text, i);
                AppendResources(text, "  reads", pass.reads);
                if (pass.inputAttachments.Count > 0)
                {
                    text.Append(pass.nativeInputAttachments ? "  inputs (native):" : "  inputs (fallback):");
                    for (int slot = 0; slot < pass.inputAttachments.Count; ++slot)
                    {
                        int resource = pass.inputAttachments[slot];
                        text.Append(" [").Append(slot).Append("] ").Append(resource >= 0 ? resources[resource].name + "#" + resource : "<none>");
                    }
                    text.AppendLine();
                }
                AppendResources(text, "  writes", pass.writes);
                AppendResources(text, "  creates", pass.creates);
                AppendResources(text, "  releases", pass.releases);
            }
            for (int i = 0; i < resources.Count; ++i)
            {
                RGResourceSnapshot resource = resources[i];
                text.Append("resource #").Append(i).Append(' ').Append(resource.name).Append(' ').Append(resource.Describe())
                    .Append(resource.imported ? " imported" : " transient").Append(" access ").Append(resource.firstUse)
                    .Append("..").Append(resource.lastUse).Append(" create ").Append(resource.createPass)
                    .Append(" release ").Append(resource.releasePass).Append(" physicalTextureIndex ").Append(resource.physicalTextureIndex).AppendLine();
            }
            return text.ToString();
        }

        private void AppendIncomingDependencies(StringBuilder text, int passIndex)
        {
            bool wroteHeader = false;
            for (int e = 0; e < edges.Count; e++)
            {
                RGDependencyEdgeSnapshot edge = edges[e];
                if (edge.toPass != passIndex)
                {
                    continue;
                }
                if (!wroteHeader)
                {
                    text.Append("  deps:");
                    wroteHeader = true;
                }
                text.Append(' ').Append(edge.fromPass).Append('(').Append(edge.kind);
                if (edge.resource >= 0 && edge.resource < resources.Count)
                {
                    text.Append(':').Append(resources[edge.resource].name).Append('#').Append(edge.resource);
                }
                text.Append(')');
            }
            if (wroteHeader)
            {
                text.AppendLine();
            }
        }

        private void AppendResources(StringBuilder text, string label, ArraySegment<int> list)
        {
            if (list.Count == 0)
            {
                return;
            }
            text.Append(label).Append(':');
            foreach (int resource in list)
            {
                text.Append(' ').Append(resources[resource].name).Append('#').Append(resource);
            }
            text.AppendLine();
        }
    }

    internal readonly struct RGGraphKey : IEquatable<RGGraphKey>
    {
        internal readonly string label;
        internal readonly EntityId firstTarget;

        internal RGGraphKey(string label, EntityId firstTarget = default)
        {
            this.label = label;
            this.firstTarget = firstTarget;
        }

        public bool Equals(RGGraphKey other) => firstTarget == other.firstTarget && label == other.label;
        public override bool Equals(object other) => other is RGGraphKey key && Equals(key);
        public override int GetHashCode() => (label?.GetHashCode() ?? 0) * 397 ^ firstTarget.GetHashCode();
    }

    // Publication and display run on the main thread. Never overwrite the published or displayed snapshot.
    internal static class RGDebugSession
    {
        private const int MaxStreams = 32;
        private static readonly Dictionary<RGGraphKey, RGGraphSnapshot> s_Latest = new Dictionary<RGGraphKey, RGGraphSnapshot>();
        // One spare for publication, one for the reader if a second stream publishes before the UI runs.
        private static readonly Stack<RGGraphSnapshot> s_Spare = new Stack<RGGraphSnapshot>(2);
        private static long s_Revision;
        public static long revision => s_Revision;
        public static long streamRevision { get; private set; }
        public static bool captureEnabled;
        public static bool paused;
        public static double interval;
        public static event Action changed;
        public static IReadOnlyDictionary<RGGraphKey, RGGraphSnapshot> latest => s_Latest;

        internal static RGGraphSnapshot FindTarget(EntityId target)
        {
            RGGraphSnapshot found = null;
            foreach (RGGraphSnapshot snapshot in s_Latest.Values)
            {
                if ((found == null || snapshot.revision > found.revision) && snapshot.FindScope(target) >= 0)
                {
                    found = snapshot;
                }
            }
            return found;
        }

        internal static void Capture(RGBuilder graph)
        {
            string label = string.IsNullOrEmpty(graph.debugLabel) ? graph.name : graph.debugLabel;
            var key = new RGGraphKey(label, graph.ScopeCount > 1 ? graph.GetScopeRecord(1).debugTarget : default);
            double now = Time.realtimeSinceStartupAsDouble;
            if (s_Latest.TryGetValue(key, out RGGraphSnapshot previous) && now - previous.capturedAt < interval)
            {
                return;
            }
            RGGraphSnapshot snapshot = graph.CaptureDebugSnapshot(s_Spare.Count > 0 ? s_Spare.Pop() : null);
            snapshot.capturedAt = now;
            snapshot.revision = ++s_Revision;
            Publish(snapshot);
        }

        internal static void Publish(RGGraphSnapshot snapshot)
        {
            var key = new RGGraphKey(snapshot.label, snapshot.scopes.Count > 1 ? snapshot.scopes[1].target : default);
            bool inserted = !s_Latest.TryGetValue(key, out RGGraphSnapshot previous);
            if (inserted || previous.scopes.Count != snapshot.scopes.Count ||
                snapshot.scopes.Count > 1 && previous.scopes[1].label != snapshot.scopes[1].label)
                ++streamRevision;
            if (inserted && s_Latest.Count == MaxStreams)
            {
                RGGraphKey oldest = default;
                foreach (KeyValuePair<RGGraphKey, RGGraphSnapshot> entry in s_Latest)
                {
                    if (previous == null || entry.Value.revision < previous.revision)
                    {
                        previous = entry.Value;
                        oldest = entry.Key;
                    }
                }
                s_Latest.Remove(oldest);
            }
            s_Latest[key] = snapshot;
            if (previous != null && !previous.displayed && previous != snapshot)
            {
                s_Spare.Push(previous);
            }
            changed?.Invoke();
        }

        internal static void ReleaseDisplay(RGGraphSnapshot snapshot)
        {
            snapshot.displayed = false;
            if (!s_Latest.ContainsValue(snapshot))
            {
                s_Spare.Push(snapshot);
            }
        }

        public static void Clear()
        {
            s_Latest.Clear();
            s_Spare.Clear();
            ++streamRevision;
            changed?.Invoke();
        }
    }
}
#endif
