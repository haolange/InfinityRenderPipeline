using System.Collections.Generic;
using System.Globalization;

namespace InfinityTech.Rendering.ShaderComposition
{
    // Binds a shader declaration to the library: components, features, passes, parameters, presets and dependencies.
    // Every unresolved reference or inconsistent declaration is reported where it was written.
    internal sealed class CompositionResolver
    {
        private static readonly string[] s_TextureDefaults = { "white", "black", "grey", "gray", "bump", "red", "linearGrey" };
        private static readonly string[] s_Stages = { "coverage", "surface", "shading" };
        private static readonly string[] s_Slots = { "material", "geometry", "surface", "shading" };

        private readonly CompositionLibrary m_Library;
        private readonly ICompositionSourceProvider m_Provider;
        private readonly CompositionDiagnostics m_Diagnostics;
        private readonly List<CompositionInput> m_DependencyInputs = new List<CompositionInput>();

        internal CompositionResolver(CompositionLibrary library, ICompositionSourceProvider provider, CompositionDiagnostics diagnostics)
        {
            m_Library = library;
            m_Provider = provider;
            m_Diagnostics = diagnostics;
        }

        internal IReadOnlyList<CompositionInput> dependencyInputs => m_DependencyInputs;

        internal ShaderModel Resolve(string path)
        {
            var fileLocation = new CompositionLocation(path, 1, 1);
            ShaderSyntax syntax = null;
            foreach (ShaderSyntax candidate in m_Library.shaders)
            {
                if (candidate.location.path != path)
                {
                    continue;
                }
                if (syntax != null)
                {
                    m_Diagnostics.Error(candidate.location, "a shader file declares one shader; the first is at " + syntax.location);
                    continue;
                }
                syntax = candidate;
            }
            if (syntax == null)
            {
                m_Diagnostics.Error(fileLocation, "the file declares no shader");
                return null;
            }

            var shader = new ShaderModel
            {
                name = syntax.name,
                path = path,
                category = syntax.category,
                meshInstancing = syntax.meshInstancing,
                instancing = syntax.instancing,
                inspector = syntax.inspector
            };
            if (string.IsNullOrEmpty(shader.name))
            {
                m_Diagnostics.Error(syntax.location, "the shader needs a name");
            }
            if (string.IsNullOrEmpty(shader.category))
            {
                m_Diagnostics.Error(syntax.location, "the shader needs a category");
            }

            // Components

            if (syntax.geometry == null)
            {
                m_Diagnostics.Error(syntax.location, "the shader needs a geometry");
            }
            else
            {
                shader.geometry = ResolveComponent(m_Library.geometries, syntax.geometry, "geometry", CompositionRequirements.vertex);
            }
            if (syntax.surface == null)
            {
                m_Diagnostics.Error(syntax.location, "the shader needs a surface");
            }
            else
            {
                shader.surface = ResolveComponent(m_Library.surfaces, syntax.surface, "surface", CompositionRequirements.fragment);
            }
            if (syntax.shading != null)
            {
                shader.shading = ResolveComponent(m_Library.shadings, syntax.shading, "shading", CompositionRequirements.fragment);
            }

            // Parameters

            int order = 0;
            AddParameters(shader, syntax.parameters, null, ref order);
            AddComponentParameters(shader, syntax.geometry, m_Library.geometries, ref order);
            AddComponentParameters(shader, syntax.surface, m_Library.surfaces, ref order);
            AddComponentParameters(shader, syntax.shading, m_Library.shadings, ref order);

            // Features

            var featureNames = new HashSet<string>();
            var keywordOwners = new Dictionary<string, string>();
            foreach (ReferenceSyntax reference in syntax.features)
            {
                if (!m_Library.features.TryGetValue(reference.name, out FeatureSyntax featureSyntax))
                {
                    m_Diagnostics.Error(reference.location, "unknown feature '" + reference.name + "'");
                    continue;
                }
                if (!featureNames.Add(reference.name))
                {
                    m_Diagnostics.Error(reference.location, "feature '" + reference.name + "' is listed twice");
                    continue;
                }
                FeatureModel feature = ResolveFeature(featureSyntax);
                foreach (string keyword in feature.keywords)
                {
                    if (keywordOwners.TryGetValue(keyword, out string owner))
                    {
                        m_Diagnostics.Error(featureSyntax.location, "keyword " + keyword + " is already declared by feature '" + owner + "'");
                        continue;
                    }
                    keywordOwners.Add(keyword, feature.name);
                }
                shader.features.Add(feature);
                AddParameters(shader, featureSyntax.parameters, feature.name, ref order);
            }

            ValidateParameterReferences(shader);
            foreach (FeatureModel feature in shader.features)
            {
                if (feature.autoTexture != null
                    && (!shader.parameterByName.TryGetValue(feature.autoTexture, out ParameterModel texture) || !texture.isTexture))
                {
                    m_Diagnostics.Error(feature.location, "auto texture '" + feature.autoTexture + "' of feature '" + feature.name + "' is not a texture parameter of the shader");
                }
                if (feature.displacement != null
                    && (!shader.parameterByName.TryGetValue(feature.displacement, out ParameterModel bound) || bound.type != EParameterType.Float))
                {
                    m_Diagnostics.Error(feature.location, "displacement '" + feature.displacement + "' of feature '" + feature.name + "' is not a float parameter of the shader");
                }
            }

            // Passes

            var lightModes = new Dictionary<string, string>();
            var passNames = new HashSet<string>();
            foreach (ReferenceSyntax reference in syntax.passSets)
            {
                // A reference names a passset or a single pass.
                if (m_Library.passSets.TryGetValue(reference.name, out PassSetSyntax passSet))
                {
                    for (int index = 0; index < passSet.passes.Count; ++index)
                    {
                        SelectPass(passSet.passes[index], passSet.passLocations[index], shader, passNames, lightModes);
                    }
                }
                else if (m_Library.passes.ContainsKey(reference.name))
                {
                    SelectPass(reference.name, reference.location, shader, passNames, lightModes);
                }
                else
                {
                    m_Diagnostics.Error(reference.location, "unknown pass or passset '" + reference.name + "'");
                }
            }
            if (shader.passes.Count == 0)
            {
                m_Diagnostics.Error(syntax.location, "the shader selects no pass");
            }
            ValidateFragmentFeatures(shader);

            // Tags, dependencies, presets

            foreach (TagSyntax tag in syntax.tags)
            {
                if (tag.key == "RenderPipeline" || tag.key.StartsWith("Infinity"))
                {
                    m_Diagnostics.Error(tag.location, "tag " + tag.key + " is written by the compiler");
                    continue;
                }
                shader.tags.Add(new TagModel(tag.key, tag.value));
            }
            foreach (TagSyntax dependency in syntax.dependencies)
            {
                ResolveDependency(shader, dependency);
            }
            foreach (PresetSyntax preset in syntax.presets)
            {
                ResolvePreset(shader, preset);
            }
            return shader;
        }

