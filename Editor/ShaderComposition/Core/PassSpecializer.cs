using System.Collections.Generic;
using System.Text;

namespace InfinityTech.Rendering.ShaderComposition
{
    // Writes one pass: render state, the keywords that reach it, the stage inputs its active stages require and the
    // includes in the pass's order, with the material block in its slot.
    internal static class PassSpecializer
    {
        internal static void WritePass(ShaderLabWriter writer, ShaderModel shader, PassModel pass, CompositionDiagnostics diagnostics, CompositionLocation location)
        {
            writer.Open("Pass");
            writer.Line("Name " + ShaderLabWriter.Quote(pass.shaderLabName));
            WritePassTags(writer, pass);
            foreach (string state in pass.states)
            {
                writer.Line(ResolveState(state, shader, diagnostics, location));
            }
            if (pass.stencil.Count > 0)
            {
                writer.Open("Stencil");
                foreach (StencilEntry entry in pass.stencil)
                {
                    writer.Line(entry.key + " " + ResolveState(entry.value, shader, diagnostics, location));
                }
                writer.Close();
            }
            writer.Blank();
            writer.Line("HLSLPROGRAM");
            foreach (string pragma in Pragmas(shader, pass))
            {
                writer.Line("#pragma " + pragma);
            }
            foreach (string line in Defines(shader, pass))
            {
                writer.Line(line);
            }
            foreach (IncludeModel include in pass.includes)
            {
                if (include.path != null)
                {
                    writer.Line("#include " + ShaderLabWriter.Quote(include.path));
                    continue;
                }
                switch (include.slot)
                {
                    case "material":
                        MaterialLayout.WriteProgramDeclarations(writer, shader);
                        break;
                    case "geometry":
                        WriteComponentInclude(writer, shader.geometry);
                        break;
                    case "surface":
                        WriteComponentInclude(writer, shader.surface);
                        break;
                    case "shading":
                        WriteComponentInclude(writer, shader.shading);
                        break;
                }
            }
            writer.Line("ENDHLSL");
            writer.Close();
        }

        private static void WriteComponentInclude(ShaderLabWriter writer, ComponentModel component)
        {
            if (component != null && !string.IsNullOrEmpty(component.hlsl))
            {
                writer.Line("#include " + ShaderLabWriter.Quote(component.hlsl));
            }
        }

        private static void WritePassTags(ShaderLabWriter writer, PassModel pass)
        {
            var tags = new List<TagModel>();
            if (!string.IsNullOrEmpty(pass.lightMode))
            {
                tags.Add(new TagModel("LightMode", pass.lightMode));
            }
            tags.AddRange(pass.tags);
            if (tags.Count > 0)
            {
                writer.Line("Tags { " + JoinTags(tags) + " }");
            }
        }

        internal static string JoinTags(List<TagModel> tags)
        {
            var parts = new List<string>(tags.Count);
            foreach (TagModel tag in tags)
            {
                parts.Add(ShaderLabWriter.Quote(tag.key) + " = " + ShaderLabWriter.Quote(tag.value));
            }
            return string.Join(" ", parts);
        }

        // "[_Property|Fallback]" reads the material property when the shader declares it, else writes the fallback.
        // "[_Property]" requires the property.
        internal static string ResolveState(string state, ShaderModel shader, CompositionDiagnostics diagnostics, CompositionLocation location)
        {
            var builder = new StringBuilder(state.Length);
            int position = 0;
            while (position < state.Length)
            {
                int open = state.IndexOf('[', position);
                if (open < 0)
                {
                    builder.Append(state, position, state.Length - position);
                    break;
                }
                int close = state.IndexOf(']', open);
                if (close < 0)
                {
                    diagnostics.Error(location, "unterminated '[' in render state \"" + state + "\"");
                    builder.Append(state, position, state.Length - position);
                    break;
                }
                builder.Append(state, position, open - position);
                string body = state.Substring(open + 1, close - open - 1);
                int bar = body.IndexOf('|');
                string property = bar < 0 ? body : body.Substring(0, bar);
                string fallback = bar < 0 ? null : body.Substring(bar + 1);
                if (shader.parameterByName.ContainsKey(property))
                {
                    builder.Append('[').Append(property).Append(']');
                }
                else if (fallback != null)
                {
                    builder.Append(fallback);
                }
                else
                {
                    diagnostics.Error(location, "render state \"" + state + "\" reads " + property + ", which the shader does not declare");
                }
                position = close + 1;
            }
            return builder.ToString();
        }

