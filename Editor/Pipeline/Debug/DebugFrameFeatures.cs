using System;
using System.Collections.Generic;
using InfinityTech.Rendering.Pipeline;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace InfinityTech.Rendering.Editor
{
    internal sealed class DebugFrameFeatures : VisualElement
    {
        private readonly CameraDebugState m_State;
        private readonly ToolbarSearchField m_Search;
        private readonly List<FeatureRow> m_Rows = new();
        private readonly List<Button> m_Filters = new();
        private readonly Label m_Empty = new Label("No matching features.");
        private string m_Filter = "All";

        private sealed class FeatureRow : VisualElement
        {
            internal readonly EFrameFeature feature;
            internal readonly EDebugView view;
            internal readonly Label nameLabel;
            internal readonly Label status = new();
            internal readonly Label reason = new();
            internal readonly Button inspect;

            internal FeatureRow(Camera camera, EFrameFeature feature)
            {
                this.feature = feature;
                view = ViewFor(feature);
                AddToClassList("debug-row");
                nameLabel = new Label(ObjectNames.NicifyVariableName(feature.ToString()));
                nameLabel.AddToClassList("feature-name");
                status.AddToClassList("feature-status");
                reason.AddToClassList("feature-reason");
                Add(nameLabel);
                Add(status);
                Add(reason);
                if (view != EDebugView.None)
                {
                    inspect = DebugViewPopup.NavigationButton(DebugViewCatalog.DisplayName(view),
                        () => DebugViewSelector.Select(camera, view));
                    inspect.SetEnabled(false);
                    inspect.AddToClassList("feature-inspect");
                    Add(inspect);
                }
            }
        }

        internal DebugFrameFeatures(Camera target, CameraDebugState state)
        {
            m_State = state;
            style.flexGrow = 1;
            var controls = new Toolbar();
            foreach (string filter in new[] { "All", "Recorded", "Off", "Blocked" })
            {
                var toggle = new ToolbarButton(() =>
                {
                    m_Filter = filter;
                    Refresh();
                }) { text = filter };
                controls.Add(toggle);
                m_Filters.Add(toggle);
            }
            controls.Add(new VisualElement { style = { flexGrow = 1 } });
            m_Search = new ToolbarSearchField { tooltip = "Filter features" };
            m_Search.RegisterValueChangedCallback(_ => Refresh());
            controls.Add(m_Search);
            Add(controls);

            var scroll = new ScrollView(ScrollViewMode.Vertical);
            Add(scroll);
            var header = new VisualElement();
            header.AddToClassList("debug-row");
            foreach (string name in new[] { "Name", "Status", "Reason", "Inspect" })
            {
                Label label = DebugViewPopup.Heading(name);
                label.AddToClassList("feature-" + name.ToLowerInvariant());
                header.Add(label);
            }
            scroll.Add(header);
            foreach (EFrameFeature feature in Enum.GetValues(typeof(EFrameFeature)))
            {
                var row = new FeatureRow(target, feature);
                scroll.Add(row);
                m_Rows.Add(row);
            }
            scroll.Add(m_Empty);
        }

        private static EDebugView ViewFor(EFrameFeature feature) => feature switch
        {
            EFrameFeature.GBuffer => EDebugView.Albedo,
            EFrameFeature.Motion => EDebugView.MotionMagnitude,
            EFrameFeature.GTAO or EFrameFeature.RTAO => EDebugView.AO,
            EFrameFeature.ContactShadow => EDebugView.ContactShadows,
            EFrameFeature.SSR => EDebugView.SSR,
            EFrameFeature.SSGI => EDebugView.SSGI,
            EFrameFeature.LocalLightList => EDebugView.LightComplexity,
            EFrameFeature.ShadowMoments => EDebugView.ShadowMoments,
            EFrameFeature.LightCookies => EDebugView.LightCookieAtlas,
            EFrameFeature.ReflectionProbes => EDebugView.ReflectionProbeAtlas,
            EFrameFeature.SubsurfaceScattering => EDebugView.SubsurfaceProfile,
            EFrameFeature.TemporalReconstruction => EDebugView.TAAConfidence,
            EFrameFeature.PostProcess => EDebugView.PreTonemapLuma,
            _ => EDebugView.None
        };

        internal void Refresh()
        {
            FrameFeatureSet features = m_State.rendering.lastFeatures;
            if (features == null)
                return;

            foreach (Button toggle in m_Filters)
                toggle.EnableInClassList("debug-selected", m_Filter == toggle.text);
            bool any = false;
            string query = m_Search.value ?? string.Empty;
            foreach (FeatureRow row in m_Rows)
            {
                EFrameFeature feature = row.feature;
                bool produced = features.IsProduced(feature);
                bool blocked = features.IsRequested(feature) && !features.IsSupported(feature);
                string status = produced ? "Recorded" : blocked ? "Blocked" : "Off";
                string unavailable = row.inspect == null ? null : m_State.UnavailableReason(row.view);
                string reason = blocked ? features.GetUnsupportedReason(feature) : unavailable;
                if (!produced && !blocked)
                {
                    if (feature == EFrameFeature.RTAO)
                        reason = m_State.lighting.rtaoBlockReason;
                    if (feature == EFrameFeature.GTAO && features.IsProduced(EFrameFeature.RTAO))
                        reason = "RTAO supplies occlusion";
                    reason ??= features.IsRequested(feature) ? "No producer recorded" : "Not requested";
                }

                if (row.inspect != null)
                {
                    bool alternateAO = !produced && (feature == EFrameFeature.GTAO || feature == EFrameFeature.RTAO);
                    row.inspect.SetEnabled(!alternateAO && unavailable == null);
                    row.inspect.tooltip = reason;
                }
                bool shown = (m_Filter == "All" || status == m_Filter) &&
                    (row.nameLabel.text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     (reason != null && reason.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0));
                any |= shown;
                row.style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
                row.status.text = status;
                row.status.EnableInClassList("debug-live", produced);
                row.status.EnableInClassList("debug-warning", blocked);
                row.reason.text = reason ?? "—";
                row.reason.tooltip = reason;
            }
            m_Empty.style.display = any ? DisplayStyle.None : DisplayStyle.Flex;
        }
    }
}