        #region Components

        private ComponentModel ResolveComponent(Dictionary<string, ComponentSyntax> table, ReferenceSyntax reference, string kind, string[] vocabulary)
        {
            if (!table.TryGetValue(reference.name, out ComponentSyntax syntax))
            {
                m_Diagnostics.Error(reference.location, "unknown " + kind + " '" + reference.name + "'");
                return null;
            }
            var component = new ComponentModel { name = syntax.name, kind = syntax.kind, hlsl = syntax.hlsl, subsurfaceKeyword = syntax.subsurfaceKeyword };
            if (string.IsNullOrEmpty(syntax.hlsl))
            {
                m_Diagnostics.Error(syntax.location, kind + " '" + syntax.name + "' needs an hlsl file");
            }
            ResolveRequirements(syntax.requirements, vocabulary, component.requirements, null);
            ResolveRequirements(syntax.coverageRequirements, CompositionRequirements.fragment, component.coverageRequirements, null);
            if (syntax.coverageRequirements.Count > 0 && syntax.kind != EComponentKind.Surface)
            {
                m_Diagnostics.Error(syntax.location, "only a surface declares coverage requirements");
            }
            foreach (string route in syntax.routes)
            {
                if (route == "deferred")
                {
                    component.routesDeferred = true;
                }
                else if (route == "forward")
                {
                    component.routesForward = true;
                }
                else
                {
                    m_Diagnostics.Error(syntax.location, "unknown route '" + route + "' (deferred or forward)");
                }
            }
            if (syntax.kind != EComponentKind.Shading && (syntax.routes.Count > 0 || syntax.subsurfaceKeyword != null))
            {
                m_Diagnostics.Error(syntax.location, "only a shading declares routes and a subsurface keyword");
            }
            if (syntax.kind == EComponentKind.Shading && syntax.routes.Count == 0)
            {
                m_Diagnostics.Error(syntax.location, "shading '" + syntax.name + "' needs routes");
            }
            return component;
        }

