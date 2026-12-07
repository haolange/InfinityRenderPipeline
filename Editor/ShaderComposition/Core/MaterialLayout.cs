using System.Collections.Generic;

namespace InfinityTech.Rendering.ShaderComposition
{
    // The single authority for a shader's material data: its Properties block, the UnityPerMaterial constant buffer
    // that every pass declares byte for byte (SRP Batcher), and the texture and sampler declarations.
    internal static class MaterialLayout
    {
        #region Properties

        internal static void WriteProperties(ShaderLabWriter writer, ShaderModel shader)
        {
            writer.Open("Properties");
            foreach (ParameterModel parameter in shader.parameters)
            {
                writer.Line(PropertyLine(parameter));
            }
            writer.Close();
        }

        private static string PropertyLine(ParameterModel parameter)
        {
            var attributes = new List<string>();
            bool engine = parameter.HasFlag(EParameterFlags.Engine);
            if (parameter.HasFlag(EParameterFlags.Hidden) || engine)
            {
                attributes.Add("[HideInInspector]");
            }
            if (parameter.HasFlag(EParameterFlags.PerRenderer))
            {
                attributes.Add("[PerRendererData]");
            }
            if (parameter.HasFlag(EParameterFlags.Main))
            {
                attributes.Add(parameter.isTexture ? "[MainTexture]" : "[MainColor]");
            }
            if (parameter.HasFlag(EParameterFlags.Hdr))
            {
                attributes.Add("[HDR]");
            }
            if (parameter.HasFlag(EParameterFlags.Gamma))
            {
                attributes.Add("[Gamma]");
            }
            if (parameter.isTexture && !parameter.HasFlag(EParameterFlags.ScaleOffset))
            {
                attributes.Add("[NoScaleOffset]");
            }
            if (parameter.HasFlag(EParameterFlags.Normal))
            {
                attributes.Add("[Normal]");
            }

            string type;
            string value;
            switch (parameter.type)
            {
                case EParameterType.Float:
                case EParameterType.Integer:
                    if (parameter.type == EParameterType.Integer && parameter.hasRange)
                    {
                        attributes.Add("[IntRange]");
                    }
                    type = parameter.hasRange
                        ? "Range(" + ShaderLabWriter.Number(parameter.rangeMinimum) + ", " + ShaderLabWriter.Number(parameter.rangeMaximum) + ")"
                        : "Float";
                    value = ShaderLabWriter.Number(parameter.defaultNumbers[0]);
                    break;
                case EParameterType.Toggle:
                    attributes.Add("[ToggleUI]");
                    type = "Float";
                    value = ShaderLabWriter.Number(parameter.defaultNumbers[0]);
                    break;
                case EParameterType.Enum:
                    attributes.Add("[Enum(" + EnumPairs(parameter) + ")]");
                    type = "Float";
                    value = ShaderLabWriter.Number(parameter.defaultNumbers[0]);
                    break;
                case EParameterType.Color:
                    type = "Color";
                    value = Vector(parameter.defaultNumbers);
                    break;
                case EParameterType.Vector:
                    type = "Vector";
                    value = Vector(parameter.defaultNumbers);
                    break;
                case EParameterType.Texture2D:
                    type = "2D";
                    value = ShaderLabWriter.Quote(parameter.defaultTexture) + " {}";
                    break;
                case EParameterType.Texture2DArray:
                    type = "2DArray";
                    value = ShaderLabWriter.Quote(parameter.defaultTexture) + " {}";
                    break;
                default:
                    type = "Cube";
                    value = ShaderLabWriter.Quote(parameter.defaultTexture) + " {}";
                    break;
            }
            string prefix = attributes.Count > 0 ? string.Join(" ", attributes) + " " : string.Empty;
            return prefix + parameter.name + " (" + ShaderLabWriter.Quote(parameter.display) + ", " + type + ") = " + value;
        }

        private static string EnumPairs(ParameterModel parameter)
        {
            var pairs = new List<string>();
            for (int index = 0; index < parameter.enumOptions.Count; ++index)
            {
                pairs.Add(parameter.enumOptions[index].Replace(",", string.Empty) + ", " + index);
            }
            return string.Join(", ", pairs);
        }

        private static string Vector(float[] numbers)
        {
            return "(" + ShaderLabWriter.Number(numbers[0]) + ", " + ShaderLabWriter.Number(numbers[1]) + ", "
                + ShaderLabWriter.Number(numbers[2]) + ", " + ShaderLabWriter.Number(numbers[3]) + ")";
        }

        #endregion Properties

        #region Program declarations

        // True when the value is read by shader code from UnityPerMaterial.
        internal static bool InConstantBuffer(ParameterModel parameter)
        {
            return !parameter.isTexture && !parameter.HasFlag(EParameterFlags.State) && !parameter.HasFlag(EParameterFlags.Engine);
        }

        // UnityPerMaterial members in their packing order: four-component values first, then scalars, each in declaration
        // order, so no vector straddles a 16-byte register and every pass agrees on the layout.
        internal static List<string> ConstantBufferMembers(ShaderModel shader)
        {
            var vectors = new List<string>();
            var scalars = new List<string>();
            foreach (ParameterModel parameter in shader.parameters)
            {
                if (parameter.isTexture)
                {
                    if (parameter.HasFlag(EParameterFlags.ScaleOffset) && !parameter.HasFlag(EParameterFlags.Engine))
                    {
                        vectors.Add("float4 " + parameter.name + "_ST;");
                    }
                    continue;
                }
                if (!InConstantBuffer(parameter))
                {
                    continue;
                }
                if (parameter.componentCount == 4)
                {
                    vectors.Add("float4 " + parameter.name + ";");
                }
                else
                {
                    scalars.Add("float " + parameter.name + ";");
                }
            }
            var members = new List<string>(vectors.Count + scalars.Count);
            members.AddRange(vectors);
            members.AddRange(scalars);
            return members;
        }

        // A shader whose every value is engine-owned or a render state (terrain) has no UnityPerMaterial buffer.
        internal static void WriteProgramDeclarations(ShaderLabWriter writer, ShaderModel shader)
        {
            List<string> members = ConstantBufferMembers(shader);
            if (members.Count > 0)
            {
                writer.Line("CBUFFER_START(UnityPerMaterial)");
                foreach (string member in members)
                {
                    writer.Line("    " + member);
                }
                writer.Line("CBUFFER_END");
            }
            foreach (ParameterModel parameter in shader.parameters)
            {
                if (!parameter.isTexture || parameter.HasFlag(EParameterFlags.Engine))
                {
                    continue;
                }
                string type = parameter.type == EParameterType.Texture2D ? "Texture2D" : parameter.type == EParameterType.Texture2DArray ? "Texture2DArray" : "TextureCube";
                writer.Line(type + " " + parameter.name + ";");
                if (parameter.samplerSource == null)
                {
                    writer.Line("SamplerState sampler" + parameter.name + ";");
                }
                else
                {
                    writer.Line("#define sampler" + parameter.name + " sampler" + parameter.samplerSource);
                }
            }
        }

        #endregion Program declarations
    }
}
