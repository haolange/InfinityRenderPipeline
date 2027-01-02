using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.Editor
{
    // Inspector rows for FrameSettings (RP Asset defaults) and FrameSettingsOverride (camera overrides). Both edit
    // the serialized masks directly so multi-object editing and Undo work.
    internal static class InfinityFrameSettingsGUI
    {
        private static readonly GUIContent[] s_Labels =
        {
            new GUIContent("Decals", "DBuffer decals."),
            new GUIContent("Ambient Occlusion", "GTAO (when its Volume is active)."),
            new GUIContent("Ray-Traced AO", "RTAO; when off, GTAO owns ambient occlusion."),
            new GUIContent("Contact Shadows", "Screen-space traced shadows of the sun and local lights."),
            new GUIContent("Screen Space Reflection"),
            new GUIContent("Screen Space GI"),
            new GUIContent("Volumetric Fog"),
            new GUIContent("Volumetric Clouds"),
            new GUIContent("Reflection Probes", "Off: only the sky reflects."),
            new GUIContent("Light Cookies", "Cookies and IES profiles."),
            new GUIContent("Analytic Shadow"),
            new GUIContent("Half Resolution Transparency", "Allow T0 and T2 materials to render at half resolution."),
        };

        private static GUIContent Label(EFrameSetting setting) => (int)setting < s_Labels.Length ? s_Labels[(int)setting] : new GUIContent(setting.ToString());

        internal static VisualElement CreateSettings(SerializedProperty frameSettings)
        {
            SerializedProperty disabled = frameSettings.FindPropertyRelative("m_Disabled");
            var root = new VisualElement();
            foreach (EFrameSetting setting in FrameSettingsUtility.All)
            {
                GUIContent label = Label(setting);
                uint bit = 1u << (int)setting;
                var toggle = new Toggle(label.text) { tooltip = label.tooltip, name = setting.ToString() };
                toggle.AddToClassList(BaseField<bool>.alignedFieldUssClassName);
                toggle.RegisterValueChangedCallback(change => SetBit(disabled, bit, change.newValue));
                root.Add(toggle);
            }
            void Refresh(SerializedProperty mask)
            {
                uint differing = 0;
                if (mask.hasMultipleDifferentValues)
                {
                    foreach (Object asset in mask.serializedObject.targetObjects)
                    {
                        using var current = new SerializedObject(asset);
                        differing |= current.FindProperty(mask.propertyPath).uintValue ^ mask.uintValue;
                    }
                }
                int index = 0;
                foreach (EFrameSetting setting in FrameSettingsUtility.All)
                {
                    var toggle = (Toggle)root[index++];
                    uint bit = 1u << (int)setting;
                    toggle.SetValueWithoutNotify((mask.uintValue & bit) == 0);
                    toggle.showMixedValue = (differing & bit) != 0;
                }
            }
            root.TrackPropertyValue(disabled, Refresh);
            Refresh(disabled);
            return root;
        }

        internal static void SetBit(SerializedProperty mask, uint bit, bool enabled)
        {
            // A mask assignment to the combined property would overwrite the other assets' unrelated bits.
            foreach (Object asset in mask.serializedObject.targetObjects)
            {
                using var current = new SerializedObject(asset);
                SerializedProperty value = current.FindProperty(mask.propertyPath);
                value.uintValue = enabled ? value.uintValue & ~bit : value.uintValue | bit;
                current.ApplyModifiedProperties();
            }
            mask.serializedObject.SetIsDifferentCacheDirty();
            mask.serializedObject.Update();
        }

        // One row per setting: an override check box, then the value (editable only when overridden).
        public static void DrawOverrides(SerializedProperty frameSettingsOverride, FrameSettings baseline)
        {
            SerializedProperty overridden = frameSettingsOverride.FindPropertyRelative("m_Overridden");
            SerializedProperty disabled = frameSettingsOverride.FindPropertyRelative("m_Values").FindPropertyRelative("m_Disabled");
            foreach (EFrameSetting setting in FrameSettingsUtility.All)
            {
                uint bit = 1u << (int)setting;
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.showMixedValue = overridden.hasMultipleDifferentValues;
                    EditorGUI.BeginChangeCheck();
                    bool isOverridden = EditorGUILayout.Toggle((overridden.uintValue & bit) != 0, GUILayout.Width(16));
                    if (EditorGUI.EndChangeCheck())
                    {
                        overridden.uintValue = isOverridden ? overridden.uintValue | bit : overridden.uintValue & ~bit;
                        // A new override starts from the value the camera already had.
                        if (isOverridden)
                            disabled.uintValue = baseline.IsEnabled(setting) ? disabled.uintValue & ~bit : disabled.uintValue | bit;
                    }
                    EditorGUI.showMixedValue = disabled.hasMultipleDifferentValues;
                    using (new EditorGUI.DisabledScope(!isOverridden))
                    {
                        bool value = isOverridden ? (disabled.uintValue & bit) == 0 : baseline.IsEnabled(setting);
                        EditorGUI.BeginChangeCheck();
                        value = EditorGUILayout.Toggle(Label(setting), value);
                        if (EditorGUI.EndChangeCheck() && isOverridden)
                            disabled.uintValue = value ? disabled.uintValue & ~bit : disabled.uintValue | bit;
                    }
                    EditorGUI.showMixedValue = false;
                }
            }
        }
    }
}
