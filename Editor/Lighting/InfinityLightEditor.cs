using System.Collections.Generic;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Rendering;
using InfinityTech.Rendering.Pipeline;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Component.Editor
{
    // Light inspector of InfinityRP: Emitter -> Distribution -> Emission layout over InfinityAdditionalLightData, the
    // light's authority, with photometric LightIntensityUtility conversions. The native Light keeps only its baking mode,
    // indirect multiplier and culling mask. A Light without the component is not rendered and offers to add it.
    [CanEditMultipleObjects]
    [CustomEditor(typeof(Light))]
    [SupportedOnRenderPipeline(typeof(InfinityRenderPipelineAsset))]
    public sealed class InfinityLightEditor : UnityEditor.Editor
    {
        private const string FoldoutPrefix = "InfinityRP.Light.Foldout.";
        private static readonly GUIContent s_UseTemperatureLabel = new GUIContent("Use Temperature", "Tint the light by its color temperature.");
        private static readonly GUIContent s_CastShadowsLabel = new GUIContent("Cast Shadows", "Enable realtime and baked shadows for this light.");
        private static readonly GUIContent s_OuterAngleLabel = new GUIContent("Outer Angle", "Outer cone angle in degrees.");
        private static readonly GUIContent s_InnerAngleLabel = new GUIContent("Inner Angle", "Inner cone falloff start angle in degrees.");
        private static readonly GUIContent s_LuxAtDistanceLabel = new GUIContent("Lux At Distance", "Reference distance in meters for local Lux intensity display.");
        private static readonly GUIContent s_SourceLengthDisabledLabel = new GUIContent("Source Length", "Only Omnidirectional Round lights support Source Length.");
        private static readonly Vector2 s_UnitDragRange = new Vector2(0f, 1f);
        private static readonly Vector2 s_SunAngleDragRange = new Vector2(0f, 15f);
        private static readonly Vector2 s_BarnDoorAngleDragRange = new Vector2(0f, 90f);
        private static readonly Vector3[] s_ConeHandleAxes = { Vector3.right, Vector3.left, Vector3.up, Vector3.down };

        private Light[] m_Lights;
        private InfinityAdditionalLightData[] m_LightData;
        private SerializedObject m_SerializedLightData;
        private InfinityAdditionalLightDataEditor.Properties m_Properties;
        private readonly List<LightUnit> m_CommonUnits = new List<LightUnit>(4);
        private readonly BoxBoundsHandle m_RectHandle = new BoxBoundsHandle { axes = PrimitiveBoundsHandle.Axes.X | PrimitiveBoundsHandle.Axes.Y };
        private readonly BoxBoundsHandle m_BoxBeamHandle = new BoxBoundsHandle { axes = PrimitiveBoundsHandle.Axes.X | PrimitiveBoundsHandle.Axes.Y };

        private void OnEnable()
        {
            m_Lights = new Light[targets.Length];
            m_LightData = new InfinityAdditionalLightData[targets.Length];
            for (int i = 0; i < targets.Length; ++i)
                m_Lights[i] = (Light)targets[i];
            Undo.undoRedoPerformed += Repaint;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= Repaint;
            m_SerializedLightData?.Dispose();
        }

        // Binds the component of every selected Light; false when any Light has none.
        private bool RefreshBindings()
        {
            bool changed = false;
            bool allPresent = true;
            for (int i = 0; i < m_Lights.Length; ++i)
            {
                m_Lights[i].TryGetComponent(out InfinityAdditionalLightData data);
                changed |= m_LightData[i] != data;
                m_LightData[i] = data;
                allPresent &= data;
            }
            if (!allPresent)
            {
                m_SerializedLightData?.Dispose();
                m_SerializedLightData = null;
                m_Properties = null;
                return false;
            }
            if (changed || m_SerializedLightData == null)
            {
                m_SerializedLightData?.Dispose();
                m_SerializedLightData = new SerializedObject(m_LightData);
                m_Properties = new InfinityAdditionalLightDataEditor.Properties(m_SerializedLightData);
            }
            m_SerializedLightData.Update();
            return true;
        }

        public override void OnInspectorGUI()
        {
            InfinityLightEditorTransactions.SyncDragState();
            serializedObject.Update();
            if (!RefreshBindings())
            {
                EditorGUILayout.HelpBox("InfinityRP renders only lights with Infinity Light Data: this light is not rendered in raster, ray tracing or global illumination.", MessageType.Warning);
                if (GUILayout.Button("Add Infinity Light Data"))
                {
                    InfinityLightEditorTransactions.AddLightData(m_Lights);
                    GUIUtility.ExitGUI();
                }
                return;
            }

            foreach (InfinityAdditionalLightData data in m_LightData)
            {
                if (!data.enabled)
                {
                    EditorGUILayout.HelpBox("A disabled Infinity Light Data is not rendered. Baking can still use its shape.", MessageType.Warning);
                    break;
                }
            }

            SerializedProperty shape = m_Properties.shape;
            SerializedProperty kindProperty = shape.FindPropertyRelative("kind");
            SerializedProperty emitterProperty = shape.FindPropertyRelative("emitter");
            SerializedProperty distributionProperty = shape.FindPropertyRelative("distribution");
            bool mixedKind = kindProperty.hasMultipleDifferentValues;
            var kind = (ELightKind)kindProperty.enumValueIndex;
            bool mixedEmitter = !mixedKind && kind == ELightKind.Local && emitterProperty.hasMultipleDifferentValues;
            var emitter = (ELocalLightEmitter)emitterProperty.enumValueIndex;
            bool mixedDistribution = !mixedKind && kind == ELightKind.Local && distributionProperty.hasMultipleDifferentValues;
            var distribution = (ELocalLightDistribution)distributionProperty.enumValueIndex;

            bool allLocal = true;
            bool allAngledSpots = true;
            bool allCones = true;
            float commonOuterAngle = 179f;
            bool anyCubeCookie = false;
            bool anyPlanarCookie = false;
            bool allPlanarEmitterCookie = true;
            bool all2DIesSupported = true;
            bool allShadowed = true;
            bool anyShadowed = false;
            bool allDistanceLimited = true;
            bool allEnabled = true;
            bool allRealtimeMode = true;
            bool anyBakeDisabled = false;
            bool anyLocalLux = false;
            string bakeDisabledReason = null;
            string pcssZeroSizeMessage = null;
            EResolvedLightShape commonResolved = default;
            bool mixedResolved = false;

            m_CommonUnits.Clear();
            IReadOnlyList<LightUnit> firstUnits = LightIntensityUtility.GetSupportedUnits(m_LightData[0].shape);
            for (int u = 0; u < firstUnits.Count; ++u)
                m_CommonUnits.Add(firstUnits[u]);

            for (int i = 0; i < m_Lights.Length; ++i)
            {
                InfinityAdditionalLightData data = m_LightData[i];
                LightSourceShape source = data.shape;
                LightCapabilities capabilities = LightShapeUtility.GetCapabilities(source);
                allLocal &= source.kind == ELightKind.Local;
                allAngledSpots &= capabilities.hasSpotAngle;
                allCones &= capabilities.hasInnerSpotAngle;
                if (capabilities.hasInnerSpotAngle)
                    commonOuterAngle = Mathf.Min(commonOuterAngle, data.spotAngle);
                anyCubeCookie |= capabilities.supportsCubeCookie;
                anyPlanarCookie |= !capabilities.supportsCubeCookie;
                allPlanarEmitterCookie &= capabilities.isPlanar;
                all2DIesSupported &= capabilities.supports2DIes;
                allShadowed &= data.castShadows;
                anyShadowed |= data.castShadows;
                allDistanceLimited &= data.maxDrawDistance > 0f;
                allEnabled &= data.enabled;
                allRealtimeMode &= m_Lights[i].lightmapBakeType == LightmapBakeType.Realtime;
                if (!capabilities.baking)
                {
                    anyBakeDisabled = true;
                    bakeDisabledReason ??= capabilities.bakeDisabledReason;
                }

                bool validCombination = LightShapeUtility.IsValidCombination(source.kind, source.emitter, source.distribution);
                EResolvedLightShape resolved = validCombination ? LightShapeUtility.Resolve(source) : EResolvedLightShape.Point;
                if (i == 0)
                    commonResolved = resolved;
                else if (commonResolved != resolved)
                    mixedResolved = true;

                if (data.castShadows && data.shadowFilter == EShadowFilter.PCSS && !LightShapeUtility.HasPCSSSize(source))
                    pcssZeroSizeMessage ??= ZeroSizePCSSMessage(resolved);

                LightUnit displayUnit = LightIntensityUtility.ResolveDisplayUnit(data, source);
                if (source.kind == ELightKind.Local && resolved != EResolvedLightShape.SpotBox && displayUnit == LightUnit.Lux)
                    anyLocalLux = true;

                for (int u = m_CommonUnits.Count - 1; u >= 0; --u)
                {
                    if (!LightIntensityUtility.IsUnitSupported(source, m_CommonUnits[u]))
                        m_CommonUnits.RemoveAt(u);
                }
            }

            if (InfinityLightInspectorGUI.Section(FoldoutPrefix + "Emitter", "Emitter"))
                DrawEmitterSection(shape, kindProperty, mixedKind, kind, mixedEmitter, emitter, mixedDistribution, commonResolved, mixedResolved);

            if (allLocal || mixedKind)
            {
                if (InfinityLightInspectorGUI.Section(FoldoutPrefix + "Distribution", "Distribution"))
                    DrawDistributionSection(shape, mixedKind, kind, mixedEmitter, mixedDistribution, emitter, distribution, allLocal, allAngledSpots, allCones, commonOuterAngle);
            }

            if (InfinityLightInspectorGUI.Section(FoldoutPrefix + "Emission", "Emission"))
                DrawEmission(anyLocalLux);

            if (InfinityLightInspectorGUI.Section(FoldoutPrefix + "Baking", "Baking"))
                DrawBaking(anyBakeDisabled, allRealtimeMode, bakeDisabledReason);

            bool mixedCookieDimensions = anyCubeCookie && anyPlanarCookie;
            if (InfinityLightInspectorGUI.Section(FoldoutPrefix + "Cookie", "Cookie & IES"))
                DrawCookies(!mixedKind && kind == ELightKind.Directional, allPlanarEmitterCookie, anyCubeCookie, mixedCookieDimensions, allLocal, all2DIesSupported);

            if (InfinityLightInspectorGUI.Section(FoldoutPrefix + "Shadows", "Shadows"))
                DrawShadows(allLocal, allShadowed, anyShadowed, allEnabled, pcssZeroSizeMessage);

            if (InfinityLightInspectorGUI.Section(FoldoutPrefix + "Volumetric", "Volumetric"))
                DrawVolumetric();

            if (InfinityLightInspectorGUI.Section(FoldoutPrefix + "Layers", allLocal ? "Layers & Distance" : "Layers"))
            {
                // The culling mask is the native Light's own fact.
                EditorGUILayout.PropertyField(GetProperty(serializedObject, "m_CullingMask"), new GUIContent("Culling Mask"));
                serializedObject.ApplyModifiedProperties();
                Edit(m_Properties.lightLayer, "Light Layers");
                if (allLocal)
                    Edit(m_Properties.maxDrawDistance, "Maximum Distance", clampMinimum: 0f);
                if (allLocal && allDistanceLimited)
                    Edit(m_Properties.maxDrawDistanceFade, "Distance Fade", clampMinimum: 0f);
            }
        }

        private void DrawEmitterSection(
            SerializedProperty shape,
            SerializedProperty kindProperty,
            bool mixedKind,
            ELightKind kind,
            bool mixedEmitter,
            ELocalLightEmitter emitter,
            bool mixedDistribution,
            EResolvedLightShape commonResolved,
            bool mixedResolved)
        {
            Edit(kindProperty, "Kind", isShape: true);
            if (mixedKind)
            {
                EditorGUILayout.HelpBox("Select lights with the same kind to edit emitter properties.", MessageType.Info);
                return;
            }

            LightCapabilities commonCapabilities = LightShapeUtility.GetCapabilities(m_LightData[0].shape);
            if (kind == ELightKind.Directional)
            {
                if (commonCapabilities.hasSunAngle)
                    Edit(shape.FindPropertyRelative("sourceAngle"), "Sun Diameter", isShape: true, dragRange: s_SunAngleDragRange, clampMinimum: 0f, clampMaximum: 90f);
                return;
            }

            DrawEmitterPopup(mixedEmitter, emitter);
            if (!mixedEmitter && !mixedResolved)
                EditorGUILayout.LabelField("Resolved Shape", FormatResolvedShape(commonResolved), EditorStyles.miniLabel);

            if (mixedEmitter || mixedDistribution)
            {
                EditorGUILayout.HelpBox("Select lights with the same emitter and distribution to edit dimensions.", MessageType.Info);
                return;
            }

            if (!commonCapabilities.validCombination)
            {
                EditorGUILayout.HelpBox(commonCapabilities.bakeDisabledReason, MessageType.Warning);
                return;
            }

            if (commonCapabilities.hasSourceRadius)
                Edit(shape.FindPropertyRelative("sourceRadius"), "Source Radius", isShape: true, clampMinimum: 0f);
            if (emitter == ELocalLightEmitter.Round)
            {
                if (commonCapabilities.hasSourceLength)
                {
                    Edit(shape.FindPropertyRelative("sourceLength"), "Source Length", isShape: true, clampMinimum: 0f);
                }
                else
                {
                    using (new EditorGUI.DisabledScope(true))
                        EditorGUILayout.FloatField(s_SourceLengthDisabledLabel, 0f);
                }
            }
            if (commonCapabilities.hasRectSize)
            {
                Edit(shape.FindPropertyRelative("sourceWidth"), "Source Width", isShape: true, clampMinimum: 0f);
                Edit(shape.FindPropertyRelative("sourceHeight"), "Source Height", isShape: true, clampMinimum: 0f);
            }
            if (commonCapabilities.hasBarnDoors)
            {
                Edit(shape.FindPropertyRelative("barnDoorAngle"), "Barn Door Angle", isShape: true, dragRange: s_BarnDoorAngleDragRange, clampMinimum: 0f, clampMaximum: 90f);
                Edit(shape.FindPropertyRelative("barnDoorLength"), "Barn Door Length", isShape: true, clampMinimum: 0f);
            }

            foreach (InfinityAdditionalLightData data in m_LightData)
            {
                if (!LightShapeUtility.IsValid(data.shape))
                {
                    EditorGUILayout.HelpBox("The light shape has no valid emitting area.", MessageType.Warning);
                    break;
                }
            }
        }

        private void DrawDistributionSection(
            SerializedProperty shape,
            bool mixedKind,
            ELightKind kind,
            bool mixedEmitter,
            bool mixedDistribution,
            ELocalLightEmitter emitter,
            ELocalLightDistribution distribution,
            bool allLocal,
            bool allAngledSpots,
            bool allCones,
            float commonOuterAngle)
        {
            if (mixedKind || kind != ELightKind.Local)
            {
                EditorGUILayout.HelpBox("Select Local lights to edit distribution settings.", MessageType.Info);
                return;
            }

            DrawDistributionPopup(mixedEmitter, mixedDistribution, emitter, distribution);
            if (!mixedEmitter && emitter == ELocalLightEmitter.Rectangle)
                EditorGUILayout.HelpBox("Rectangle emitters only support Hemisphere distribution.", MessageType.Info);

            if (allLocal)
                Edit(m_Properties.range, "Range", clampMinimum: 0.01f);

            if (allAngledSpots)
            {
                SerializedProperty spotAngleProperty = m_Properties.spotAngle;
                InfinityLightInspectorGUI.FloatSliderValue(
                    s_OuterAngleLabel,
                    spotAngleProperty.floatValue,
                    spotAngleProperty.hasMultipleDifferentValues,
                    new Vector2(1f, 179f),
                    new Vector2(1f, 179f),
                    out float nextOuter,
                    out bool outerChanged);
                if (outerChanged)
                {
                    InfinityLightEditorTransactions.ApplySpotAngles(m_Lights, m_LightData, nextOuter, null, mergeDrag: true);
                    m_SerializedLightData.Update();
                    commonOuterAngle = nextOuter;
                }
            }

            if (allCones)
            {
                SerializedProperty innerAngleProperty = m_Properties.innerSpotAngle;
                InfinityLightInspectorGUI.FloatSliderValue(
                    s_InnerAngleLabel,
                    innerAngleProperty.floatValue,
                    innerAngleProperty.hasMultipleDifferentValues,
                    new Vector2(0f, commonOuterAngle),
                    new Vector2(0f, commonOuterAngle),
                    out float nextInner,
                    out bool innerChanged);
                if (innerChanged)
                {
                    InfinityLightEditorTransactions.ApplySpotAngles(m_Lights, m_LightData, null, nextInner, mergeDrag: true);
                    m_SerializedLightData.Update();
                }
            }

            if (!mixedEmitter && !mixedDistribution)
            {
                LightCapabilities commonCapabilities = LightShapeUtility.GetCapabilities(m_LightData[0].shape);
                if (commonCapabilities.hasPyramidAspect)
                    Edit(shape.FindPropertyRelative("pyramidAspect"), "Aspect Ratio", isShape: true, clampMinimum: 0.01f);
                if (commonCapabilities.hasBoxSize)
                {
                    SerializedProperty boxSize = shape.FindPropertyRelative("boxSize");
                    Edit(boxSize.FindPropertyRelative("x"), "Beam Width", isShape: true, clampMinimum: 0.001f);
                    Edit(boxSize.FindPropertyRelative("y"), "Beam Height", isShape: true, clampMinimum: 0.001f);
                }
            }
        }

        private void DrawEmission(bool anyLocalLux)
        {
            SerializedProperty useTemperature = m_Properties.useColorTemperature;
            bool temperatureEnabled = !useTemperature.hasMultipleDifferentValues && useTemperature.boolValue;

            InfinityAdditionalLightData first = m_LightData[0];
            LightUnit firstUnit = LightIntensityUtility.ResolveDisplayUnit(first, first.shape);
            bool mixedUnit = false;
            float firstDisplayIntensity = LightIntensityUtility.ToDisplayIntensity(first, first.shape, firstUnit);
            bool mixedIntensity = false;
            for (int i = 1; i < m_LightData.Length; ++i)
            {
                InfinityAdditionalLightData data = m_LightData[i];
                LightUnit candidateUnit = LightIntensityUtility.ResolveDisplayUnit(data, data.shape);
                if (candidateUnit != firstUnit)
                    mixedUnit = true;
                float candidateDisplay = LightIntensityUtility.ToDisplayIntensity(data, data.shape, candidateUnit);
                if (Mathf.Abs(candidateDisplay - firstDisplayIntensity) > 1e-4f * Mathf.Max(1f, Mathf.Abs(firstDisplayIntensity)))
                    mixedIntensity = true;
            }

            InfinityLightInspectorGUI.ColorAndIntensity(
                m_Properties.color,
                firstDisplayIntensity,
                mixedIntensity,
                firstUnit,
                mixedUnit,
                m_CommonUnits,
                temperatureEnabled,
                out float nextIntensity,
                out bool intensityChanged,
                out LightUnit nextUnit,
                out bool unitChanged);
            InfinityLightEditorTransactions.ApplyProperty(m_Lights, m_LightData, m_SerializedLightData, mergeDrag: true);

            if (unitChanged)
            {
                InfinityLightEditorTransactions.ApplyDisplayUnit(m_Lights, m_LightData, nextUnit);
                m_SerializedLightData.Update();
            }
            if (intensityChanged)
            {
                InfinityLightEditorTransactions.ApplyDisplayIntensity(m_Lights, m_LightData, nextIntensity, mixedUnit ? null : firstUnit, mergeDrag: true);
                m_SerializedLightData.Update();
            }

            if (anyLocalLux)
            {
                using var luxChange = new EditorGUI.ChangeCheckScope();
                EditorGUILayout.PropertyField(m_Properties.luxAtDistance, s_LuxAtDistanceLabel);
                if (luxChange.changed)
                {
                    m_Properties.luxAtDistance.floatValue = Mathf.Max(0.01f, m_Properties.luxAtDistance.floatValue);
                    InfinityLightEditorTransactions.ApplyProperty(m_Lights, m_LightData, m_SerializedLightData);
                }
            }

            Edit(m_Properties.intensityEditMode, "Intensity Edit Mode");

            Edit(useTemperature, s_UseTemperatureLabel.text);
            if (temperatureEnabled || useTemperature.hasMultipleDifferentValues)
            {
                using (new EditorGUI.DisabledScope(!temperatureEnabled))
                using (var change = new EditorGUI.ChangeCheckScope())
                {
                    InfinityLightInspectorGUI.Temperature(m_Properties.colorTemperature);
                    if (change.changed)
                        InfinityLightEditorTransactions.ApplyProperty(m_Lights, m_LightData, m_SerializedLightData, mergeDrag: true);
                }
            }
            // The indirect multiplier stays on the native Light: the lightmapper reads it there, and the GI relight reads
            // it through the world light record.
            InfinityLightInspectorGUI.FloatSlider(GetProperty(serializedObject, "m_BounceIntensity"), new GUIContent("Indirect Multiplier"), new Vector2(0f, 16f));
            serializedObject.ApplyModifiedProperties();

            Edit(m_Properties.diffuse, "Diffuse Weight", dragRange: s_UnitDragRange);
            Edit(m_Properties.specular, "Specular Weight", dragRange: s_UnitDragRange);
        }

        private void DrawEmitterPopup(bool mixedEmitter, ELocalLightEmitter emitter)
        {
            using var change = new EditorGUI.ChangeCheckScope();
            EditorGUI.showMixedValue = mixedEmitter;
            var next = (ELocalLightEmitter)EditorGUILayout.EnumPopup("Emitter", emitter);
            EditorGUI.showMixedValue = false;
            if (!change.changed)
                return;

            InfinityLightEditorTransactions.ApplyShapes(m_Lights, m_LightData, (LightSourceShape s) =>
            {
                var normalized = LightShapeUtility.NormalizeCombination(next, s.distribution, keepEmitter: true);
                s.kind = ELightKind.Local;
                s.emitter = normalized.emitter;
                s.distribution = normalized.distribution;
                return s;
            });
            GUIUtility.ExitGUI();
        }

        private void DrawDistributionPopup(bool mixedEmitter, bool mixedDistribution, ELocalLightEmitter emitter, ELocalLightDistribution distribution)
        {
            Rect row = EditorGUILayout.GetControlRect();
            Rect field = EditorGUI.PrefixLabel(row, new GUIContent("Distribution"));
            string buttonText = mixedDistribution ? "—" : ObjectNames.NicifyVariableName(distribution.ToString());
            if (!EditorGUI.DropdownButton(field, new GUIContent(buttonText), FocusType.Keyboard))
                return;

            // The menu callback runs after this inspector pass: it captures the selection as it is now.
            Light[] selectedLights = (Light[])m_Lights.Clone();
            InfinityAdditionalLightData[] selectedData = (InfinityAdditionalLightData[])m_LightData.Clone();
            var menu = new GenericMenu();
            foreach (ELocalLightDistribution candidate in (ELocalLightDistribution[])System.Enum.GetValues(typeof(ELocalLightDistribution)))
            {
                string label = ObjectNames.NicifyVariableName(candidate.ToString());
                bool allowed = mixedEmitter || LightShapeUtility.IsValidCombination(ELightKind.Local, emitter, candidate);
                if (allowed)
                {
                    bool on = !mixedDistribution && distribution == candidate;
                    menu.AddItem(new GUIContent(label), on, () => InfinityLightEditorTransactions.ApplyShapes(selectedLights, selectedData, (LightSourceShape s) =>
                    {
                        var normalized = LightShapeUtility.NormalizeCombination(s.emitter, candidate, keepEmitter: false);
                        s.kind = ELightKind.Local;
                        s.emitter = normalized.emitter;
                        s.distribution = normalized.distribution;
                        return s;
                    }));
                }
                else
                {
                    string reason = emitter == ELocalLightEmitter.Rectangle
                        ? $"{label} (Rectangle supports Hemisphere only)"
                        : $"{label} (Unsupported for {emitter})";
                    menu.AddDisabledItem(new GUIContent(reason));
                }
            }
            menu.ShowAsContext();
        }

        private static string FormatResolvedShape(EResolvedLightShape resolved) => resolved switch
        {
            EResolvedLightShape.SpotCone => "Cone",
            EResolvedLightShape.SpotPyramid => "Pyramid",
            EResolvedLightShape.SpotBox => "Parallel Box",
            EResolvedLightShape.DiskCone => "Disk + Cone (Realtime Only)",
            EResolvedLightShape.Line => "Line (Realtime Only)",
            EResolvedLightShape.Tube => "Tube (Realtime Only)",
            _ => resolved.ToString()
        };

        private void DrawBaking(bool anyBakeDisabled, bool allRealtimeMode, string bakeDisabledReason)
        {
            using (new EditorGUI.DisabledScope(anyBakeDisabled && allRealtimeMode))
            using (var change = new EditorGUI.ChangeCheckScope())
            {
                SerializedProperty lightmapping = GetProperty(serializedObject, "m_Lightmapping");
                EditorGUILayout.PropertyField(lightmapping, new GUIContent("Mode"));
                if (change.changed)
                {
                    var mode = (LightmapBakeType)lightmapping.intValue;
                    serializedObject.Update();
                    if (!anyBakeDisabled || mode == LightmapBakeType.Realtime)
                    {
                        InfinityLightEditorTransactions.ApplyBakeMode(m_Lights, m_LightData, mode);
                        GUIUtility.ExitGUI();
                    }
                }
            }
            DrawMixedLightNotes();
            if (anyBakeDisabled)
            {
                EditorGUILayout.HelpBox(bakeDisabledReason, MessageType.Info);
                if (!allRealtimeMode && GUILayout.Button("Switch to Realtime"))
                {
                    InfinityLightEditorTransactions.ApplyBakeMode(m_Lights, m_LightData, LightmapBakeType.Realtime);
                    GUIUtility.ExitGUI();
                }
            }
        }

        // Only the first two visible Mixed directional lights keep baked visibility (sideband G and B); local lights never
        // read a shadowmask.
        private void DrawMixedLightNotes()
        {
            bool mixedLocal = false;
            bool mixedDirectional = false;
            for (int i = 0; i < m_Lights.Length; ++i)
            {
                if (m_Lights[i].lightmapBakeType != LightmapBakeType.Mixed)
                    continue;
                if (m_LightData[i].shape.kind == ELightKind.Directional)
                    mixedDirectional = true;
                else
                    mixedLocal = true;
            }
            if (mixedLocal)
                EditorGUILayout.HelpBox("Local lights do not read the shadowmask. A Mixed local light bakes indirect lighting and keeps its realtime shadow inside the shadow distance only.", MessageType.Info);
            if (mixedDirectional && CountMixedDirectionalLights() > LightContext.MixedLightSlotCount)
                EditorGUILayout.HelpBox("More than two Mixed directional lights are enabled in the open scenes. Only the first two visible ones keep their baked visibility; the others keep their realtime shadow only.", MessageType.Warning);
        }

        private static int CountMixedDirectionalLights()
        {
            int count = 0;
            foreach (InfinityAdditionalLightData data in Object.FindObjectsByType<InfinityAdditionalLightData>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                Light light = data.attachedLight;
                if (data.isActiveAndEnabled && light != null && light.enabled && data.shape.kind == ELightKind.Directional
                    && light.lightmapBakeType == LightmapBakeType.Mixed)
                {
                    count++;
                }
            }
            return count;
        }

        private void DrawCookies(bool isDirectional, bool isPlanarEmitter, bool anyCubeCookie, bool mixedCookieDimensions, bool allLocal, bool supportsPlanarIES)
        {
            SerializedProperty cookie = m_Properties.cookie;
            bool directionalCookie = isDirectional
                && !cookie.hasMultipleDifferentValues && cookie.objectReferenceValue is Texture directionalTexture
                && directionalTexture.dimension == TextureDimension.Tex2D;
            using (new EditorGUI.DisabledScope(mixedCookieDimensions))
                Edit(cookie, "Cookie");
            if (directionalCookie)
                Edit(m_Properties.cookieSize, "Cookie Size");
            if (mixedCookieDimensions)
                EditorGUILayout.HelpBox("Edit point-light Cubemap cookies separately from 2D cookies.", MessageType.Info);
            else
                DrawCookieWarnings(cookie, anyCubeCookie, isPlanarEmitter);
            if (!allLocal)
                return;

            SerializedProperty ies = m_Properties.iesProfile;
            Edit(ies, "IES Profile");
            if (!ies.hasMultipleDifferentValues && ies.objectReferenceValue is Texture iesTexture
                && iesTexture.dimension == TextureDimension.Tex2D && !supportsPlanarIES)
            {
                EditorGUILayout.HelpBox("A 2D IES profile applies to Cone, Pyramid, and Disk + Cone lights only. Use a Cube IES texture for other local lights.", MessageType.Warning);
            }
        }

        private void DrawShadows(bool allLocal, bool allShadowed, bool anyShadowed, bool allEnabled, string pcssZeroSizeMessage)
        {
            Rect shadowToggleRow = EditorGUILayout.GetControlRect();
            using (new EditorGUI.PropertyScope(shadowToggleRow, s_CastShadowsLabel, m_Properties.castShadows))
            {
                bool previousMixed = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = anyShadowed && !allShadowed;
                using var change = new EditorGUI.ChangeCheckScope();
                bool castShadows = EditorGUI.Toggle(shadowToggleRow, s_CastShadowsLabel, allShadowed);
                EditorGUI.showMixedValue = previousMixed;
                if (change.changed)
                {
                    m_Properties.castShadows.boolValue = castShadows;
                    InfinityLightEditorTransactions.ApplyProperty(m_Lights, m_LightData, m_SerializedLightData);
                }
            }
            using (new EditorGUI.DisabledScope(!allShadowed))
            {
                Edit(m_Properties.shadowStrength, "Strength", dragRange: new Vector2(0f, 1f), clampMinimum: 0f, clampMaximum: 1f);
                Edit(m_Properties.shadowNearPlane, "Near Plane", dragRange: new Vector2(0.1f, 10f), clampMinimum: 0.1f, clampMaximum: 10f);
                Edit(m_Properties.shadowBias, "Depth Bias", dragRange: new Vector2(0f, 2f), clampMinimum: 0f, clampMaximum: 2f);
                Edit(m_Properties.shadowNormalBias, "Normal Bias", dragRange: new Vector2(0f, 3f), clampMinimum: 0f, clampMaximum: 3f);
                Edit(m_Properties.shadowLayer, "Caster Layers");
                Edit(m_Properties.shadowFilter, "Filter");
                if (pcssZeroSizeMessage != null)
                    EditorGUILayout.HelpBox(pcssZeroSizeMessage, MessageType.Info);
                if (allLocal)
                {
                    Edit(m_Properties.shadowDistance, "Shadow Distance", clampMinimum: 0f);
                    SerializedProperty updateMode = m_Properties.shadowUpdateMode;
                    Edit(updateMode, "Update Mode");
                    if (!updateMode.hasMultipleDifferentValues && updateMode.enumValueIndex != (int)EShadowUpdateMode.EveryFrame)
                    {
                        if (updateMode.enumValueIndex == (int)EShadowUpdateMode.OnDemand)
                        {
                            using var disabled = new EditorGUI.DisabledScope(!allEnabled);
                            if (GUILayout.Button("Request Shadow Map Rendering"))
                            {
                                foreach (InfinityAdditionalLightData data in m_LightData)
                                    data.RequestShadowMapRendering();
                                SceneView.RepaintAll();
                            }
                        }
                        EditorGUILayout.HelpBox("Cached shadows keep the casters from the last render.", MessageType.Info);
                    }
                }
            }
            Edit(m_Properties.enableContactShadow, "Contact Shadows");
        }

        private void DrawVolumetric()
        {
            SerializedProperty enabled = m_Properties.enableVolumetric;
            Edit(enabled, "Enabled");
            using var disabled = new EditorGUI.DisabledScope(enabled.hasMultipleDifferentValues || !enabled.boolValue);
            Edit(m_Properties.volumetricIntensity, "Intensity", dragRange: new Vector2(0f, 32f), clampMinimum: 0f);
            Edit(m_Properties.volumetricOcclusion, "Shadow Weight", dragRange: s_UnitDragRange);
        }

        private static void DrawCookieWarnings(SerializedProperty cookie, bool usesCube, bool isEmitterTexture)
        {
            if (cookie.hasMultipleDifferentValues || !(cookie.objectReferenceValue is Texture texture))
                return;
            TextureDimension dimension = usesCube ? TextureDimension.Cube : TextureDimension.Tex2D;
            if (texture.dimension != dimension)
            {
                string message = usesCube
                    ? "Point lights use Cubemap cookies. This texture is ignored."
                    : "This light requires a 2D cookie. The assigned texture is ignored.";
                EditorGUILayout.HelpBox(message, MessageType.Warning);
            }
            else if (isEmitterTexture)
                EditorGUILayout.HelpBox("The cookie is used as the emitter texture.", MessageType.Info);
        }

        private static string ZeroSizePCSSMessage(EResolvedLightShape resolved) => resolved switch
        {
            EResolvedLightShape.SpotBox => "Parallel Box lights emit a collimated beam with no emitter radius; PCSS falls back to PCF.",
            EResolvedLightShape.Directional => "Sun Diameter is 0°; PCSS falls back to PCF until Sun Diameter is above 0.",
            EResolvedLightShape.Point => "Source Radius and Source Length are 0; PCSS falls back to PCF until Source Radius or Source Length is above 0.",
            _ => "Source Radius is 0; PCSS falls back to PCF until Source Radius is above 0.",
        };

        // ------------------------------------------------------------------------------------------------------------
        // Scene view handles (in the light's local frame; forward = +Z, right = +X)

        private void OnSceneGUI()
        {
            InfinityLightEditorTransactions.SyncDragState();
            var light = (Light)target;
            if (light == null || !light.TryGetComponent(out InfinityAdditionalLightData data))
                return;
            LightSourceShape shape = data.shape;
            float range = data.range;
            float spotAngle = data.spotAngle;
            Color color = data.color;
            color.a = 1;
            Matrix4x4 frame = Matrix4x4.TRS(light.transform.position, light.transform.rotation, Vector3.one);
            using (new Handles.DrawingScope(color, frame))
            {
                EditorGUI.BeginChangeCheck();
                EResolvedLightShape resolved = LightShapeUtility.IsValidCombination(shape.kind, shape.emitter, shape.distribution)
                    ? LightShapeUtility.Resolve(shape)
                    : EResolvedLightShape.Point;
                switch (resolved)
                {
                    case EResolvedLightShape.Directional:
                        Handles.ArrowHandleCap(0, Vector3.zero, Quaternion.identity, HandleUtility.GetHandleSize(Vector3.zero), EventType.Repaint);
                        break;
                    case EResolvedLightShape.Point:
                    case EResolvedLightShape.Sphere:
                    case EResolvedLightShape.Line:
                    case EResolvedLightShape.Tube:
                        range = Handles.RadiusHandle(Quaternion.identity, Vector3.zero, range);
                        shape.sourceRadius = SourceRadiusHandle(shape.sourceRadius);
                        if (shape.sourceLength > 0)
                        {
                            Vector3 end = new Vector3(shape.sourceLength * 0.5f, 0, 0);
                            Handles.DrawLine(-end, end);
                            if (shape.sourceRadius > 0)
                            {
                                Handles.DrawWireDisc(-end, Vector3.right, shape.sourceRadius);
                                Handles.DrawWireDisc(end, Vector3.right, shape.sourceRadius);
                                Handles.DrawLine(-end + Vector3.up * shape.sourceRadius, end + Vector3.up * shape.sourceRadius);
                                Handles.DrawLine(-end - Vector3.up * shape.sourceRadius, end - Vector3.up * shape.sourceRadius);
                                Handles.DrawLine(-end + Vector3.forward * shape.sourceRadius, end + Vector3.forward * shape.sourceRadius);
                                Handles.DrawLine(-end - Vector3.forward * shape.sourceRadius, end - Vector3.forward * shape.sourceRadius);
                            }
                            Vector3 moved = Handles.Slider(end, Vector3.right, HandleUtility.GetHandleSize(end) * 0.05f, Handles.DotHandleCap, 0);
                            shape.sourceLength = Mathf.Max(0, moved.x * 2);
                        }
                        break;
                    case EResolvedLightShape.SpotBox:
                        m_BoxBeamHandle.center = Vector3.zero;
                        m_BoxBeamHandle.size = new Vector3(shape.boxSize.x, shape.boxSize.y, 0);
                        m_BoxBeamHandle.SetColor(color);
                        m_BoxBeamHandle.DrawHandle();
                        shape.boxSize = new Vector2(Mathf.Max(0.01f, m_BoxBeamHandle.size.x), Mathf.Max(0.01f, m_BoxBeamHandle.size.y));
                        range = RangeHandle(range);
                        Handles.DrawWireCube(new Vector3(0, 0, range * 0.5f), new Vector3(shape.boxSize.x, shape.boxSize.y, range));
                        break;
                    case EResolvedLightShape.SpotCone:
                        range = RangeHandle(range);
                        spotAngle = ConeHandle(range, spotAngle, 0f);
                        shape.sourceRadius = SourceRadiusHandle(shape.sourceRadius);
                        break;
                    case EResolvedLightShape.SpotPyramid:
                        range = RangeHandle(range);
                        PyramidHandle(range, ref spotAngle, ref shape.pyramidAspect);
                        shape.sourceRadius = SourceRadiusHandle(shape.sourceRadius);
                        break;
                    case EResolvedLightShape.Rect:
                        m_RectHandle.center = Vector3.zero;
                        m_RectHandle.size = new Vector3(shape.sourceWidth, shape.sourceHeight, 0);
                        m_RectHandle.SetColor(color);
                        m_RectHandle.DrawHandle();
                        shape.sourceWidth = Mathf.Max(0, m_RectHandle.size.x);
                        shape.sourceHeight = Mathf.Max(0, m_RectHandle.size.y);
                        if (shape.barnDoorLength > 0)
                            DrawBarnDoors(shape.sourceWidth * 0.5f, shape.sourceHeight * 0.5f, shape.barnDoorAngle, shape.barnDoorLength);
                        Handles.DrawLine(Vector3.zero, Vector3.forward * Mathf.Min(range, HandleUtility.GetHandleSize(Vector3.zero)));
                        range = RangeHandle(range);
                        break;
                    case EResolvedLightShape.Disk:
                    case EResolvedLightShape.DiskCone:
                        Handles.DrawWireDisc(Vector3.zero, Vector3.forward, shape.sourceRadius);
                        Vector3 radiusPoint = new Vector3(shape.sourceRadius, 0, 0);
                        Vector3 movedRadius = Handles.Slider(radiusPoint, Vector3.right,
                            HandleUtility.GetHandleSize(radiusPoint) * 0.05f, Handles.DotHandleCap, 0);
                        shape.sourceRadius = Mathf.Max(0, movedRadius.x);
                        if (resolved == EResolvedLightShape.DiskCone)
                            spotAngle = ConeHandle(range, spotAngle, shape.sourceRadius);
                        range = RangeHandle(range);
                        break;
                }
                if (EditorGUI.EndChangeCheck())
                    InfinityLightEditorTransactions.ApplySceneEdit(light, data, shape, range, spotAngle, mergeDrag: true);
            }
        }

        private static float SourceRadiusHandle(float radius)
        {
            if (radius <= 0)
            {
                return radius;
            }
            return Handles.RadiusHandle(Quaternion.identity, Vector3.zero, radius, true);
        }

        private static float RangeHandle(float range)
        {
            Vector3 tip = Vector3.forward * range;
            Vector3 moved = Handles.Slider(tip, Vector3.forward, HandleUtility.GetHandleSize(tip) * 0.05f, Handles.DotHandleCap, 0);
            return Mathf.Max(0.01f, moved.z);
        }

        // Cone outline at range, optionally originating from a disk rim of diskRadius.
        private static float ConeHandle(float range, float spotAngle, float diskRadius)
        {
            float tan = Mathf.Tan(0.5f * spotAngle * Mathf.Deg2Rad);
            Vector3 center = Vector3.forward * range;
            float rim = diskRadius + range * tan;
            Handles.DrawWireDisc(center, Vector3.forward, rim);
            foreach (Vector3 direction in s_ConeHandleAxes)
                Handles.DrawLine(direction * diskRadius, center + direction * rim);
            Vector3 handle = center + Vector3.up * rim;
            Vector3 moved = Handles.Slider(handle, Vector3.up, HandleUtility.GetHandleSize(handle) * 0.05f, Handles.DotHandleCap, 0);
            return 2 * Mathf.Atan2(Mathf.Max(0, moved.y - diskRadius), range) * Mathf.Rad2Deg;
        }

        private static void PyramidHandle(float range, ref float spotAngle, ref float aspect)
        {
            Vector2 tangents = LightShapeUtility.PyramidTangents(spotAngle, aspect);
            Vector3 a = new Vector3(-tangents.x, -tangents.y, 1) * range;
            Vector3 b = new Vector3(tangents.x, -tangents.y, 1) * range;
            Vector3 c = new Vector3(tangents.x, tangents.y, 1) * range;
            Vector3 d = new Vector3(-tangents.x, tangents.y, 1) * range;
            Handles.DrawPolyLine(a, b, c, d, a);
            Handles.DrawLine(Vector3.zero, a);
            Handles.DrawLine(Vector3.zero, b);
            Handles.DrawLine(Vector3.zero, c);
            Handles.DrawLine(Vector3.zero, d);

            Vector3 center = Vector3.forward * range;
            Vector3 upHandle = center + Vector3.up * (range * tangents.y);
            Vector3 movedUp = Handles.Slider(upHandle, Vector3.up, HandleUtility.GetHandleSize(upHandle) * 0.05f, Handles.DotHandleCap, 0);
            Vector3 rightHandle = center + Vector3.right * (range * tangents.x);
            Vector3 movedRight = Handles.Slider(rightHandle, Vector3.right, HandleUtility.GetHandleSize(rightHandle) * 0.05f, Handles.DotHandleCap, 0);

            if ((movedUp - upHandle).sqrMagnitude <= 1e-10f && (movedRight - rightHandle).sqrMagnitude <= 1e-10f)
                return;

            float nextTanY = Mathf.Max(0.005f, movedUp.y / range);
            float nextTanX = Mathf.Max(0.005f, movedRight.x / range);
            spotAngle = Mathf.Clamp(2f * Mathf.Atan(Mathf.Max(nextTanX, nextTanY)) * Mathf.Rad2Deg, 1f, 179f);
            aspect = Mathf.Clamp(nextTanX / nextTanY, 0.01f, 100f);
        }

        private static void DrawBarnDoors(float halfWidth, float halfHeight, float angleDegrees, float length)
        {
            float radians = Mathf.Clamp(angleDegrees, 0f, 90f) * Mathf.Deg2Rad;
            float forward = Mathf.Cos(radians) * length;
            float flare = Mathf.Sin(radians) * length;

            Vector3 c00 = new Vector3(-halfWidth, -halfHeight, 0f);
            Vector3 c10 = new Vector3(halfWidth, -halfHeight, 0f);
            Vector3 c11 = new Vector3(halfWidth, halfHeight, 0f);
            Vector3 c01 = new Vector3(-halfWidth, halfHeight, 0f);

            Handles.DrawPolyLine(c00, c00 + new Vector3(-flare, 0f, forward), c01 + new Vector3(-flare, 0f, forward), c01);
            Handles.DrawPolyLine(c10, c10 + new Vector3(flare, 0f, forward), c11 + new Vector3(flare, 0f, forward), c11);
            Handles.DrawPolyLine(c00, c00 + new Vector3(0f, -flare, forward), c10 + new Vector3(0f, -flare, forward), c10);
            Handles.DrawPolyLine(c01, c01 + new Vector3(0f, flare, forward), c11 + new Vector3(0f, flare, forward), c11);
        }

        // Draws one component property and applies a change as one undoable edit that also writes the native mirror.
        private void Edit(SerializedProperty property, string label, bool isShape = false, Vector2? dragRange = null, float? clampMinimum = null, float? clampMaximum = null)
        {
            if (property == null)
                throw new System.InvalidOperationException($"Light property '{label}' is unavailable.");
            using var change = new EditorGUI.ChangeCheckScope();
            var content = new GUIContent(label, property.tooltip);
            if (dragRange is Vector2 range)
                InfinityLightInspectorGUI.FloatSlider(property, content, range);
            else
                EditorGUILayout.PropertyField(property, content);
            if (!change.changed)
                return;

            if (property.propertyType == SerializedPropertyType.Float)
            {
                float value = property.floatValue;
                if (clampMinimum.HasValue) value = Mathf.Max(clampMinimum.Value, value);
                if (clampMaximum.HasValue) value = Mathf.Min(clampMaximum.Value, value);
                property.floatValue = value;
            }

            bool mergeDrag = dragRange.HasValue;
            if (isShape)
            {
                if (!InfinityLightEditorTransactions.ApplyShapeProperty(m_Lights, m_LightData, property, mergeDrag: mergeDrag))
                    return;
            }
            else
            {
                InfinityLightEditorTransactions.ApplyProperty(m_Lights, m_LightData, m_SerializedLightData, mergeDrag);
            }
            GUIUtility.ExitGUI();
        }

        private static SerializedProperty GetProperty(SerializedObject owner, string name)
        {
            return owner.FindProperty(name)
                ?? throw new System.InvalidOperationException($"Light property '{name}' is unavailable.");
        }
    }
}