        private void ResolveRequirements(List<RequirementSyntax> syntaxes, string[] vocabulary, List<RequirementModel> requirements, List<string> implicitConditions)
        {
            foreach (RequirementSyntax syntax in syntaxes)
            {
                if (System.Array.IndexOf(vocabulary, syntax.name) < 0)
                {
                    m_Diagnostics.Error(syntax.location, "unknown requirement '" + syntax.name + "' (" + string.Join(", ", vocabulary) + ")");
                    continue;
                }
                var conditions = new List<string>(syntax.conditions);
                if (implicitConditions != null && conditions.Count == 0)
                {
                    conditions.AddRange(implicitConditions);
                }
                requirements.Add(new RequirementModel(syntax.name, conditions));
            }
        }

        private void AddComponentParameters(ShaderModel shader, ReferenceSyntax reference, Dictionary<string, ComponentSyntax> table, ref int order)
        {
            if (reference != null && table.TryGetValue(reference.name, out ComponentSyntax syntax))
            {
                AddParameters(shader, syntax.parameters, null, ref order);
            }
        }

        #endregion Components

        #region Parameters

        private void AddParameters(ShaderModel shader, List<ParameterGroupSyntax> groups, string feature, ref int order)
        {
            foreach (ParameterGroupSyntax group in groups)
            {
                for (int index = 0; index < group.repeat; ++index)
                {
                    string indexText = index.ToString(CultureInfo.InvariantCulture);
                    foreach (ParameterSyntax syntax in group.parameters)
                    {
                        if (group.repeat > 1 && !syntax.name.Contains(CompositionLexer.IndexPlaceholder))
                        {
                            if (index == 0)
                            {
                                m_Diagnostics.Error(syntax.location, "a parameter of a repeated group needs " + CompositionLexer.IndexPlaceholder + " in its name");
                            }
                            continue;
                        }
                        ParameterModel parameter = ResolveParameter(syntax, indexText);
                        parameter.group = Expand(group.name, indexText);
                        parameter.feature = feature;
                        parameter.declarationOrder = order;
                        order += 1;
                        if (shader.parameterByName.TryGetValue(parameter.name, out ParameterModel existing))
                        {
                            m_Diagnostics.Error(syntax.location, "parameter " + parameter.name + " is already declared at " + existing.location);
                            continue;
                        }
                        shader.parameters.Add(parameter);
                        shader.parameterByName.Add(parameter.name, parameter);
                    }
                }
            }
        }

        // A fragment-only keyword is undefined in the vertex program, so a stage input it switches would give the two
        // stages different Varyings.
        private void ValidateFragmentFeatures(ShaderModel shader)
        {
            var conditioned = new HashSet<string>();
            void Collect(List<RequirementModel> requirements)
            {
                foreach (RequirementModel requirement in requirements)
                {
                    conditioned.UnionWith(requirement.conditions);
                }
            }
            foreach (ComponentModel component in new[] { shader.geometry, shader.surface, shader.shading })
            {
                if (component != null)
                {
                    Collect(component.requirements);
                    Collect(component.coverageRequirements);
                }
            }
            foreach (PassModel pass in shader.passes)
            {
                Collect(pass.vertexRequirements);
                Collect(pass.fragmentRequirements);
            }
            foreach (FeatureModel feature in shader.features)
            {
                if (!feature.fragmentOnly)
                {
                    continue;
                }
                foreach (string keyword in feature.keywords)
                {
                    if (conditioned.Contains(keyword))
                    {
                        m_Diagnostics.Error(feature.location, "keyword " + keyword + " of fragment-only feature '" + feature.name + "' switches a stage input; use stage all");
                    }
                }
            }
        }

