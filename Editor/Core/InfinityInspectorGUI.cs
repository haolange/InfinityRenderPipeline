using System;
using UnityEditor;
using UnityEngine;

namespace InfinityTech.Rendering.Editor
{
    public static class InfinityInspectorGUI
    {
        private const float MinCascadeSplitGap = 0.01f;

        private static readonly Color[] s_CascadeColors =
        {
            new Color(0.24f, 0.56f, 0.90f, 0.85f),
            new Color(0.26f, 0.72f, 0.52f, 0.85f),
            new Color(0.88f, 0.66f, 0.24f, 0.85f),
            new Color(0.82f, 0.36f, 0.36f, 0.85f)
        };

        private static readonly int s_CascadeSplitControlHash = "InfinityCascadeSplitBar".GetHashCode();
        private static int s_ActiveCascadeHandle = -1;
        private static GUIStyle s_CenteredWhiteMiniLabel;

        private static GUIStyle CenteredWhiteMiniLabel
        {
            get
            {
                if (s_CenteredWhiteMiniLabel == null)
                {
                    s_CenteredWhiteMiniLabel = new GUIStyle(EditorStyles.whiteMiniLabel)
                    {
                        alignment = TextAnchor.MiddleCenter
                    };
                }
                return s_CenteredWhiteMiniLabel;
            }
        }

        public static bool BeginFoldout(string key, string title, bool defaultOpen = true)
        {
            bool open = SessionState.GetBool(key, defaultOpen);
            EditorGUILayout.BeginVertical();
            bool next = EditorGUILayout.Foldout(open, title, true, EditorStyles.foldoutHeader);
            if (next != open)
            {
                SessionState.SetBool(key, next);
            }

            return next;
        }

        public static void EndFoldout()
        {
            EditorGUILayout.EndVertical();
        }

        public static void DrawSectionSubheader(string title)
        {
            EditorGUILayout.Space(6.0f);
            Rect labelRect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            EditorGUI.LabelField(labelRect, title, EditorStyles.miniBoldLabel);
            Rect lineRect = EditorGUILayout.GetControlRect(false, 1.0f);
            EditorGUI.DrawRect(lineRect, new Color(0.5f, 0.5f, 0.5f, 0.25f));
            EditorGUILayout.Space(2.0f);
        }

        public static void DrawPowerOfTwoResolutionPopup(SerializedProperty property, GUIContent label, int[] values, GUIContent[] optionLabels)
        {
            if (!property.hasMultipleDifferentValues && Array.IndexOf(values, property.intValue) < 0)
            {
                EditorGUILayout.PropertyField(property, label);
                return;
            }

            Rect rect = EditorGUILayout.GetControlRect(true);
            EditorGUI.BeginProperty(rect, label, property);
            bool previousMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = property.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            int nextValue = EditorGUI.IntPopup(rect, label, property.intValue, optionLabels, values);
            if (EditorGUI.EndChangeCheck())
            {
                property.intValue = nextValue;
            }
            EditorGUI.showMixedValue = previousMixed;
            EditorGUI.EndProperty();
        }

        public static void DrawFloatFieldWithUnit(SerializedProperty property, GUIContent label, string unit, float minValue = float.NegativeInfinity)
        {
            Rect rect = EditorGUILayout.GetControlRect(true);
            EditorGUI.BeginProperty(rect, label, property);
            bool previousMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = property.hasMultipleDifferentValues;

            Rect fieldRect = EditorGUI.PrefixLabel(rect, label);
            const float unitWidth = 22.0f;
            const float spacing = 4.0f;
            if (fieldRect.width > unitWidth + spacing + 16.0f)
            {
                Rect numberRect = new Rect(fieldRect.x, fieldRect.y, fieldRect.width - unitWidth - spacing, fieldRect.height);
                Rect unitRect = new Rect(numberRect.xMax + spacing, fieldRect.y, unitWidth, fieldRect.height);
                EditorGUI.BeginChangeCheck();
                float next = EditorGUI.FloatField(numberRect, property.floatValue);
                if (EditorGUI.EndChangeCheck())
                {
                    property.floatValue = float.IsNegativeInfinity(minValue) ? next : Mathf.Max(minValue, next);
                }
                EditorGUI.LabelField(unitRect, unit, EditorStyles.miniLabel);
            }
            else
            {
                EditorGUI.PropertyField(fieldRect, property, GUIContent.none);
            }

            EditorGUI.showMixedValue = previousMixed;
            EditorGUI.EndProperty();
        }

