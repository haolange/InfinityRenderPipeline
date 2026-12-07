using System.Collections.Generic;
using System.Globalization;

namespace InfinityTech.Rendering.ShaderComposition
{
    // Recursive-descent parser of the composition language. A malformed item is reported once and skipped to the
    // next ';' or closing brace, so one mistake does not hide the rest of the file.
    internal sealed class CompositionParser
    {
        private readonly List<CompositionToken> m_Tokens;
        private readonly CompositionDiagnostics m_Diagnostics;
        private int m_Position;

        private CompositionParser(List<CompositionToken> tokens, CompositionDiagnostics diagnostics)
        {
            m_Tokens = tokens;
            m_Diagnostics = diagnostics;
        }

        internal static CompositionFileSyntax Parse(string path, string text, CompositionDiagnostics diagnostics)
        {
            List<CompositionToken> tokens = CompositionLexer.Tokenize(path, text, diagnostics);
            var parser = new CompositionParser(tokens, diagnostics);
            var file = new CompositionFileSyntax { path = path };
            parser.ParseFile(file);
            return file;
        }

        #region Tokens

        private CompositionToken current => m_Tokens[m_Position];

        private CompositionToken Advance()
        {
            CompositionToken token = m_Tokens[m_Position];
            if (token.kind != ECompositionToken.End)
            {
                m_Position += 1;
            }
            return token;
        }

        private bool AtSymbol(string symbol)
        {
            return current.Is(ECompositionToken.Symbol, symbol);
        }

        private bool AtWord(string word)
        {
            return current.Is(ECompositionToken.Identifier, word);
        }

        private bool AcceptSymbol(string symbol)
        {
            if (AtSymbol(symbol))
            {
                Advance();
                return true;
            }
            return false;
        }

        private bool AcceptWord(string word)
        {
            if (AtWord(word))
            {
                Advance();
                return true;
            }
            return false;
        }

        private bool ExpectSymbol(string symbol)
        {
            if (AcceptSymbol(symbol))
            {
                return true;
            }
            m_Diagnostics.Error(current.location, "expected '" + symbol + "' but found " + Describe(current));
            return false;
        }

        private bool ExpectIdentifier(out string identifier)
        {
            if (current.kind == ECompositionToken.Identifier)
            {
                identifier = Advance().text;
                return true;
            }
            m_Diagnostics.Error(current.location, "expected an identifier but found " + Describe(current));
            identifier = null;
            return false;
        }

        private bool ExpectString(out string text)
        {
            if (current.kind == ECompositionToken.String)
            {
                text = Advance().text;
                return true;
            }
            m_Diagnostics.Error(current.location, "expected a string but found " + Describe(current));
            text = null;
            return false;
        }

