using System.Collections.Generic;

namespace InfinityTech.Rendering.ShaderComposition
{
    // What a material inspector needs to know about a composed shader: parameters with their groups and owning
    // features, the features with their keywords, the presets, and the routes.
    internal sealed class MaterialSchema
    {
        internal string shaderName;
        internal string category;
        internal bool routesDeferred;
        internal bool routesForward;
        internal string subsurfaceKeyword;
        internal readonly List<ParameterModel> parameters = new List<ParameterModel>();
        internal readonly List<FeatureModel> features = new List<FeatureModel>();
        internal readonly List<PresetModel> presets = new List<PresetModel>();

        internal static MaterialSchema Build(ShaderModel shader)
        {
            var schema = new MaterialSchema
            {
                shaderName = shader.name,
                category = shader.category,
                routesDeferred = shader.shading != null && shader.shading.routesDeferred,
                routesForward = shader.shading != null && shader.shading.routesForward,
                subsurfaceKeyword = shader.shading != null ? shader.shading.subsurfaceKeyword : null
            };
            foreach (ParameterModel parameter in shader.parameters)
            {
                if (!parameter.HasFlag(EParameterFlags.Engine))
                {
                    schema.parameters.Add(parameter);
                }
            }
            schema.features.AddRange(shader.features);
            schema.presets.AddRange(shader.presets);
            return schema;
        }
    }
}
