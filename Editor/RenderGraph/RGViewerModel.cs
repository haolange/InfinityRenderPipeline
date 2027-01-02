using System;
using System.Collections.Generic;
using UnityEngine;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Editor
{
    internal enum ERGViewerScale { Overview, Passes, Resources }
    internal enum ERGViewerLinks { Selection, Waits, Flow, Compiled }

    // Everything in this index belongs to one published revision. A pass number is always execution order.
    internal sealed class RGViewerModel
    {
        internal sealed class Access
        {
            internal readonly List<int> readers = new List<int>();
            internal readonly List<int> writers = new List<int>();
            internal int lastWriter = -1;
            internal int firstScope = -1;
            internal bool shared;

            internal void Visit(int scope)
            {
                if (firstScope < 0) firstScope = scope;
                shared |= scope != firstScope;
            }
        }

        internal readonly struct Link
        {
            internal readonly int from;
            internal readonly int to;
            internal readonly int resource;

            internal Link(int from, int to, int resource)
            {
                this.from = from;
                this.to = to;
                this.resource = resource;
            }
        }

        internal RGGraphSnapshot graph;
        internal readonly List<Link> flow = new List<Link>();
        internal readonly List<Link> waits = new List<Link>();
        internal readonly Access[] access;
        internal readonly List<int>[] ports;
        internal readonly string[] passTitles;
        internal readonly string[] descriptions;
        internal readonly string[] features;
        internal readonly int sharedCount;

        internal RGViewerModel(RGGraphSnapshot graph)
        {
            this.graph = graph;
            access = new Access[graph.resources.Count];
            descriptions = new string[access.Length];
            for (int i = 0; i < access.Length; ++i)
            {
                access[i] = new Access();
                descriptions[i] = graph.resources[i].Describe();
            }

            passTitles = new string[graph.passes.Count];
            features = new string[graph.passes.Count];
            ports = new List<int>[graph.passes.Count];
            for (int i = 0; i < graph.passes.Count; ++i)
            {
                RGPassSnapshot pass = graph.passes[i];
                int slash = pass.name.IndexOf('/');
                features[i] = slash < 0 ? "" : pass.name.Substring(0, slash);
                passTitles[i] = DisplayTitle(string.IsNullOrEmpty(pass.localName) ? pass.name : pass.localName);
                ports[i] = new List<int>();
                foreach (int id in pass.writes)
                {
                    if (!ports[i].Contains(id)) ports[i].Add(id);
                }
                foreach (int id in pass.reads)
                {
                    if (!ports[i].Contains(id)) ports[i].Add(id);
                }
                if (pass.culled) continue;
                if (pass.waitsForPass >= 0) waits.Add(new Link(pass.waitsForPass, i, -1));
                // Read before writing so a read-modify-write sees the previous version.
                foreach (int id in ports[i])
                {
                    Access use = access[id];
                    use.Visit(pass.scopeId);
                    if (pass.Reads(id))
                    {
                        use.readers.Add(i);
                        if (use.lastWriter >= 0) flow.Add(new Link(use.lastWriter, i, id));
                    }
                    if (pass.Writes(id))
                    {
                        use.writers.Add(i);
                        use.lastWriter = i;
                    }
                }
            }
            foreach (Access use in access)
            {
                if (use.shared) ++sharedCount;
            }
            for (int i = 0; i < ports.Length; ++i)
            {
                RGPassSnapshot pass = graph.passes[i];
                int Rank(int id) => (pass.Writes(id) ? 100 : 0)
                    + (graph.resources[id].type == ERGResourceType.Texture ? 25 : 0)
                    + (graph.resources[id].imported ? 0 : 10) + Math.Min(9, access[id].readers.Count);
                ports[i].Sort((left, right) => Rank(right).CompareTo(Rank(left)));
            }
        }

        internal static string DisplayTitle(string name)
        {
            foreach (string prefix in s_Prefixes)
            {
                if (name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.Ordinal))
                {
                    name = name.Substring(prefix.Length);
                    break;
                }
            }
            return UnityEditor.ObjectNames.NicifyVariableName(name);
        }

        private static readonly string[] s_Prefixes = { "Compute", "Raster", "RayTracing", "Upload", "Copy" };

        internal static bool SameAccess(ArraySegment<int> left, ArraySegment<int> right)
        {
            if (left.Count != right.Count) return false;
            for (int i = 0; i < left.Count; ++i)
            {
                if (left[i] != right[i]) return false;
            }
            return true;
        }

        // Reuse the existing display on structurally unchanged frames, including its viewport and selection.
        internal bool Matches(RGGraphSnapshot candidate)
        {
            if (graph == candidate) return true;
            if (graph.label != candidate.label || graph.peakLiveBytes != candidate.peakLiveBytes || graph.passes.Count != candidate.passes.Count
                || graph.resources.Count != candidate.resources.Count || graph.edges.Count != candidate.edges.Count
                || graph.scopes.Count != candidate.scopes.Count) return false;
            for (int i = 0; i < graph.scopes.Count; ++i)
            {
                RGScopeSnapshot a = graph.scopes[i], b = candidate.scopes[i];
                if (a.target != b.target || a.label != b.label || a.discarded != b.discarded || a.parentScopeId != b.parentScopeId || a.boundary != b.boundary) return false;
            }
            for (int i = 0; i < graph.passes.Count; ++i)
            {
                RGPassSnapshot a = graph.passes[i], b = candidate.passes[i];
                if (a.name != b.name || a.localName != b.localName || a.type != b.type || a.declarationIndex != b.declarationIndex
                    || a.culled != b.culled || a.cullReason != b.cullReason || a.scopeId != b.scopeId || a.asyncCompute != b.asyncCompute
                    || a.mergeGroup != b.mergeGroup || a.subpass != b.subpass || a.waitsForPass != b.waitsForPass || a.segment != b.segment
                    || a.signalsToPass != b.signalsToPass || a.graphicsFence != b.graphicsFence || a.allowCulling != b.allowCulling
                    || a.nativeInputAttachments != b.nativeInputAttachments || !SameAccess(a.inputAttachments, b.inputAttachments)
                    || !SameAccess(a.reads, b.reads) || !SameAccess(a.writes, b.writes) || !SameAccess(a.creates, b.creates)
                    || !SameAccess(a.releases, b.releases)) return false;
            }
            for (int i = 0; i < graph.edges.Count; ++i)
            {
                RGDependencyEdgeSnapshot a = graph.edges[i], b = candidate.edges[i];
                if (a.fromPass != b.fromPass || a.toPass != b.toPass || a.resource != b.resource || a.kind != b.kind) return false;
            }
            for (int i = 0; i < graph.resources.Count; ++i)
            {
                RGResourceSnapshot a = graph.resources[i], b = candidate.resources[i];
                if (a.type != b.type || a.physicalTextureIndex != b.physicalTextureIndex || a.name != b.name
                    || a.createPass != b.createPass || a.releasePass != b.releasePass || a.firstUse != b.firstUse || a.lastUse != b.lastUse
                    || a.imported != b.imported || a.width != b.width || a.height != b.height || a.slices != b.slices
                    || a.capacityWidth != b.capacityWidth || a.capacityHeight != b.capacityHeight || a.format != b.format
                    || a.estimatedBytes != b.estimatedBytes || a.memoryless != b.memoryless) return false;
            }
            return true;
        }
    }
}