        public static void DrawPercentSlider(SerializedProperty property, GUIContent label, float minFraction, float maxFraction)
        {
            Rect rect = EditorGUILayout.GetControlRect(true);
            EditorGUI.BeginProperty(rect, label, property);
            bool previousMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = property.hasMultipleDifferentValues;

            Rect fieldRect = EditorGUI.PrefixLabel(rect, label);
            const float unitWidth = 18.0f;
            const float spacing = 4.0f;
            Rect sliderRect = fieldRect.width > unitWidth + spacing + 24.0f
                ? new Rect(fieldRect.x, fieldRect.y, fieldRect.width - unitWidth - spacing, fieldRect.height)
                : fieldRect;

            EditorGUI.BeginChangeCheck();
            float percent = EditorGUI.Slider(sliderRect, property.floatValue * 100.0f, minFraction * 100.0f, maxFraction * 100.0f);
            if (EditorGUI.EndChangeCheck())
            {
                property.floatValue = Mathf.Clamp(Mathf.Round(percent * 10.0f) * 0.001f, minFraction, maxFraction);
            }

            if (sliderRect.width < fieldRect.width)
            {
                Rect unitRect = new Rect(sliderRect.xMax + spacing, fieldRect.y, unitWidth, fieldRect.height);
                EditorGUI.LabelField(unitRect, "%", EditorStyles.miniLabel);
            }

            EditorGUI.showMixedValue = previousMixed;
            EditorGUI.EndProperty();
        }

