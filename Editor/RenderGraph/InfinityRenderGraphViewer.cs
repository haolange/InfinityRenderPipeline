using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Editor
{
    public sealed class InfinityRenderGraphViewer : EditorWindow
    {
        private const string Menu = "Window/Analysis/Infinity Render Graph Viewer";
        private readonly List<(string title, int scope, int pass, int resource)> m_Items = new List<(string, int, int, int)>();
        private RGViewerCanvas m_Canvas;
        private ListView m_List;
        private ScrollView m_Details;
        private Label m_Status;
        private Label m_Summary;
        private Label m_Hint;
        private Label m_Frame;
        private ToolbarMenu m_Streams;
        private ToolbarMenu m_Scopes;
        private ToolbarMenu m_Links;
        private ToolbarMenu m_Waits;
        private ToolbarButton m_Pause;
        private ToolbarButton m_Shared;
        private ToolbarButton m_Order;
        private ToolbarButton[] m_Scales;
        private ToolbarButton m_Nodes;
        private ToolbarButton m_Matrix;
        private ToolbarSearchField m_Search;
        private bool m_Dirty;
        private bool m_Single;
        private bool m_OnlyShared;
        private bool m_Compact;
        private int m_Pile = -1;
        private EntityId m_Target;
        private RGGraphKey m_Stream;
        private long m_Revision;
        private long m_StreamRevision = -1;
        private readonly Dictionary<RGGraphKey, string> m_StreamNames = new Dictionary<RGGraphKey, string>();
        private double m_LastRefresh;
        private long m_CaptureAfter;
        private RGGraphSnapshot Graph => m_Canvas?.model?.graph;

        [MenuItem(Menu)]
        private static void Open() => GetWindow<InfinityRenderGraphViewer>().Show();

        internal static void OpenForTarget(EntityId target)
        {
            var window = GetWindow<InfinityRenderGraphViewer>();
            window.m_Target = target;
            window.m_Dirty = true;
            window.Show();
            if (RGDebugSession.FindTarget(target) == null) window.CaptureOnce();
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("Render Graph Viewer");
            minSize = new Vector2(720, 360);
            RGDebugSession.changed += Invalidate;
            RGDebugSession.captureEnabled = true;
            RGDebugSession.interval = .25;
            EditorApplication.update += OnUpdate;
            m_Dirty = true;
        }

        private void OnDisable()
        {
            EditorApplication.update -= OnUpdate;
            RGDebugSession.changed -= Invalidate;
            RGDebugSession.captureEnabled = false;
            RGDebugSession.paused = false;
            RGDebugSession.interval = 0;
            if (Graph != null) RGDebugSession.ReleaseDisplay(Graph);
            RGDebugSession.Clear();
            m_Canvas = null;
        }

        private void Invalidate() => m_Dirty = true;

        private void CaptureOnce()
        {
            m_Single = true;
            m_CaptureAfter = RGDebugSession.revision;
            RGDebugSession.interval = 0;
            RGDebugSession.paused = false;
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll();
        }

        private void TogglePause()
        {
            m_Single = false;
            RGDebugSession.paused = !RGDebugSession.paused;
            RGDebugSession.interval = .25;
            m_Pause.text = RGDebugSession.paused ? "Resume" : "Pause";
            if (!RGDebugSession.paused) EditorApplication.QueuePlayerLoopUpdate();
        }

        private void OnUpdate()
        {
            if (!m_Dirty || m_Canvas == null || (!m_Single && EditorApplication.timeSinceStartup - m_LastRefresh < .15)) return;
            m_LastRefresh = EditorApplication.timeSinceStartup;
            m_Dirty = false;
            RGGraphSnapshot candidate = null;
            if (m_Target != default)
                candidate = RGDebugSession.FindTarget(m_Target);
            else if (!RGDebugSession.latest.TryGetValue(m_Stream, out candidate))
            {
                foreach (RGGraphSnapshot graph in RGDebugSession.latest.Values)
                {
                    if (candidate == null || candidate.scopes.Count < graph.scopes.Count) candidate = graph;
                }
            }
            UpdateStreams();
            if (candidate == null)
            {
                if (m_Target != default) m_Status.text = "Waiting for the requested view to render…";
                return;
            }
            var key = new RGGraphKey(candidate.label, candidate.scopes.Count > 1 ? candidate.scopes[1].target : default);
            if (m_Single && candidate.revision > m_CaptureAfter) TogglePause();
            if (candidate.revision == m_Revision && m_Stream.Equals(key) && m_Target == default) return;
            m_Frame.text = $"Frame {candidate.frame}   /   {candidate.revision}";
            m_Streams.text = m_StreamNames[key];
            m_Streams.tooltip = key.firstTarget == default ? candidate.label : "First target  " + key.firstTarget.ToString();
            int requestedScope = m_Target != default ? candidate.FindScope(m_Target) : -1;
            bool changedStream = !key.Equals(m_Stream) || m_Canvas.model == null || m_Revision < 0;
            m_Revision = candidate.revision;
            m_Stream = key;
            m_Target = default;
            RGGraphSnapshot previous = Graph;
            if (!changedStream && requestedScope < 0 && m_Canvas.model.Matches(candidate))
            {
                if (previous != candidate)
                {
                    candidate.displayed = true;
                    m_Canvas.model.graph = candidate;
                    RGDebugSession.ReleaseDisplay(previous);
                }
                return;
            }
            int previousPass = m_Canvas.selected;
            bool retain = !changedStream && previous != null && previousPass >= 0 && previousPass < candidate.passes.Count
                && previous.passes[previousPass].name == candidate.passes[previousPass].name
                && previous.passes[previousPass].scopeId == candidate.passes[previousPass].scopeId
                && previous.scopes[previous.passes[previousPass].scopeId].target == candidate.scopes[candidate.passes[previousPass].scopeId].target;
            var model = new RGViewerModel(candidate);
            bool retainScopes = !changedStream && SameScopes(previous, candidate);
            if (previous != null && previous != candidate) RGDebugSession.ReleaseDisplay(previous);
            candidate.displayed = true;
            m_Canvas.model = model;
            if (!retainScopes)
            {
                m_Canvas.collapsed.Clear();
                m_Canvas.scope = -1;
            }
            if (requestedScope >= 0) m_Canvas.scope = requestedScope;
            m_Canvas.traced = -1;
            m_Canvas.pinned.Clear();
            m_Pile = -1;
            int initial = requestedScope >= 0 ? candidate.passes.FindIndex(pass => pass.scopeId == requestedScope) :
                retain ? previousPass : model.waits.Count > 0 ? model.waits[model.waits.Count - 1].to : candidate.passes.Count == 0 ? -1 : 0;
            m_Canvas.selected = initial;
            m_Status.text = $"{candidate.passes.Count} passes    ·    {candidate.resources.Count} resources    ·    {candidate.edges.Count} dependencies    ·    {model.waits.Count} waits";
            m_Summary.text = $"{candidate.CountCulled()} culled    {candidate.CountReordered()} moved    {candidate.CountAsync()} async    {candidate.segmentCount} segments    Peak {candidate.peakLiveBytes / 1048576f:0.0} MiB";
            m_Shared.text = "Shared IDs  " + model.sharedCount;
            m_Waits.menu.MenuItems().Clear();
            m_Waits.text = "Waits  " + model.waits.Count;
            m_Waits.SetEnabled(model.waits.Count > 0);
            foreach (var wait in model.waits)
                m_Waits.menu.AppendAction($"{wait.from} → {wait.to}   {model.passTitles[wait.to]}", _ => Select(wait.to, -1));
            UpdateScopes();
            Refresh();
            if (requestedScope >= 0 || changedStream && m_Canvas.scale != ERGViewerScale.Overview) m_Canvas.Reveal(initial, -1);
        }

        private static bool SameScopes(RGGraphSnapshot previous, RGGraphSnapshot candidate)
        {
            if (previous.scopes.Count != candidate.scopes.Count) return false;
            for (int i = 0; i < candidate.scopes.Count; ++i)
                if (previous.scopes[i].target != candidate.scopes[i].target || previous.scopes[i].label != candidate.scopes[i].label) return false;
            return true;
        }

        private static string StreamName(RGGraphSnapshot graph)
        {
            if (graph.scopes.Count < 2) return graph.label;
            RGScopeSnapshot first = graph.scopes[1];
            string extra = graph.scopes.Count > 2 ? $" +{graph.scopes.Count - 2}" : "";
            return $"{graph.label} • {first.label}{extra}";
        }

        private void UpdateStreams()
        {
            if (m_StreamRevision == RGDebugSession.streamRevision) return;
            m_StreamRevision = RGDebugSession.streamRevision;
            m_Streams.menu.MenuItems().Clear();
            m_StreamNames.Clear();
            var counts = new Dictionary<string, int>();
            var numbers = new Dictionary<string, int>();
            foreach (var pair in RGDebugSession.latest)
            {
                string name = StreamName(pair.Value);
                counts.TryGetValue(name, out int count);
                counts[name] = count + 1;
            }
            foreach (var pair in RGDebugSession.latest)
            {
                RGGraphKey key = pair.Key;
                string name = StreamName(pair.Value);
                if (counts[name] > 1)
                {
                    numbers.TryGetValue(name, out int number);
                    numbers[name] = number + 1;
                    name += $"  ({number + 1})";
                }
                m_StreamNames.Add(key, name);
                if (key.Equals(m_Stream)) m_Streams.text = name;
                m_Streams.menu.AppendAction(name, _ =>
                {
                    m_Target = default;
                    m_Stream = key;
                    m_Revision = -1;
                    m_Canvas.scope = -1;
                    m_Canvas.collapsed.Clear();
                    Invalidate();
                }, _ => key.Equals(m_Stream) ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
        }

        private void UpdateScopes()
        {
            m_Scopes.menu.MenuItems().Clear();
            for (int i = -1; i < Graph.scopes.Count; ++i)
            {
                int id = i;
                if (id >= 0 && Graph.scopes[id].discarded) continue;
                string name = i < 0 ? "All scopes" : $"{i}   {Graph.scopes[i].label}";
                if (id == m_Canvas.scope)
                {
                    m_Scopes.text = name;
                    m_Scopes.tooltip = id < 0 || Graph.scopes[id].target == default ? name : "Target  " + Graph.scopes[id].target.ToString();
                }
                m_Scopes.menu.AppendAction(name, _ =>
                {
                    m_Canvas.scope = id;
                    m_Scopes.text = name;
                    m_Scopes.tooltip = id < 0 || Graph.scopes[id].target == default ? name : "Target  " + Graph.scopes[id].target.ToString();
                    int target = id < 0 ? 0 : Graph.passes.FindIndex(pass => pass.scopeId == id);
                    Select(target < Graph.passes.Count ? target : -1, -1);
                });
            }
        }

        private void Clear()
        {
            if (Graph != null) RGDebugSession.ReleaseDisplay(Graph);
            RGDebugSession.Clear();
            m_Canvas.model = null;
            m_Canvas.selected = m_Canvas.traced = m_Canvas.scope = -1;
            m_Canvas.pinned.Clear();
            m_Canvas.collapsed.Clear();
            m_Frame.text = m_Summary.text = "";
            m_Status.text = "Waiting for a compiled graph…";
            m_Streams.text = "Graph";
            m_Streams.tooltip = "";
            m_Scopes.text = "All scopes";
            m_Scopes.tooltip = "";
            m_Scopes.menu.MenuItems().Clear();
            m_Shared.text = "Shared IDs";
            m_Waits.menu.MenuItems().Clear();
            m_Waits.text = "Waits";
            m_Waits.SetEnabled(false);
            m_OnlyShared = false;
            m_Pile = -1;
            m_Revision = 0;
            Refresh();
        }

        private static ToolbarButton Tool(VisualElement toolbar, string name, Action action)
        {
            var button = new ToolbarButton(action) { text = name };
            toolbar.Add(button);
            return button;
        }

        private static void Active(VisualElement button, bool selected)
        {
            button.style.backgroundColor = selected ? new StyleColor(new Color32(52, 91, 126, 255)) : new StyleColor(StyleKeyword.Null);
        }

        public void CreateGUI()
        {
            VisualElement root = rootVisualElement;
            root.Clear();
            root.style.backgroundColor = (Color)new Color32(35, 39, 45, 255);
            root.style.color = (Color)new Color32(217, 224, 234, 255);
            var toolbar = new Toolbar();
            root.Add(toolbar);
            m_Nodes = Tool(toolbar, "Nodes", () => Mode(false));
            m_Matrix = Tool(toolbar, "Matrix", () => Mode(true));
            toolbar.Add(new ToolbarSpacer());
            m_Streams = new ToolbarMenu { text = "Graph" };
            m_Streams.style.maxWidth = Length.Percent(29);
            toolbar.Add(m_Streams);
            m_Scopes = new ToolbarMenu { text = "All scopes" };
            m_Scopes.style.maxWidth = 160;
            toolbar.Add(m_Scopes);
            toolbar.Add(new ToolbarSpacer { flex = true });
            m_Pause = Tool(toolbar, "Pause", TogglePause);
            Tool(toolbar, "Capture", CaptureOnce).tooltip = "Capture the next compiled frame and freeze";
            Tool(toolbar, "Copy", () =>
            {
                if (Graph != null) EditorGUIUtility.systemCopyBuffer = Graph.ToText();
            }).tooltip = "Copy compiled graph and logical IDs";
            Tool(toolbar, "Clear", Clear);

            var controls = new Toolbar();
            root.Add(controls);
            m_Search = new ToolbarSearchField();
            m_Search.style.width = 176;
            m_Search.RegisterValueChangedCallback(evt =>
            {
                m_Canvas.filter = evt.newValue.Trim();
                m_OnlyShared = false;
                m_Pile = -1;
                Refresh();
            });
            controls.Add(m_Search);
            m_Scales = new ToolbarButton[3];
            for (int i = 0; i < m_Scales.Length; ++i)
            {
                var scale = (ERGViewerScale)i;
                m_Scales[i] = Tool(controls, scale.ToString(), () => Zoom(scale));
            }
            m_Order = Tool(controls, "Order: Exec", () =>
            {
                m_Canvas.recordOrder = !m_Canvas.recordOrder;
                m_Order.text = m_Canvas.recordOrder ? "Order: Record" : "Order: Exec";
                Refresh();
            });
            m_Links = new ToolbarMenu { text = "Selected + waits" };
            controls.Add(m_Links);
            string[] names = { "Selected + waits", "Waits only", "Selected flow", "Compiled edges" };
            for (int i = 0; i < names.Length; ++i)
            {
                int index = i;
                m_Links.menu.AppendAction(names[i], _ =>
                {
                    m_Canvas.links = (ERGViewerLinks)index;
                    m_Links.text = names[index];
                    m_Canvas.MarkDirtyRepaint();
                });
            }
            var filters = new ToolbarMenu { text = "Filter" };
            controls.Add(filters);
            void AddFilter(string title, Func<bool> value, Action toggle)
            {
                filters.menu.AppendAction(title, _ => { toggle(); Refresh(); }, _ => value() ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            AddFilter("Show culled", () => m_Canvas.showCulled, () => m_Canvas.showCulled = !m_Canvas.showCulled);
            AddFilter("Show imported", () => m_Canvas.showImported, () => m_Canvas.showImported = !m_Canvas.showImported);
            AddFilter("Show unused", () => m_Canvas.showUnused, () => m_Canvas.showUnused = !m_Canvas.showUnused);
            AddFilter("Matrix dependencies", () => m_Canvas.dependencies, () => m_Canvas.dependencies = !m_Canvas.dependencies);
            AddFilter("Isolate selection in matrix", () => m_Canvas.isolate, () => m_Canvas.isolate = !m_Canvas.isolate);
            controls.Add(new ToolbarSpacer { flex = true });
            m_Waits = new ToolbarMenu { text = "Waits" };
            m_Waits.SetEnabled(false);
            controls.Add(m_Waits);
            m_Shared = Tool(controls, "Shared IDs", () => ShowResources(-1));
            Tool(controls, "Fit", () => m_Canvas.Fit());
            Tool(controls, "List", () => Toggle(m_List));
            Tool(controls, "Details", () => Toggle(m_Details));

            VisualElement summary = Strip(root);
            m_Status = Text(summary, "Waiting for a compiled graph…");
            m_Status.style.flexGrow = 1;
            m_Summary = Text(summary, "");
            m_Frame = Text(summary, "");
            var body = new VisualElement();
            body.style.flexGrow = 1;
            body.style.minHeight = 0;
            body.style.flexDirection = FlexDirection.Row;
            root.Add(body);
            m_List = new ListView(m_Items, 23, MakeItem, BindItem) { selectionType = SelectionType.None };
            m_List.style.width = 203;
            m_List.style.flexShrink = 0;
            body.Add(m_List);
            m_Canvas = new RGViewerCanvas { select = Select, fold = Fold, zoom = Zoom, pile = ShowResources };
            body.Add(m_Canvas);
            m_Details = new ScrollView(ScrollViewMode.Vertical);
            m_Details.style.width = 266;
            m_Details.style.flexShrink = 0;
            body.Add(m_Details);
            m_Hint = Text(Strip(root), "");
            body.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                bool compact = evt.newRect.width < 1060;
                if (compact == m_Compact) return;
                m_Compact = compact;
                m_List.style.display = compact ? DisplayStyle.None : DisplayStyle.Flex;
                m_Summary.style.display = m_List.style.display;
                m_Search.style.width = compact ? 92 : 176;
                m_Scopes.style.maxWidth = compact ? 112 : 160;
            });
            Mode(false);
            m_Dirty = true;
        }

        private static Label Text(VisualElement parent, string value)
        {
            var label = new Label(value);
            label.style.marginLeft = label.style.marginRight = 6;
            label.style.overflow = Overflow.Hidden;
            label.style.textOverflow = TextOverflow.Ellipsis;
            label.style.unityTextAlign = TextAnchor.MiddleLeft;
            parent.Add(label);
            return label;
        }

        private static VisualElement Strip(VisualElement parent)
        {
            var strip = new VisualElement();
            strip.style.height = 27;
            strip.style.flexShrink = 0;
            strip.style.backgroundColor = (Color)new Color32(42, 47, 54, 255);
            strip.style.flexDirection = FlexDirection.Row;
            strip.style.alignItems = Align.Center;
            parent.Add(strip);
            return strip;
        }

        private static void Toggle(VisualElement element)
        {
            element.style.display = element.resolvedStyle.display == DisplayStyle.None ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void Mode(bool matrix)
        {
            m_Canvas.matrix = matrix;
            Active(m_Nodes, !matrix);
            Active(m_Matrix, matrix);
            m_Order.style.display = matrix ? DisplayStyle.Flex : DisplayStyle.None;
            m_Links.style.display = matrix ? DisplayStyle.None : DisplayStyle.Flex;
            foreach (var button in m_Scales) button.style.display = m_Links.style.display;
            Zoom(m_Canvas.scale);
        }

        private void Zoom(ERGViewerScale scale)
        {
            m_Canvas.SetScale(scale);
            for (int i = 0; i < m_Scales.Length; ++i) Active(m_Scales[i], i == (int)scale);
            Refresh();
            if (Graph != null) m_Canvas.Reveal(m_Canvas.selected, m_Canvas.traced);
        }

        private void Fold(int scope)
        {
            if (!m_Canvas.collapsed.Remove(scope)) m_Canvas.collapsed.Add(scope);
            Refresh();
        }

        private void Select(int pass, int resource)
        {
            if (resource >= 0 && pass < 0)
            {
                var access = m_Canvas.model.access[resource];
                if (access.writers.Count > 0) pass = access.writers[0];
                else if (access.readers.Count > 0) pass = access.readers[0];
            }
            if (pass >= 0 && m_Canvas.scope >= 0 && Graph.passes[pass].scopeId != m_Canvas.scope)
            {
                m_Canvas.scope = -1;
                UpdateScopes();
            }
            m_Canvas.selected = pass;
            m_Canvas.traced = resource;
            Refresh();
            m_Canvas.Reveal(pass, resource);
        }

        private void ShowResources(int pass)
        {
            m_OnlyShared = pass < 0 && !m_OnlyShared;
            m_Pile = pass == m_Pile ? -1 : pass;
            m_List.style.display = DisplayStyle.Flex;
            m_Search.SetValueWithoutNotify("");
            m_Canvas.filter = "";
            Refresh();
            if (m_Items.Count > 0) m_List.ScrollToItem(0);
        }

        private VisualElement MakeItem()
        {
            var button = new Button();
            button.style.unityTextAlign = TextAnchor.MiddleLeft;
            button.style.marginTop = button.style.marginBottom = 0;
            button.style.borderLeftWidth = button.style.borderBottomWidth = button.style.borderTopWidth = button.style.borderRightWidth = 0;
            button.style.overflow = Overflow.Hidden;
            button.style.textOverflow = TextOverflow.Ellipsis;
            button.clicked += () =>
            {
                var item = m_Items[(int)button.userData];
                if (item.scope >= 0) Fold(item.scope);
                else Select(item.pass, item.resource);
            };
            return button;
        }

        private void BindItem(VisualElement element, int index)
        {
            var button = (Button)element;
            var item = m_Items[index];
            button.userData = index;
            button.text = item.title;
            button.tooltip = item.pass >= 0 ? Graph.passes[item.pass].name : item.title;
            button.style.unityFontStyleAndWeight = item.scope >= 0 ? FontStyle.Bold : FontStyle.Normal;
            button.style.color = (Color)(item.pass >= 0 && Graph.passes[item.pass].asyncCompute
                ? new Color32(204, 173, 250, 255) : new Color32(219, 226, 237, 255));
            bool active = item.resource >= 0 ? item.resource == m_Canvas.traced : item.pass >= 0 && item.pass == m_Canvas.selected;
            button.style.backgroundColor = (Color)(active ? new Color32(52, 91, 126, 255) :
                item.scope >= 0 ? new Color32(48, 54, 64, 255) : new Color32(0, 0, 0, 0));
        }

        private void Refresh()
        {
            m_Hint.text = m_Canvas.matrix
                ? "R  Read      W  Write      RW  Both     •     Drag to pan     •     Select a cell to trace its logical ID"
                : "Execution ↓   ·   Violet  Async    Gold  Wait    Blue  Compute    Orange  Raster    ·    Alt + wheel  Zoom    Drag  Pan    F  Fit    Arrows  Step    ·    Order, not GPU duration";
            m_Canvas.Reflow();
            Active(m_Shared, m_OnlyShared);
            m_Items.Clear();
            m_Details.Clear();
            int active = -1;
            if (Graph != null)
            {
                var model = m_Canvas.model;
                if (!m_OnlyShared && m_Pile < 0)
                {
                    int scope = -1;
                    for (int i = 0; i < Graph.passes.Count; ++i)
                    {
                        var pass = Graph.passes[i];
                        if (m_Canvas.scope >= 0 && pass.scopeId != m_Canvas.scope || !m_Canvas.showCulled && pass.culled || !m_Canvas.MatchesPass(i)) continue;
                        if (pass.scopeId != scope)
                        {
                            scope = pass.scopeId;
                            m_Items.Add(((m_Canvas.collapsed.Contains(scope) ? "▸  " : "▾  ") + scope + "   " + pass.scopeLabel, scope, -1, -1));
                        }
                        if (!m_Canvas.collapsed.Contains(scope))
                        {
                            if (i == m_Canvas.selected) active = m_Items.Count;
                            m_Items.Add(($"{i:00}   {model.passTitles[i]}", -1, i, -1));
                        }
                    }
                }
                for (int i = 0; i < Graph.resources.Count; ++i)
                {
                    var resource = Graph.resources[i];
                    if (!m_Canvas.showImported && resource.imported || !m_Canvas.showUnused && resource.firstUse < 0) continue;
                    if (m_OnlyShared ? !model.access[i].shared : m_Pile >= 0 ? !model.ports[m_Pile].Contains(i) :
                        m_Canvas.filter.Length != 0 ? !m_Canvas.MatchesResource(i) : !m_Canvas.pinned.Contains(i)) continue;
                    if (i == m_Canvas.traced) active = m_Items.Count;
                    m_Items.Add(($"#{i}   {resource.name}", -1, -1, i));
                }
                Details();
            }
            m_List.RefreshItems();
            if (active >= 0 && m_List.resolvedStyle.display != DisplayStyle.None) m_List.ScrollToItem(active);
        }

        private void Title(string value)
        {
            var label = Text(m_Details, value);
            label.style.marginTop = 10;
            label.style.marginBottom = 4;
            label.style.unityFontStyleAndWeight = FontStyle.Bold;
            label.style.whiteSpace = WhiteSpace.Normal;
        }

        private void Row(string value)
        {
            var label = Text(m_Details, value);
            label.style.whiteSpace = WhiteSpace.Normal;
            label.style.marginBottom = 3;
        }

        private void Link(string value, Action action)
        {
            var button = new Button(action) { text = value, tooltip = value };
            button.style.unityTextAlign = TextAnchor.MiddleLeft;
            button.style.overflow = Overflow.Hidden;
            button.style.textOverflow = TextOverflow.Ellipsis;
            button.style.borderLeftWidth = button.style.borderBottomWidth = button.style.borderTopWidth = button.style.borderRightWidth = 0;
            button.style.backgroundColor = (Color)new Color32(43, 49, 58, 255);
            button.style.color = (Color)new Color32(195, 216, 237, 255);
            button.RegisterCallback<PointerEnterEvent>(evt =>
                ((VisualElement)evt.currentTarget).style.backgroundColor = (Color)new Color32(52, 91, 126, 255));
            button.RegisterCallback<PointerLeaveEvent>(evt =>
                ((VisualElement)evt.currentTarget).style.backgroundColor = (Color)new Color32(43, 49, 58, 255));
            button.style.marginTop = 0;
            button.style.marginBottom = 1;
            button.style.height = 21;
            button.style.flexShrink = 0;
            m_Details.Add(button);
        }

        private void PassLink(string role, int pass, int resource = -1)
        {
            Link($"{role}   {pass:00}   {Graph.passes[pass].name}   ·   {Graph.passes[pass].scopeLabel}", () => Select(pass, resource));
        }

        private void RelatedResources(int traced, bool physical)
        {
            var resource = Graph.resources[traced];
            if (physical && resource.physicalTextureIndex < 0) return;
            bool first = true;
            for (int id = 0; id < Graph.resources.Count; ++id)
            {
                var other = Graph.resources[id];
                if (id == traced || other.type != resource.type) continue;
                if (physical ? resource.physicalTextureIndex != other.physicalTextureIndex :
                    m_Canvas.model.descriptions[traced] != m_Canvas.model.descriptions[id]) continue;
                if (first)
                {
                    Title(physical ? "Same imported target" : "Same displayed spec");
                    Row(physical ? "Different logical views of one imported texture." : "Distinct logical IDs. Matching dimensions do not prove allocation reuse.");
                    first = false;
                }
                int target = id;
                Link($"#{id}    {other.name}    {other.firstUse} – {other.lastUse}", () => Select(-1, target));
            }
        }

        private void Details()
        {
            int traced = m_Canvas.traced;
            int selected = m_Canvas.selected;
            if (traced >= 0)
            {
                RGResourceSnapshot item = Graph.resources[traced];
                var use = m_Canvas.model.access[traced];
                Title($"#{traced}   {item.name}");
                Row(item.Describe());
                Row($"{item.type}    {(item.imported ? "Imported" : item.memoryless ? "Memoryless" : "Transient")}");
                if (item.estimatedBytes > 0) Row($"Estimated   {item.estimatedBytes / 1024f:0.#} KiB");
                Row(item.firstUse < 0 ? "Unused" : $"Live   {item.firstUse} – {item.lastUse}" + (use.shared ? "    Across scopes" : ""));
                Link(m_Canvas.pinned.Contains(traced) ? "Unpin ID" : "Pin ID", () =>
                {
                    if (!m_Canvas.pinned.Remove(traced)) m_Canvas.pinned.Add(traced);
                    Refresh();
                });
                Link("Clear trace", () => Select(selected, -1));
                if (item.createPass >= 0) PassLink("Create", item.createPass, traced);
                if (item.releasePass >= 0) PassLink("Release", item.releasePass, traced);
                foreach (int pass in use.writers) PassLink("Write", pass, traced);
                foreach (int pass in use.readers) PassLink("Read", pass, traced);
                RelatedResources(traced, true);
                RelatedResources(traced, false);
                return;
            }
            if (selected >= 0)
            {
                RGPassSnapshot pass = Graph.passes[selected];
                Title($"{selected:00}   {pass.name}");
                Row($"Scope {pass.scopeId}   {pass.scopeLabel}   {Graph.scopes[pass.scopeId].boundary}");
                Row($"{pass.type}    {(pass.asyncCompute ? "Async" : "Graphics")}    Segment {pass.segment}");
                Row($"Recorded {pass.declarationIndex}    Executed {selected}");
                Row(pass.culled ? "Culled   " + pass.cullReason : pass.allowCulling ? "Cullable" : "Culling disabled");
                if (pass.mergeGroup >= 0) Row($"Native group {pass.mergeGroup}    Subpass {pass.subpass}");
                if (pass.waitsForPass >= 0) PassLink("Wait for", pass.waitsForPass);
                if (pass.signalsToPass >= 0) PassLink("Signal", pass.signalsToPass);
                if (pass.inputAttachments.Count > 0)
                {
                    Title(pass.nativeInputAttachments ? "Native inputs" : "Sampled inputs");
                    for (int slot = 0; slot < pass.inputAttachments.Count; ++slot)
                    {
                        int id = pass.inputAttachments[slot];
                        if (id >= 0) Link($"Slot {slot}    #{id}    {Graph.resources[id].name}", () => Select(selected, id));
                        else Row($"Slot {slot}    Empty");
                    }
                }
                Title($"Resources    {m_Canvas.model.ports[selected].Count}");
                foreach (int id in m_Canvas.model.ports[selected])
                {
                    string mode = pass.Reads(id) ? pass.Writes(id) ? "RW" : "R" : "W";
                    if (pass.UsesInputAttachment(id)) mode += pass.nativeInputAttachments ? " Input" : " Sample";
                    Link($"{mode}   #{id}   {Graph.resources[id].name}", () => Select(selected, id));
                }
                foreach (int id in pass.creates) Link($"Create   #{id}   {Graph.resources[id].name}", () => Select(selected, id));
                foreach (int id in pass.releases) Link($"Release   #{id}   {Graph.resources[id].name}", () => Select(selected, id));
                Title("Compiled dependencies");
                foreach (var edge in Graph.edges)
                {
                    if (edge.fromPass == selected) PassLink(edge.kind + " →", edge.toPass, edge.resource);
                    else if (edge.toPass == selected) PassLink(edge.kind + " ←", edge.fromPass, edge.resource);
                }
            }
            Title("Compiler");
            foreach (var marker in Graph.compileMarkers) Row(marker);
        }
    }
}
