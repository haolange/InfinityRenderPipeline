using System;
using System.Collections.Generic;
using InfinityTech.Rendering.Pipeline;
using InfinityTech.Rendering.Pipeline.Editor;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace InfinityTech.Rendering.Editor
{
    internal sealed class InfinityRenderingDebugger : EditorWindow
    {
        private readonly List<Camera> m_Cameras = new();
        private readonly List<Button> m_Links = new();
        private Camera[] m_GameCameras = Array.Empty<Camera>();
        private Camera m_Target;
        private string m_TargetLabel;
        private CameraDebugState m_State;
        private ToolbarButton m_CameraPicker;
        private Label m_Title;
        private Label m_Message;
        private Label m_Source;
        private Button m_Graph;
        private VisualElement m_Navigation;
        private VisualElement m_Content;
        private string m_CurrentPage = "Frame";
        private Action m_Refresh;

        [MenuItem("Window/Infinity/Pipeline Settings", false, 0)]
        private static void OpenSettings() => SettingsService.OpenProjectSettings(InfinityRenderPipelineAssetEditor.QualityPage);

        [MenuItem("Window/Analysis/Infinity Rendering Debugger", false, 10006)]
        private static void Open() => OpenForCamera(null);

        internal static void OpenForCamera(Camera camera)
        {
            var window = GetWindow<InfinityRenderingDebugger>();
            window.titleContent = new GUIContent("Infinity Rendering Debugger");
            window.Show();
            if (camera != null)
                window.BindCamera(camera);
        }

        private void CreateGUI()
        {
            minSize = new Vector2(650, 340);
            var root = rootVisualElement;
            DebugViewSelector.ApplyStyle(root);
            var toolbar = new Toolbar();
            m_CameraPicker = new ToolbarButton(ShowCameras) { tooltip = "Debug a Game camera or Scene view" };
            m_CameraPicker.style.minWidth = 164;
            m_CameraPicker.style.maxWidth = Length.Percent(45);
            toolbar.Add(m_CameraPicker);
            toolbar.Add(new VisualElement { style = { flexGrow = 1 } });
            toolbar.Add(new DebugViewSelector(() => m_Target));
            toolbar.Add(new ToolbarButton(OpenSettings) { text = "Settings" });
            root.Add(toolbar);

            var body = new VisualElement();
            body.AddToClassList("debug-body");
            root.Add(body);
            var navigationScroll = new ScrollView(ScrollViewMode.Vertical);
            navigationScroll.AddToClassList("debug-nav");
            body.Add(navigationScroll);
            m_Navigation = new VisualElement();
            navigationScroll.Add(m_Navigation);
            navigationScroll.Add(DebugViewPopup.Heading("Inspect"));
            m_Graph = DebugViewPopup.NavigationButton("Render Graph  ↗", () =>
            {
                if (m_Target != null)
                    InfinityRenderGraphViewer.OpenForTarget(m_Target.GetEntityId());
            });
            navigationScroll.Add(m_Graph);
            navigationScroll.Add(DebugViewPopup.NavigationButton("Volume  ↗", () =>
                EditorApplication.ExecuteMenuItem("Window/Analysis/Rendering Debugger")));

            var page = new VisualElement();
            page.AddToClassList("debug-page");
            body.Add(page);
            m_Title = new Label();
            m_Title.AddToClassList("debug-title");
            page.Add(m_Title);
            m_Source = new Label();
            m_Source.AddToClassList("debug-source");
            page.Add(m_Source);
            m_Content = new VisualElement { style = { flexGrow = 1, minHeight = 0 } };
            page.Add(m_Content);
            m_Message = new Label();
            m_Message.AddToClassList("debug-notice");
            root.Add(m_Message);

            FindCameras();
            BindCamera(m_Target != null ? m_Target : m_Cameras.Count > 0 ? m_Cameras[0] : null);
            m_Cameras.Clear();
            root.schedule.Execute(Refresh).Every(250);
        }

        private void FindCameras()
        {
            m_Cameras.Clear();
            if (InfinityDebugOverlay.InfinityActive)
            {
                int cameraCount = Camera.allCamerasCount;
                if (cameraCount > m_GameCameras.Length)
                    m_GameCameras = new Camera[cameraCount];
                int count = cameraCount > 0 ? Camera.GetAllCameras(m_GameCameras) : 0;
                for (int i = 0; i < count; ++i)
                {
                    Camera camera = m_GameCameras[i];
                    if (DebugViewCatalog.AppliesTo(camera.cameraType) && camera.cameraType != CameraType.SceneView)
                        m_Cameras.Add(camera);
                }
                Array.Clear(m_GameCameras, 0, count);
                foreach (SceneView scene in SceneView.sceneViews)
                {
                    if (scene.camera != null)
                        m_Cameras.Add(scene.camera);
                }
            }

        }

        private void ShowCameras()
        {
            FindCameras();
            var menu = new GenericDropdownMenu();
            foreach (Camera camera in m_Cameras)
                menu.AddItem(CameraName(camera), camera == m_Target, () => BindCamera(camera));
            if (m_Cameras.Count == 0)
                menu.AddDisabledItem("No active cameras", false);
            m_Cameras.Clear();
            menu.DropDown(m_CameraPicker.worldBound, m_CameraPicker, DropdownMenuSizeMode.Auto);
        }

        private static string DisplayName(Camera camera)
        {
            return camera.cameraType == CameraType.SceneView ? "Scene View" : camera.name.Replace('/', '∕');
        }

        private string CameraName(Camera camera)
        {
            string name = DisplayName(camera);
            int index = 0;
            int count = 0;
            foreach (Camera candidate in m_Cameras)
            {
                if (DisplayName(candidate) != name)
                    continue;
                ++count;
                if (camera == candidate)
                    index = count;
            }
            return count > 1 ? $"{name} ({index})" : name;
        }

        private void BindCamera(Camera camera)
        {
            m_Target = camera;
            if (m_CameraPicker == null)
                return;

            m_State = null;
            m_Refresh = null;
            m_Content.Clear();
            m_Navigation.Clear();
            m_Links.Clear();
            m_Graph.SetEnabled(camera != null);
            if (camera == null)
            {
                m_Title.text = "No camera selected";
                m_CameraPicker.text = "Select camera  ▾";
                m_CameraPicker.tooltip = "Debug a Game camera or Scene view";
                m_Source.text = "Choose a rendered camera in the toolbar.";
                return;
            }

            var settings = InfinityDebugDisplaySettings.current;
            m_State = settings.ForCamera(camera);
            m_State.RequestAvailability();
            FindCameras();
            m_TargetLabel = CameraName(camera);
            m_Cameras.Clear();
            m_CameraPicker.text = m_TargetLabel + "  ▾";
            m_CameraPicker.tooltip = $"{m_TargetLabel}  ·  {camera.GetEntityId()}";
            m_Navigation.Add(DebugViewPopup.Heading("Camera"));
            AddPage("Frame", null);
            foreach (DebugUI.Panel panel in settings.GetPanels(camera))
            {
                if (panel.displayName == "Infinity Rendering")
                {
                    foreach (DebugUI.Foldout section in panel.children)
                        AddPage(section.displayName, section);
                }
                else
                {
                    if (panel.displayName == "Infinity Timings")
                        m_Navigation.Add(DebugViewPopup.Heading("Pipeline"));
                    AddPage(panel.displayName.Replace("Infinity ", ""), panel);
                }
            }

            DebugViewSelector.RequestFrame();
        }

        private void AddPage(string title, DebugUI.IContainer source)
        {
            Action open = () =>
            {
                m_CurrentPage = title;
                foreach (Button link in m_Links)
                    link.EnableInClassList("debug-selected", link.text == title);
                m_Title.text = title;
                m_Content.Clear();
                bool pipeline = title == "Mesh" || title == "Timings";
                m_Source.text = pipeline
                    ? title == "Mesh" ? "Pipeline override and counters across cameras" : "Pass timing sums across all cameras in the previous frame"
                    : "Camera  /  " + m_TargetLabel;
                if (source == null)
                {
                    var frame = new DebugFrameFeatures(m_Target, m_State);
                    m_Content.Add(frame);
                    m_Refresh = frame.Refresh;
                }
                else
                {
                    var stats = new DebugStatistics(source);
                    m_Content.Add(stats);
                    m_Refresh = stats.Refresh;
                }
                Refresh();
            };
            Button button = DebugViewPopup.NavigationButton(title, open);
            m_Navigation.Add(button);
            m_Links.Add(button);
            if (title == m_CurrentPage)
                open();
        }

        private void Refresh()
        {
            string message = null;
            bool active = InfinityDebugOverlay.InfinityActive;
            m_CameraPicker.SetEnabled(active);
            if (m_State != null && (!active || m_Target == null ||
                (m_Target.cameraType != CameraType.SceneView && !m_Target.isActiveAndEnabled)))
                BindCamera(null);

            if (!active)
                message = "InfinityRP is not the active render pipeline.";
            else if (m_State != null)
            {
                m_State.RequestAvailability();
                message = m_State.notice;
                bool waiting = m_State.rendering.lastFeatures == null && m_CurrentPage != "Mesh" && m_CurrentPage != "Timings";
                m_Content.style.display = waiting ? DisplayStyle.None : DisplayStyle.Flex;
                if (waiting)
                    message = "Waiting for this camera to render.";
                else
                    m_Refresh();
            }
            m_Message.text = message;
            m_Message.style.display = string.IsNullOrEmpty(message) ? DisplayStyle.None : DisplayStyle.Flex;
        }
    }
}
