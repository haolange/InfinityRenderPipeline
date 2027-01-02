using InfinityTech.Rendering.Editor;
using InfinityTech.Rendering.LightPipeline;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace InfinityTech.Rendering.Pipeline.Editor
{
    internal sealed class InfinityCascadeSplits : VisualElement
    {
        private readonly SerializedProperty m_Distance;
        private readonly SerializedProperty m_Count;
        private readonly SerializedProperty m_Ratios;
        private readonly SerializedProperty m_Blend;
        private readonly VisualElement m_Track = new VisualElement { name = "cascade-track" };
        private readonly VisualElement[] m_Handles = new VisualElement[3];
        private readonly Label[] m_Zones = new Label[4];
        private readonly VisualElement[] m_Rows = new VisualElement[4];
        private readonly FloatField[] m_Ends = new FloatField[4];
        private readonly Label[] m_Spans = new Label[4];
        private readonly Label[] m_Overlaps = new Label[4];
        private readonly HelpBox m_Message = new HelpBox("", HelpBoxMessageType.Info);
        private readonly ToolbarToggle m_Metric = new ToolbarToggle { text = "Meters" };
        private readonly ToolbarToggle m_Percent = new ToolbarToggle { text = "Percent" };
        private readonly Slider m_BlendSlider = new Slider("Blend Width (%)", 0f, 50f) { showInputField = true };
        private int m_DragGroup = -1;
        private int m_DragPointer;
        private float m_Scale;
        private Vector3 m_DisplayedRatios;
        private float m_DisplayedBlend;
        private int m_VisibleCount;

        internal InfinityCascadeSplits(SerializedObject owner)
        {
            m_Distance = owner.FindProperty("shadowDistance");
            m_Count = owner.FindProperty("cascadeCount");
            m_Ratios = owner.FindProperty("cascadeSplitRatios");
            m_Blend = owner.FindProperty("cascadeBlendWidth");
            Add(new PropertyField(m_Distance, "Shadow Distance (m)") { tooltip = "Zero disables real-time shadows." });
            Add(new PropertyField(m_Count, "Cascade Count"));
            m_BlendSlider.AddToClassList(BaseField<float>.alignedFieldUssClassName);
            m_BlendSlider.RegisterValueChangedCallback(change =>
            {
                m_Blend.floatValue = Mathf.Clamp(change.newValue, 0f, 50f) * .01f;
                owner.ApplyModifiedProperties();
                Refresh();
            });
            Add(m_BlendSlider);
            var toolbar = new Toolbar();
            toolbar.Add(new Label("Cascade Splits") { style = { flexGrow = 1, unityTextAlign = TextAnchor.MiddleLeft } });
            toolbar.Add(m_Metric);
            toolbar.Add(m_Percent);
            toolbar.Add(new ToolbarButton(() => SetRatios(ShadowAllocator.DefaultCascadeRatios))
                { text = "Reset", tooltip = "Restore default split positions" });
            Add(toolbar);
            Add(m_Message);
            m_Metric.SetValueWithoutNotify(true);
            m_Metric.RegisterValueChangedCallback(change => SetUnit(change.newValue));
            m_Percent.RegisterValueChangedCallback(change => SetUnit(!change.newValue));
            m_Track.style.height = 44;
            m_Track.style.marginTop = 4;
            m_Track.style.marginBottom = 4;
            m_Track.style.marginLeft = m_Track.style.marginRight = 7;
            m_Track.generateVisualContent += DrawTrack;
            Add(m_Track);
            var header = Row();
            header.Add(Column("Zone", 16));
            header.Add(Column("Split end", 30));
            header.Add(Column("Span", 27));
            header.Add(Column("Overlap", 27));
            Add(header);
            header.name = "cascade-columns";
            for (int index = 0; index < 4; ++index)
            {
                int split = index;
                var zone = new Label("C" + index) { pickingMode = PickingMode.Ignore };
                zone.AddToClassList("irp-split-zone");
                zone.RegisterCallback<GeometryChangedEvent>(evt =>
                    zone.style.visibility = evt.newRect.width < 30 ? Visibility.Hidden : Visibility.Visible);
                m_Track.Add(zone);
                m_Zones[index] = zone;
                var row = Row();
                var label = Column("C" + index, 16);
                label.style.borderLeftColor = InfinityInspectorGUI.s_CascadeColors[index];
                label.style.borderLeftWidth = 4;
                label.style.paddingLeft = 4;
                row.Add(label);
                var field = new FloatField { name = "split-end-" + index, isDelayed = true, formatString = "0.###" };
                field.style.width = Length.Percent(30);
                field.style.marginLeft = field.style.marginRight = 0;
                field.RegisterValueChangedCallback(change => Edit(split, change.newValue / m_Scale));
                m_Ends[index] = field;
                row.Add(field);
                row.Add(m_Spans[index] = Column("", 27));
                row.Add(m_Overlaps[index] = Column("", 27));
                m_Rows[index] = row;
                Add(row);
            }
            for (int index = 0; index < m_Handles.Length; ++index) AddHandle(index);
            this.TrackSerializedObjectValue(owner, _ => Refresh());
            Refresh();
        }

        private static VisualElement Row() => new VisualElement
        {
            style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, minHeight = 21 }
        };

        private static Label Column(string text, int percent) => new Label(text)
        {
            style = { width = Length.Percent(percent), marginLeft = 0, marginRight = 0, unityTextAlign = TextAnchor.MiddleCenter }
        };

        private void AddHandle(int index)
        {
            var handle = new VisualElement { name = "split-handle-" + index, focusable = true, tabIndex = 0 };
            handle.AddToClassList("irp-split-handle");
            handle.Add(new Label("▼") { pickingMode = PickingMode.Ignore });
            handle.Add(new Label("▲") { pickingMode = PickingMode.Ignore });
            m_Track.Add(handle);
            m_Handles[index] = handle;
            handle.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0 || m_DragGroup >= 0) return;
                handle.Focus();
                m_DragPointer = evt.pointerId;
                handle.CapturePointer(evt.pointerId);
                Undo.IncrementCurrentGroup();
                m_DragGroup = Undo.GetCurrentGroup();
                evt.StopPropagation();
            });
            handle.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (!handle.HasPointerCapture(evt.pointerId) || m_Track.layout.width <= 0) return;
                Edit(index, m_Track.WorldToLocal(evt.position).x / m_Track.layout.width);
                evt.StopPropagation();
            });
            handle.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (handle.HasPointerCapture(evt.pointerId)) handle.ReleasePointer(evt.pointerId);
            });
            handle.RegisterCallback<PointerCaptureOutEvent>(_ => FinishDrag());
            handle.RegisterCallback<FocusOutEvent>(_ =>
            {
                if (m_DragGroup >= 0 && handle.HasPointerCapture(m_DragPointer))
                    handle.ReleasePointer(m_DragPointer);
            });
            handle.RegisterCallback<DetachFromPanelEvent>(_ => FinishDrag());
            handle.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode != KeyCode.LeftArrow && evt.keyCode != KeyCode.RightArrow) return;
                float delta = evt.shiftKey ? .01f : .001f;
                Edit(index, m_Ratios.vector3Value[index] + (evt.keyCode == KeyCode.LeftArrow ? -delta : delta));
                evt.StopPropagation();
            });
        }

        private void FinishDrag()
        {
            if (m_DragGroup < 0) return;
            Undo.SetCurrentGroupName("Adjust cascade splits");
            Undo.CollapseUndoOperations(m_DragGroup);
            m_DragGroup = -1;
        }

        internal void SetUnit(bool metric)
        {
            m_Metric.SetValueWithoutNotify(metric);
            m_Percent.SetValueWithoutNotify(!metric);
            Refresh();
        }

        private void Edit(int index, float value)
        {
            if (index >= m_VisibleCount - 1) return;
            Vector3 ratios = m_Ratios.vector3Value;
            InfinityInspectorGUI.SetCascadeSplitRatio(ref ratios, index, m_VisibleCount, value);
            SetRatios(ratios);
        }

        private void SetRatios(Vector3 ratios)
        {
            m_Ratios.vector3Value = ratios;
            m_Ratios.serializedObject.ApplyModifiedProperties();
            Refresh();
        }

        private void Refresh()
        {
            bool mixed = m_Count.hasMultipleDifferentValues || m_Ratios.hasMultipleDifferentValues ||
                         m_Distance.hasMultipleDifferentValues || m_Blend.hasMultipleDifferentValues;
            Vector3 ratios = m_Ratios.vector3Value;
            bool valid = InfinityInspectorGUI.AreCascadeSplitsValid(ratios);
            m_DisplayedRatios = ratios;
            m_DisplayedBlend = m_Blend.floatValue;
            bool off = m_Distance.floatValue <= 0;
            int count = Mathf.Clamp(m_Count.intValue, 1, ShadowAllocator.CascadeCount);
            bool single = count == 1;
            m_BlendSlider.SetValueWithoutNotify(m_Blend.floatValue * 100f);
            m_BlendSlider.showMixedValue = m_Blend.hasMultipleDifferentValues;
            m_BlendSlider.SetEnabled(mixed || !(off || single));
            m_Message.messageType = mixed || valid ? HelpBoxMessageType.Info : HelpBoxMessageType.Error;
            m_Message.text = mixed ? "Distances, counts, splits or blends differ. Select one asset to edit its layout."
                : !valid ? "Invalid cascade boundaries. Reset the splits before rendering."
                : off ? "Real-time shadows are disabled." : single ? "A single cascade covers the full distance." : "";
            m_VisibleCount = mixed || !valid || off || single ? 0 : count;
            DisplayStyle display = m_VisibleCount == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            m_Message.style.display = m_VisibleCount == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            m_Track.style.display = display;
            this.Q("cascade-columns").style.display = display;
            m_Scale = m_Metric.value ? m_Distance.floatValue : 100f;
            string unit = m_Metric.value ? " m" : "%";
            for (int index = 0; index < 4; ++index)
            {
                bool hasHandle = index + 1 < m_VisibleCount;
                if (index < 3) m_Handles[index].style.display = hasHandle ? DisplayStyle.Flex : DisplayStyle.None;
                m_Zones[index].style.display = m_Rows[index].style.display = index < m_VisibleCount ? DisplayStyle.Flex : DisplayStyle.None;
                if (index >= m_VisibleCount) continue;
                float start = index == 0 ? 0f : ratios[index - 1];
                float end = hasHandle ? ratios[index] : 1f;
                m_Zones[index].style.left = Length.Percent(start * 100f);
                m_Zones[index].style.width = Length.Percent((end - start) * 100f);
                m_Ends[index].SetEnabled(hasHandle);
                m_Ends[index].SetValueWithoutNotify(end * m_Scale);
                m_Spans[index].text = ((end - start) * m_Scale).ToString("0.##") + unit;
                m_Overlaps[index].text = hasHandle ? (end * m_Blend.floatValue * m_Scale).ToString("0.##") + unit : "—";
                if (!hasHandle) continue;
                m_Handles[index].style.left = Length.Percent(end * 100f);
                m_Handles[index].tooltip = $"Split {index + 1}   {end * m_Scale:0.###}{unit}  •  Drag or use arrow keys";
            }
            m_Track.MarkDirtyRepaint();
        }

        private void DrawTrack(MeshGenerationContext context)
        {
            if (m_VisibleCount == 0) return;
            Painter2D painter = context.painter2D;
            float width = m_Track.contentRect.width;
            float start = 0;
            for (int index = 0; index < m_VisibleCount; ++index)
            {
                bool last = index == m_VisibleCount - 1;
                float end = last ? width : m_DisplayedRatios[index] * width;
                painter.fillColor = InfinityInspectorGUI.s_CascadeColors[index];
                painter.BeginPath();
                painter.MoveTo(new Vector2(start, 8));
                painter.LineTo(new Vector2(end, 8));
                painter.LineTo(new Vector2(end, 36));
                painter.LineTo(new Vector2(start, 36));
                painter.ClosePath();
                painter.Fill();
                float overlap = last ? end : Mathf.Max(start, end * (1f - m_DisplayedBlend));
                painter.strokeColor = new Color(0f, 0f, 0f, .48f);
                painter.lineWidth = 1.5f;
                for (float x = overlap; x < end; x += 5f)
                {
                    painter.BeginPath();
                    painter.MoveTo(new Vector2(x, 36));
                    painter.LineTo(new Vector2(Mathf.Min(end, x + 9), 36 - Mathf.Min(1f, (end - x) / 9f) * 28));
                    painter.Stroke();
                }
                painter.BeginPath();
                painter.MoveTo(new Vector2(end, 8));
                painter.LineTo(new Vector2(end, 36));
                painter.Stroke();
                start = end;
            }
        }
    }
}
