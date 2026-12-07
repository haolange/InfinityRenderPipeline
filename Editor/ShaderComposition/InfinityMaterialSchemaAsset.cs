using System;
using UnityEngine;

namespace InfinityTech.Rendering.ShaderComposition.Editor
{
    // The material schema of a composed shader, stored by InfinityShaderImporter beside the shader: what
    // InfinityMaterialGUI draws (parameters by group, with the feature that owns them), the features with their keywords
    // and the presets. It is a read-only artifact of the import; nothing writes it afterwards.
    internal sealed class InfinityMaterialSchemaAsset : ScriptableObject
    {
        [Serializable]
        internal struct Parameter
        {
            public string name;
            public string display;
            public string group;
            public string tooltip;
            // The feature whose keyword shows the parameter; empty for the surface's own parameters.
            public string feature;
            public bool hidden;
            public bool texture;
        }

        [Serializable]
        internal struct Feature
        {
            public string name;
            public string display;
            public string[] keywords;
            public string[] options;
            // A surface option (drawn with the surface options) rather than an optical feature.
            public bool option;
            // Enabling the feature requires the forward route.
            public bool forward;
            // The keyword follows a texture (MaterialKeywordUtility.ApplyTextureKeywords) and has no toggle.
            public string autoTexture;
            // The engine sets the keyword; the inspector shows nothing.
            public bool engine;
        }

        [Serializable]
        internal struct PresetValue
        {
            public string property;
            public float[] numbers;
        }

        [Serializable]
        internal struct Preset
        {
            public string name;
            // The keyword of each feature the preset enables; every other feature is off.
            public string[] keywords;
            public PresetValue[] values;
        }

        public string shaderName;
        public string category;
        public bool routesDeferred;
        public bool routesForward;
        public Parameter[] parameters = Array.Empty<Parameter>();
        public Feature[] features = Array.Empty<Feature>();
        public Preset[] presets = Array.Empty<Preset>();

        internal static InfinityMaterialSchemaAsset Create(MaterialSchema schema)
        {
            var asset = CreateInstance<InfinityMaterialSchemaAsset>();
            asset.name = "Schema";
            asset.shaderName = schema.shaderName;
            asset.category = schema.category;
            asset.routesDeferred = schema.routesDeferred;
            asset.routesForward = schema.routesForward;
            asset.parameters = new Parameter[schema.parameters.Count];
            for (int index = 0; index < schema.parameters.Count; ++index)
            {
                ParameterModel parameter = schema.parameters[index];
                asset.parameters[index] = new Parameter
                {
                    name = parameter.name,
                    display = parameter.display,
                    group = parameter.group,
                    tooltip = parameter.tooltip ?? string.Empty,
                    feature = parameter.feature ?? string.Empty,
                    hidden = parameter.HasFlag(EParameterFlags.Hidden),
                    texture = parameter.isTexture
                };
            }
            asset.features = new Feature[schema.features.Count];
            for (int index = 0; index < schema.features.Count; ++index)
            {
                FeatureModel feature = schema.features[index];
                asset.features[index] = new Feature
                {
                    name = feature.name,
                    display = string.IsNullOrEmpty(feature.display) ? feature.name : feature.display,
                    keywords = feature.keywords.ToArray(),
                    options = feature.options.ToArray(),
                    option = feature.option,
                    forward = feature.forward,
                    autoTexture = feature.autoTexture ?? string.Empty,
                    engine = feature.owner == EKeywordOwner.Engine
                };
            }
            asset.presets = new Preset[schema.presets.Count];
            for (int index = 0; index < schema.presets.Count; ++index)
            {
                PresetModel preset = schema.presets[index];
                var keywords = new string[preset.keywords.Count];
                for (int keyword = 0; keyword < keywords.Length; ++keyword)
                {
                    keywords[keyword] = preset.keywords[keyword].Value;
                }
                var values = new PresetValue[preset.assignments.Count];
                for (int value = 0; value < values.Length; ++value)
                {
                    values[value] = new PresetValue { property = preset.assignments[value].Key, numbers = preset.assignments[value].Value };
                }
                asset.presets[index] = new Preset { name = preset.name, keywords = keywords, values = values };
            }
            return asset;
        }
    }
}
