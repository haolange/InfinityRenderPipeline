using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace InfinityTech.Rendering.ShaderComposition.Editor
{
    /// <summary>
    /// Imports an .infinityshader: compiles the composition (Editor/ShaderComposition/Core) in memory and creates the
    /// shader with ShaderUtil.CreateShaderAsset, which tracks the HLSL includes. Every library and dependency shader the
    /// compiler asked for, readable or not, is a source dependency; the importer version follows the compiler. A
    /// composition error is an import error at its file and line, and the asset becomes an error shader that draws
    /// magenta, never a stale shader.
    /// Sub-assets: the material schema the inspector reads and the generated ShaderLab for review.
    /// </summary>
    [ScriptedImporter(ShaderCompositionCompiler.Version, Extension)]
    internal sealed class InfinityShaderImporter : ScriptedImporter
    {
        internal const string Extension = "infinityshader";
        internal const string GeneratedName = "Generated";

        // Reads composition sources through the asset database's physical paths, so package paths resolve like asset paths,
        // and records every path the compiler asked for, read or not.
        private sealed class SourceProvider : ICompositionSourceProvider
        {
            internal readonly HashSet<string> requested = new HashSet<string>(System.StringComparer.Ordinal);

            public bool TryRead(string path, out string text)
            {
                requested.Add(path);
                string physical = FileUtil.GetPhysicalPath(path);
                if (string.IsNullOrEmpty(physical) || !File.Exists(physical))
                {
                    text = null;
                    return false;
                }
                text = File.ReadAllText(physical, Encoding.UTF8);
                return true;
            }
        }

        private const string ErrorShaderSource = @"Shader ""{0}""
{{
    SubShader
    {{
        Tags {{ ""RenderPipeline"" = ""InfinityRenderPipeline"" }}
        Pass
        {{
            HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Fragment
            float4x4 unity_ObjectToWorld;
            float4x4 unity_MatrixVP;
            float4 Vertex(float4 positionOS : POSITION) : SV_POSITION
            {{
                return mul(unity_MatrixVP, mul(unity_ObjectToWorld, float4(positionOS.xyz, 1.0)));
            }}
            float4 Fragment() : SV_Target
            {{
                return float4(1, 0, 1, 1);
            }}
            ENDHLSL
        }}
    }}
    Fallback Off
}}
";

        public override void OnImportAsset(AssetImportContext ctx)
        {
            var sources = new SourceProvider();
            CompositionResult result = ShaderCompositionCompiler.Compile(ctx.assetPath, sources);
            // A library or dependency that could not be read is a dependency too: creating or fixing it reimports this shader.
            foreach (string path in sources.requested)
            {
                if (path != ctx.assetPath)
                {
                    ctx.DependsOnSourceAsset(path);
                }
            }
            foreach (CompositionDiagnostic diagnostic in result.diagnostics)
            {
                if (diagnostic.severity == ECompositionSeverity.Error)
                {
                    ctx.LogImportError(diagnostic.ToString());
                }
                else
                {
                    ctx.LogImportWarning(diagnostic.ToString());
                }
            }

            Shader shader;
            if (result.succeeded)
            {
                shader = ShaderUtil.CreateShaderAsset(ctx, result.shaderLab, false);
                foreach (ShaderMessage message in ShaderUtil.GetShaderMessages(shader))
                {
                    string text = message.file + "(" + message.line + "): " + message.message + " " + message.messageDetails + " (" + message.platform + ")";
                    if (message.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error)
                    {
                        ctx.LogImportError(text);
                    }
                    else
                    {
                        ctx.LogImportWarning(text);
                    }
                }
            }
            else
            {
                string name = "Hidden/InfinityPipeline/CompositionError/" + Path.GetFileNameWithoutExtension(ctx.assetPath);
                shader = ShaderUtil.CreateShaderAsset(ctx, string.Format(ErrorShaderSource, name), false);
            }
            ctx.AddObjectToAsset("MainAsset", shader);
            ctx.SetMainObject(shader);
            if (result.succeeded)
            {
                ctx.AddObjectToAsset("Schema", InfinityMaterialSchemaAsset.Create(result.schema));
                ctx.AddObjectToAsset(GeneratedName, new TextAsset(result.shaderLab) { name = GeneratedName });
            }
        }

        // The generated ShaderLab of an imported composition, or null when the import failed.
        internal static TextAsset LoadGenerated(string assetPath)
        {
            foreach (Object asset in AssetDatabase.LoadAllAssetRepresentationsAtPath(assetPath))
            {
                if (asset is TextAsset text && text.name == GeneratedName)
                {
                    return text;
                }
            }
            return null;
        }

        // The material schema of a composed shader, or null for any other shader.
        internal static InfinityMaterialSchemaAsset LoadSchema(Shader shader)
        {
            string path = AssetDatabase.GetAssetPath(shader);
            if (string.IsNullOrEmpty(path) || !path.EndsWith("." + Extension, System.StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            foreach (Object asset in AssetDatabase.LoadAllAssetRepresentationsAtPath(path))
            {
                if (asset is InfinityMaterialSchemaAsset schema)
                {
                    return schema;
                }
            }
            return null;
        }
    }
}