        private void SelectPass(string passName, CompositionLocation location, ShaderModel shader, HashSet<string> passNames, Dictionary<string, string> lightModes)
        {
            if (!m_Library.passes.TryGetValue(passName, out PassSyntax passSyntax))
            {
                m_Diagnostics.Error(location, "unknown pass '" + passName + "'");
                return;
            }
            if (!passNames.Add(passName))
            {
                m_Diagnostics.Error(location, "pass '" + passName + "' is selected twice");
                return;
            }
            PassModel pass = ResolvePass(passSyntax, shader);
            if (!string.IsNullOrEmpty(pass.lightMode))
            {
                if (lightModes.TryGetValue(pass.lightMode, out string other))
                {
                    m_Diagnostics.Error(passSyntax.location, "LightMode " + pass.lightMode + " is already used by pass '" + other + "'");
                }
                else
                {
                    lightModes.Add(pass.lightMode, passName);
                }
            }
            shader.passes.Add(pass);
        }

        private static string Expand(string text, string index)
        {
            return text == null ? null : text.Replace(CompositionLexer.IndexPlaceholder, index);
        }

        private ParameterModel ResolveParameter(ParameterSyntax syntax, string index)
        {
            var parameter = new ParameterModel
            {
                name = Expand(syntax.name, index),
                display = Expand(syntax.display, index),
                type = syntax.type,
                hasRange = syntax.hasRange,
                rangeMinimum = syntax.rangeMinimum,
                rangeMaximum = syntax.rangeMaximum,
                flags = syntax.flags,
                samplerSource = Expand(syntax.samplerSource, index),
                tooltip = syntax.tooltip,
                location = syntax.location
            };
            parameter.enumOptions.AddRange(syntax.enumOptions);

            // Flags

            bool texture = parameter.isTexture;
            if (!texture && (parameter.HasFlag(EParameterFlags.ScaleOffset) || parameter.HasFlag(EParameterFlags.Normal) || parameter.samplerSource != null))
            {
                m_Diagnostics.Error(syntax.location, "scaleoffset, normal and sampler apply to textures only");
            }
            if (parameter.HasFlag(EParameterFlags.Hdr) && parameter.type != EParameterType.Color)
            {
                m_Diagnostics.Error(syntax.location, "hdr applies to colors only");
            }
            if (parameter.hasRange && parameter.type != EParameterType.Float && parameter.type != EParameterType.Integer)
            {
                m_Diagnostics.Error(syntax.location, "range applies to float and int parameters only");
            }
            if (parameter.hasRange && parameter.rangeMinimum > parameter.rangeMaximum)
            {
                m_Diagnostics.Error(syntax.location, "range minimum exceeds its maximum");
            }
            if (parameter.type == EParameterType.Enum && parameter.enumOptions.Count < 2)
            {
                m_Diagnostics.Error(syntax.location, "an enum needs at least two options");
            }
            if (parameter.HasFlag(EParameterFlags.Engine) && parameter.HasFlag(EParameterFlags.State))
            {
                m_Diagnostics.Error(syntax.location, "a parameter is either engine-provided or state, not both");
            }

            // Default

            ValueSyntax value = syntax.defaultValue;
            if (texture)
            {
                parameter.defaultTexture = parameter.HasFlag(EParameterFlags.Normal) ? "bump" : "white";
                if (parameter.type == EParameterType.TextureCube)
                {
                    parameter.defaultTexture = string.Empty;
                }
                if (value != null)
                {
                    if (value.identifier == null || System.Array.IndexOf(s_TextureDefaults, value.identifier) < 0)
                    {
                        m_Diagnostics.Error(value.location, "a texture default is one of " + string.Join(", ", s_TextureDefaults));
                    }
                    else
                    {
                        parameter.defaultTexture = value.identifier;
                    }
                }
                return parameter;
            }
            if (value == null)
            {
                if (parameter.type == EParameterType.Color)
                {
                    parameter.defaultNumbers[3] = 1;
                }
                return parameter;
            }
            if (value.identifier != null)
            {
                m_Diagnostics.Error(value.location, "expected a numeric default for " + parameter.name);
                return parameter;
            }
            int count = parameter.componentCount;
            bool colorWithoutAlpha = parameter.type == EParameterType.Color && value.numbers.Count == 3;
            if (value.numbers.Count != count && !colorWithoutAlpha)
            {
                m_Diagnostics.Error(value.location, parameter.name + " expects " + count + " default value(s)");
                return parameter;
            }
            for (int component = 0; component < value.numbers.Count; ++component)
            {
                parameter.defaultNumbers[component] = value.numbers[component];
            }
            if (colorWithoutAlpha)
            {
                parameter.defaultNumbers[3] = 1;
            }
            if (parameter.type == EParameterType.Enum && (parameter.defaultNumbers[0] < 0 || parameter.defaultNumbers[0] >= parameter.enumOptions.Count || parameter.defaultNumbers[0] != (int)parameter.defaultNumbers[0]))
            {
                m_Diagnostics.Error(value.location, "the default of enum " + parameter.name + " is not one of its option indices");
            }
            if (parameter.type == EParameterType.Toggle && parameter.defaultNumbers[0] != 0 && parameter.defaultNumbers[0] != 1)
            {
                m_Diagnostics.Error(value.location, "the default of toggle " + parameter.name + " is 0 or 1");
            }
            if (parameter.hasRange && (parameter.defaultNumbers[0] < parameter.rangeMinimum || parameter.defaultNumbers[0] > parameter.rangeMaximum))
            {
                m_Diagnostics.Error(value.location, "the default of " + parameter.name + " is outside its range");
            }
            return parameter;
        }

