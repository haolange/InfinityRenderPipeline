using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.MaterialPipeline
{
    /// <summary>
    /// The one writer of a composed shader's texture keywords: each "_Texture:_KEYWORD" pair of the subshader tag
    /// InfinityTextureKeywords turns its keyword on exactly when the texture is assigned. The material inspector, the
    /// upgraders and scripts call it after they change a texture; validation never does.
    /// </summary>
    public static class MaterialKeywordUtility
    {
        static readonly ShaderTagId s_TextureKeywordsTag = new ShaderTagId("InfinityTextureKeywords");

        public static void ApplyTextureKeywords(Material material)
        {
            if (material == null)
            {
                throw new ArgumentNullException(nameof(material));
            }
            Shader shader = material.shader;
            string pairs = shader.FindSubshaderTagValue(0, s_TextureKeywordsTag).name;
            foreach (string pair in pairs.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int separator = pair.IndexOf(':');
                if (separator <= 0 || separator == pair.Length - 1)
                {
                    throw new InvalidOperationException($"Shader '{shader.name}' has a malformed InfinityTextureKeywords entry '{pair}'.");
                }
                int texture = Shader.PropertyToID(pair.Substring(0, separator));
                var keyword = new LocalKeyword(shader, pair.Substring(separator + 1));
                bool assigned = material.HasTexture(texture) && material.GetTexture(texture) != null;
                if (material.IsKeywordEnabled(keyword) != assigned)
                {
                    material.SetKeyword(keyword, assigned);
                }
            }
        }
    }
}
