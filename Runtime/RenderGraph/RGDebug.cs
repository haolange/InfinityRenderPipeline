using System;
using System.Collections.Generic;
using System.Text;

namespace InfinityTech.Rendering.RenderGraph
{
    internal struct RGScopeSnapshot
    {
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
        public int[] reads;
        public int[] inputAttachments;
        public bool nativeInputAttachments;
        public int[] writes;
        public int[] creates;
        public int[] releases;
    }

    internal struct RGResourceSnapshot
    {
        public ERGResourceType type;
        public int index;
        public string name;
        public bool imported;
        public string description;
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
            text.Append("graph ").Append(label).Append(" frame ").Append(frame)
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
                if (pass.inputAttachments != null && pass.inputAttachments.Length > 0)
                {
                    text.Append(pass.nativeInputAttachments ? "  inputs (native):" : "  inputs (fallback):");
                    for (int slot = 0; slot < pass.inputAttachments.Length; ++slot)
                    {
                        int resource = pass.inputAttachments[slot];
                        text.Append(" [").Append(slot).Append("] ").Append(resource >= 0 ? resources[resource].name : "<none>");
                    }
                    text.AppendLine();
                }
                AppendResources(text, "  writes", pass.writes);
                AppendResources(text, "  creates", pass.creates);
                AppendResources(text, "  releases", pass.releases);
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
                    text.Append(':').Append(resources[edge.resource].name);
                }
                text.Append(')');
            }
            if (wroteHeader)
            {
                text.AppendLine();
            }
        }

        private void AppendResources(StringBuilder text, string label, int[] list)
        {
            if (list == null || list.Length == 0)
            {
                return;
            }
            text.Append(label).Append(':');
            foreach (int resource in list)
            {
                text.Append(' ').Append(resources[resource].name);
            }
            text.AppendLine();
        }
    }

    /// <summary>
    /// Hook of the RenderGraph Viewer (Editor/RenderGraph/InfinityRenderGraphViewer.cs). While a viewer is open every
    /// executed graph publishes a snapshot right after compilation, keyed by its label (the camera); nothing is
    /// recorded or allocated otherwise.
    /// </summary>
    internal static class RGDebugSession
    {
        private static readonly Dictionary<string, RGGraphSnapshot> s_Latest = new Dictionary<string, RGGraphSnapshot>();

        public static bool captureEnabled;
        // Keeps the current snapshots while the viewer inspects them.
        public static bool paused;
        public static event Action changed;

        public static IReadOnlyDictionary<string, RGGraphSnapshot> latest => s_Latest;

        internal static void Publish(RGGraphSnapshot snapshot)
        {
            if (paused || snapshot == null)
            {
                return;
            }
            s_Latest[snapshot.label ?? string.Empty] = snapshot;
            changed?.Invoke();
        }

        public static void Clear()
        {
            s_Latest.Clear();
            changed?.Invoke();
        }
    }
}
