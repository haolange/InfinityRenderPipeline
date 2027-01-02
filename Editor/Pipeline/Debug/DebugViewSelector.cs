using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.Editor
{
    // Overlay and window bind to the same camera selection. The popup captures its target on open.
    internal sealed class DebugViewSelector : VisualElement
    {
        internal const string StylePath = "Packages/com.infinity.render-pipeline/Editor/Pipeline/Debug/InfinityDebug.uss";
        private readonly Func<Camera> m_Target;
        private readonly ToolbarButton m_Mode;
        private readonly ToolbarButton m_Clear;
        private EDebugView m_Displayed;
        private string m_Notice;

        internal DebugViewSelector(Func<Camera> target)
        {
            m_Target = target;
            style.flexDirection = FlexDirection.Row;
            m_Mode = new ToolbarButton(ShowMenu)
            {
                text = "Infinity  ·  Lit  ▾",
                tooltip = "Infinity debug views",
                style = { width = 178, overflow = Overflow.Hidden, textOverflow = TextOverflow.Ellipsis }
            };
            m_Clear = new ToolbarButton(() => Select(m_Target(), EDebugView.None))
            {
                text = "×", tooltip = "Return to Lit", style = { width = 22 }
            };
            Add(m_Mode);
            Add(m_Clear);
            schedule.Execute(Refresh).Every(120);
        }

        internal static string Select(Camera camera, EDebugView view)
        {
            if (camera == null || !InfinityDebugOverlay.InfinityActive)
                return "The target camera is no longer available.";

            var settings = InfinityDebugDisplaySettings.current;
            string reason = settings.ForCamera(camera).UnavailableReason(view);
            if (reason != null)
                return reason;

            settings.SetCameraDebugView(camera, view);
            RequestFrame();
            return null;
        }

        internal static void ApplyStyle(VisualElement root)
        {
            root.styleSheets.Add(AssetDatabase.LoadAssetAtPath<StyleSheet>(StylePath));
            root.AddToClassList("infinity-debug");
            root.EnableInClassList("debug-light", !EditorGUIUtility.isProSkin);
        }

        internal static void RequestFrame()
        {
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll();
        }

        private void ShowMenu()
        {
            Camera camera = m_Target();
            if (camera != null)
                UnityEditor.PopupWindow.Show(m_Mode.worldBound, new DebugViewPopup(camera));
        }

        private void Refresh()
        {
            Camera camera = m_Target();
            bool available = camera != null && InfinityDebugOverlay.InfinityActive;
            SetEnabled(available);
            if (!available)
                return;

            CameraDebugState state = InfinityDebugDisplaySettings.current.ForCamera(camera);
            m_Clear.SetEnabled(state.view != EDebugView.None || state.notice != null);
            if (state.view == m_Displayed && m_Notice == state.notice)
                return;

            m_Displayed = state.view;
            m_Notice = state.notice;
            string name = state.view == EDebugView.None ? "Infinity  ·  Lit" : DebugViewCatalog.DisplayName(state.view);
            m_Mode.text = name.Replace("Global Illumination", "GI") + (m_Notice == null ? "  ▾" : "  !  ▾");
            m_Mode.tooltip = m_Notice ?? name;
            if (m_Notice != null && camera.cameraType == CameraType.SceneView)
            {
                foreach (SceneView scene in SceneView.sceneViews)
                    if (scene.camera == camera)
                        scene.ShowNotification(new GUIContent(m_Notice));
            }
        }
    }

    internal sealed class DebugViewPopup : PopupWindowContent
    {
        private readonly Camera m_Target;
        private readonly CameraDebugState m_State;
        private readonly Dictionary<EDebugViewPanel, Button> m_Groups = new();
        private readonly List<(EDebugView view, Button button, Label status)> m_Items = new();
        private EDebugViewPanel m_Group;
        private ToolbarSearchField m_Search;
        private VisualElement m_ItemsContainer;
        private Label m_Heading;
        private Label m_Help;
        private Button m_Sampling;

        internal DebugViewPopup(Camera camera)
        {
            m_Target = camera;
            m_State = InfinityDebugDisplaySettings.current.ForCamera(camera);
            m_State.RequestAvailability();
            m_Group = m_State.view == EDebugView.None ? EDebugViewPanel.ScreenSpace : DebugViewCatalog.PanelOf(m_State.view);
        }

        public override Vector2 GetWindowSize() => new Vector2(518, 354);

        public override VisualElement CreateGUI()
        {
            var root = new VisualElement();
            DebugViewSelector.ApplyStyle(root);
            var toolbar = new Toolbar();
            toolbar.AddToClassList("debug-popup-tools");
            m_Search = new ToolbarSearchField { tooltip = "Search all debug views" };
            m_Search.RegisterValueChangedCallback(_ => ShowGroup());
            m_Search.style.flexGrow = 1;
            m_Search.style.maxWidth = StyleKeyword.None;
            toolbar.Add(m_Search);
            m_Sampling = new ToolbarButton(() =>
            {
                m_State.stable = !m_State.stable;
                UpdateSampling();
                DebugViewSelector.RequestFrame();
            }) { tooltip = "Stable removes projection jitter from spatial views. Screen space and temporal diagnostics preserve source sampling." };
            toolbar.Add(m_Sampling);
            root.Add(toolbar);

            var body = new VisualElement();
            body.AddToClassList("debug-body");
            root.Add(body);
            var navigation = new VisualElement();
            navigation.AddToClassList("debug-nav");
            body.Add(navigation);
            navigation.Add(NavigationButton("Lit", () => Pick(EDebugView.None)));
            navigation.Add(Heading("Debug views"));
            foreach (EDebugViewPanel panel in DebugViewCatalog.Panels)
            {
                Button group = NavigationButton(DebugViewCatalog.PanelName(panel), () =>
                {
                    m_Group = panel;
                    m_Search.SetValueWithoutNotify(string.Empty);
                    ShowGroup();
                });
                m_Groups.Add(panel, group);
                navigation.Add(group);
            }

            var pane = new VisualElement { style = { flexGrow = 1, flexBasis = 0, minWidth = 0 } };
            m_Heading = Heading(string.Empty);
            pane.Add(m_Heading);
            var scroll = new ScrollView(ScrollViewMode.Vertical);
            m_ItemsContainer = scroll.contentContainer;
            pane.Add(scroll);
            body.Add(pane);
            m_Help = new Label();
            m_Help.AddToClassList("debug-help");
            root.Add(m_Help);

            root.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape)
                {
                    editorWindow.Close();
                    evt.StopPropagation();
                }
                else if (evt.keyCode == KeyCode.Return && m_Search.Contains(evt.target as VisualElement))
                {
                    foreach (var item in m_Items)
                    {
                        if (item.button.enabledSelf)
                        {
                            Pick(item.view);
                            break;
                        }
                    }
                }
            }, TrickleDown.TrickleDown);
            UpdateSampling();
            ShowGroup();
            root.schedule.Execute(m_Search.Focus);
            root.schedule.Execute(Refresh).Every(200);
            DebugViewSelector.RequestFrame();
            return root;
        }

        internal static Button NavigationButton(string text, Action action)
        {
            var button = new Button(action) { text = text };
            button.AddToClassList("debug-link");
            return button;
        }

        internal static Label Heading(string name)
        {
            var label = new Label(name.ToUpperInvariant());
            label.AddToClassList("debug-heading");
            return label;
        }

        private void UpdateSampling()
        {
            m_Sampling.text = m_State.stable ? "Stable" : "Source";
            m_Sampling.EnableInClassList("debug-selected", m_State.stable);
            RestoreHelp();
        }

        private void RestoreHelp()
        {
            m_Help.text = m_State.notice ?? (m_State.stable
                ? "Spatial views use a stable projection. Temporal diagnostics keep source sampling."
                : "Use this camera’s original projection and sampling.");
        }

        private void Pick(EDebugView view)
        {
            string reason = DebugViewSelector.Select(m_Target, view);
            if (reason != null)
            {
                m_Help.text = reason;
                return;
            }
            editorWindow.Close();
        }

        private void ShowGroup()
        {
            string query = m_Search.value?.Trim() ?? string.Empty;
            bool searching = query.Length > 0;
            m_Heading.text = searching ? "SEARCH RESULTS" : DebugViewCatalog.PanelName(m_Group).ToUpperInvariant();
            m_Items.Clear();
            m_ItemsContainer.Clear();
            RestoreHelp();
            foreach (var group in m_Groups)
            {
                bool selected = group.Key == m_Group;
                group.Value.EnableInClassList("debug-selected", selected && !searching);
                if (!selected && !searching)
                    continue;

                foreach (EDebugView view in DebugViewCatalog.ViewsOf(group.Key))
                {
                    if (view == EDebugView.None)
                        continue;
                    string name = DebugViewCatalog.DisplayName(view);
                    if (searching && name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                        view.ToString().IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    var row = new VisualElement();
                    row.AddToClassList("debug-row");
                    Button button = NavigationButton(name.Replace("Global Illumination", "GI"), () => Pick(view));
                    button.AddToClassList("debug-option");
                    var status = new Label();
                    status.AddToClassList("debug-reason");
                    status.pickingMode = PickingMode.Ignore;
                    row.Add(button);
                    row.Add(status);
                    row.RegisterCallback<PointerEnterEvent>(_ => m_Help.text = m_State.UnavailableReason(view) ?? name);
                    row.RegisterCallback<PointerLeaveEvent>(_ => RestoreHelp());
                    m_ItemsContainer.Add(row);
                    m_Items.Add((view, button, status));
                }
            }
            if (m_Items.Count == 0)
                m_ItemsContainer.Add(new Label("No matching views."));
            Refresh();
        }

        private void Refresh()
        {
            if (m_Target == null || !InfinityDebugOverlay.InfinityActive)
            {
                editorWindow.Close();
                return;
            }

            m_State.RequestAvailability();
            foreach (var item in m_Items)
            {
                string reason = m_State.UnavailableReason(item.view);
                bool selected = item.view == m_State.view;
                item.button.SetEnabled(reason == null);
                item.button.EnableInClassList("debug-selected", selected);
                item.status.text = reason ?? (selected ? "Active" : string.Empty);
                item.button.parent.tooltip = reason;
            }
        }
    }
}
