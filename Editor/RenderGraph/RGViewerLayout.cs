using System;
using System.Collections.Generic;
using UnityEngine;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Editor
{
    // Preserve compiled order. Only the asynchronous prefix and the independent graphics run
    // before the next queue wait may share a row. The vertical axis never represents duration.
    internal sealed class RGViewerLayout
    {
        internal sealed class Block
        {
            internal Rect bounds;
            internal int first;
            internal int last;
            internal bool header;
            internal string title;
            internal string summary;
            internal int lane;
            internal int Count => last - first + 1;
        }

        internal readonly List<Block> blocks = new List<Block>();
        internal readonly List<(Block from, Block to)> guides = new List<(Block, Block)>();
        internal readonly Block[] positions;
        internal readonly float width;
        internal readonly float height;
        private readonly RGViewerModel m_Model;
        private readonly float m_RowHeight;
        private readonly float m_Gap;
        private readonly bool m_Group;
        private Block m_Left;
        private Block m_Right;

        internal RGViewerLayout(RGViewerModel model, float availableWidth, ERGViewerScale scale, HashSet<int> collapsed, int scopeFilter, bool culled)
        {
            m_Model = model;
            m_Group = scale == ERGViewerScale.Overview;
            m_RowHeight = m_Group ? 52 : scale == ERGViewerScale.Passes ? 82 : 133;
            m_Gap = m_Group ? 21 : 29;
            width = Mathf.Max(availableWidth, m_Group ? 630 : scale == ERGViewerScale.Passes ? 790 : 960);
            List<RGPassSnapshot> passes = model.graph.passes;
            positions = new Block[passes.Count];
            float top = 10;
            for (int start = 0; start < passes.Count;)
            {
                int scopeId = passes[start].scopeId;
                int end = start + 1;
                while (end < passes.Count && passes[end].scopeId == scopeId) ++end;
                if (scopeFilter < 0 || scopeFilter == scopeId)
                {
                    RGScopeSnapshot scope = model.graph.scopes[scopeId];
                    bool folded = collapsed.Contains(scopeId);
                    var header = new Block
                    {
                        first = start, last = end - 1, header = true, title = scope.label,
                        summary = $"{end - start} passes     #{start:D2} – {end - 1:D2}",
                        bounds = new Rect(52, top, width - 104, 27)
                    };
                    blocks.Add(header);
                    top += 39;
                    m_Left = m_Right = null;
                    if (folded)
                    {
                        for (int i = start; i < end; ++i) positions[i] = header;
                    }
                    else
                    {
                        for (int i = start; i < end;)
                        {
                            if (!culled && passes[i].culled)
                            {
                                ++i;
                                continue;
                            }
                            int split = i;
                            while (split < end && passes[split].asyncCompute && !passes[split].culled
                                && (split == i || passes[split].waitsForPass < 0) && split - i < 12) ++split;
                            int stop = split;
                            while (stop < end && !passes[stop].asyncCompute)
                            {
                                if (stop > i && (passes[stop].waitsForPass >= 0 || !culled && passes[stop].culled)) break;
                                if (stop > split && (passes[stop].mergeGroup < 0 || passes[stop].mergeGroup != passes[stop - 1].mergeGroup))
                                {
                                    if (stop - split >= 12 || model.features[stop].Length > 0 && model.features[stop] != model.features[stop - 1]) break;
                                }
                                ++stop;
                            }
                            if (stop == i) ++stop;
                            bool fork = split > i && stop > split;
                            if (fork)
                            {
                                top = AddRun(i, split, top, -1) - m_RowHeight - m_Gap;
                                top = AddRun(split, stop, top, 1);
                            }
                            else
                            {
                                top = AddRun(i, stop, top, split > i ? -1 : 0);
                            }
                            i = stop;
                        }
                    }
                }
                start = end;
            }
            height = top;
        }

        private float AddRun(int start, int end, float top, int lane)
        {
            float span = Mathf.Min(lane == 0 ? width * .78f : width * .5f - 55, m_Group ? 510 : 720);
            float center = lane == 0 ? width * .5f : width * .5f + lane * (span * .5f + 15);
            List<RGPassSnapshot> passes = m_Model.graph.passes;
            for (int index = start; index < end;)
            {
                int last = m_Group ? end - 1 : index;
                string title = m_Model.passTitles[index];
                if (last != index)
                {
                    string feature = m_Model.features[index];
                    title = feature.Length > 0 && feature == m_Model.features[last]
                        ? RGViewerModel.DisplayTitle(feature) : title + " → " + m_Model.passTitles[last];
                }
                var reads = new HashSet<int>();
                var writes = new HashSet<int>();
                for (int i = index; i <= last; ++i)
                {
                    reads.UnionWith(passes[i].reads);
                    writes.UnionWith(passes[i].writes);
                }
                var block = new Block
                {
                    title = title, summary = $"{reads.Count}R  {writes.Count}W", first = index, last = last,
                    bounds = new Rect(center - span * .5f, top, span, m_RowHeight), lane = lane
                };
                blocks.Add(block);
                for (int i = index; i <= last; ++i) positions[i] = block;
                if (lane <= 0 && m_Left != null) guides.Add((m_Left, block));
                if (lane >= 0 && m_Right != null && (lane > 0 || m_Right != m_Left)) guides.Add((m_Right, block));
                if (lane <= 0) m_Left = block;
                if (lane >= 0) m_Right = block;
                top += m_RowHeight + m_Gap;
                index = last + 1;
            }
            return top;
        }
    }
}
