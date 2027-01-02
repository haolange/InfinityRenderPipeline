using System;
using System.Collections.Generic;
using UnityEditor.UIElements;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace InfinityTech.Rendering.Editor
{
    // Unity owns the widgets and validation. Only bound rows read the displayed values.
    internal sealed class DebugStatistics : VisualElement
    {
        private readonly DebugUI.IContainer m_Source;
        private readonly ToolbarSearchField m_Search;
        private readonly ListView m_Table;
        private readonly List<DebugUI.Widget> m_Rows = new();
        private readonly List<DebugUI.Widget> m_Visible = new();
        private readonly HashSet<StatisticRow> m_Bound = new();

        internal DebugStatistics(DebugUI.IContainer source)
        {
            m_Source = source;
            style.flexGrow = 1;
            var controls = new Toolbar();
            controls.Add(new VisualElement { style = { flexGrow = 1 } });
            m_Search = new ToolbarSearchField { tooltip = "Filter by name" };
            m_Search.RegisterValueChangedCallback(_ => Refresh());
            controls.Add(m_Search);
            Add(controls);
            m_Table = new ListView
            {
                selectionType = SelectionType.None,
                virtualizationMethod = CollectionVirtualizationMethod.DynamicHeight,
                makeItem = () => new StatisticRow(),
                bindItem = (element, index) =>
                {
                    var row = (StatisticRow)element;
                    row.Bind(m_Rows[index]);
                    m_Bound.Add(row);
                },
                unbindItem = (element, _) => m_Bound.Remove((StatisticRow)element),
                itemsSource = m_Rows,
                style = { flexGrow = 1 }
            };
            Add(m_Table);
        }

        internal void Refresh()
        {
            m_Visible.Clear();
            Filter(m_Source, m_Search.value ?? string.Empty);
            if (!SameRows())
            {
                m_Rows.Clear();
                m_Rows.AddRange(m_Visible);
                m_Table.RefreshItems();
            }
            foreach (StatisticRow row in m_Bound)
                row.Refresh();
        }

        private void Filter(DebugUI.IContainer source, string query)
        {
            for (int index = 0; index < source.children.Count; ++index)
            {
                DebugUI.Widget widget = source.children[index];
                if (widget.isHidden)
                    continue;
                if (widget is DebugUI.IContainer nested)
                    Filter(nested, query);
                else if (widget.displayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    m_Visible.Add(widget);
            }
        }

        private bool SameRows()
        {
            if (m_Rows.Count != m_Visible.Count)
                return false;
            for (int index = 0; index < m_Rows.Count; ++index)
            {
                if (m_Rows[index] != m_Visible[index])
                    return false;
            }
            return true;
        }

        private sealed class StatisticRow : VisualElement
        {
            private readonly Label m_Name = new();
            private readonly Label m_Value = new();
            private readonly VisualElement m_Control = new();
            private DebugUI.Widget m_Widget;
            private Action m_Read;

            internal StatisticRow()
            {
                AddToClassList("debug-row");
                m_Name.AddToClassList("stat-name");
                m_Control.AddToClassList("stat-value");
                Add(m_Name);
                Add(m_Control);
            }

            internal void Bind(DebugUI.Widget widget)
            {
                if (m_Widget != widget)
                {
                    m_Widget = widget;
                    m_Control.Clear();
                    m_Name.text = widget.displayName;
                    tooltip = widget.tooltip;
                    m_Read = CreateField(widget);
                }
                Refresh();
            }

            internal void Refresh() => m_Read();

            private Action CreateField(DebugUI.Widget widget)
            {
                switch (widget)
                {
                    case DebugUI.Value value:
                        m_Control.Add(m_Value);
                        return () => m_Value.text = value.GetValue()?.ToString() ?? "—";
                    case DebugUI.BoolField flag:
                        var toggle = new Toggle();
                        toggle.RegisterValueChangedCallback(evt =>
                        {
                            flag.SetValue(evt.newValue);
                            DebugViewSelector.RequestFrame();
                        });
                        m_Control.Add(toggle);
                        return () => toggle.SetValueWithoutNotify(flag.GetValue());
                    case DebugUI.IntField number:
                        var field = new IntegerField { isDelayed = true };
                        field.RegisterValueChangedCallback(evt =>
                        {
                            number.SetValue(evt.newValue);
                            field.SetValueWithoutNotify(number.GetValue());
                            DebugViewSelector.RequestFrame();
                        });
                        m_Control.Add(field);
                        return () =>
                        {
                            if (!(field.panel?.focusController.focusedElement is VisualElement focus) || !field.Contains(focus))
                                field.SetValueWithoutNotify(number.GetValue());
                        };
                    case DebugUI.EnumField choice:
                        var choices = new List<string>(choice.enumNames.Length);
                        foreach (var name in choice.enumNames)
                            choices.Add(name.text);
                        var dropdown = new DropdownField(choices, 0);
                        dropdown.RegisterValueChangedCallback(evt =>
                        {
                            choice.SetValue(choice.enumValues[choices.IndexOf(evt.newValue)]);
                            DebugViewSelector.RequestFrame();
                        });
                        m_Control.Add(dropdown);
                        return () => dropdown.SetValueWithoutNotify(choices[Array.IndexOf(choice.enumValues, choice.GetValue())]);
                    default:
                        throw new NotSupportedException($"Unsupported Infinity debugger widget {widget.displayName}.");
                }
            }
        }
    }
}
