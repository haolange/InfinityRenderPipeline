using System.Collections.Generic;

namespace InfinityTech.Rendering.ShaderComposition
{
    internal enum EKeywordOwner
    {
        // Set by the material (inspector, presets, ApplyTextureKeywords): shader_feature_local.
        Material = 0,
        // Set by the engine on the material (terrain holes): multi_compile_local.
        Engine = 1
    }

    // The pass kinds a feature keyword can reach; each pass declares exactly one kind.
    internal static class CompositionPassKinds
    {
        internal static readonly string[] all = { "shadow", "depth", "gbuffer", "forward", "emissive", "motion", "translucent", "meta", "unlit", "basemap", "capture" };

        internal static bool IsKnown(string kind)
        {
            return System.Array.IndexOf(all, kind) >= 0;
        }
    }

    // The logical inputs a stage can require. Vertex requirements become INFINITY_ATTRIBUTE_* and fragment requirements
    // INFINITY_VARYING_*; each geometry component (Shaders/Library/Geometry) closes them: a varying implies its attribute.
    internal static class CompositionRequirements
    {
        internal static readonly string[] vertex = { "normal", "tangent", "uv0", "uv1", "uv2", "uv3", "color", "previousposition" };
        internal static readonly string[] fragment = { "position", "normal", "tangent", "uv0", "uv1", "uv2", "uv3", "color", "motion", "frontface" };

        internal static string AttributeDefine(string requirement)
        {
            return "INFINITY_ATTRIBUTE_" + requirement.ToUpperInvariant();
        }

        internal static string VaryingDefine(string requirement)
        {
            switch (requirement)
            {
                case "position":
                    return "INFINITY_VARYING_POSITION_WS";
                case "normal":
                    return "INFINITY_VARYING_NORMAL_WS";
                case "tangent":
                    return "INFINITY_VARYING_TANGENT_WS";
                case "frontface":
                    return "INFINITY_VARYING_FRONT_FACE";
                default:
                    return "INFINITY_VARYING_" + requirement.ToUpperInvariant();
            }
        }
    }

    // A requirement after resolution: the keywords that switch it on, or none when it is unconditional.
    internal sealed class RequirementModel
    {
        internal readonly string name;
        internal readonly List<string> conditions;

        internal RequirementModel(string name, List<string> conditions)
        {
            this.name = name;
            this.conditions = conditions;
        }

        internal bool unconditional => conditions.Count == 0;
    }

    // One material parameter with its single declaration; repeat groups are already expanded.
    internal sealed class ParameterModel
    {
        internal string name;
        internal string display;
        internal EParameterType type;
        internal readonly List<string> enumOptions = new List<string>();
        internal bool hasRange;
        internal float rangeMinimum;
        internal float rangeMaximum;
        internal EParameterFlags flags;
        internal string samplerSource;
        internal string tooltip;
        internal readonly float[] defaultNumbers = new float[4];
        internal string defaultTexture;
        internal string group;
        internal string feature;
        internal int declarationOrder;
        internal CompositionLocation location;

        internal bool isTexture => type == EParameterType.Texture2D || type == EParameterType.Texture2DArray || type == EParameterType.TextureCube;

        internal bool HasFlag(EParameterFlags flag)
        {
            return (flags & flag) != 0;
        }

        // Number of floats a non-texture value holds.
        internal int componentCount => type == EParameterType.Color || type == EParameterType.Vector ? 4 : 1;
    }

    internal sealed class FeatureModel
    {
        internal string name;
        internal string display;
        internal readonly List<string> keywords = new List<string>();
        internal readonly List<string> options = new List<string>();
        internal EKeywordOwner owner;
        internal bool fragmentOnly;
        internal readonly HashSet<string> passKinds = new HashSet<string>();
        internal bool forward;
        internal bool option;
        internal string autoTexture;
        // The float parameter bounding the vertex displacement (meters) of a feature that moves vertices: mesh entities
        // using it enter the motion pass and grow their culling bounds by it (subshader tag InfinityVertexDisplacement).
        internal string displacement;
        internal readonly List<RequirementModel> requirements = new List<RequirementModel>();
        internal CompositionLocation location;

