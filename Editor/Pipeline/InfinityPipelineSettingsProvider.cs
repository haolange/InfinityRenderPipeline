using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace InfinityTech.Rendering.Pipeline.Editor
{
    // Unity owns the Graphics default and Quality assignments. This page edits the assets they reference.
    internal sealed class InfinityPipelineSettingsProvider : SettingsProvider
    {
        private readonly bool m_Quality;
        private readonly VisualElement m_Editor = new VisualElement();
        private SerializedObject m_Binding;
        private int m_SelectedLevel;

        [SettingsProvider]
        private static SettingsProvider Graphics() => new InfinityPipelineSettingsProvider(false);

        [SettingsProvider]
        private static SettingsProvider Quality() => new InfinityPipelineSettingsProvider(true);

        private InfinityPipelineSettingsProvider(bool quality)
            : base(quality ? InfinityRenderPipelineAssetEditor.QualityPage : InfinityRenderPipelineAssetEditor.GraphicsPage,
                   SettingsScope.Project)
        {
            m_Quality = quality;
            keywords = quality
                ? new HashSet<string> { "InfinityRP", "Quality", "Cascades", "Shadows", "Temporal", "Frame Settings", "Lighting" }
                : new HashSet<string> { "InfinityRP", "Graphics", "Volume", "Shaders", "Resources" };
        }

        public override void OnActivate(string searchContext, VisualElement rootElement)
        {
            var scroll = new ScrollView();
            rootElement.Add(scroll);
            var page = new VisualElement { style = { marginLeft = 12, marginRight = 12, marginBottom = 12, maxWidth = 950 } };
            scroll.Add(page);
            InfinityRenderPipelineAssetEditor.ApplyStyle(page);
            string category = m_Quality ? "Quality" : "Graphics";
            var title = new Label(category + "  /  InfinityRP");
            title.AddToClassList("irp-settings-title");
            page.Add(title);
            var toolbar = new Toolbar();
            toolbar.Add(new ToolbarButton(() => SettingsService.OpenProjectSettings("Project/" + category))
                { text = m_Quality ? "Edit assignments ↗" : "Edit default pipeline ↗" });
            toolbar.Add(new ToolbarButton(() => SettingsService.OpenProjectSettings(m_Quality
                ? InfinityRenderPipelineAssetEditor.GraphicsPage : InfinityRenderPipelineAssetEditor.QualityPage))
                { text = m_Quality ? "Global settings ↗" : "Quality levels ↗" });
            page.Add(toolbar);
            var fallback = GraphicsSettings.defaultRenderPipeline;
            page.Add(Reference("Graphics Default", fallback));
            if (m_Quality) BuildQuality(page, fallback);
            else BuildGraphics(page);
        }

        public override void OnDeactivate()
        {
            ReleaseBinding();
            m_Editor.RemoveFromHierarchy();
            base.OnDeactivate();
        }

        private void ReleaseBinding()
        {
            m_Editor.Unbind();
            m_Editor.Clear();
            m_Binding?.Dispose();
            m_Binding = null;
        }

        private static VisualElement Reference(string label, UnityEngine.Object asset)
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            var field = new ObjectField(label) { value = asset, allowSceneObjects = false, style = { flexGrow = 1 } };
            field.AddToClassList(BaseField<UnityEngine.Object>.alignedFieldUssClassName);
            field.SetEnabled(false);
            row.Add(field);
            var open = new Button(() => EditorUtility.OpenPropertyEditor(asset)) { text = "Inspector ↗" };
            open.SetEnabled(asset != null);
            row.Add(open);
            return row;
        }

        private static Label Heading(string text)
        {
            var label = new Label(text);
            label.AddToClassList("irp-settings-group");
            return label;
        }

        private void BuildQuality(VisualElement page, RenderPipelineAsset fallback)
        {
            page.Add(Heading("Quality Levels"));
            string[] names = QualitySettings.names;
            var assets = new RenderPipelineAsset[names.Length];
            var rows = new Button[names.Length];
            int active = QualitySettings.GetQualityLevel();
            void Select(int level)
            {
                rows[m_SelectedLevel].RemoveFromClassList("irp-quality-selected");
                m_SelectedLevel = level;
                rows[level].AddToClassList("irp-quality-selected");
                ReleaseBinding();
                if (assets[level] is not InfinityRenderPipelineAsset asset)
                {
                    m_Editor.Add(new HelpBox("This quality level does not use an Infinity pipeline asset.", HelpBoxMessageType.Info));
                    return;
                }
                var shared = new List<string>();
                for (int index = 0; index < names.Length; ++index)
                    if (assets[index] == asset) shared.Add(names[index]);
                m_Editor.Add(Heading(asset.name));
                m_Editor.Add(new HelpBox("Edits apply to " + string.Join(", ", shared) + ". Selecting a row does not change the active quality level.",
                    shared.Count > 1 ? HelpBoxMessageType.Warning : HelpBoxMessageType.Info));
                m_Binding = new SerializedObject(asset);
                var inspector = InfinityRenderPipelineAssetEditor.CreateSettings(m_Binding, true);
                m_Editor.Add(inspector);
                inspector.Bind(m_Binding);
            }
            for (int index = 0; index < names.Length; ++index)
            {
                int level = index;
                var assigned = QualitySettings.GetRenderPipelineAssetAt(index);
                assets[index] = assigned != null ? assigned : fallback;
                string source = assigned != null ? "Override" : "Inherited";
                string assetName = assets[index] != null ? assets[index].name : "Built-in";
                string text = $"{names[index]}{(index == active ? "  • Active" : "")}      {assetName}   ·   {source}";
                var button = new Button(() => Select(level)) { text = text, tooltip = text };
                button.AddToClassList("irp-quality");
                rows[index] = button;
                page.Add(button);
            }
            page.Add(m_Editor);
            Select(active);
        }

        private void BuildGraphics(VisualElement page)
        {
            var settings = GraphicsSettings.GetSettingsForRenderPipeline<InfinityRenderPipeline>() as InfinityRenderPipelineGlobalSettings;
            page.Add(Reference("Global Settings", settings));
            page.Add(m_Editor);
            if (!settings)
            {
                m_Editor.Add(new HelpBox("Infinity Global Settings is not registered. Check Project Settings → Graphics.", HelpBoxMessageType.Warning));
                return;
            }

            m_Binding = new SerializedObject(settings);
            m_Editor.Add(Heading("Default Volume"));
            var resources = new VisualElement();
            resources.Add(Heading("Pipeline Resources"));
            bool foundProfile = false;
            using var property = m_Binding.GetIterator();
            // Enumerate the registered containers instead of depending on their serialized list order.
            bool enterChildren = true;
            while (property.Next(enterChildren))
            {
                enterChildren = property.propertyType != SerializedPropertyType.ManagedReference;
                if (enterChildren) continue;
                object container = property.managedReferenceValue;
                if (container is InfinityDefaultVolumeProfileSettings)
                {
                    foundProfile = true;
                    m_Editor.Add(new PropertyField(property.Copy()));
                }
                else if (container is IRenderPipelineResources)
                {
                    var group = new Foldout { value = false };
                    group.AddToClassList("irp-section");
                    using var field = property.Copy();
                    using var end = property.GetEndProperty();
                    int count = 0;
                    int missing = 0;
                    bool descend = true;
                    while (field.NextVisible(descend) && !SerializedProperty.EqualContents(field, end) && field.depth > property.depth)
                    {
                        descend = false;
                        if (field.propertyType != SerializedPropertyType.ObjectReference) continue;
                        count++;
                        if (!field.objectReferenceValue) missing++;
                        var item = new PropertyField(field.Copy());
                        item.SetEnabled(false);
                        group.Add(item);
                    }
                    string name = ObjectNames.NicifyVariableName(container.GetType().Name.Replace("InfinityRenderPipeline", ""));
                    group.text = $"{name}   ·   {count - missing} / {count}";
                    if (missing != 0) group.Add(new HelpBox($"{missing} references missing. Check the pipeline wizard.", HelpBoxMessageType.Warning));
                    resources.Add(group);
                }
            }
            if (!foundProfile)
                m_Editor.Add(new HelpBox("Default Volume settings are missing.", HelpBoxMessageType.Warning));
            m_Editor.Add(resources);
            m_Editor.Bind(m_Binding);
        }
    }
}
