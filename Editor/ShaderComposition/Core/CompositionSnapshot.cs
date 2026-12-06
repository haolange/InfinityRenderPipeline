using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace InfinityTech.Rendering.ShaderComposition
{
    // A reviewable copy of a generated shader for offline gates (Tests/Editor/ShaderComposition/Snapshots~). The header
    // records the compiler source hash, the importer version and the hash of every composition input; Tools/StaticCheck
    // recomputes both hashes.
    internal static class CompositionSnapshot
    {
        internal const string HeaderTitle = "// Infinity Shader composition snapshot. Regenerate with Infinity > Shaders > Write Composition Snapshots, or Tools/ShaderComposition~.";

        internal static string Format(CompositionResult result, string compilerHash)
        {
            var builder = new StringBuilder(result.shaderLab.Length + 1024);
            builder.Append(HeaderTitle).Append('\n');
            builder.Append("// compiler ").Append(compilerHash).Append('\n');
            builder.Append("// version ").Append(ShaderCompositionCompiler.Version).Append('\n');
            foreach (CompositionInput input in result.inputs)
            {
                builder.Append("// input ").Append(input.path).Append(' ').Append(TextHash(input.text)).Append('\n');
            }
            builder.Append('\n');
            builder.Append(result.shaderLab);
            return builder.ToString();
        }

        // Text identity independent of line endings and a byte order mark.
        internal static string Normalize(string text)
        {
            if (text.Length > 0 && text[0] == '﻿')
            {
                text = text.Substring(1);
            }
            return text.Replace("\r\n", "\n");
        }

        internal static string TextHash(string text)
        {
            return Hash(Normalize(text));
        }

        // Hash over the compiler's own sources: each relative path, a newline, its normalized text and a newline, in
        // ordinal path order.
        internal static string CompilerHash(IEnumerable<KeyValuePair<string, string>> sources)
        {
            var ordered = new List<KeyValuePair<string, string>>(sources);
            ordered.Sort((left, right) => string.CompareOrdinal(left.Key, right.Key));
            var builder = new StringBuilder();
            foreach (KeyValuePair<string, string> source in ordered)
            {
                builder.Append(source.Key).Append('\n').Append(Normalize(source.Value)).Append('\n');
            }
            return Hash(builder.ToString());
        }

        private static string Hash(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var hex = new StringBuilder(digest.Length * 2);
                foreach (byte value in digest)
                {
                    hex.Append(value.ToString("x2"));
                }
                return hex.ToString();
            }
        }
    }
}