        private void ValidateParameterReferences(ShaderModel shader)
        {
            foreach (ParameterModel parameter in shader.parameters)
            {
                if (parameter.samplerSource == null)
                {
                    continue;
                }
                if (!shader.parameterByName.TryGetValue(parameter.samplerSource, out ParameterModel source) || !source.isTexture)
                {
                    m_Diagnostics.Error(parameter.location, "sampler source " + parameter.samplerSource + " is not a texture parameter of the shader");
                    continue;
                }
                if (source.samplerSource != null)
                {
                    m_Diagnostics.Error(parameter.location, "sampler source " + parameter.samplerSource + " borrows a sampler itself");
                }
                if (source.HasFlag(EParameterFlags.Engine) != parameter.HasFlag(EParameterFlags.Engine))
                {
                    m_Diagnostics.Error(parameter.location, "a material texture and an engine texture cannot share a sampler");
                }
            }
        }

        #endregion Parameters

        #region Features

        private FeatureModel ResolveFeature(FeatureSyntax syntax)
        {
            var feature = new FeatureModel
            {
                name = syntax.name,
                display = syntax.display ?? syntax.name,
                forward = syntax.forward,
                option = syntax.option,
                autoTexture = syntax.autoTexture,
                displacement = syntax.displacement,
                location = syntax.location
            };
            feature.keywords.AddRange(syntax.keywords);
            feature.options.AddRange(syntax.options);
            if (feature.keywords.Count == 0)
            {
                m_Diagnostics.Error(syntax.location, "feature '" + syntax.name + "' needs at least one keyword");
            }
            foreach (string keyword in feature.keywords)
            {
                if (!keyword.StartsWith("_") || keyword.ToUpperInvariant() != keyword)
                {
                    m_Diagnostics.Error(syntax.location, "feature keyword " + keyword + " must be upper case and start with '_'");
                }
            }
            if (feature.options.Count != 0 && feature.options.Count != feature.keywords.Count)
            {
                m_Diagnostics.Error(syntax.location, "feature '" + syntax.name + "' names " + feature.options.Count + " options for " + feature.keywords.Count + " keywords");
            }
            if (feature.autoTexture != null && feature.keywords.Count != 1)
            {
                m_Diagnostics.Error(syntax.location, "an auto feature has exactly one keyword");
            }
            switch (syntax.owner)
            {
                case "material":
                    feature.owner = EKeywordOwner.Material;
                    break;
                case "engine":
                    feature.owner = EKeywordOwner.Engine;
                    break;
                default:
                    m_Diagnostics.Error(syntax.location, "unknown owner '" + syntax.owner + "' (material or engine)");
                    break;
            }
            switch (syntax.stage)
            {
                case "all":
                    break;
                case "fragment":
                    feature.fragmentOnly = true;
                    break;
                default:
                    m_Diagnostics.Error(syntax.location, "unknown stage '" + syntax.stage + "' (all or fragment)");
                    break;
            }
            if (syntax.passes.Count == 0)
            {
                m_Diagnostics.Error(syntax.location, "feature '" + syntax.name + "' needs passes");
            }
            foreach (string kind in syntax.passes)
            {
                if (kind == "all")
                {
                    feature.passKinds.UnionWith(CompositionPassKinds.all);
                    continue;
                }
                if (!CompositionPassKinds.IsKnown(kind))
                {
                    m_Diagnostics.Error(syntax.location, "unknown pass kind '" + kind + "' (" + string.Join(", ", CompositionPassKinds.all) + ", all)");
                    continue;
                }
                feature.passKinds.Add(kind);
            }
            if (feature.fragmentOnly && syntax.requirements.Count > 0)
            {
                m_Diagnostics.Error(syntax.location, "a fragment-only feature cannot change stage inputs; use stage all");
            }
            if (feature.fragmentOnly && feature.displacement != null)
            {
                m_Diagnostics.Error(syntax.location, "a fragment-only feature cannot displace vertices; use stage all");
            }
            ResolveRequirements(syntax.requirements, CompositionRequirements.fragment, feature.requirements, feature.keywords);
            return feature;
        }

