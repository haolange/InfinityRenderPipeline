using System.Globalization;
using System.Text;

namespace InfinityTech.Rendering.ShaderComposition
{
    // Indented text with Unix line endings; the generated shader is identical on every platform.
    internal sealed class ShaderLabWriter
    {
        private const string k_Indent = "    ";

        private readonly StringBuilder m_Builder = new StringBuilder(16384);
        private int m_Depth;

        internal void Line(string text)
        {
            if (text.Length > 0)
            {
                for (int level = 0; level < m_Depth; ++level)
                {
                    m_Builder.Append(k_Indent);
                }
                m_Builder.Append(text);
            }
            m_Builder.Append('\n');
        }

        internal void Blank()
        {
            m_Builder.Append('\n');
        }

        internal void Open(string header)
        {
            Line(header);
            Line("{");
            m_Depth += 1;
        }

        internal void Close()
        {
            m_Depth -= 1;
            Line("}");
        }

        public override string ToString()
        {
            return m_Builder.ToString();
        }

        // Shortest invariant decimal form without an exponent: 1, 0.5, 0.04.
        internal static string Number(float value)
        {
            if (value == 0)
            {
                return "0";
            }
            return value.ToString("0.#########", CultureInfo.InvariantCulture);
        }

        internal static string Quote(string text)
        {
            return "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }
    }
}
