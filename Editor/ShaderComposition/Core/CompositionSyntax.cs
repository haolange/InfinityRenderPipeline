using System.Collections.Generic;

namespace InfinityTech.Rendering.ShaderComposition
{
    internal enum EComponentKind
    {
        Geometry = 0,
        Surface = 1,
        Shading = 2
    }

    internal enum EParameterType
    {
        Float = 0,
        Integer = 1,
        Color = 2,
        Vector = 3,
        Toggle = 4,
        Enum = 5,
        Texture2D = 6,
        Texture2DArray = 7,
        TextureCube = 8
    }

    [System.Flags]
    internal enum EParameterFlags
    {
        None = 0,
        Hidden = 1 << 0,
        Hdr = 1 << 1,
        ScaleOffset = 1 << 2,
        // Read by C# or render state only: declared as a property, absent from UnityPerMaterial.
        State = 1 << 3,
        // Set by the engine (terrain splat data): declared hidden, bound by the consuming component.
        Engine = 1 << 4,
        Main = 1 << 5,
        Normal = 1 << 6,
        Gamma = 1 << 7,
        PerRenderer = 1 << 8
    }

    // The syntax tree of one composition source, as written.
    internal sealed class CompositionFileSyntax
    {
        internal string path;
        internal readonly List<ImportSyntax> imports = new List<ImportSyntax>();
        internal readonly List<DeclarationSyntax> declarations = new List<DeclarationSyntax>();
    }

    internal sealed class ImportSyntax
    {
        internal string path;
        internal CompositionLocation location;
    }

    internal abstract class DeclarationSyntax
    {
        internal string name;
        internal CompositionLocation location;
    }

    // A logical stage input (normal, tangent, uv0, motion, ...), optionally required only when one of the keywords is on.
    internal sealed class RequirementSyntax
    {
        internal string name;
        internal readonly List<string> conditions = new List<string>();
        internal CompositionLocation location;
    }

    internal sealed class ValueSyntax
    {
        internal readonly List<float> numbers = new List<float>();
        internal string identifier;
        internal CompositionLocation location;
    }

    internal sealed class ParameterSyntax
    {
        internal EParameterType type;
        internal readonly List<string> enumOptions = new List<string>();
        internal string name;
        internal string display;
        internal bool hasRange;
        internal float rangeMinimum;
        internal float rangeMaximum;
        internal EParameterFlags flags;
        internal string samplerSource;
        internal string tooltip;
        internal ValueSyntax defaultValue;
        internal CompositionLocation location;
    }

    internal sealed class ParameterGroupSyntax
    {
        internal string name;
        internal int repeat = 1;
        internal readonly List<ParameterSyntax> parameters = new List<ParameterSyntax>();
        internal CompositionLocation location;
    }

    internal sealed class ComponentSyntax : DeclarationSyntax
    {
        internal EComponentKind kind;
        internal string hlsl;
        internal readonly List<RequirementSyntax> requirements = new List<RequirementSyntax>();
        internal readonly List<RequirementSyntax> coverageRequirements = new List<RequirementSyntax>();
        internal readonly List<ParameterGroupSyntax> parameters = new List<ParameterGroupSyntax>();
        internal readonly List<string> routes = new List<string>();
        internal string subsurfaceKeyword;
    }

    internal sealed class FeatureSyntax : DeclarationSyntax
    {
        internal string display;
        internal readonly List<string> keywords = new List<string>();
        internal readonly List<string> options = new List<string>();
        internal string owner = "material";
        internal string stage = "all";
        internal readonly List<string> passes = new List<string>();
        internal bool forward;
        internal bool option;
        internal string autoTexture;
        // The float parameter that bounds the feature's vertex displacement in meters.
        internal string displacement;
        internal readonly List<RequirementSyntax> requirements = new List<RequirementSyntax>();
        internal readonly List<ParameterGroupSyntax> parameters = new List<ParameterGroupSyntax>();
    }

    internal sealed class StencilEntrySyntax
    {
        internal string key;
        internal string value;
        internal CompositionLocation location;
    }

    // An include of a pass program: a file path, or one of the slots material, geometry, surface, shading.
    internal sealed class IncludeSyntax
    {
        internal string path;
        internal string slot;
        internal CompositionLocation location;
    }

    internal sealed class TagSyntax
    {
        internal string key;
        internal string value;
        internal CompositionLocation location;
    }

    internal sealed class PassSyntax : DeclarationSyntax
    {
        internal string shaderLabName;
        internal string lightMode;
        internal string kind;
        internal readonly List<string> states = new List<string>();
        internal readonly List<StencilEntrySyntax> stencil = new List<StencilEntrySyntax>();
        internal readonly List<string> pragmas = new List<string>();
        internal readonly List<string> defines = new List<string>();
        internal readonly List<string> stages = new List<string>();
        internal readonly List<RequirementSyntax> vertexRequirements = new List<RequirementSyntax>();
        internal readonly List<RequirementSyntax> fragmentRequirements = new List<RequirementSyntax>();
        internal readonly List<IncludeSyntax> includes = new List<IncludeSyntax>();
        internal readonly List<TagSyntax> tags = new List<TagSyntax>();
        internal string vertexEntry;
        internal string fragmentEntry;
    }

    internal sealed class PassSetSyntax : DeclarationSyntax
    {
        internal readonly List<string> passes = new List<string>();
        internal readonly List<CompositionLocation> passLocations = new List<CompositionLocation>();
    }

    internal sealed class PresetFeatureSyntax
    {
        internal string feature;
        internal string keyword;
        internal CompositionLocation location;
    }

    internal sealed class PresetAssignmentSyntax
    {
        internal string parameter;
        internal ValueSyntax value;
        internal CompositionLocation location;
    }

    internal sealed class PresetSyntax
    {
        internal string name;
        internal readonly List<PresetFeatureSyntax> features = new List<PresetFeatureSyntax>();
        internal readonly List<PresetAssignmentSyntax> assignments = new List<PresetAssignmentSyntax>();
        internal CompositionLocation location;
    }

    internal sealed class ReferenceSyntax
    {
        internal string name;
        internal CompositionLocation location;
    }

    internal sealed class ShaderSyntax : DeclarationSyntax
    {
        internal string category;
        internal ReferenceSyntax geometry;
        internal ReferenceSyntax surface;
        internal ReferenceSyntax shading;
        internal readonly List<ReferenceSyntax> features = new List<ReferenceSyntax>();
        internal readonly List<ReferenceSyntax> passSets = new List<ReferenceSyntax>();
        internal bool meshInstancing;
        internal string instancing;
        internal readonly List<TagSyntax> tags = new List<TagSyntax>();
        internal readonly List<TagSyntax> dependencies = new List<TagSyntax>();
        internal string inspector;
        internal readonly List<PresetSyntax> presets = new List<PresetSyntax>();
        internal readonly List<ParameterGroupSyntax> parameters = new List<ParameterGroupSyntax>();
    }
}