        private bool ExpectNumber(out float number)
        {
            if (current.kind == ECompositionToken.Number && float.TryParse(current.text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
            {
                Advance();
                return true;
            }
            m_Diagnostics.Error(current.location, "expected a number but found " + Describe(current));
            number = 0;
            return false;
        }

        private static string Describe(CompositionToken token)
        {
            switch (token.kind)
            {
                case ECompositionToken.End:
                    return "end of file";
                case ECompositionToken.String:
                    return "string \"" + token.text + "\"";
                default:
                    return "'" + token.text + "'";
            }
        }

        // Skips the rest of a malformed item: up to and including the next ';' at this depth, or up to its closing brace.
        private void Recover()
        {
            int depth = 0;
            while (current.kind != ECompositionToken.End)
            {
                if (AtSymbol("{"))
                {
                    depth += 1;
                }
                else if (AtSymbol("}"))
                {
                    if (depth == 0)
                    {
                        return;
                    }
                    depth -= 1;
                    if (depth == 0)
                    {
                        Advance();
                        return;
                    }
                }
                else if (AtSymbol(";") && depth == 0)
                {
                    Advance();
                    return;
                }
                Advance();
            }
        }

        private void EndItem()
        {
            if (!ExpectSymbol(";"))
            {
                Recover();
            }
        }

        #endregion Tokens

        #region File

        private void ParseFile(CompositionFileSyntax file)
        {
            while (current.kind != ECompositionToken.End)
            {
                CompositionLocation location = current.location;
                if (AcceptWord("import"))
                {
                    if (ExpectString(out string path))
                    {
                        file.imports.Add(new ImportSyntax { path = path, location = location });
                    }
                    EndItem();
                    continue;
                }
                if (AcceptWord("geometry"))
                {
                    AddDeclaration(file, ParseComponent(EComponentKind.Geometry, location));
                    continue;
                }
                if (AcceptWord("surface"))
                {
                    AddDeclaration(file, ParseComponent(EComponentKind.Surface, location));
                    continue;
                }
                if (AcceptWord("shading"))
                {
                    AddDeclaration(file, ParseComponent(EComponentKind.Shading, location));
                    continue;
                }
                if (AcceptWord("feature"))
                {
                    AddDeclaration(file, ParseFeature(location));
                    continue;
                }
                if (AcceptWord("pass"))
                {
                    AddDeclaration(file, ParsePass(location));
                    continue;
                }
                if (AcceptWord("passset"))
                {
                    AddDeclaration(file, ParsePassSet(location));
                    continue;
                }
                if (AcceptWord("shader"))
                {
                    AddDeclaration(file, ParseShader(location));
                    continue;
                }
                m_Diagnostics.Error(location, "expected a declaration (import, geometry, surface, shading, feature, pass, passset or shader) but found " + Describe(current));
                Advance();
                Recover();
            }
        }

        private static void AddDeclaration(CompositionFileSyntax file, DeclarationSyntax declaration)
        {
            if (declaration != null)
            {
                file.declarations.Add(declaration);
            }
        }

        // Runs a '{' item* '}' block, calling parseItem for every item until the closing brace.
        private void ParseBlock(System.Func<bool> parseItem)
        {
            if (!ExpectSymbol("{"))
            {
                Recover();
                return;
            }
            while (!AtSymbol("}") && current.kind != ECompositionToken.End)
            {
                int start = m_Position;
                if (!parseItem())
                {
                    m_Diagnostics.Error(current.location, "unexpected " + Describe(current));
                    Advance();
                    Recover();
                }
                if (m_Position == start)
                {
                    Advance();
                }
            }
            ExpectSymbol("}");
        }

        #endregion File

        #region Components

        private ComponentSyntax ParseComponent(EComponentKind kind, CompositionLocation location)
        {
            if (!ExpectIdentifier(out string name))
            {
                Recover();
                return null;
            }
            var component = new ComponentSyntax { kind = kind, name = name, location = location };
            ParseBlock(() =>
            {
                if (AcceptWord("hlsl"))
                {
                    ExpectString(out component.hlsl);
                    EndItem();
                    return true;
                }
                if (AcceptWord("coverage"))
                {
                    if (AcceptWord("requires"))
                    {
                        ParseRequirements(component.coverageRequirements);
                    }
                    else
                    {
                        m_Diagnostics.Error(current.location, "expected 'requires' after 'coverage'");
                    }
                    EndItem();
                    return true;
                }
                if (AcceptWord("requires"))
                {
                    ParseRequirements(component.requirements);
                    EndItem();
                    return true;
                }
                if (AcceptWord("parameters"))
                {
                    ParseParameterBlock(component.parameters);
                    return true;
                }
                if (AcceptWord("routes"))
                {
                    ParseIdentifierList(component.routes);
                    EndItem();
                    return true;
                }
                if (AcceptWord("subsurface"))
                {
                    ExpectIdentifier(out component.subsurfaceKeyword);
                    EndItem();
                    return true;
                }
                return false;
            });
            return component;
        }

        private void ParseRequirements(List<RequirementSyntax> requirements)
        {
            do
            {
                CompositionLocation location = current.location;
                if (!ExpectIdentifier(out string name))
                {
                    return;
                }
                var requirement = new RequirementSyntax { name = name, location = location };
                if (AcceptWord("when"))
                {
                    do
                    {
                        if (ExpectIdentifier(out string keyword))
                        {
                            requirement.conditions.Add(keyword);
                        }
                    }
                    while (AcceptSymbol("||"));
                }
                requirements.Add(requirement);
            }
            while (AcceptSymbol(","));
        }

        private void ParseIdentifierList(List<string> identifiers)
        {
            do
            {
                if (!ExpectIdentifier(out string identifier))
                {
                    return;
                }
                identifiers.Add(identifier);
            }
            while (AcceptSymbol(","));
        }

        private void ParseStringList(List<string> strings)
        {
            do
            {
                if (!ExpectString(out string text))
                {
                    return;
                }
                strings.Add(text);
            }
            while (AcceptSymbol(","));
        }

        #endregion Components

        #region Parameters

        private void ParseParameterBlock(List<ParameterGroupSyntax> groups)
        {
            ParseBlock(() =>
            {
                CompositionLocation location = current.location;
                if (!AcceptWord("group"))
                {
                    return false;
                }
                var group = new ParameterGroupSyntax { location = location };
                ExpectString(out group.name);
                if (AcceptWord("repeat"))
                {
                    if (ExpectNumber(out float repeat))
                    {
                        group.repeat = (int)repeat;
                        if (group.repeat < 1 || repeat != group.repeat)
                        {
                            m_Diagnostics.Error(location, "repeat must be a positive integer");
                            group.repeat = 1;
                        }
                    }
                }
                ParseBlock(() => ParseParameter(group));
                groups.Add(group);
                return true;
            });
        }

        private bool ParseParameter(ParameterGroupSyntax group)
        {
            CompositionLocation location = current.location;
            if (current.kind != ECompositionToken.Identifier)
            {
                return false;
            }
            var parameter = new ParameterSyntax { location = location };
            string typeName = Advance().text;
            switch (typeName)
            {
                case "float":
                    parameter.type = EParameterType.Float;
                    break;
                case "int":
                    parameter.type = EParameterType.Integer;
                    break;
                case "color":
                    parameter.type = EParameterType.Color;
                    break;
                case "vector":
                    parameter.type = EParameterType.Vector;
                    break;
                case "toggle":
                    parameter.type = EParameterType.Toggle;
                    break;
                case "texture2D":
                    parameter.type = EParameterType.Texture2D;
                    break;
                case "texture2DArray":
                    parameter.type = EParameterType.Texture2DArray;
                    break;
                case "textureCube":
                    parameter.type = EParameterType.TextureCube;
                    break;
                case "enum":
                    parameter.type = EParameterType.Enum;
                    if (ExpectSymbol("("))
                    {
                        ParseStringList(parameter.enumOptions);
                        ExpectSymbol(")");
                    }
                    break;
                default:
                    m_Diagnostics.Error(location, "unknown parameter type '" + typeName + "'");
                    Recover();
                    return true;
            }
            if (!ExpectIdentifier(out parameter.name) || !ExpectString(out parameter.display))
            {
                Recover();
                return true;
            }
            while (current.kind == ECompositionToken.Identifier)
            {
                CompositionLocation attributeLocation = current.location;
                string attribute = Advance().text;
                switch (attribute)
                {
                    case "range":
                        if (ExpectSymbol("(") && ExpectNumber(out parameter.rangeMinimum) && ExpectSymbol(",") && ExpectNumber(out parameter.rangeMaximum) && ExpectSymbol(")"))
                        {
                            parameter.hasRange = true;
                        }
                        break;
                    case "sampler":
                        if (ExpectSymbol("("))
                        {
                            ExpectIdentifier(out parameter.samplerSource);
                            ExpectSymbol(")");
                        }
                        break;
                    case "tooltip":
                        if (ExpectSymbol("("))
                        {
                            ExpectString(out parameter.tooltip);
                            ExpectSymbol(")");
                        }
                        break;
                    case "hidden":
                        parameter.flags |= EParameterFlags.Hidden;
                        break;
                    case "hdr":
                        parameter.flags |= EParameterFlags.Hdr;
                        break;
                    case "scaleoffset":
                        parameter.flags |= EParameterFlags.ScaleOffset;
                        break;
                    case "state":
                        parameter.flags |= EParameterFlags.State;
                        break;
                    case "engine":
                        parameter.flags |= EParameterFlags.Engine;
                        break;
                    case "main":
                        parameter.flags |= EParameterFlags.Main;
                        break;
                    case "normal":
                        parameter.flags |= EParameterFlags.Normal;
                        break;
                    case "gamma":
                        parameter.flags |= EParameterFlags.Gamma;
                        break;
                    case "perrenderer":
                        parameter.flags |= EParameterFlags.PerRenderer;
                        break;
                    default:
                        m_Diagnostics.Error(attributeLocation, "unknown parameter attribute '" + attribute + "'");
                        break;
                }
            }
            if (AcceptSymbol("="))
            {
                parameter.defaultValue = ParseValue();
            }
            EndItem();
            group.parameters.Add(parameter);
            return true;
        }

        private ValueSyntax ParseValue()
        {
            var value = new ValueSyntax { location = current.location };
            if (current.kind == ECompositionToken.Identifier)
            {
                value.identifier = Advance().text;
                return value;
            }
            if (AcceptSymbol("("))
            {
                do
                {
                    if (ExpectNumber(out float number))
                    {
                        value.numbers.Add(number);
                    }
                }
                while (AcceptSymbol(","));
                ExpectSymbol(")");
                return value;
            }
            if (ExpectNumber(out float single))
            {
                value.numbers.Add(single);
            }
            return value;
        }

        #endregion Parameters

        #region Features

        private FeatureSyntax ParseFeature(CompositionLocation location)
        {
            if (!ExpectIdentifier(out string name))
            {
                Recover();
                return null;
            }
            var feature = new FeatureSyntax { name = name, location = location };
            ParseBlock(() =>
            {
                if (AcceptWord("display"))
                {
                    ExpectString(out feature.display);
                    EndItem();
                    return true;
                }
                if (AcceptWord("keywords"))
                {
                    while (current.kind == ECompositionToken.Identifier)
                    {
                        feature.keywords.Add(Advance().text);
                    }
                    EndItem();
                    return true;
                }
                if (AcceptWord("options"))
                {
                    ParseStringList(feature.options);
                    EndItem();
                    return true;
                }
                if (AcceptWord("owner"))
                {
                    ExpectIdentifier(out feature.owner);
                    EndItem();
                    return true;
                }
                if (AcceptWord("stage"))
                {
                    ExpectIdentifier(out feature.stage);
                    EndItem();
                    return true;
                }
                if (AcceptWord("passes"))
                {
                    ParseIdentifierList(feature.passes);
                    EndItem();
                    return true;
                }
                if (AcceptWord("forward"))
                {
                    feature.forward = true;
                    EndItem();
                    return true;
                }
                if (AcceptWord("option"))
                {
                    feature.option = true;
                    EndItem();
                    return true;
                }
                if (AcceptWord("auto"))
                {
                    ExpectIdentifier(out feature.autoTexture);
                    EndItem();
                    return true;
                }
                if (AcceptWord("displacement"))
                {
                    ExpectIdentifier(out feature.displacement);
                    EndItem();
                    return true;
                }
                if (AcceptWord("requires"))
                {
                    ParseRequirements(feature.requirements);
                    EndItem();
                    return true;
                }
                if (AcceptWord("parameters"))
                {
                    ParseParameterBlock(feature.parameters);
                    return true;
                }
                return false;
            });
            return feature;
        }

        #endregion Features

        #region Passes

        private PassSyntax ParsePass(CompositionLocation location)
        {
            if (!ExpectIdentifier(out string name))
            {
                Recover();
                return null;
            }
            var pass = new PassSyntax { name = name, location = location };
            ParseBlock(() =>
            {
                CompositionLocation itemLocation = current.location;
                if (AcceptWord("name"))
                {
                    ExpectString(out pass.shaderLabName);
                    EndItem();
                    return true;
                }
                if (AcceptWord("lightmode"))
                {
                    ExpectString(out pass.lightMode);
                    EndItem();
                    return true;
                }
                if (AcceptWord("kind"))
                {
                    ExpectIdentifier(out pass.kind);
                    EndItem();
                    return true;
                }
                if (AcceptWord("state"))
                {
                    ParseStringList(pass.states);
                    EndItem();
                    return true;
                }
                if (AcceptWord("stencil"))
                {
                    ParseBlock(() =>
                    {
                        CompositionLocation entryLocation = current.location;
                        if (current.kind != ECompositionToken.Identifier)
                        {
                            return false;
                        }
                        string key = Advance().text;
                        string value;
                        if (current.kind == ECompositionToken.String || current.kind == ECompositionToken.Identifier || current.kind == ECompositionToken.Number)
                        {
                            value = Advance().text;
                        }
                        else
                        {
                            m_Diagnostics.Error(current.location, "expected a stencil value but found " + Describe(current));
                            Recover();
                            return true;
                        }
                        pass.stencil.Add(new StencilEntrySyntax { key = key, value = value, location = entryLocation });
                        EndItem();
                        return true;
                    });
                    return true;
                }
                if (AcceptWord("pragmas"))
                {
                    ParseStringList(pass.pragmas);
                    EndItem();
                    return true;
                }
                if (AcceptWord("define"))
                {
                    ParseIdentifierList(pass.defines);
                    EndItem();
                    return true;
                }
                if (AcceptWord("stages"))
                {
                    ParseIdentifierList(pass.stages);
                    EndItem();
                    return true;
                }
                if (AcceptWord("requires"))
                {
                    if (AcceptWord("vertex"))
                    {
                        ParseRequirements(pass.vertexRequirements);
                    }
                    else if (AcceptWord("fragment"))
                    {
                        ParseRequirements(pass.fragmentRequirements);
                    }
                    else
                    {
                        m_Diagnostics.Error(current.location, "expected 'vertex' or 'fragment' after 'requires'");
                    }
                    EndItem();
                    return true;
                }
                if (AcceptWord("include"))
                {
                    var include = new IncludeSyntax { location = itemLocation };
                    if (current.kind == ECompositionToken.String)
                    {
                        include.path = Advance().text;
                    }
                    else
                    {
                        ExpectIdentifier(out include.slot);
                    }
                    pass.includes.Add(include);
                    EndItem();
                    return true;
                }
                if (AcceptWord("tag"))
                {
                    pass.tags.Add(ParseTag(itemLocation));
                    EndItem();
                    return true;
                }
                if (AcceptWord("vertex"))
                {
                    ExpectString(out pass.vertexEntry);
                    EndItem();
                    return true;
                }
                if (AcceptWord("fragment"))
                {
                    ExpectString(out pass.fragmentEntry);
                    EndItem();
                    return true;
                }
                return false;
            });
            return pass;
        }

        private TagSyntax ParseTag(CompositionLocation location)
        {
            var tag = new TagSyntax { location = location };
            ExpectString(out tag.key);
            ExpectSymbol("=");
            ExpectString(out tag.value);
            return tag;
        }

        private PassSetSyntax ParsePassSet(CompositionLocation location)
        {
            if (!ExpectIdentifier(out string name))
            {
                Recover();
                return null;
            }
            var passSet = new PassSetSyntax { name = name, location = location };
            ParseBlock(() =>
            {
                do
                {
                    CompositionLocation passLocation = current.location;
                    if (!ExpectIdentifier(out string pass))
                    {
                        Recover();
                        return true;
                    }
                    passSet.passes.Add(pass);
                    passSet.passLocations.Add(passLocation);
                }
                while (AcceptSymbol(","));
                EndItem();
                return true;
            });
            return passSet;
        }

        #endregion Passes

        #region Shader

        private ShaderSyntax ParseShader(CompositionLocation location)
        {
            if (!ExpectString(out string name))
            {
                Recover();
                return null;
            }
            var shader = new ShaderSyntax { name = name, location = location };
            ParseBlock(() =>
            {
                CompositionLocation itemLocation = current.location;
                if (AcceptWord("category"))
                {
                    ExpectIdentifier(out shader.category);
                    EndItem();
                    return true;
                }
                if (AcceptWord("geometry"))
                {
                    shader.geometry = ParseReference(itemLocation);
                    EndItem();
                    return true;
                }
                if (AcceptWord("surface"))
                {
                    shader.surface = ParseReference(itemLocation);
                    EndItem();
                    return true;
                }
                if (AcceptWord("shading"))
                {
                    shader.shading = ParseReference(itemLocation);
                    EndItem();
                    return true;
                }
                if (AcceptWord("feature"))
                {
                    do
                    {
                        ReferenceSyntax reference = ParseReference(current.location);
                        if (reference != null)
                        {
                            shader.features.Add(reference);
                        }
                    }
                    while (AcceptSymbol(","));
                    EndItem();
                    return true;
                }
                if (AcceptWord("passes"))
                {
                    do
                    {
                        ReferenceSyntax reference = ParseReference(current.location);
                        if (reference != null)
                        {
                            shader.passSets.Add(reference);
                        }
                    }
                    while (AcceptSymbol(","));
                    EndItem();
                    return true;
                }
                if (AcceptWord("meshinstancing"))
                {
                    shader.meshInstancing = true;
                    EndItem();
                    return true;
                }
                if (AcceptWord("instancing"))
                {
                    ExpectString(out shader.instancing);
                    EndItem();
                    return true;
                }
                if (AcceptWord("tag"))
                {
                    shader.tags.Add(ParseTag(itemLocation));
                    EndItem();
                    return true;
                }
                if (AcceptWord("dependency"))
                {
                    shader.dependencies.Add(ParseTag(itemLocation));
                    EndItem();
                    return true;
                }
                if (AcceptWord("inspector"))
                {
                    ExpectString(out shader.inspector);
                    EndItem();
                    return true;
                }
                if (AcceptWord("parameters"))
                {
                    ParseParameterBlock(shader.parameters);
                    return true;
                }
                if (AcceptWord("preset"))
                {
                    shader.presets.Add(ParsePreset(itemLocation));
                    return true;
                }
                return false;
            });
            return shader;
        }

        private ReferenceSyntax ParseReference(CompositionLocation location)
        {
            if (!ExpectIdentifier(out string name))
            {
                return null;
            }
            return new ReferenceSyntax { name = name, location = location };
        }

        private PresetSyntax ParsePreset(CompositionLocation location)
        {
            var preset = new PresetSyntax { location = location };
            ExpectString(out preset.name);
            ParseBlock(() =>
            {
                CompositionLocation itemLocation = current.location;
                if (AcceptWord("feature"))
                {
                    var feature = new PresetFeatureSyntax { location = itemLocation };
                    ExpectIdentifier(out feature.feature);
                    if (current.kind == ECompositionToken.Identifier)
                    {
                        feature.keyword = Advance().text;
                    }
                    preset.features.Add(feature);
                    EndItem();
                    return true;
                }
                if (current.kind == ECompositionToken.Identifier)
                {
                    var assignment = new PresetAssignmentSyntax { location = itemLocation, parameter = Advance().text };
                    if (ExpectSymbol("="))
                    {
                        assignment.value = ParseValue();
                    }
                    preset.assignments.Add(assignment);
                    EndItem();
                    return true;
                }
                return false;
            });
            return preset;
        }

        #endregion Shader
    }
}
