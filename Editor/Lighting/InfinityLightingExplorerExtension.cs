using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.Editor
{
    // Window/Rendering/Light Explorer under Infinity: Unity's tabs plus the Infinity light and probe data and the Volumes.
    // The light shape is shown read-only: editing it here would bypass the native Light sync the Light inspector does.
    [SupportedOnRenderPipeline(typeof(InfinityRenderPipelineAsset))]
    public sealed class InfinityLightingExplorerExtension : DefaultLightingExplorerExtension
    {
        private static readonly GUIContent s_Enabled = new GUIContent("Enabled");
        private static readonly GUIContent s_Name = new GUIContent("Name");

        public override LightingExplorerTab[] GetContentTabs()
        {
            return new[]
            {
                new LightingExplorerTab("Lights", GetLights, GetLightColumns, true),
                new LightingExplorerTab("Infinity Lights", GetInfinityLights, GetInfinityLightColumns, true),
                new LightingExplorerTab("Reflection Probes", GetReflectionProbes, GetReflectionProbeColumns, true),
                new LightingExplorerTab("Infinity Probes", GetInfinityProbes, GetInfinityProbeColumns, true),
                new LightingExplorerTab("Light Probes", GetLightProbes, GetLightProbeColumns, true),
                new LightingExplorerTab("Volumes", GetVolumes, GetVolumeColumns, true),
                new LightingExplorerTab("Static Emissives", GetEmissives, GetEmissivesColumns, false),
            };
        }

        private static Object[] GetInfinityLights() => GetObjectsForLightingExplorer<InfinityAdditionalLightData>().Cast<Object>().ToArray();
        private static Object[] GetInfinityProbes() => GetObjectsForLightingExplorer<InfinityAdditionalReflectionProbeData>().Cast<Object>().ToArray();
        private static Object[] GetVolumes() => GetObjectsForLightingExplorer<UnityEngine.Rendering.Volume>().Cast<Object>().ToArray();

        private static LightingExplorerTableColumn Column(LightingExplorerTableColumn.DataType type, string label, string property, int width) =>
            new LightingExplorerTableColumn(type, new GUIContent(label), property, width);

        protected override LightingExplorerTableColumn[] GetLightColumns()
        {
            LightingExplorerTableColumn[] columns = base.GetLightColumns();
            // Unity 6000.6's legacy Type/Shape popups omit Tube, Pyramid and Box. Keep the other native columns;
            // shape edits belong to the Infinity inspector's authored-shape/native-light Undo transaction.
            columns[2] = new LightingExplorerTableColumn(LightingExplorerTableColumn.DataType.Custom,
                new GUIContent("Native Type", "Read-only; edit Type and Shape in the Light inspector."), "m_Type", 120,
                (r, prop, dep) =>
                {
                    var light = prop?.serializedObject.targetObject as Light;
                    if (light)
                    {
                        EditorGUI.LabelField(r, light.type.ToString());
                    }
                });
            columns[3] = new LightingExplorerTableColumn(LightingExplorerTableColumn.DataType.Custom,
                new GUIContent("Shape", "Read-only effective Infinity shape."), "m_Type", 120, (r, prop, dep) =>
                {
                    var light = prop?.serializedObject.targetObject as Light;
                    // Scene close can repaint a table row after its native Light has been destroyed.
                    if (!light)
                    {
                        return;
                    }
                    LightSourceShape shape = light.TryGetComponent<InfinityAdditionalLightData>(out var data)
                        ? data.shape : LightShapeUtility.FromUnityLight(light);
                    EditorGUI.LabelField(r, DescribeShape(shape));
                });
            if (columns.Length > 9)
            {
                columns[9] = new LightingExplorerTableColumn(LightingExplorerTableColumn.DataType.Custom,
                    new GUIContent("Cast Shadows", "Enable realtime and baked shadows for this light."), "m_Shadows.m_Type", 85,
                    (r, prop, dep) =>
                    {
                        if (prop == null)
                            return;
                        using var scope = new EditorGUI.PropertyScope(r, GUIContent.none, prop);
                        bool previousMixed = EditorGUI.showMixedValue;
                        EditorGUI.showMixedValue = prop.hasMultipleDifferentValues;
                        bool enabled = prop.intValue != (int)LightShadows.None;
                        using var change = new EditorGUI.ChangeCheckScope();
                        bool next = EditorGUI.Toggle(r, enabled);
                        EditorGUI.showMixedValue = previousMixed;
                        if (change.changed)
                            prop.intValue = (int)(next ? LightShadows.Soft : LightShadows.None);
                    });
            }
            return columns;
        }

        private static LightingExplorerTableColumn[] GetInfinityLightColumns()
        {
            return new[]
            {
                new LightingExplorerTableColumn(LightingExplorerTableColumn.DataType.Checkbox, s_Enabled, "m_Enabled", 50),
                new LightingExplorerTableColumn(LightingExplorerTableColumn.DataType.Name, s_Name, null, 200),
                new LightingExplorerTableColumn(LightingExplorerTableColumn.DataType.Custom, new GUIContent("Shape"), "m_Shape.kind", 120, (r, prop, dep) =>
                {
                    var data = prop.serializedObject.targetObject as InfinityAdditionalLightData;
                    EditorGUI.LabelField(r, data != null && data.attachedLight != null ? DescribeShape(data.shape) : "-");
                }),
                Column(LightingExplorerTableColumn.DataType.Enum, "Shadow Filter", "m_ShadowFilter", 90),
                Column(LightingExplorerTableColumn.DataType.Enum, "Shadow Update", "m_ShadowUpdateMode", 100),
                Column(LightingExplorerTableColumn.DataType.Float, "Shadow Distance", "m_ShadowDistance", 90),
                Column(LightingExplorerTableColumn.DataType.Checkbox, "Contact Shadows", "enableContactShadow", 60),
                Column(LightingExplorerTableColumn.DataType.Checkbox, "Volumetric", "enableVolumetric", 60),
                Column(LightingExplorerTableColumn.DataType.Float, "Max Distance", "maxDrawDistance", 80),
                Column(LightingExplorerTableColumn.DataType.Float, "Diffuse", "diffuse", 60),
                Column(LightingExplorerTableColumn.DataType.Float, "Specular", "specular", 60),
                Column(LightingExplorerTableColumn.DataType.Enum, "Light Layers", "lightLayer", 110),
            };
        }

        private static string DescribeShape(in LightSourceShape shape)
        {
            if (!LightShapeUtility.IsValidCombination(shape.kind, shape.emitter, shape.distribution))
            {
                return "Invalid";
            }
            return LightShapeUtility.Resolve(shape) switch
            {
                EResolvedLightShape.Directional => "Directional",
                EResolvedLightShape.Point => "Point",
                EResolvedLightShape.Sphere => "Sphere",
                EResolvedLightShape.Line => "Line",
                EResolvedLightShape.Tube => "Tube",
                EResolvedLightShape.SpotCone => "Cone Spot",
                EResolvedLightShape.SpotPyramid => "Pyramid Spot",
                EResolvedLightShape.SpotBox => "Box Spot",
                EResolvedLightShape.Rect => "Rect",
                EResolvedLightShape.Disk => "Disk",
                EResolvedLightShape.DiskCone => "Disk + Cone",
                _ => shape.kind.ToString(),
            };
        }

        private static LightingExplorerTableColumn[] GetInfinityProbeColumns()
        {
            return new[]
            {
                new LightingExplorerTableColumn(LightingExplorerTableColumn.DataType.Checkbox, s_Enabled, "m_Enabled", 50),
                new LightingExplorerTableColumn(LightingExplorerTableColumn.DataType.Name, s_Name, null, 200),
                Column(LightingExplorerTableColumn.DataType.Enum, "Influence", "influence", 80),
                Column(LightingExplorerTableColumn.DataType.Float, "Sphere Radius", "sphereRadius", 90),
            };
        }

        private static LightingExplorerTableColumn[] GetVolumeColumns()
        {
            return new[]
            {
                new LightingExplorerTableColumn(LightingExplorerTableColumn.DataType.Checkbox, s_Enabled, "m_Enabled", 50),
                new LightingExplorerTableColumn(LightingExplorerTableColumn.DataType.Name, s_Name, null, 200),
                Column(LightingExplorerTableColumn.DataType.Checkbox, "Global", "m_IsGlobal", 50),
                Column(LightingExplorerTableColumn.DataType.Float, "Priority", "priority", 60),
                Column(LightingExplorerTableColumn.DataType.Float, "Weight", "weight", 60),
                Column(LightingExplorerTableColumn.DataType.Float, "Blend Distance", "blendDistance", 90),
                new LightingExplorerTableColumn(LightingExplorerTableColumn.DataType.Custom, new GUIContent("Profile"), "sharedProfile", 160, (r, prop, dep) =>
                {
                    EditorGUI.PropertyField(r, prop, GUIContent.none);
                }),
            };
        }
    }
}