        #endregion Features

        #region Passes

        private PassModel ResolvePass(PassSyntax syntax, ShaderModel shader)
        {
            var pass = new PassModel
            {
                declaration = syntax.name,
                shaderLabName = syntax.shaderLabName,
                lightMode = syntax.lightMode,
                kind = syntax.kind,
                vertexEntry = syntax.vertexEntry ?? "SurfaceVertex",
                fragmentEntry = syntax.fragmentEntry ?? "SurfaceFragment"
            };
            if (string.IsNullOrEmpty(pass.shaderLabName))
            {
                m_Diagnostics.Error(syntax.location, "pass '" + syntax.name + "' needs a name");
            }
            if (string.IsNullOrEmpty(pass.kind) || !CompositionPassKinds.IsKnown(pass.kind))
            {
                m_Diagnostics.Error(syntax.location, "pass '" + syntax.name + "' needs a kind (" + string.Join(", ", CompositionPassKinds.all) + ")");
            }
            pass.states.AddRange(syntax.states);
            foreach (StencilEntrySyntax entry in syntax.stencil)
            {
                pass.stencil.Add(new StencilEntry { key = entry.key, value = entry.value });
            }
            pass.pragmas.AddRange(syntax.pragmas);
            pass.defines.AddRange(syntax.defines);
            foreach (string stage in syntax.stages)
            {
                if (System.Array.IndexOf(s_Stages, stage) < 0)
                {
                    m_Diagnostics.Error(syntax.location, "unknown stage '" + stage + "' (coverage, surface, shading)");
                    continue;
                }
                pass.stages.Add(stage);
            }
            ResolveRequirements(syntax.vertexRequirements, CompositionRequirements.vertex, pass.vertexRequirements, null);
            ResolveRequirements(syntax.fragmentRequirements, CompositionRequirements.fragment, pass.fragmentRequirements, null);
            foreach (IncludeSyntax include in syntax.includes)
            {
                if (include.slot != null)
                {
                    if (System.Array.IndexOf(s_Slots, include.slot) < 0)
                    {
                        m_Diagnostics.Error(include.location, "unknown include slot '" + include.slot + "' (material, geometry, surface, shading)");
                        continue;
                    }
                    if (include.slot == "shading" && shader.shading == null && syntax.stages.Contains("shading"))
                    {
                        m_Diagnostics.Error(include.location, "pass '" + syntax.name + "' needs a shading but the shader declares none");
                        continue;
                    }
                }
                pass.includes.Add(new IncludeModel { path = include.path, slot = include.slot });
            }
            if (pass.stages.Contains("shading") && shader.shading == null)
            {
                m_Diagnostics.Error(syntax.location, "pass '" + syntax.name + "' shades but the shader declares no shading");
            }
            foreach (TagSyntax tag in syntax.tags)
            {
                if (tag.key == "LightMode")
                {
                    m_Diagnostics.Error(tag.location, "LightMode is declared with lightmode");
                    continue;
                }
                pass.tags.Add(new TagModel(tag.key, tag.value));
            }
            return pass;
        }