        public static void DrawMemoryReadout(string label, double mib, string detail = null)
        {
            Rect rect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight);
            Rect indented = EditorGUI.IndentedRect(rect);
            string text = string.IsNullOrEmpty(detail)
                ? $"{label}: ~{mib:0.0} MiB"
                : $"{label}: ~{mib:0.0} MiB ({detail})";
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUI.LabelField(indented, text, EditorStyles.miniLabel);
            }
        }

        public static void DrawCascadeSplitBar(SerializedProperty ratiosProperty, int cascadeCount, float shadowDistance, Vector3 defaultRatios)
        {
            cascadeCount = Mathf.Clamp(cascadeCount, 1, 4);
            float safeDistance = Mathf.Max(0.0f, shadowDistance);
            Vector3 ratios = ratiosProperty.vector3Value;
            bool mixed = ratiosProperty.hasMultipleDifferentValues;
            bool valid = AreCascadeSplitsValid(ratios);

            Rect barRect = EditorGUI.IndentedRect(EditorGUILayout.GetControlRect(false, 28.0f));
            EditorGUI.DrawRect(barRect, new Color(0.12f, 0.12f, 0.12f, 0.9f));
            Rect innerRect = new Rect(barRect.x + 1.0f, barRect.y + 1.0f, Mathf.Max(1.0f, barRect.width - 2.0f), Mathf.Max(1.0f, barRect.height - 2.0f));

            if (mixed || (!valid && cascadeCount > 1))
            {
                EditorGUI.DrawRect(innerRect, new Color(0.35f, 0.22f, 0.22f, 0.65f));
                EditorGUI.LabelField(innerRect, mixed ? "Multiple Cascade Split Values" : "Invalid Cascade Splits", EditorStyles.centeredGreyMiniLabel);
            }
            else if (cascadeCount == 1)
            {
                EditorGUI.DrawRect(innerRect, s_CascadeColors[0]);
                EditorGUI.LabelField(innerRect, $"C0  100% ({safeDistance:0.#} m)", EditorStyles.whiteMiniLabel);
            }
            else
            {
                int handleCount = cascadeCount - 1;
                float prev = 0.0f;
                for (int c = 0; c < cascadeCount; ++c)
                {
                    float end = c < handleCount ? ratios[c] : 1.0f;
                    float segStart = innerRect.x + prev * innerRect.width;
                    float segWidth = Mathf.Max(1.0f, (end - prev) * innerRect.width);
                    var segRect = new Rect(segStart, innerRect.y, segWidth, innerRect.height);
                    EditorGUI.DrawRect(segRect, s_CascadeColors[c]);
                    if (segWidth >= 34.0f)
                    {
                        float pct = (end - prev) * 100.0f;
                        string segLabel = segWidth >= 78.0f
                            ? $"C{c} {pct:0.#}%"
                            : $"C{c}";
                        EditorGUI.LabelField(segRect, segLabel, CenteredWhiteMiniLabel);
                    }
                    prev = end;
                }

                int controlId = GUIUtility.GetControlID(s_CascadeSplitControlHash, FocusType.Passive, innerRect);
                Event evt = Event.current;
                for (int h = 0; h < handleCount; ++h)
                {
                    float x = innerRect.x + ratios[h] * innerRect.width;
                    var hitRect = new Rect(x - 4.0f, innerRect.y, 8.0f, innerRect.height);
                    EditorGUI.DrawRect(new Rect(x - 1.0f, innerRect.y, 2.0f, innerRect.height), Color.white);
                    EditorGUIUtility.AddCursorRect(hitRect, MouseCursor.ResizeHorizontal);

                    if (evt.type == EventType.MouseDown && evt.button == 0 && hitRect.Contains(evt.mousePosition))
                    {
                        GUIUtility.hotControl = controlId;
                        s_ActiveCascadeHandle = h;
                        evt.Use();
                    }
                }

                if (evt.type == EventType.MouseDrag && GUIUtility.hotControl == controlId && s_ActiveCascadeHandle >= 0 && s_ActiveCascadeHandle < handleCount)
                {
                    float normalizedX = (evt.mousePosition.x - innerRect.x) / Mathf.Max(1.0f, innerRect.width);
                    SetCascadeSplitRatio(ref ratios, s_ActiveCascadeHandle, cascadeCount, Mathf.Round(normalizedX * 1000.0f) * 0.001f);
                    ratiosProperty.vector3Value = ratios;
                    GUI.changed = true;
                    evt.Use();
                }
                else if (evt.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
                {
                    GUIUtility.hotControl = 0;
                    s_ActiveCascadeHandle = -1;
                    evt.Use();
                }
            }

            if (!mixed && valid && cascadeCount > 1)
            {
                Rect readoutRect = EditorGUI.IndentedRect(EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight));
                string summary = string.Empty;
                float prevFrac = 0.0f;
                int activeSplits = cascadeCount - 1;
                for (int c = 0; c < cascadeCount; ++c)
                {
                    float endFrac = c < activeSplits ? ratios[c] : 1.0f;
                    if (c > 0)
                    {
                        summary += "   ";
                    }
                    summary += $"C{c}: {prevFrac * safeDistance:0.#}–{endFrac * safeDistance:0.#} m ({(endFrac - prevFrac) * 100.0f:0.#}%)";
                    prevFrac = endFrac;
                }
                EditorGUI.LabelField(readoutRect, summary, EditorStyles.miniLabel);

                ++EditorGUI.indentLevel;
                for (int i = 0; i < activeSplits; ++i)
                {
                    EditorGUI.BeginChangeCheck();
                    float edited = EditorGUILayout.DelayedFloatField($"Split {i} (Ratio)", ratios[i]);
                    if (EditorGUI.EndChangeCheck())
                    {
                        SetCascadeSplitRatio(ref ratios, i, cascadeCount, edited);
                        ratiosProperty.vector3Value = ratios;
                    }
                }
                --EditorGUI.indentLevel;
            }

            if (!mixed && !valid)
            {
                EditorGUILayout.HelpBox("Cascade splits must be strictly increasing inside (0, 1). Rendering fails until this is fixed.", MessageType.Error);
                if (GUILayout.Button("Reset Default Splits"))
                {
                    ratiosProperty.vector3Value = defaultRatios;
                }
            }
        }

        public static bool AreCascadeSplitsValid(Vector3 ratios)
        {
            return ratios.x > 0.0f && ratios.y > ratios.x && ratios.z > ratios.y && ratios.z < 1.0f;
        }

        private static void SetCascadeSplitRatio(ref Vector3 ratios, int index, int cascadeCount, float rawValue)
        {
            float min = index == 0 ? MinCascadeSplitGap : ratios[index - 1] + MinCascadeSplitGap;
            float max = 1.0f - (3 - index) * MinCascadeSplitGap;
            if (index + 1 < cascadeCount - 1)
            {
                max = Mathf.Min(max, ratios[index + 1] - MinCascadeSplitGap);
            }
            ratios[index] = Mathf.Clamp(rawValue, min, max);

            // Preserve unused trailing components in strictly increasing order inside (0, 1)
            // so changing Cascade Count or runtime ValidateCascadeRatios never sees invalid ratios.
            for (int j = index + 1; j < 3; ++j)
            {
                float floor = ratios[j - 1] + MinCascadeSplitGap;
                float ceiling = 1.0f - (3 - j) * MinCascadeSplitGap;
                if (ratios[j] < floor || ratios[j] > ceiling)
                {
                    ratios[j] = Mathf.Clamp(floor, floor, ceiling);
                }
            }
        }
    }
}
