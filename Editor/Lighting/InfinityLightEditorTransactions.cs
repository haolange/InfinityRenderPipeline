using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Component.Editor
{
    // Undoable light edits. Every edit writes InfinityAdditionalLightData (the light's authority) and records the native
    // Light too, because InfinityAdditionalLightData.ApplyToNative mirrors the edit into it inside the same Undo group.
    internal static class InfinityLightEditorTransactions
    {
        private static int s_ActiveDragHotControl;
        private static int s_ActiveDragUndoGroup = -1;

        internal static void SyncDragState()
        {
            if (GUIUtility.hotControl == 0)
            {
                s_ActiveDragHotControl = 0;
                s_ActiveDragUndoGroup = -1;
            }
        }

        // Adds the component to every Light that lacks one. Reset adopts the native values, so the light keeps its look.
        internal static void AddLightData(Light[] lights)
        {
            int group = Begin("Add Infinity Light Data");
            try
            {
                foreach (Light light in lights)
                {
                    if (!light.TryGetComponent(out InfinityAdditionalLightData _))
                    {
                        // Reset mirrors the adopted shape into the native Light (a Disc becomes a Rectangle carrier).
                        Undo.RecordObject(light, "Add Infinity Light Data");
                        Undo.AddComponent<InfinityAdditionalLightData>(light.gameObject);
                    }
                }
                Complete();
            }
            catch
            {
                Rollback(group);
                throw;
            }
        }

        // Applies an Inspector edit of a non-shape component property and mirrors it into the native Lights.
        internal static void ApplyProperty(Light[] lights, InfinityAdditionalLightData[] lightData, SerializedObject serializedLightData, bool mergeDrag = false)
        {
            if (!serializedLightData.hasModifiedProperties)
                return;
            int group = Begin("Edit Infinity Light", mergeDrag);
            try
            {
                Undo.RecordObjects(lights, "Edit Infinity Light");
                serializedLightData.ApplyModifiedProperties();
                for (int i = 0; i < lightData.Length; ++i)
                {
                    lightData[i].ApplyToNative();
                    RecordPrefab(lightData[i]);
                    RecordPrefab(lights[i]);
                }
                Complete();
            }
            catch
            {
                Rollback(group);
                throw;
            }
        }

        // Applies an Inspector edit of a shape field: the intensity follows the light's edit mode, and a shape the
        // lightmapper cannot bake switches a Mixed / Baked light to Realtime after confirmation. The edited value is staged per
        // light without applying it, so nothing (the native mirror included) is written before the confirmation and the
        // Realtime switch. Returns false when nothing changed or the user declined.
        internal static bool ApplyShapeProperty(Light[] lights, InfinityAdditionalLightData[] lightData, SerializedProperty editedProperty,
            Func<string, bool> confirmRealtimeSwitch = null, bool mergeDrag = false)
        {
            var previous = new LightSourceShape[lightData.Length];
            var current = new LightSourceShape[lightData.Length];
            for (int i = 0; i < lightData.Length; ++i)
            {
                previous[i] = lightData[i].shape;
                using var staged = new SerializedObject(lightData[i]);
                staged.CopyFromSerializedProperty(editedProperty);
                current[i] = ReadShape(staged.FindProperty("m_Shape"));
            }
            // The shared serialized object keeps no pending edit: the commit below writes through the component.
            editedProperty.serializedObject.Update();

            int group = Begin("Edit Light Shape", mergeDrag);
            try
            {
                RecordAll(lights, lightData, "Edit Light Shape");
                if (!CommitShapes(lights, lightData, previous, current, confirmRealtimeSwitch))
                {
                    Rollback(group);
                    return false;
                }
                Complete();
                return true;
            }
            catch
            {
                Rollback(group);
                throw;
            }
        }

        private static LightSourceShape ReadShape(SerializedProperty shape) => new LightSourceShape
        {
            kind = (ELightKind)shape.FindPropertyRelative("kind").enumValueIndex,
            emitter = (ELocalLightEmitter)shape.FindPropertyRelative("emitter").enumValueIndex,
            distribution = (ELocalLightDistribution)shape.FindPropertyRelative("distribution").enumValueIndex,
            sourceRadius = shape.FindPropertyRelative("sourceRadius").floatValue,
            sourceLength = shape.FindPropertyRelative("sourceLength").floatValue,
            sourceWidth = shape.FindPropertyRelative("sourceWidth").floatValue,
            sourceHeight = shape.FindPropertyRelative("sourceHeight").floatValue,
            barnDoorAngle = shape.FindPropertyRelative("barnDoorAngle").floatValue,
            barnDoorLength = shape.FindPropertyRelative("barnDoorLength").floatValue,
            sourceAngle = shape.FindPropertyRelative("sourceAngle").floatValue,
            pyramidAspect = shape.FindPropertyRelative("pyramidAspect").floatValue,
            boxSize = shape.FindPropertyRelative("boxSize").vector2Value,
        };

        // Applies a shape transform (emitter or distribution selection) to every light.
        internal static bool ApplyShapes(Light[] lights, InfinityAdditionalLightData[] lightData, Func<LightSourceShape, LightSourceShape> transform,
            Func<string, bool> confirmRealtimeSwitch = null)
        {
            var previous = new LightSourceShape[lightData.Length];
            var current = new LightSourceShape[lightData.Length];
            for (int i = 0; i < lightData.Length; ++i)
            {
                previous[i] = lightData[i].shape;
                current[i] = transform(previous[i]);
            }

            int group = Begin("Edit Light Shape");
            try
            {
                RecordAll(lights, lightData, "Edit Light Shape");
                if (!CommitShapes(lights, lightData, previous, current, confirmRealtimeSwitch))
                {
                    Rollback(group);
                    return false;
                }
                Complete();
                return true;
            }
            catch
            {
                Rollback(group);
                throw;
            }
        }

        // Writes current[i] as the shape of every light whose shape changed, inside the caller's Undo group.
        private static bool CommitShapes(Light[] lights, InfinityAdditionalLightData[] lightData, LightSourceShape[] previous, LightSourceShape[] current,
            Func<string, bool> confirmRealtimeSwitch)
        {
            var changed = new bool[lightData.Length];
            var switchToRealtime = new bool[lightData.Length];
            bool anyChanged = false;
            string confirmationReason = null;
            for (int i = 0; i < lightData.Length; ++i)
            {
                if (previous[i].emitter != ELocalLightEmitter.Disk && current[i].emitter == ELocalLightEmitter.Disk && current[i].sourceRadius <= 0)
                    current[i].sourceRadius = 0.5f;
                changed[i] = !previous[i].Equals(current[i]);
                anyChanged |= changed[i];
                if (!changed[i])
                    continue;
                // Resolves the combination eagerly: an invalid one throws before anything is written.
                LightShapeUtility.NativeType(current[i]);
                LightCapabilities capabilities = LightShapeUtility.GetCapabilities(current[i]);
                if (!capabilities.baking && lights[i].lightmapBakeType != LightmapBakeType.Realtime)
                {
                    switchToRealtime[i] = true;
                    confirmationReason ??= capabilities.bakeDisabledReason;
                }
            }
            if (!anyChanged)
                return false;

            if (confirmationReason != null)
            {
                string message = $"{confirmationReason}\n\nApply the new shape and switch the selected Mixed/Baked light mode to Realtime?";
                if (!(confirmRealtimeSwitch ?? DefaultConfirmRealtimeSwitch)(message))
                    return false;
            }

            for (int i = 0; i < lightData.Length; ++i)
            {
                if (!changed[i])
                    continue;
                InfinityAdditionalLightData data = lightData[i];
                Light light = lights[i];
                if (switchToRealtime[i])
                    SetRealtime(light);
                float outerAngle = LightIntensityUtility.GetEffectiveSpotAngle(data);
                float innerAngle = LightIntensityUtility.GetEffectiveInnerSpotAngle(data, outerAngle);
                float adjustedIntensity = LightIntensityUtility.AdjustIntensityForShapeEdit(
                    data.intensity, previous[i], current[i], innerAngle, outerAngle, innerAngle, outerAngle, data.intensityEditMode);
                data.SetShape(current[i]);
                if (!Mathf.Approximately(data.intensity, adjustedIntensity))
                    data.intensity = adjustedIntensity;
                MarkDirty(light, data);
            }
            return true;
        }

        internal static void ApplyDisplayIntensity(Light[] lights, InfinityAdditionalLightData[] lightData, float displayIntensity, LightUnit? sharedUnit, bool mergeDrag = false)
        {
            if (!float.IsFinite(displayIntensity))
                return;
            float clampedDisplay = Mathf.Max(0f, displayIntensity);
            int group = Begin("Edit Light Intensity", mergeDrag);
            try
            {
                for (int i = 0; i < lightData.Length; ++i)
                {
                    InfinityAdditionalLightData data = lightData[i];
                    LightSourceShape shape = data.shape;
                    LightUnit unit = sharedUnit ?? LightIntensityUtility.ResolveDisplayUnit(data, shape);
                    float canonical = LightIntensityUtility.ToCanonicalIntensity(data, shape, unit, clampedDisplay);
                    if (!float.IsFinite(canonical) || Mathf.Approximately(data.intensity, canonical))
                        continue;
                    RecordPair(lights[i], data, "Edit Light Intensity");
                    data.intensity = canonical;
                    MarkDirty(lights[i], data);
                }
                Complete();
            }
            catch
            {
                Rollback(group);
                throw;
            }
        }

        internal static void ApplyDisplayUnit(Light[] lights, InfinityAdditionalLightData[] lightData, LightUnit targetUnit)
        {
            int group = Begin("Change Light Unit");
            try
            {
                for (int i = 0; i < lightData.Length; ++i)
                {
                    InfinityAdditionalLightData data = lightData[i];
                    if (!LightIntensityUtility.IsUnitSupported(data.shape, targetUnit) || data.lightUnit == targetUnit)
                        continue;
                    RecordPair(lights[i], data, "Change Light Unit");
                    data.lightUnit = targetUnit;
                    MarkDirty(lights[i], data);
                }
                Complete();
            }
            catch
            {
                Rollback(group);
                throw;
            }
        }

        // Spot angle edits keep the intensity's meaning per the light's edit mode.
        internal static void ApplySpotAngles(Light[] lights, InfinityAdditionalLightData[] lightData, float? newOuterAngle, float? newInnerAngle, bool mergeDrag = false)
        {
            if (!newOuterAngle.HasValue && !newInnerAngle.HasValue)
                return;

            int group = Begin("Edit Spot Angle", mergeDrag);
            try
            {
                for (int i = 0; i < lightData.Length; ++i)
                {
                    InfinityAdditionalLightData data = lightData[i];
                    LightSourceShape shape = data.shape;
                    float previousOuter = LightIntensityUtility.GetEffectiveSpotAngle(data);
                    float previousInner = LightIntensityUtility.GetEffectiveInnerSpotAngle(data, previousOuter);
                    float nextOuter = newOuterAngle.HasValue ? Mathf.Clamp(newOuterAngle.Value, 1f, 179f) : previousOuter;
                    float nextInner = newInnerAngle.HasValue
                        ? Mathf.Clamp(newInnerAngle.Value, 0f, nextOuter)
                        : Mathf.Clamp(previousInner, 0f, nextOuter);
                    if (Mathf.Approximately(data.spotAngle, nextOuter) && Mathf.Approximately(data.innerSpotAngle, nextInner))
                        continue;

                    float adjustedIntensity = LightIntensityUtility.AdjustIntensityForShapeEdit(
                        data.intensity, shape, shape, previousInner, previousOuter, nextInner, nextOuter, data.intensityEditMode);
                    RecordPair(lights[i], data, "Edit Spot Angle");
                    data.spotAngle = nextOuter;
                    data.innerSpotAngle = nextInner;
                    if (!Mathf.Approximately(data.intensity, adjustedIntensity))
                        data.intensity = adjustedIntensity;
                    MarkDirty(lights[i], data);
                }
                Complete();
            }
            catch
            {
                Rollback(group);
                throw;
            }
        }

        private static bool DefaultConfirmRealtimeSwitch(string message) =>
            EditorUtility.DisplayDialog("Switch Light Mode to Realtime", message, "Apply and Switch to Realtime", "Cancel");

        // The baking mode stays on the native Light, which owns it; a shape the lightmapper cannot bake allows Realtime only.
        internal static void ApplyBakeMode(Light[] lights, InfinityAdditionalLightData[] lightData, LightmapBakeType mode)
        {
            for (int i = 0; i < lights.Length; ++i)
            {
                if (lights[i].lightmapBakeType == mode || mode == LightmapBakeType.Realtime)
                    continue;
                LightCapabilities capabilities = LightShapeUtility.GetCapabilities(lightData[i].shape);
                if (!capabilities.baking)
                    throw new InvalidOperationException(capabilities.bakeDisabledReason ?? "This light shape is Realtime only.");
            }

            int group = Begin("Light Baking Mode");
            try
            {
                foreach (Light light in lights)
                {
                    if (light.lightmapBakeType == mode)
                        continue;
                    Undo.RecordObject(light, "Light Baking Mode");
                    light.lightmapBakeType = mode;
                    if (light.lightmapBakeType != mode)
                        throw new InvalidOperationException("Unity rejected the requested light baking mode.");
                    EditorUtility.SetDirty(light);
                    RecordPrefab(light);
                }
                Complete();
            }
            catch
            {
                Rollback(group);
                throw;
            }
        }

        // A Scene view handle edit of the shape, range or spot angle of one light.
        internal static bool ApplySceneEdit(
            Light light,
            InfinityAdditionalLightData data,
            in LightSourceShape current,
            float range,
            float spotAngle,
            Func<string, bool> confirmRealtimeSwitch = null,
            bool mergeDrag = false)
        {
            LightSourceShape previous = data.shape;
            bool shapeChanged = !previous.Equals(current);
            float desiredRange = data.range == range ? data.range : Mathf.Max(0.01f, range);
            float desiredSpotAngle = data.spotAngle == spotAngle ? data.spotAngle : Mathf.Clamp(spotAngle, 1f, 179f);
            bool spotAngleChanged = !Mathf.Approximately(data.spotAngle, desiredSpotAngle);
            if (!shapeChanged && data.range == desiredRange && !spotAngleChanged)
                return false;

            bool switchToRealtime = false;
            if (shapeChanged)
            {
                LightShapeUtility.NativeType(current);
                LightCapabilities capabilities = LightShapeUtility.GetCapabilities(current);
                if (!capabilities.baking && light.lightmapBakeType != LightmapBakeType.Realtime)
                {
                    switchToRealtime = true;
                    string reason = capabilities.bakeDisabledReason ?? "This light shape is Realtime only.";
                    string message = $"{reason}\n\nApply the new shape and switch the selected Mixed/Baked light mode to Realtime?";
                    if (!(confirmRealtimeSwitch ?? DefaultConfirmRealtimeSwitch)(message))
                        return false;
                }
            }

            float previousOuter = LightIntensityUtility.GetEffectiveSpotAngle(data);
            float previousInner = LightIntensityUtility.GetEffectiveInnerSpotAngle(data, previousOuter);
            float nextInner = Mathf.Clamp(previousInner, 0f, desiredSpotAngle);
            float adjustedIntensity = (shapeChanged || spotAngleChanged)
                ? LightIntensityUtility.AdjustIntensityForShapeEdit(
                    data.intensity, previous, current, previousInner, previousOuter, nextInner, desiredSpotAngle, data.intensityEditMode)
                : data.intensity;

            int group = Begin("Edit Light", mergeDrag);
            try
            {
                RecordPair(light, data, "Edit Light");
                if (switchToRealtime)
                    SetRealtime(light);
                if (shapeChanged)
                    data.SetShape(current);
                if (data.range != desiredRange)
                    data.range = desiredRange;
                if (spotAngleChanged)
                    data.spotAngle = desiredSpotAngle;
                if (!Mathf.Approximately(data.intensity, adjustedIntensity))
                    data.intensity = adjustedIntensity;
                MarkDirty(light, data);
                Complete();
                return true;
            }
            catch
            {
                Rollback(group);
                throw;
            }
        }

        private static void SetRealtime(Light light)
        {
            light.lightmapBakeType = LightmapBakeType.Realtime;
            if (light.lightmapBakeType != LightmapBakeType.Realtime)
                throw new InvalidOperationException("Unity rejected switching the light mode to Realtime.");
        }

        private static void RecordPair(Light light, InfinityAdditionalLightData data, string name)
        {
            Undo.RecordObjects(new UnityEngine.Object[] { light, data }, name);
        }

        private static void RecordAll(Light[] lights, InfinityAdditionalLightData[] lightData, string name)
        {
            var objects = new UnityEngine.Object[lights.Length + lightData.Length];
            lights.CopyTo(objects, 0);
            lightData.CopyTo(objects, lights.Length);
            Undo.RecordObjects(objects, name);
        }

        private static void MarkDirty(Light light, InfinityAdditionalLightData data)
        {
            EditorUtility.SetDirty(data);
            EditorUtility.SetDirty(light);
            RecordPrefab(data);
            RecordPrefab(light);
        }

        private static int Begin(string name, bool mergeDrag = false)
        {
            int hotControl = GUIUtility.hotControl;
            bool continuingDrag = mergeDrag && hotControl != 0 && hotControl == s_ActiveDragHotControl
                && Undo.GetCurrentGroup() == s_ActiveDragUndoGroup;
            if (!continuingDrag)
            {
                Undo.IncrementCurrentGroup();
                int nextGroup = Undo.GetCurrentGroup();
                s_ActiveDragHotControl = mergeDrag && hotControl != 0 ? hotControl : 0;
                s_ActiveDragUndoGroup = mergeDrag && hotControl != 0 ? nextGroup : -1;
            }
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(name);
            return group;
        }

        private static void Complete()
        {
            Undo.FlushUndoRecordObjects();
        }

        private static void Rollback(int group)
        {
            Undo.FlushUndoRecordObjects();
            Undo.RevertAllDownToGroup(group);
        }

        private static void RecordPrefab(UnityEngine.Object target)
        {
            if (PrefabUtility.IsPartOfPrefabInstance(target))
                PrefabUtility.RecordPrefabInstancePropertyModifications(target);
        }
    }
}
