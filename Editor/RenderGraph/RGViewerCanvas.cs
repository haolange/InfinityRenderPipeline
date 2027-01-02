using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Editor
{
    // Shared viewport for the two projections. Only visible glyphs are retained elements.
    internal sealed class RGViewerCanvas : VisualElement
    {
        private const float NameWidth = 210;
        private const float Header = 204;
        private const float TitleOverhang = 84;
        private const float Row = 23;
        private static readonly Color s_Surface = new Color32(26, 29, 34, 255);
        private static readonly Color s_Panel = new Color32(40, 47, 57, 255);
        private static readonly Color s_AsyncPanel = new Color32(49, 43, 65, 255);
        private static readonly Color s_Focus = new Color32(38, 63, 86, 255);
        private static readonly Color s_Accent = new Color32(129, 194, 255, 255);
        private static readonly Color s_Async = new Color32(192, 156, 244, 255);
        private static readonly Color s_Raster = new Color32(237, 173, 104, 255);
        private static readonly Color s_Wait = new Color32(255, 201, 107, 255);
        private static readonly Color s_Text = new Color32(224, 231, 241, 255);
        private static readonly Color s_Soft = new Color32(162, 176, 195, 255);
        private static readonly Color s_Guide = new Color32(94, 111, 133, 255);
        private static readonly Color s_Read = new Color32(91, 201, 175, 255);
        private static readonly Color s_Write = new Color32(237, 138, 103, 255);
        private readonly List<Label> m_Labels = new List<Label>();
        private readonly List<(Rect rect, Color color)> m_Boxes = new List<(Rect, Color)>();
        private readonly List<(Rect box, int pass, int resource, int scope)> m_Hits = new List<(Rect, int, int, int)>();
        private readonly HashSet<(int from, int to, bool wait)> m_Drawn = new HashSet<(int, int, bool)>();
        private readonly List<int> m_Ports = new List<int>();
        private readonly List<int> m_Columns = new List<int>();
        private readonly List<int> m_Rows = new List<int>();
        private readonly Dictionary<int, ERGDependencyKind> m_Dependencies = new Dictionary<int, ERGDependencyKind>();
        private int m_LabelCount;
        private RGViewerLayout m_Layout;
        private Vector2 m_Offset;
        private Vector2 m_Limit;
        private Vector2 m_DragStart;
        private Vector2 m_Origin;
        private int m_DragPointer = -1;
        private bool m_Dragged;
        private int m_HoverRow = -1;
        private int m_HoverColumn = -1;
        private float m_Cell = 30;
        private float m_NodeZoom = 1;
        private bool m_Fit;
        private RGGraphSnapshot Graph => model.graph;
        internal RGViewerModel model;
        internal readonly HashSet<int> collapsed = new HashSet<int>();
        internal readonly List<int> pinned = new List<int>();
        internal int selected = -1;
        internal int traced = -1;
        internal int scope = -1;
        internal bool matrix;
        internal bool showCulled = true;
        internal bool showImported = true;
        internal bool showUnused;
        internal bool recordOrder;
        internal bool isolate;
        internal bool dependencies = true;
        internal ERGViewerScale scale { get; private set; }
        internal ERGViewerLinks links;
        internal string filter = "";
        internal Action<int, int> select;
        internal Action<int> fold;
        internal Action<ERGViewerScale> zoom;
        internal Action<int> pile;

        internal RGViewerCanvas()
        {
            style.flexGrow = 1;
            style.minWidth = 0;
            style.overflow = Overflow.Hidden;
            style.backgroundColor = s_Surface;
            focusable = true;
            generateVisualContent += Paint;
            RegisterCallback<GeometryChangedEvent>(_ => Reflow());
            RegisterCallback<WheelEvent>(OnWheel);
            RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button > 1) return;
                Focus();
                m_DragPointer = evt.pointerId;
                m_DragStart = evt.localPosition;
                m_Origin = m_Offset;
                m_Dragged = false;
                this.CapturePointer(evt.pointerId);
            });
            RegisterCallback<PointerCaptureOutEvent>(_ => m_DragPointer = -1);
            RegisterCallback<PointerMoveEvent>(OnMove);
            RegisterCallback<PointerUpEvent>(OnRelease);
            RegisterCallback<PointerLeaveEvent>(_ => SetHover(-1, -1));
            RegisterCallback<KeyDownEvent>(evt =>
            {
                if (model == null) return;
                int step = evt.keyCode == KeyCode.LeftArrow || evt.keyCode == KeyCode.UpArrow ? -1 :
                    evt.keyCode == KeyCode.RightArrow || evt.keyCode == KeyCode.DownArrow ? 1 : 0;
                if (step != 0 && Graph.passes.Count > 0) select(Mathf.Clamp(selected + step, 0, Graph.passes.Count - 1), -1);
                else if (evt.keyCode == KeyCode.F) Fit();
                else if (evt.keyCode == KeyCode.Escape) select(selected, -1);
                else return;
                evt.StopPropagation();
            });
        }

        internal void Fit()
        {
            if (matrix) m_Cell = Mathf.Clamp((contentRect.width - NameWidth - TitleOverhang) / Mathf.Max(1, m_Columns.Count), 9, 54);
            else
            {
                if (scale != ERGViewerScale.Overview) zoom(ERGViewerScale.Overview);
                m_Fit = true;
            }
            m_Offset = Vector2.zero;
            Reflow();
        }

        internal void SetScale(ERGViewerScale nextScale)
        {
            scale = nextScale;
            m_Fit = false;
        }

        private void OnWheel(WheelEvent evt)
        {
            if (model == null) return;
            if (evt.altKey || evt.ctrlKey || evt.commandKey)
            {
                if (matrix)
                {
                    float column = (evt.localMousePosition.x - NameWidth + m_Offset.x) / m_Cell;
                    m_Cell = Mathf.Clamp(m_Cell - 3 * Mathf.Sign(evt.delta.y), 9, 54);
                    m_Offset.x = column * m_Cell - evt.localMousePosition.x + NameWidth;
                    Reflow();
                }
                else
                {
                    foreach (var hit in m_Hits)
                    {
                        if (hit.pass >= 0 && hit.box.Contains(evt.localMousePosition))
                        {
                            selected = hit.pass;
                            break;
                        }
                    }
                    zoom((ERGViewerScale)Mathf.Clamp((int)scale - (int)Mathf.Sign(evt.delta.y), 0, 2));
                }
            }
            else
            {
                m_Offset += 16 * (evt.shiftKey ? new Vector2(evt.delta.y, 0) : (Vector2)evt.delta);
                Refresh();
            }
            evt.StopPropagation();
        }

        private void SetHover(int column, int row)
        {
            if (column == m_HoverColumn && row == m_HoverRow) return;
            m_HoverColumn = column;
            m_HoverRow = row;
            if (matrix) Refresh();
        }

        private void OnMove(PointerMoveEvent evt)
        {
            Vector2 point = evt.localPosition;
            if (evt.pointerId == m_DragPointer)
            {
                if ((point - m_DragStart).sqrMagnitude > 9) m_Dragged = true;
                if (m_Dragged)
                {
                    m_Offset = m_Origin + m_DragStart - point;
                    Refresh();
                }
            }
            else if (matrix && model != null)
            {
                int col = Mathf.FloorToInt((point.x - NameWidth + m_Offset.x) / m_Cell);
                int row = Mathf.FloorToInt((point.y - Header + m_Offset.y) / Row);
                SetHover(point.x >= NameWidth && col < m_Columns.Count ? col : -1, point.y >= Header && row < m_Rows.Count ? row : -1);
            }
        }

        private void OnRelease(PointerUpEvent evt)
        {
            if (evt.pointerId != m_DragPointer) return;
            this.ReleasePointer(evt.pointerId);
            if (m_Dragged || model == null) return;
            Vector2 point = evt.localPosition;
            if (matrix)
            {
                int col = Mathf.FloorToInt((point.x - NameWidth + m_Offset.x) / m_Cell);
                int row = Mathf.FloorToInt((point.y - Header + m_Offset.y) / Row);
                int id = point.y >= Header && row < m_Rows.Count ? m_Rows[row] : -1;
                int pass = point.x >= NameWidth && col < m_Columns.Count ? m_Columns[col] : -1;
                if (pass >= 0 || id >= 0) select(pass, id);
                return;
            }
            for (int index = m_Hits.Count - 1; index >= 0; --index)
            {
                var hit = m_Hits[index];
                if (!hit.box.Contains(point)) continue;
                if (hit.scope >= 0) fold(hit.scope);
                else if (hit.resource == -2) pile(hit.pass);
                else
                {
                    select(hit.pass, hit.resource);
                    if (evt.clickCount == 2 && scale != ERGViewerScale.Resources) zoom(scale + 1);
                }
                break;
            }
        }

        internal void Reflow()
        {
            if (model == null || !(contentRect.width > 0 && contentRect.height > 0))
            {
                Refresh();
                return;
            }
            if (matrix)
            {
                m_Columns.Clear();
                m_Dependencies.Clear();
                if (dependencies && selected >= 0)
                {
                    foreach (var edge in Graph.edges)
                    {
                        if (edge.fromPass == selected) m_Dependencies[edge.toPass] = edge.kind;
                        if (edge.toPass == selected) m_Dependencies[edge.fromPass] = edge.kind;
                    }
                }
                for (int i = 0; i < Graph.passes.Count; ++i)
                {
                    int index = recordOrder ? Graph.recordOrder[i] : i;
                    RGPassSnapshot pass = Graph.passes[index];
                    if ((scope < 0 || pass.scopeId == scope) && !collapsed.Contains(pass.scopeId) && (showCulled || !pass.culled)) m_Columns.Add(index);
                }
                m_Rows.Clear();
                for (int id = 0; id < Graph.resources.Count; ++id)
                {
                    RGResourceSnapshot resource = Graph.resources[id];
                    if ((!showImported && resource.imported) || (!showUnused && resource.firstUse < 0)) continue;
                    if (isolate && (traced >= 0 ? traced != id : selected >= 0 && !model.ports[selected].Contains(id))) continue;
                    bool match = MatchesResource(id);
                    bool touched = false;
                    foreach (int index in m_Columns)
                    {
                        if (!model.ports[index].Contains(id)) continue;
                        touched = true;
                        if (match || MatchesPass(index))
                        {
                            match = true;
                            break;
                        }
                    }
                    if (match && (scope < 0 && collapsed.Count == 0 || touched)) m_Rows.Add(id);
                }
                m_Limit = new Vector2(NameWidth + m_Cell * m_Columns.Count + TitleOverhang, Header + m_Rows.Count * Row + 12) - contentRect.size;
            }
            else
            {
                m_Layout = new RGViewerLayout(model, contentRect.width, scale, collapsed, scope, showCulled);
                m_NodeZoom = m_Fit
                    ? Mathf.Min(1, Mathf.Min(contentRect.height / m_Layout.height, contentRect.width / m_Layout.width))
                    : 1;
                m_Limit = new Vector2(m_Layout.width, m_Layout.height) * m_NodeZoom - contentRect.size;
            }
            m_Limit = Vector2.Max(Vector2.zero, m_Limit);
            Refresh();
        }

        private bool Matches(string value) => filter.Length == 0 || value.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;

        internal bool MatchesPass(int pass) => Matches(Graph.passes[pass].name) || Matches(model.passTitles[pass])
            || int.TryParse(filter, out int index) && index == pass;

        internal bool MatchesResource(int id) => Matches(Graph.resources[id].name)
            || int.TryParse(filter.AsSpan(filter.StartsWith("#", StringComparison.Ordinal) ? 1 : 0), out int index) && index == id;

        internal void Reveal(int pass, int resource)
        {
            if (matrix)
            {
                int col = m_Columns.IndexOf(pass);
                int row = m_Rows.IndexOf(resource);
                if (col >= 0) m_Offset.x = (col + .5f) * m_Cell - (contentRect.width - NameWidth) * .5f;
                if (row >= 0) m_Offset.y = (row + .5f) * Row - (contentRect.height - Header) * .4f;
            }
            else if (pass >= 0 && m_Layout != null && pass < m_Layout.positions.Length && m_Layout.positions[pass] is RGViewerLayout.Block block)
            {
                m_Offset = block.bounds.center * m_NodeZoom - contentRect.size * new Vector2(.5f, .42f);
            }
            Refresh();
        }

        private Rect Local(Rect bounds)
        {
            Vector2 center = new Vector2(Mathf.Max(0, (contentRect.width - m_Layout.width * m_NodeZoom) * .5f), 0);
            return new Rect(bounds.position * m_NodeZoom - m_Offset + center, bounds.size * m_NodeZoom);
        }

        private void Refresh()
        {
            m_Offset = Vector2.Min(m_Limit, Vector2.Max(Vector2.zero, m_Offset));
            m_LabelCount = 0;
            m_Boxes.Clear();
            m_Hits.Clear();
            if (model != null && contentRect.width > 0 && contentRect.height > 0)
            {
                if (matrix) Matrix();
                else if (m_Layout != null) Nodes();
                if (m_Limit.y > 0)
                {
                    float factor = contentRect.height / (contentRect.height + m_Limit.y);
                    Box(new Rect(contentRect.width - 6, m_Offset.y * factor, 4, contentRect.height * factor), s_Guide);
                }
                if (m_Limit.x > 0)
                {
                    float factor = contentRect.width / (contentRect.width + m_Limit.x);
                    Box(new Rect(m_Offset.x * factor, contentRect.height - 6, contentRect.width * factor, 4), s_Guide);
                }
            }
            for (int i = m_LabelCount; i < m_Labels.Count; ++i) m_Labels[i].style.display = DisplayStyle.None;
            MarkDirtyRepaint();
        }

        private void Box(Rect rect, Color color) => m_Boxes.Add((rect, color));

        private void Caption(Rect rect, string value, Color color, bool bold = false, bool centered = false, float angle = 0)
        {
            float unit = matrix ? 1 : m_NodeZoom;
            if (rect.width < 4 * unit || !contentRect.Overlaps(rect)) return;
            if (m_LabelCount == m_Labels.Count)
            {
                var entry = new Label { pickingMode = PickingMode.Ignore };
                entry.style.position = Position.Absolute;
                entry.style.overflow = Overflow.Hidden;
                entry.style.textOverflow = TextOverflow.Ellipsis;
                entry.style.whiteSpace = WhiteSpace.NoWrap;
                entry.style.marginLeft = entry.style.marginRight = entry.style.marginTop = entry.style.marginBottom = 0;
                entry.style.paddingLeft = entry.style.paddingRight = 0;
                entry.style.transformOrigin = new TransformOrigin(0, Length.Percent(50));
                m_Labels.Add(entry);
                Add(entry);
            }
            Label label = m_Labels[m_LabelCount++];
            label.style.display = DisplayStyle.Flex;
            label.style.left = rect.x;
            label.style.top = rect.y;
            label.style.width = rect.width;
            label.style.height = rect.height;
            label.style.color = color;
            label.style.unityFontStyleAndWeight = bold ? FontStyle.Bold : FontStyle.Normal;
            label.style.fontSize = (rect.height < 19 * unit ? 10 : 12) * unit;
            label.style.unityTextAlign = centered ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
            label.style.rotate = new Rotate(new Angle(angle));
            label.text = value;
        }

        private static Color Tone(RGPassSnapshot pass) => pass.culled ? s_Guide : pass.asyncCompute ? s_Async :
            pass.type == EPassType.Raster ? s_Raster : pass.type == EPassType.Transfer ? s_Soft : s_Accent;

        private void Nodes()
        {
            float unit = m_NodeZoom;
            foreach (RGViewerLayout.Block block in m_Layout.blocks)
            {
                Rect rect = Local(block.bounds);
                if (!contentRect.Overlaps(rect)) continue;
                RGPassSnapshot first = Graph.passes[block.first];
                bool focus = false;
                for (int i = block.first; i <= block.last; ++i)
                {
                    focus |= traced >= 0 ? model.ports[i].Contains(traced) : i == selected;
                    if (filter.Length > 0) focus |= MatchesPass(i);
                }
                if (block.header)
                {
                    Box(rect, s_Panel);
                    bool folded = collapsed.Contains(first.scopeId);
                    string scopeTitle = (folded ? "▶  " : "▼  ") + first.scopeId + "    " + block.title;
                    if (focus && traced >= 0) scopeTitle += "     #" + traced + "  " + Graph.resources[traced].name;
                    Caption(new Rect(rect.x + 10 * unit, rect.y, rect.width - 160 * unit, rect.height), scopeTitle, focus ? s_Accent : s_Text, true);
                    Caption(new Rect(rect.xMax - 139 * unit, rect.y, 134 * unit, rect.height), block.summary, s_Soft);
                    m_Hits.Add((rect, -1, -1, first.scopeId));
                    continue;
                }
                Box(rect, focus ? s_Accent : new Color32(67, 76, 92, 255));
                Box(new Rect(rect.x + unit, rect.y + unit, rect.width - 2 * unit, rect.height - 2 * unit),
                    focus ? s_Focus : first.asyncCompute ? s_AsyncPanel : s_Panel);
                bool overview = scale == ERGViewerScale.Overview;
                string queue = overview ? first.asyncCompute ? "ASYNC   " : block.lane == 1 ? "GFX   " : "" : $"{block.first:D2}   ";
                string summary = block.summary;
                if (first.waitsForPass >= 0) summary = $"↳ {first.waitsForPass}    " + summary;
                else if (!overview && first.mergeGroup >= 0) summary = $"RP {first.mergeGroup}.{first.subpass}    " + summary;
                float summaryWidth = summary.Length * 7 * unit;
                float top = 26 * unit;
                Caption(new Rect(rect.x + 8 * unit, rect.y, rect.width - summaryWidth - 20 * unit, top), queue + block.title, first.asyncCompute ? s_Async : s_Text, true);
                Caption(new Rect(rect.xMax - summaryWidth - 6 * unit, rect.y, summaryWidth, top), summary, first.waitsForPass >= 0 ? s_Wait : s_Soft);
                m_Hits.Add((rect, block.first, -1, -1));
                if (overview)
                {
                    float span = Mathf.Min(44 * unit, (rect.width - 12 * unit) / block.Count);
                    for (int i = block.first; i <= block.last; ++i)
                    {
                        Rect cell = new Rect(rect.x + 7 * unit + span * (i - block.first), rect.y + top, span - 2 * unit, rect.height - top - 5 * unit);
                        Color tone = Tone(Graph.passes[i]);
                        bool chosen = traced >= 0 ? model.ports[i].Contains(traced) : selected == i;
                        Box(cell, chosen ? tone : Color.Lerp(s_Surface, tone, .22f));
                        Box(new Rect(cell.x, cell.yMax - 2 * unit, cell.width, 2 * unit), tone);
                        Caption(cell, i.ToString("D2"), chosen ? s_Surface : s_Text, chosen, true);
                        m_Hits.Add((cell, i, -1, -1));
                    }
                    continue;
                }
                int pass = block.first;
                m_Ports.Clear();
                if (traced >= 0 && model.ports[pass].Contains(traced)) m_Ports.Add(traced);
                foreach (int id in pinned)
                {
                    if (id != traced && model.ports[pass].Contains(id)) m_Ports.Add(id);
                }
                foreach (int id in model.ports[pass])
                {
                    if (!m_Ports.Contains(id)) m_Ports.Add(id);
                }
                if (m_Ports.Count == 0)
                {
                    Caption(new Rect(rect.x + 8, rect.y + top, rect.width - 15, 22), "No declared resources", s_Soft);
                    continue;
                }
                bool detail = scale == ERGViewerScale.Resources;
                int slots = Mathf.Max(1, Mathf.FloorToInt((rect.width - 54) / (detail ? 150 : 96)));
                int visible = Mathf.Min(m_Ports.Count, slots);
                float pitch = (rect.width - 52) / visible;
                for (int j = 0; j < visible; ++j)
                {
                    int id = m_Ports[j];
                    RGResourceSnapshot resource = Graph.resources[id];
                    Rect tile = new Rect(rect.x + 7 + j * pitch, rect.y + top, pitch - 4, rect.height - top - 6);
                    bool read = first.Reads(id);
                    bool write = first.Writes(id);
                    Box(tile, traced == id ? s_Focus : s_Surface);
                    string access = read && write ? "R/W" : read ? "R" : "W";
                    Caption(new Rect(tile.x + 5, tile.y + 1, tile.width - 8, 18), (pinned.Contains(id) ? "◆ " : "") + $"#{id}   {access}", write ? s_Write : s_Read);
                    Caption(new Rect(tile.x + 5, tile.y + 19, tile.width - 9, 21), resource.name, s_Text, true);
                    if (detail)
                    {
                        string dimensions = resource.type == ERGResourceType.Texture
                            ? $"{resource.width}×{resource.height}    /    {resource.capacityWidth}×{resource.capacityHeight}" : model.descriptions[id];
                        Caption(new Rect(tile.x + 5, tile.y + 42, tile.width - 8, 18), dimensions, s_Soft);
                        if (resource.type == ERGResourceType.Texture)
                            Caption(new Rect(tile.x + 5, tile.y + 59, tile.width - 8, 18), resource.format.ToString(), s_Soft);
                        Caption(new Rect(tile.x + 5, tile.y + 78, tile.width - 8, 18),
                            resource.imported ? "Imported" : $"{resource.estimatedBytes / 1048576f:0.###} MiB", s_Accent);
                    }
                    m_Hits.Add((tile, pass, id, -1));
                }
                Rect more = new Rect(rect.xMax - 45, rect.y + top, 38, rect.height - top - 6);
                Box(more, s_Focus);
                Caption(more, visible < m_Ports.Count ? "+" + (m_Ports.Count - visible) : "•••", s_Text, false, true);
                m_Hits.Add((more, pass, -2, -1));
            }
        }

        private void Matrix()
        {
            int startColumn = Mathf.FloorToInt(m_Offset.x / m_Cell);
            int endColumn = Mathf.Min(m_Columns.Count, Mathf.CeilToInt((m_Offset.x + contentRect.width - NameWidth) / m_Cell));
            int startRow = Mathf.FloorToInt(m_Offset.y / Row);
            int endRow = Mathf.Min(m_Rows.Count, Mathf.CeilToInt((m_Offset.y + contentRect.height - Header) / Row));
            Box(new Rect(0, 0, contentRect.width, Header), s_Panel);
            Caption(new Rect(12, 14, NameWidth - 20, 23), $"{m_Columns.Count} passes   ·   {m_Rows.Count} resources", s_Text, true);
            Caption(new Rect(12, 46, NameWidth - 20, 21), "■  Read", s_Read);
            Caption(new Rect(12, 68, NameWidth - 20, 21), "■  Write", s_Write);
            Caption(new Rect(12, 90, NameWidth - 20, 21), "■  Read + write", s_Wait);
            Caption(new Rect(12, 117, NameWidth - 20, 18), "Scope ID", s_Soft);
            Caption(new Rect(12, 135, NameWidth - 20, 18), "Execution", s_Text, !recordOrder);
            Caption(new Rect(12, 153, NameWidth - 20, 18), "Record    ·    Gold = moved", s_Text, recordOrder);
            Caption(new Rect(12, 171, NameWidth - 20, 18), dependencies ? "Dependencies + waits" : "Queue waits", s_Soft);
            for (int column = startColumn; column < endColumn; ++column)
            {
                int pass = m_Columns[column];
                float x = NameWidth + column * m_Cell - m_Offset.x;
                if (x < NameWidth) continue;
                RGPassSnapshot entry = Graph.passes[pass];
                Color tone = Tone(entry);
                if (pass == selected || column == m_HoverColumn)
                    Box(new Rect(x, 0, m_Cell, contentRect.height), s_Focus);
                Box(new Rect(x, Header - 6, m_Cell - 1, 5), tone);
                if (column > 0 && entry.scopeId != Graph.passes[m_Columns[column - 1]].scopeId)
                    Box(new Rect(x - 1, 117, 1, contentRect.height - 117), s_Guide);
                if (m_Cell >= 20 || column % Mathf.CeilToInt(20 / m_Cell) == 0)
                {
                    float width = Mathf.Max(18, m_Cell);
                    float titleWidth = Mathf.Min(126, (contentRect.width - x - 9) / .545f);
                    Caption(new Rect(x + 3, 100, titleWidth, 17), model.passTitles[pass], pass == selected ? s_Accent : s_Text, false, false, -57);
                    Caption(new Rect(x, 117, width, 17), entry.scopeId.ToString(), s_Soft, false, true);
                    Caption(new Rect(x, 135, width, 17), pass.ToString(), s_Text, !recordOrder, true);
                    Caption(new Rect(x, 153, width, 17), entry.declarationIndex.ToString(), entry.declarationIndex != pass ? s_Wait : s_Text, recordOrder, true);
                }
                if (entry.waitsForPass >= 0) Box(new Rect(x + 1, 190, m_Cell - 2, 4), s_Wait);
                if (m_Dependencies.TryGetValue(pass, out var kind))
                {
                    Color color = kind == ERGDependencyKind.RAW ? s_Read : kind == ERGDependencyKind.WAR ? s_Wait :
                        kind == ERGDependencyKind.WAW ? s_Write : s_Async;
                    if (m_Cell >= 26) Caption(new Rect(x, 171, m_Cell, 17), kind <= ERGDependencyKind.WAW ? kind.ToString() : "ORD", color, true, true);
                    else Box(new Rect(x + 1, 175, m_Cell - 2, 9), color);
                }
            }
            for (int row = startRow; row < endRow; ++row)
            {
                float y = Header + row * Row - m_Offset.y;
                if (y < Header) continue;
                int id = m_Rows[row];
                RGResourceSnapshot resource = Graph.resources[id];
                if (id == traced || row == m_HoverRow) Box(new Rect(0, y, contentRect.width, Row), s_Focus);
                else if (row % 2 == 0) Box(new Rect(0, y, contentRect.width, Row), new Color32(255, 255, 255, 9));
                Caption(new Rect(8, y, 36, Row), id.ToString(), s_Soft);
                Caption(new Rect(44, y, NameWidth - 49, Row), resource.name, resource.imported ? s_Accent : s_Text);
                for (int column = startColumn; column < endColumn; ++column)
                {
                    float x = NameWidth + column * m_Cell - m_Offset.x;
                    if (x < NameWidth) continue;
                    int pass = m_Columns[column];
                    RGPassSnapshot entry = Graph.passes[pass];
                    bool read = entry.Reads(id);
                    bool write = entry.Writes(id);
                    if (read || write)
                        Box(new Rect(x + 1, y + 2, m_Cell - 2, Row - 4), entry.culled ? s_Guide : read && write ? s_Wait : read ? s_Read : s_Write);
                    else if (!recordOrder && pass >= resource.firstUse && pass <= resource.lastUse)
                        Box(new Rect(x, y + 4, m_Cell - 1, Row - 8), new Color32(121, 151, 183, 72));
                }
            }
        }

        private void Paint(MeshGenerationContext context)
        {
            if (model == null) return;
            if (!matrix && m_Layout != null) Connections(context.painter2D);
            // Each draw stays below UI Toolkit's 16-bit vertex index limit.
            for (int first = 0; first < m_Boxes.Count; first += 16000)
            {
                int count = Mathf.Min(16000, m_Boxes.Count - first);
                MeshWriteData mesh = context.Allocate(count * 4, count * 6);
                for (int i = 0; i < count; ++i)
                {
                    var box = m_Boxes[first + i];
                    Rect rect = box.rect;
                    Vertex vertex = new Vertex { tint = box.color };
                    vertex.position = new Vector3(rect.x, rect.y, Vertex.nearZ);
                    mesh.SetNextVertex(vertex);
                    vertex.position.x = rect.xMax;
                    mesh.SetNextVertex(vertex);
                    vertex.position.y = rect.yMax;
                    mesh.SetNextVertex(vertex);
                    vertex.position.x = rect.xMin;
                    mesh.SetNextVertex(vertex);
                    int start = i * 4;
                    mesh.SetNextIndex((ushort)start);
                    mesh.SetNextIndex((ushort)(start + 1));
                    mesh.SetNextIndex((ushort)(start + 2));
                    mesh.SetNextIndex((ushort)start);
                    mesh.SetNextIndex((ushort)(start + 2));
                    mesh.SetNextIndex((ushort)(start + 3));
                }
            }
        }

        private void Connections(Painter2D painter)
        {
            m_Drawn.Clear();
            foreach (var pair in m_Layout.guides)
            {
                Rect a = Local(pair.from.bounds), b = Local(pair.to.bounds);
                if (b.y < 0 || a.yMax > contentRect.height) continue;
                Vector2 from = new Vector2(a.center.x, a.yMax);
                Vector2 to = new Vector2(b.center.x, b.y);
                float bend = pair.to.lane == 0 ? to.y - 9 * m_NodeZoom : from.y + 9 * m_NodeZoom;
                painter.strokeColor = s_Guide;
                painter.lineWidth = 1.3f;
                painter.BeginPath();
                painter.MoveTo(from);
                painter.BezierCurveTo(new Vector2(from.x, bend), new Vector2(to.x, bend), to);
                painter.Stroke();
                Arrow(painter, to, s_Guide);
            }
            if (links == ERGViewerLinks.Compiled)
            {
                foreach (RGDependencyEdgeSnapshot edge in Graph.edges)
                {
                    bool focus = traced >= 0 ? edge.resource == traced : edge.fromPass == selected || edge.toPass == selected;
                    Wire(painter, edge.fromPass, edge.toPass, false, focus ? s_Accent : new Color32(140, 156, 178, 70));
                }
            }
            else if (links != ERGViewerLinks.Waits)
            {
                foreach (var edge in model.flow)
                {
                    if (traced >= 0 ? edge.resource == traced : edge.from == selected || edge.to == selected)
                        Wire(painter, edge.from, edge.to, false, traced >= 0 || edge.from == selected ? s_Read : s_Accent);
                }
            }
            if (links != ERGViewerLinks.Flow)
            {
                foreach (var edge in model.waits) Wire(painter, edge.from, edge.to, true, s_Wait);
            }
        }

        private void Wire(Painter2D painter, int source, int destination, bool wait, Color color)
        {
            var first = m_Layout.positions[source];
            var last = m_Layout.positions[destination];
            if (first == null || last == null || first == last || !m_Drawn.Add((first.first, last.first, wait))) return;
            Rect a = Local(first.bounds), b = Local(last.bounds);
            if (b.y < 0 || a.yMax > contentRect.height || a.yMax > b.y) return;
            float offset = (wait ? 4 : -4) * m_NodeZoom;
            Vector2 start = new Vector2(a.center.x + offset, a.yMax);
            Vector2 end = new Vector2(b.center.x + offset, b.y);
            painter.lineWidth = wait ? 1.7f : 1.5f;
            painter.strokeColor = color;
            painter.BeginPath();
            if (b.y - a.yMax < 36 * m_NodeZoom)
            {
                Vector2 elbow = new Vector2(start.x, (start.y + end.y) * .5f);
                Vector2 exit = new Vector2(end.x, elbow.y);
                if (wait)
                {
                    Dash(painter, start, elbow);
                    Dash(painter, elbow, exit);
                    Dash(painter, exit, end);
                }
                else
                {
                    painter.MoveTo(start);
                    painter.BezierCurveTo(elbow, exit, end);
                }
            }
            else
            {
                int side = first.lane + last.lane > 0 ? 1 : -1;
                float track = wait ? 7 : 13 + first.first % 5 * 3;
                float rail = Local(new Rect(side < 0 ? track : m_Layout.width - track, 0, 0, 0)).x;
                Vector2 upper = new Vector2(rail, start.y + 7 * m_NodeZoom);
                Vector2 lower = new Vector2(rail, end.y - 7 * m_NodeZoom);
                Vector2 elbow = new Vector2(start.x, upper.y);
                Vector2 exit = new Vector2(end.x, lower.y);
                if (wait)
                {
                    Dash(painter, start, elbow);
                    Dash(painter, elbow, upper);
                    Dash(painter, new Vector2(rail, Mathf.Max(-6, upper.y)), new Vector2(rail, Mathf.Min(contentRect.height + 6, lower.y)));
                    Dash(painter, lower, exit);
                    Dash(painter, exit, end);
                }
                else
                {
                    painter.MoveTo(start);
                    painter.LineTo(elbow);
                    painter.LineTo(upper);
                    painter.LineTo(lower);
                    painter.LineTo(exit);
                    painter.LineTo(end);
                }
            }
            painter.Stroke();
            Arrow(painter, end, color);
        }

        private static void Dash(Painter2D painter, Vector2 from, Vector2 to)
        {
            float length = Vector2.Distance(from, to);
            if (length < .01f) return;
            Vector2 step = (to - from) / length;
            for (float i = 0; i < length; i += 9)
            {
                painter.MoveTo(from + i * step);
                painter.LineTo(from + Mathf.Min(length, i + 5) * step);
            }
        }

        private void Arrow(Painter2D painter, Vector2 point, Color color)
        {
            painter.fillColor = color;
            painter.BeginPath();
            painter.MoveTo(point);
            painter.LineTo(point + new Vector2(3, -5) * m_NodeZoom);
            painter.LineTo(point + new Vector2(-3, -5) * m_NodeZoom);
            painter.ClosePath();
            painter.Fill();
        }
    }
}