        internal bool ReachesPass(string kind)
        {
            return passKinds.Contains(kind);
        }
    }

    internal sealed class ComponentModel
    {
        internal string name;
        internal EComponentKind kind;
        internal string hlsl;
        internal readonly List<RequirementModel> requirements = new List<RequirementModel>();
        internal readonly List<RequirementModel> coverageRequirements = new List<RequirementModel>();
        internal bool routesDeferred;
        internal bool routesForward;
        internal string subsurfaceKeyword;
    }

    internal sealed class StencilEntry
    {
        internal string key;
        internal string value;
    }

    // An include of a pass program: a file path, or a slot that the shader's material block or components fill.
    internal sealed class IncludeModel
    {
        internal string path;
        internal string slot;
    }

    internal sealed class TagModel
    {
        internal string key;
        internal string value;

        internal TagModel(string key, string value)
        {
            this.key = key;
            this.value = value;
        }
    }

    internal sealed class PassModel
    {
        internal string declaration;
        internal string shaderLabName;
        internal string lightMode;
        internal string kind;
        internal readonly List<string> states = new List<string>();
        internal readonly List<StencilEntry> stencil = new List<StencilEntry>();
        internal readonly List<string> pragmas = new List<string>();
        internal readonly List<string> defines = new List<string>();
        internal readonly HashSet<string> stages = new HashSet<string>();
        internal readonly List<RequirementModel> vertexRequirements = new List<RequirementModel>();
        internal readonly List<RequirementModel> fragmentRequirements = new List<RequirementModel>();
        internal readonly List<IncludeModel> includes = new List<IncludeModel>();
        internal readonly List<TagModel> tags = new List<TagModel>();
        internal string vertexEntry;
        internal string fragmentEntry;
    }

    internal sealed class PresetModel
    {
        internal string name;
        // The keyword each listed feature turns on; features not listed are off.
        internal readonly List<KeyValuePair<string, string>> keywords = new List<KeyValuePair<string, string>>();
        internal readonly List<KeyValuePair<string, float[]>> assignments = new List<KeyValuePair<string, float[]>>();
    }

    internal sealed class DependencyModel
    {
        internal string key;
        internal string path;
        internal string shaderName;
    }

    // A shader after resolution: every reference bound, every parameter expanded, every pass selected.
    internal sealed class ShaderModel
    {
        internal string name;
        internal string path;
        internal string category;
        internal bool meshInstancing;
        internal string instancing;
        internal string inspector;
        internal ComponentModel geometry;
        internal ComponentModel surface;
        internal ComponentModel shading;
        internal readonly List<FeatureModel> features = new List<FeatureModel>();
        internal readonly List<PassModel> passes = new List<PassModel>();
        internal readonly List<ParameterModel> parameters = new List<ParameterModel>();
        internal readonly Dictionary<string, ParameterModel> parameterByName = new Dictionary<string, ParameterModel>();
        internal readonly List<TagModel> tags = new List<TagModel>();
        internal readonly List<DependencyModel> dependencies = new List<DependencyModel>();
        internal readonly List<PresetModel> presets = new List<PresetModel>();

        // The shading model's subsurface keyword only when this shader actually declares a feature owning it.
        internal string ActiveSubsurfaceKeyword()
        {
            if (shading == null || string.IsNullOrEmpty(shading.subsurfaceKeyword))
            {
                return null;
            }
            foreach (FeatureModel feature in features)
            {
                if (feature.keywords.Contains(shading.subsurfaceKeyword))
                {
                    return shading.subsurfaceKeyword;
                }
            }
            return null;
        }
    }
}
