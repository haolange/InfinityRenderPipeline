using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Editor
{
    /// <summary>
    /// Window/Analysis/Infinity Render Graph Viewer: the last compiled unified frame graph snapshot. Columns are passes
    /// in compiled execution order or declaration (recording) order (orange bar = async compute, gray = culled, amber
    /// index = moved by the scheduler, top stripe = scope), rows are resources; a cell shows reading (green), writing
    /// (red) or both (yellow), and the band behind the cells is the pool lifetime. Selecting a pass displays its
    /// RAW/WAR/WAW/scope/barrier dependencies and cross-queue sync links. Capturing runs only while the window is open
    /// (RGDebugSession).
    /// </summary>
    public sealed class InfinityRenderGraphViewer : EditorWindow
    {
        private const float kNameWidth = 260f;
        private const float kCellSize = 22f;
        private const float kScopeStripeHeight = 3f;
        private const float kHeaderBarHeight = 14f;
        private const float kIndexRowHeight = 13f;
        private const float kDepBandHeight = 24f;
        private const float kHeaderHeight = kScopeStripeHeight + kHeaderBarHeight + kIndexRowHeight * 2f;

        private static readonly Color kRead = new Color(0.30f, 0.80f, 0.35f);
        private static readonly Color kWrite = new Color(0.90f, 0.30f, 0.25f);
        private static readonly Color kReadWrite = new Color(0.95f, 0.80f, 0.20f);
        private static readonly Color kLifetime = new Color(0.35f, 0.55f, 0.90f, 0.35f);
        private static readonly Color kGraphics = new Color(0.30f, 0.45f, 0.70f);
        private static readonly Color kAsync = new Color(0.90f, 0.55f, 0.15f);
        private static readonly Color kCulled = new Color(0.35f, 0.35f, 0.35f);
        private static readonly Color kReordered = new Color(0.95f, 0.72f, 0.15f, 0.35f);
        private static readonly Color kSync = new Color(0.20f, 0.90f, 0.95f);
        private static readonly Color kScopeDivider = new Color(1f, 1f, 1f, 0.25f);
        private static readonly Color[] kScopeColors =
        {
            new Color(0.45f, 0.60f, 0.85f),
            new Color(0.35f, 0.78f, 0.55f),
            new Color(0.85f, 0.55f, 0.30f),
            new Color(0.70f, 0.45f, 0.88f),
            new Color(0.88f, 0.40f, 0.55f),
            new Color(0.30f, 0.78f, 0.82f)
        };

        [SerializeField] private string m_SelectedGraph;
        [SerializeField] private int m_SelectedScopeId = -1;
        [SerializeField] private bool m_ShowCulled = true;
        [SerializeField] private bool m_ShowImported = true;
        [SerializeField] private bool m_ShowUnused;
        [SerializeField] private bool m_ShowDependencies = true;
        [SerializeField] private bool m_OrderByRecord;
        [SerializeField] private string m_Filter = string.Empty;
        private Vector2 m_GridScroll;
        private Vector2 m_DetailScroll;
        private int m_SelectedPass = -1;
        private int m_SelectedResource = -1;
        private bool m_Dirty;
        private double m_LastRepaint;
        private GUIStyle m_CenteredMini;

        [MenuItem("Window/Analysis/Infinity Render Graph Viewer")]
        private static void Open()
        {
            var window = GetWindow<InfinityRenderGraphViewer>();
            window.titleContent = new GUIContent("Render Graph Viewer");
            window.Show();
        }

        private void OnEnable()
        {
            RGDebugSession.captureEnabled = true;
            RGDebugSession.changed += OnGraphChanged;
            EditorApplication.update += OnUpdate;
        }

        private void OnDisable()
        {
            RGDebugSession.changed -= OnGraphChanged;
            EditorApplication.update -= OnUpdate;
            RGDebugSession.captureEnabled = false;
            RGDebugSession.paused = false;
        }

        private void OnGraphChanged() => m_Dirty = true;

        // Graphs compile every frame; repainting at most a few times per second keeps the Editor responsive.
        private void OnUpdate()
        {
            if (!m_Dirty || EditorApplication.timeSinceStartup - m_LastRepaint < 0.25) return;
            m_Dirty = false;
            m_LastRepaint = EditorApplication.timeSinceStartup;
            Repaint();
        }

        private GUIStyle CenteredMiniStyle()
        {
            if (m_CenteredMini == null)
            {
                m_CenteredMini = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 9,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
            }
            return m_CenteredMini;
        }

        private void OnGUI()
        {
            IReadOnlyDictionary<string, RGGraphSnapshot> graphs = RGDebugSession.latest;
            RGGraphSnapshot selected = ResolveSelectedGraph(graphs);
            DrawToolbar(graphs, selected);
            if (graphs.Count == 0 || selected == null)
            {
                EditorGUILayout.HelpBox("No graph captured yet. Render a Game or Scene view with the Infinity Render Pipeline.", MessageType.Info);
                return;
            }

            List<int> passes = VisiblePasses(selected);
            List<int> resources = VisibleResources(selected, passes);
            EditorGUILayout.LabelField(
                $"Frame {selected.frame} ({selected.label}): {selected.passes.Count} passes ({selected.CountCulled()} culled, {selected.CountAsync()} async, {selected.CountReordered()} reordered, {selected.scopes.Count} scopes, {selected.segmentCount} segments, {selected.edges.Count} deps), {selected.resources.Count} resources, peak live {selected.peakLiveBytes / 1024} KiB",
                EditorStyles.miniLabel);
            if (selected.compileMarkers != null && selected.compileMarkers.Length > 0)
            {
                EditorGUILayout.LabelField("Compile: " + string.Join(" → ", selected.compileMarkers), EditorStyles.miniLabel);
            }

            float detailHeight = Mathf.Min(200f, position.height * 0.35f);
            float headerOverhead = selected.compileMarkers != null && selected.compileMarkers.Length > 0 ? 78f : 60f;
            Rect gridArea = GUILayoutUtility.GetRect(position.width, Mathf.Max(80f, position.height - detailHeight - headerOverhead));
            DrawGrid(gridArea, selected, passes, resources);
            DrawDetails(selected, detailHeight);
        }

        private RGGraphSnapshot ResolveSelectedGraph(IReadOnlyDictionary<string, RGGraphSnapshot> graphs)
        {
            if (graphs.Count == 0)
            {
                return null;
            }
            if (string.IsNullOrEmpty(m_SelectedGraph) || !graphs.ContainsKey(m_SelectedGraph))
            {
                m_SelectedGraph = graphs.ContainsKey("Frame") ? "Frame" : graphs.Keys.First();
            }
            return graphs[m_SelectedGraph];
        }

        private void DrawToolbar(IReadOnlyDictionary<string, RGGraphSnapshot> graphs, RGGraphSnapshot selected)
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                string[] labels = graphs.Keys.ToArray();
                if (labels.Length > 1)
                {
                    int index = Mathf.Max(0, Array.IndexOf(labels, m_SelectedGraph));
                    int newIndex = EditorGUILayout.Popup(index, labels, EditorStyles.toolbarPopup, GUILayout.Width(120));
                    string nextGraph = labels[Mathf.Clamp(newIndex, 0, labels.Length - 1)];
                    if (nextGraph != m_SelectedGraph)
                    {
                        m_SelectedGraph = nextGraph;
                        m_SelectedScopeId = -1;
                        m_SelectedPass = m_SelectedResource = -1;
                    }
                }
                else if (labels.Length == 1)
                {
                    GUILayout.Label(labels[0], EditorStyles.toolbarButton, GUILayout.Width(70));
                }

                if (selected != null)
                {
                    DrawScopePopup(selected);
                }

                RGDebugSession.paused = GUILayout.Toggle(RGDebugSession.paused, "Pause", EditorStyles.toolbarButton, GUILayout.Width(48));
                m_ShowCulled = GUILayout.Toggle(m_ShowCulled, "Culled", EditorStyles.toolbarButton, GUILayout.Width(50));
                m_ShowImported = GUILayout.Toggle(m_ShowImported, "Imported", EditorStyles.toolbarButton, GUILayout.Width(62));
                m_ShowUnused = GUILayout.Toggle(m_ShowUnused, "Unused", EditorStyles.toolbarButton, GUILayout.Width(52));
                m_ShowDependencies = GUILayout.Toggle(m_ShowDependencies, "Deps", EditorStyles.toolbarButton, GUILayout.Width(44));
                if (GUILayout.Button(m_OrderByRecord ? "Order: Rec" : "Order: Exec", EditorStyles.toolbarButton, GUILayout.Width(80)))
                {
                    m_OrderByRecord = !m_OrderByRecord;
                }
                GUILayout.Space(4);
                m_Filter = EditorGUILayout.TextField(m_Filter, EditorStyles.toolbarSearchField, GUILayout.MinWidth(100));
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Copy", EditorStyles.toolbarButton, GUILayout.Width(42)) && selected != null)
                {
                    EditorGUIUtility.systemCopyBuffer = selected.ToText();
                }
                if (GUILayout.Button("Clear", EditorStyles.toolbarButton, GUILayout.Width(42)))
                {
                    RGDebugSession.Clear();
                    m_SelectedScopeId = -1;
                    m_SelectedPass = m_SelectedResource = -1;
                }
            }
        }

        private void DrawScopePopup(RGGraphSnapshot graph)
        {
            var optionLabels = new List<string>(graph.scopes.Count + 1) { "All Scopes" };
            var optionIds = new List<int>(graph.scopes.Count + 1) { -1 };
            int currentOption = 0;
            for (int i = 0; i < graph.scopes.Count; i++)
            {
                RGScopeSnapshot scope = graph.scopes[i];
                if (scope.discarded)
                {
                    continue;
                }
                if (scope.id == m_SelectedScopeId)
                {
                    currentOption = optionIds.Count;
                }
                optionIds.Add(scope.id);
                optionLabels.Add($"{scope.id}: {scope.label}");
            }
            if (currentOption == 0 && m_SelectedScopeId >= 0)
            {
                m_SelectedScopeId = -1;
            }
            int chosen = EditorGUILayout.Popup(currentOption, optionLabels.ToArray(), EditorStyles.toolbarPopup, GUILayout.Width(160));
            m_SelectedScopeId = optionIds[Mathf.Clamp(chosen, 0, optionIds.Count - 1)];
        }

        private List<int> VisiblePasses(RGGraphSnapshot graph)
        {
            var list = new List<int>(graph.passes.Count);
            bool useRecordOrder = m_OrderByRecord && graph.recordOrder.Count == graph.passes.Count;
            int count = useRecordOrder ? graph.recordOrder.Count : graph.passes.Count;
            for (int i = 0; i < count; i++)
            {
                int passIndex = useRecordOrder ? graph.recordOrder[i] : i;
                RGPassSnapshot pass = graph.passes[passIndex];
                if (!m_ShowCulled && pass.culled) continue;
                if (m_SelectedScopeId >= 0 && pass.scopeId != m_SelectedScopeId) continue;
                list.Add(passIndex);
            }
            return list;
        }

        private List<int> VisibleResources(RGGraphSnapshot graph, List<int> visiblePasses)
        {
            HashSet<int> scopeResources = null;
            if (m_SelectedScopeId >= 0)
            {
                scopeResources = new HashSet<int>();
                for (int i = 0; i < visiblePasses.Count; i++)
                {
                    RGPassSnapshot pass = graph.passes[visiblePasses[i]];
                    AddAll(scopeResources, pass.reads);
                    AddAll(scopeResources, pass.writes);
                    AddAll(scopeResources, pass.creates);
                    AddAll(scopeResources, pass.releases);
                }
            }

            var list = new List<int>(graph.resources.Count);
            for (int i = 0; i < graph.resources.Count; i++)
            {
                RGResourceSnapshot resource = graph.resources[i];
                if (!m_ShowImported && resource.imported) continue;
                if (!m_ShowUnused && resource.firstUse < 0) continue;
                if (scopeResources != null && !scopeResources.Contains(i)) continue;
                if (!string.IsNullOrEmpty(m_Filter) && resource.name.IndexOf(m_Filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                list.Add(i);
            }
            return list;
        }

        private static void AddAll(HashSet<int> target, int[] items)
        {
            if (items == null) return;
            for (int i = 0; i < items.Length; i++)
            {
                target.Add(items[i]);
            }
        }

        private void DrawGrid(Rect area, RGGraphSnapshot graph, List<int> passes, List<int> resources)
        {
            float depBand = m_ShowDependencies ? kDepBandHeight : 0f;
            float rowsTop = kHeaderHeight + depBand;
            var content = new Rect(0, 0, kNameWidth + passes.Count * kCellSize, rowsTop + resources.Count * kCellSize);
            m_GridScroll = GUI.BeginScrollView(area, m_GridScroll, content);

            // Corner legend for scope/queue, execution index, and recording index.
            GUI.Label(new Rect(4, kScopeStripeHeight, kNameWidth - 8, kHeaderBarHeight), "Resource  |  Bar: Graphics / Async / Culled", EditorStyles.miniLabel);
            GUI.Label(new Rect(4, kScopeStripeHeight + kHeaderBarHeight, kNameWidth - 8, kIndexRowHeight), m_OrderByRecord ? "Execution index (sorted by Record)" : "Execution index", EditorStyles.miniLabel);
            GUI.Label(new Rect(4, kScopeStripeHeight + kHeaderBarHeight + kIndexRowHeight, kNameWidth - 8, kIndexRowHeight), "Record index (amber = moved)", EditorStyles.miniLabel);
            if (m_ShowDependencies)
            {
                GUI.Label(new Rect(4, kHeaderHeight, kNameWidth - 8, kDepBandHeight),
                    m_SelectedPass >= 0 ? "Deps: RAW(G) WAR(O) WAW(R) Scope(P) Sync(C)" : "Select a pass to visualize deps & sync",
                    EditorStyles.miniLabel);
            }

            var column = new Dictionary<int, int>(passes.Count);
            var incomingKinds = new Dictionary<int, ERGDependencyKind>();
            var outgoingKinds = new Dictionary<int, ERGDependencyKind>();
            if (m_ShowDependencies && m_SelectedPass >= 0)
            {
                for (int e = 0; e < graph.edges.Count; e++)
                {
                    RGDependencyEdgeSnapshot edge = graph.edges[e];
                    if (edge.toPass == m_SelectedPass) incomingKinds[edge.fromPass] = edge.kind;
                    if (edge.fromPass == m_SelectedPass) outgoingKinds[edge.toPass] = edge.kind;
                }
            }

            GUIStyle centeredMini = CenteredMiniStyle();
            Color previousColor = GUI.color;
            int previousScope = -1;
            for (int c = 0; c < passes.Count; c++)
            {
                int passIndex = passes[c];
                column[passIndex] = c;
                RGPassSnapshot pass = graph.passes[passIndex];
                float x = kNameWidth + c * kCellSize;
                bool moved = pass.declarationIndex != passIndex;

                if (c > 0 && pass.scopeId != previousScope)
                {
                    EditorGUI.DrawRect(new Rect(x - 1f, 0, 1.5f, content.height), kScopeDivider);
                }
                previousScope = pass.scopeId;

                Color scopeColor = kScopeColors[Mathf.Abs(pass.scopeId) % kScopeColors.Length];
                EditorGUI.DrawRect(new Rect(x, 0, kCellSize - 1, kScopeStripeHeight), scopeColor);

                var barRect = new Rect(x, kScopeStripeHeight, kCellSize - 1, kHeaderBarHeight - 1);
                EditorGUI.DrawRect(barRect, pass.culled ? kCulled : pass.asyncCompute ? kAsync : kGraphics);
                if (pass.waitsForPass >= 0 || pass.signalsToPass >= 0)
                {
                    EditorGUI.DrawRect(new Rect(barRect.xMax - 5, barRect.y + 1, 4, 4), kSync);
                }
                if (passIndex == m_SelectedPass)
                {
                    EditorGUI.DrawRect(new Rect(barRect.x, barRect.yMax - 3, barRect.width, 3), Color.white);
                }
                else if (incomingKinds.TryGetValue(passIndex, out ERGDependencyKind inKind))
                {
                    EditorGUI.DrawRect(new Rect(barRect.x, barRect.yMax - 3, barRect.width, 3), DependencyColor(inKind));
                }
                else if (outgoingKinds.TryGetValue(passIndex, out ERGDependencyKind outKind))
                {
                    EditorGUI.DrawRect(new Rect(barRect.x, barRect.yMax - 3, barRect.width, 3), DependencyColor(outKind));
                }

                var execRect = new Rect(x, kScopeStripeHeight + kHeaderBarHeight, kCellSize - 1, kIndexRowHeight);
                var recRect = new Rect(x, kScopeStripeHeight + kHeaderBarHeight + kIndexRowHeight, kCellSize - 1, kIndexRowHeight);
                if (moved)
                {
                    EditorGUI.DrawRect(recRect, kReordered);
                }
                GUI.color = passIndex == m_SelectedPass ? Color.white : new Color(0.88f, 0.88f, 0.88f);
                GUI.Label(execRect, passIndex.ToString(), centeredMini);
                GUI.color = moved ? new Color(1f, 0.88f, 0.45f) : new Color(0.72f, 0.72f, 0.72f);
                GUI.Label(recRect, pass.declarationIndex.ToString(), centeredMini);
                GUI.color = previousColor;

                string tip = $"Exec #{passIndex} / Rec #{pass.declarationIndex} [{pass.scopeId}: {pass.scopeLabel}]\n{pass.name} ({pass.type}{(pass.asyncCompute ? ", async" : "")}{(pass.culled ? ", culled" : "")}, segment {pass.segment}{(pass.mergeGroup >= 0 ? ", merge " + pass.mergeGroup + "." + pass.subpass : "")})";
                if (GUI.Button(new Rect(x, 0, kCellSize - 1, kHeaderHeight), new GUIContent(string.Empty, tip), GUIStyle.none))
                {
                    m_SelectedPass = passIndex;
                    m_SelectedResource = -1;
                }
            }

            if (m_ShowDependencies && m_SelectedPass >= 0 && column.TryGetValue(m_SelectedPass, out int selectedCol))
            {
                DrawDependencyBand(graph, column, selectedCol, kHeaderHeight);
            }

            for (int r = 0; r < resources.Count; r++)
            {
                int resourceIndex = resources[r];
                RGResourceSnapshot resource = graph.resources[resourceIndex];
                float y = rowsTop + r * kCellSize;
                if ((r & 1) == 0) EditorGUI.DrawRect(new Rect(0, y, content.width, kCellSize), new Color(0, 0, 0, 0.08f));
                string label = (resource.imported ? "• " : "") + resource.name;
                var nameRect = new Rect(2, y, kNameWidth - 4, kCellSize);
                if (GUI.Button(nameRect, new GUIContent(label, resource.description), resourceIndex == m_SelectedResource ? EditorStyles.boldLabel : EditorStyles.label))
                {
                    m_SelectedResource = resourceIndex;
                    m_SelectedPass = -1;
                }

                int start = resource.createPass >= 0 ? resource.createPass : resource.firstUse;
                int end = resource.releasePass >= 0 ? resource.releasePass : resource.lastUse;
                if (!resource.imported && start >= 0 && end >= start)
                {
                    if (m_OrderByRecord)
                    {
                        for (int p = start; p <= end; p++)
                        {
                            if (!column.TryGetValue(p, out int c)) continue;
                            EditorGUI.DrawRect(new Rect(kNameWidth + c * kCellSize, y + 2, kCellSize - 1, kCellSize - 4), kLifetime);
                        }
                    }
                    else
                    {
                        float x0 = float.MaxValue, x1 = float.MinValue;
                        for (int p = start; p <= end; p++)
                        {
                            if (!column.TryGetValue(p, out int c)) continue;
                            x0 = Mathf.Min(x0, kNameWidth + c * kCellSize);
                            x1 = Mathf.Max(x1, kNameWidth + (c + 1) * kCellSize);
                        }
                        if (x1 > x0) EditorGUI.DrawRect(new Rect(x0, y + 2, x1 - x0, kCellSize - 4), kLifetime);
                    }
                }

                foreach (KeyValuePair<int, int> entry in column)
                {
                    RGPassSnapshot pass = graph.passes[entry.Key];
                    bool reads = Array.IndexOf(pass.reads, resourceIndex) >= 0;
                    bool writes = Array.IndexOf(pass.writes, resourceIndex) >= 0;
                    if (!reads && !writes) continue;
                    Color color = reads && writes ? kReadWrite : writes ? kWrite : kRead;
                    if (pass.culled) color *= 0.5f;
                    EditorGUI.DrawRect(new Rect(kNameWidth + entry.Value * kCellSize + 3, y + 4, kCellSize - 7, kCellSize - 8), color);
                }
            }
            GUI.EndScrollView();
        }

        private void DrawDependencyBand(RGGraphSnapshot graph, Dictionary<int, int> column, int selectedCol, float bandTop)
        {
            EditorGUI.DrawRect(new Rect(kNameWidth, bandTop, column.Count * kCellSize, kDepBandHeight), new Color(0f, 0f, 0f, 0.14f));
            float targetX = kNameWidth + selectedCol * kCellSize + (kCellSize - 1f) * 0.5f;
            float inY = bandTop + 6f;
            float outY = bandTop + 16f;

            for (int e = 0; e < graph.edges.Count; e++)
            {
                RGDependencyEdgeSnapshot edge = graph.edges[e];
                if (edge.toPass == m_SelectedPass && column.TryGetValue(edge.fromPass, out int fromCol))
                {
                    float fromX = kNameWidth + fromCol * kCellSize + (kCellSize - 1f) * 0.5f;
                    Color color = DependencyColor(edge.kind);
                    DrawBracket(fromX, targetX, inY, bandTop + 1f, color, 1.5f);
                }
                else if (edge.fromPass == m_SelectedPass && column.TryGetValue(edge.toPass, out int toCol))
                {
                    float toX = kNameWidth + toCol * kCellSize + (kCellSize - 1f) * 0.5f;
                    Color color = DependencyColor(edge.kind);
                    DrawBracket(targetX, toX, outY, bandTop + kDepBandHeight - 2f, color, 1.5f);
                }
            }

            RGPassSnapshot selectedPass = graph.passes[m_SelectedPass];
            if (selectedPass.waitsForPass >= 0 && column.TryGetValue(selectedPass.waitsForPass, out int waitCol))
            {
                float waitX = kNameWidth + waitCol * kCellSize + (kCellSize - 1f) * 0.5f;
                DrawBracket(waitX, targetX, bandTop + 11f, bandTop + 1f, kSync, 2.5f);
            }
            if (selectedPass.signalsToPass >= 0 && column.TryGetValue(selectedPass.signalsToPass, out int sigCol))
            {
                float sigX = kNameWidth + sigCol * kCellSize + (kCellSize - 1f) * 0.5f;
                DrawBracket(targetX, sigX, bandTop + 13f, bandTop + kDepBandHeight - 2f, kSync, 2.5f);
            }
        }

        private static void DrawBracket(float x0, float x1, float y, float tickY, Color color, float thickness)
        {
            float left = Mathf.Min(x0, x1);
            float width = Mathf.Max(thickness, Mathf.Abs(x1 - x0));
            EditorGUI.DrawRect(new Rect(left, y, width, thickness), color);
            float tickTop = Mathf.Min(y, tickY);
            float tickHeight = Mathf.Max(thickness, Mathf.Abs(y - tickY));
            EditorGUI.DrawRect(new Rect(x0 - 0.5f, tickTop, 1.5f, tickHeight), color);
            EditorGUI.DrawRect(new Rect(x1 - 1f, tickTop, 2.5f, tickHeight), color);
        }

        private static Color DependencyColor(ERGDependencyKind kind)
        {
            switch (kind)
            {
                case ERGDependencyKind.RAW: return new Color(0.30f, 0.85f, 0.35f);
                case ERGDependencyKind.WAR: return new Color(0.95f, 0.65f, 0.20f);
                case ERGDependencyKind.WAW: return new Color(0.95f, 0.30f, 0.25f);
                case ERGDependencyKind.ScopeEntry:
                case ERGDependencyKind.OrderedScope: return new Color(0.72f, 0.48f, 0.95f);
                case ERGDependencyKind.SideEffect: return new Color(0.95f, 0.35f, 0.78f);
                case ERGDependencyKind.DeclaredPreGroup: return new Color(0.65f, 0.90f, 0.30f);
                default: return Color.gray;
            }
        }

        private void DrawDetails(RGGraphSnapshot graph, float height)
        {
            m_DetailScroll = EditorGUILayout.BeginScrollView(m_DetailScroll, GUILayout.Height(height));
            if (m_SelectedPass >= 0 && m_SelectedPass < graph.passes.Count)
            {
                RGPassSnapshot pass = graph.passes[m_SelectedPass];
                EditorGUILayout.LabelField($"Exec #{m_SelectedPass} / Rec #{pass.declarationIndex}: {pass.localName}", EditorStyles.boldLabel);
                if (pass.declarationIndex != m_SelectedPass)
                {
                    EditorGUILayout.LabelField("Scheduled", $"Moved from record #{pass.declarationIndex} to execution #{m_SelectedPass}");
                }
                if (pass.name != pass.localName)
                {
                    EditorGUILayout.LabelField(pass.name, EditorStyles.wordWrappedLabel);
                }
                string boundary = (uint)pass.scopeId < (uint)graph.scopes.Count ? $" ({graph.scopes[pass.scopeId].boundary})" : string.Empty;
                EditorGUILayout.LabelField("Scope", $"{pass.scopeId}: {pass.scopeLabel}{boundary}");
                EditorGUILayout.LabelField("Type", pass.type.ToString());
                EditorGUILayout.LabelField("Queue", pass.asyncCompute ? "Async compute" : "Graphics");
                EditorGUILayout.LabelField("Segment", pass.segment.ToString());
                if (pass.mergeGroup >= 0) EditorGUILayout.LabelField("Native pass", pass.mergeGroup + " subpass " + pass.subpass);
                EditorGUILayout.LabelField("Culled", pass.culled ? "Yes (" + (string.IsNullOrEmpty(pass.cullReason) ? "unused output" : pass.cullReason) + ")" : pass.allowCulling ? "No (cullable)" : "No (culling disabled)");
                if (pass.waitsForPass >= 0) EditorGUILayout.LabelField("Waits for (fence)", PassName(graph, pass.waitsForPass));
                if (pass.signalsToPass >= 0) EditorGUILayout.LabelField("Signals (fence)", PassName(graph, pass.signalsToPass));
                DrawEdgeList(graph, "Incoming deps", m_SelectedPass, true);
                DrawEdgeList(graph, "Outgoing deps", m_SelectedPass, false);
                DrawResourceList(graph, "Reads", pass.reads);
                if (pass.inputAttachments != null && pass.inputAttachments.Length > 0)
                {
                    string mode = pass.nativeInputAttachments ? "Native: " : "Fallback (SRV): ";
                    EditorGUILayout.LabelField("Input attachments", mode + string.Join(", ", pass.inputAttachments.Select((r, slot) => $"[{slot}] {(r >= 0 ? graph.resources[r].name : "<none>")}")), EditorStyles.wordWrappedLabel);
                }
                DrawResourceList(graph, "Writes", pass.writes);
                DrawResourceList(graph, "Allocates", pass.creates);
                DrawResourceList(graph, "Releases after", pass.releases);
            }
            else if (m_SelectedResource >= 0 && m_SelectedResource < graph.resources.Count)
            {
                RGResourceSnapshot resource = graph.resources[m_SelectedResource];
                EditorGUILayout.LabelField(resource.name, EditorStyles.boldLabel);
                EditorGUILayout.LabelField("Kind", resource.type + (resource.imported ? " (imported)" : " (pooled)"));
                EditorGUILayout.LabelField("Size", resource.description + (resource.estimatedBytes > 0 ? " (~" + resource.estimatedBytes / 1024 + " KiB)" : ""));
                if (resource.memoryless) EditorGUILayout.LabelField("Memory", "memoryless");
                EditorGUILayout.LabelField("Used", resource.firstUse < 0 ? "Never (all users culled)" : PassName(graph, resource.firstUse) + " → " + PassName(graph, resource.lastUse));
                if (resource.createPass >= 0) EditorGUILayout.LabelField("Allocated by", PassName(graph, resource.createPass));
                if (resource.releasePass >= 0) EditorGUILayout.LabelField("Released after", PassName(graph, resource.releasePass));
                var producers = new List<string>();
                var consumers = new List<string>();
                for (int i = 0; i < graph.passes.Count; i++)
                {
                    if (Array.IndexOf(graph.passes[i].writes, m_SelectedResource) >= 0) producers.Add(PassName(graph, i));
                    if (Array.IndexOf(graph.passes[i].reads, m_SelectedResource) >= 0) consumers.Add(PassName(graph, i));
                }
                EditorGUILayout.LabelField("Writers", producers.Count == 0 ? "-" : string.Join(", ", producers), EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField("Readers", consumers.Count == 0 ? "-" : string.Join(", ", consumers), EditorStyles.wordWrappedLabel);
            }
            else
            {
                EditorGUILayout.LabelField("Click a pass header or a resource name.", EditorStyles.miniLabel);
                if (graph.scopes.Count > 0)
                {
                    EditorGUILayout.LabelField("Scopes", string.Join(", ", graph.scopes.Select(s => $"{s.id}:{s.label} [{s.boundary}{(s.discarded ? ", discarded" : "")}]")), EditorStyles.wordWrappedLabel);
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private static void DrawEdgeList(RGGraphSnapshot graph, string label, int passIndex, bool incoming)
        {
            var items = new List<string>();
            for (int e = 0; e < graph.edges.Count; e++)
            {
                RGDependencyEdgeSnapshot edge = graph.edges[e];
                if (incoming && edge.toPass != passIndex) continue;
                if (!incoming && edge.fromPass != passIndex) continue;
                int other = incoming ? edge.fromPass : edge.toPass;
                string resource = edge.resource >= 0 && edge.resource < graph.resources.Count ? ":" + graph.resources[edge.resource].name : string.Empty;
                string arrow = incoming ? " ← " : " → ";
                items.Add($"{edge.kind}{resource}{arrow}{PassName(graph, other)}");
            }
            if (items.Count > 0)
            {
                EditorGUILayout.LabelField(label, string.Join(", ", items), EditorStyles.wordWrappedLabel);
            }
        }

        private static string PassName(RGGraphSnapshot graph, int index)
        {
            if (index < 0 || index >= graph.passes.Count) return "-";
            RGPassSnapshot pass = graph.passes[index];
            return $"#{index}(r{pass.declarationIndex}) [{pass.scopeLabel}] {pass.name}";
        }

        private static void DrawResourceList(RGGraphSnapshot graph, string label, int[] resources)
        {
            if (resources == null || resources.Length == 0) return;
            EditorGUILayout.LabelField(label, string.Join(", ", resources.Select(r => graph.resources[r].name)), EditorStyles.wordWrappedLabel);
        }
    }
}