        #endregion Passes

        #region Dependencies and presets

        private void ResolveDependency(ShaderModel shader, TagSyntax syntax)
        {
            if (!m_Provider.TryRead(syntax.value, out string text))
            {
                m_Diagnostics.Error(syntax.location, "cannot read dependency '" + syntax.value + "'");
                return;
            }
            m_DependencyInputs.Add(new CompositionInput(syntax.value, text));
            var local = new CompositionDiagnostics();
            CompositionFileSyntax file = CompositionParser.Parse(syntax.value, text, local);
            string name = null;
            foreach (DeclarationSyntax declaration in file.declarations)
            {
                if (declaration is ShaderSyntax dependency)
                {
                    name = dependency.name;
                    break;
                }
            }
            if (name == null)
            {
                m_Diagnostics.Error(syntax.location, "dependency '" + syntax.value + "' declares no shader");
                return;
            }
            shader.dependencies.Add(new DependencyModel { key = syntax.key, path = syntax.value, shaderName = name });
        }

        private void ResolvePreset(ShaderModel shader, PresetSyntax syntax)
        {
            var preset = new PresetModel { name = syntax.name };
            if (string.IsNullOrEmpty(preset.name))
            {
                m_Diagnostics.Error(syntax.location, "a preset needs a name");
            }
            foreach (PresetModel existing in shader.presets)
            {
                if (existing.name == preset.name)
                {
                    m_Diagnostics.Error(syntax.location, "preset '" + preset.name + "' is declared twice");
                }
            }
            foreach (PresetFeatureSyntax entry in syntax.features)
            {
                FeatureModel feature = shader.features.Find(candidate => candidate.name == entry.feature);
                if (feature == null)
                {
                    m_Diagnostics.Error(entry.location, "preset '" + preset.name + "' names feature '" + entry.feature + "' that the shader does not list");
                    continue;
                }
                if (feature.autoTexture != null)
                {
                    m_Diagnostics.Error(entry.location, "feature '" + feature.name + "' follows its texture and cannot be set by a preset");
                    continue;
                }
                string keyword = entry.keyword;
                if (keyword == null)
                {
                    if (feature.keywords.Count != 1)
                    {
                        m_Diagnostics.Error(entry.location, "feature '" + feature.name + "' has several keywords; the preset must name one");
                        continue;
                    }
                    keyword = feature.keywords[0];
                }
                else if (!feature.keywords.Contains(keyword))
                {
                    m_Diagnostics.Error(entry.location, "keyword " + keyword + " is not a keyword of feature '" + feature.name + "'");
                    continue;
                }
                preset.keywords.Add(new KeyValuePair<string, string>(feature.name, keyword));
            }
            foreach (PresetAssignmentSyntax assignment in syntax.assignments)
            {
                if (!shader.parameterByName.TryGetValue(assignment.parameter, out ParameterModel parameter))
                {
                    m_Diagnostics.Error(assignment.location, "preset '" + preset.name + "' assigns unknown parameter " + assignment.parameter);
                    continue;
                }
                if (parameter.isTexture || assignment.value == null || assignment.value.identifier != null)
                {
                    m_Diagnostics.Error(assignment.location, "a preset assigns numbers to non-texture parameters");
                    continue;
                }
                int count = parameter.componentCount;
                bool colorWithoutAlpha = parameter.type == EParameterType.Color && assignment.value.numbers.Count == 3;
                if (assignment.value.numbers.Count != count && !colorWithoutAlpha)
                {
                    m_Diagnostics.Error(assignment.location, parameter.name + " expects " + count + " value(s)");
                    continue;
                }
                var values = new float[4];
                for (int component = 0; component < assignment.value.numbers.Count; ++component)
                {
                    values[component] = assignment.value.numbers[component];
                }
                if (colorWithoutAlpha)
                {
                    values[3] = 1;
                }
                preset.assignments.Add(new KeyValuePair<string, float[]>(parameter.name, values));
            }
            shader.presets.Add(preset);
        }

        #endregion Dependencies and presets
    }
}