        internal static List<string> Pragmas(ShaderModel shader, PassModel pass)
        {
            var pragmas = new List<string>
            {
                "target 4.5",
                "vertex " + pass.vertexEntry,
                "fragment " + pass.fragmentEntry
            };
            if (!string.IsNullOrEmpty(shader.instancing))
            {
                pragmas.Add("multi_compile_instancing");
                pragmas.Add("instancing_options " + shader.instancing);
            }
            pragmas.AddRange(pass.pragmas);
            foreach (FeatureModel feature in shader.features)
            {
                if (!feature.ReachesPass(pass.kind))
                {
                    continue;
                }
                string directive = feature.owner == EKeywordOwner.Engine ? "multi_compile_local" : "shader_feature_local";
                if (feature.fragmentOnly)
                {
                    directive += "_fragment";
                }
                pragmas.Add(directive + " _ " + string.Join(" ", feature.keywords));
            }
            return pragmas;
        }

        internal static List<string> Defines(ShaderModel shader, PassModel pass)
        {
            var lines = new List<string>
            {
                "#define INFINITY_PASS_" + pass.kind.ToUpperInvariant() + " 1"
            };
            foreach (string define in pass.defines)
            {
                lines.Add("#define " + define + " 1");
            }
            if (shader.meshInstancing)
            {
                lines.Add("#define INFINITY_MESH_INSTANCING 1");
            }

            var vertex = new Dictionary<string, List<string>>();
            var fragment = new Dictionary<string, List<string>>();
            var vertexOrder = new List<string>();
            var fragmentOrder = new List<string>();
            if (shader.geometry != null)
            {
                Merge(vertex, vertexOrder, shader.geometry.requirements);
            }
            Merge(vertex, vertexOrder, pass.vertexRequirements);
            Merge(fragment, fragmentOrder, pass.fragmentRequirements);
            if (pass.stages.Contains("coverage") && shader.surface != null)
            {
                Merge(fragment, fragmentOrder, shader.surface.coverageRequirements);
            }
            if (pass.stages.Contains("surface") && shader.surface != null)
            {
                Merge(fragment, fragmentOrder, shader.surface.requirements);
                foreach (FeatureModel feature in shader.features)
                {
                    if (feature.ReachesPass(pass.kind))
                    {
                        Merge(fragment, fragmentOrder, feature.requirements);
                    }
                }
            }
            if (pass.stages.Contains("shading") && shader.shading != null)
            {
                Merge(fragment, fragmentOrder, shader.shading.requirements);
            }
            HashSet<string> declared = DeclaredKeywords(shader, pass);
            foreach (string name in vertexOrder)
            {
                Emit(lines, CompositionRequirements.AttributeDefine(name), vertex[name], declared);
            }
            foreach (string name in fragmentOrder)
            {
                Emit(lines, CompositionRequirements.VaryingDefine(name), fragment[name], declared);
            }
            return lines;
        }

        // The keywords this pass compiles variants for: its own pragmas and every feature that reaches it. A requirement
        // condition naming any other keyword can never hold in this pass.
        private static HashSet<string> DeclaredKeywords(ShaderModel shader, PassModel pass)
        {
            var declared = new HashSet<string>();
            foreach (string pragma in pass.pragmas)
            {
                string[] words = pragma.Split(new[] { ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
                for (int index = 1; index < words.Length; ++index)
                {
                    declared.Add(words[index]);
                }
            }
            foreach (FeatureModel feature in shader.features)
            {
                if (feature.ReachesPass(pass.kind))
                {
                    declared.UnionWith(feature.keywords);
                }
            }
            return declared;
        }

        // An unconditional requirement is stored as null; otherwise the union of the keywords that switch it on.
        private static void Merge(Dictionary<string, List<string>> table, List<string> order, List<RequirementModel> requirements)
        {
            foreach (RequirementModel requirement in requirements)
            {
                if (!table.TryGetValue(requirement.name, out List<string> conditions))
                {
                    order.Add(requirement.name);
                    table.Add(requirement.name, requirement.unconditional ? null : new List<string>(requirement.conditions));
                    continue;
                }
                if (conditions == null)
                {
                    continue;
                }
                if (requirement.unconditional)
                {
                    table[requirement.name] = null;
                    continue;
                }
                foreach (string keyword in requirement.conditions)
                {
                    if (!conditions.Contains(keyword))
                    {
                        conditions.Add(keyword);
                    }
                }
            }
        }

        private static void Emit(List<string> lines, string define, List<string> conditions, HashSet<string> declared)
        {
            if (conditions == null)
            {
                lines.Add("#define " + define + " 1");
                return;
            }
            var tests = new List<string>(conditions.Count);
            foreach (string keyword in conditions)
            {
                if (declared.Contains(keyword))
                {
                    tests.Add("defined(" + keyword + ")");
                }
            }
            if (tests.Count == 0)
            {
                return;
            }
            lines.Add("#if " + string.Join(" || ", tests));
            lines.Add("#define " + define + " 1");
            lines.Add("#endif");
        }
    }
}
