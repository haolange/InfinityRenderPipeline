using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace InfinityTech.Rendering.ShaderComposition.Tests
{
    public class ShaderCompositionCompilerTests
    {
        private const string k_Library = "Packages/test/Library.infinityshaderlib";
        private const string k_Shader = "Packages/test/Test.infinityshader";

        // A small library with the shapes the package libraries use: one geometry, surface and shading, a texture-driven
        // feature, a forward-only feature, an engine-owned feature and three passes of different kinds.
        private const string k_LibraryText = @"
geometry Mesh
{
    hlsl ""Packages/test/Mesh.hlsl"";
    requires normal, tangent when _NORMALMAP || _ANISOTROPY;
}

surface Standard
{
    hlsl ""Packages/test/Standard.hlsl"";
    requires position, normal, uv0;
    coverage requires uv0 when _ALPHATEST_ON;
    parameters
    {
        group ""Options""
        {
            enum(""Deferred"", ""Forward"") _SurfaceRoute ""Surface Route"" state = 0;
            float _CullMode ""Cull"" state = 2;
        }
        group ""Base""
        {
            texture2D _BaseColorMap ""Base Color Map"" scaleoffset main = white;
            color _BaseColor ""Base Color"" main = (1, 1, 1, 1);
            float _Roughness ""Roughness"" range(0, 1) = 0.5;
            texture2D _NormalMap ""Normal Map"" normal sampler(_BaseColorMap);
            float _NormalScale ""Normal Scale"" = 1;
        }
    }
}

shading Microfacet
{
    hlsl ""Packages/test/Microfacet.hlsl"";
    routes deferred, forward;
    subsurface _SUBSURFACE_SCREENSPACE;
}

feature NormalMap
{
    keywords _NORMALMAP;
    auto _NormalMap;
    passes gbuffer, forward;
    requires tangent;
}

feature AlphaClip
{
    keywords _ALPHATEST_ON;
    option;
    passes all;
    parameters
    {
        group ""Coverage""
        {
            float _AlphaCutoff ""Alpha Cutoff"" range(0, 1) = 0.5;
        }
    }
}

feature Anisotropy
{
    keywords _ANISOTROPY;
    forward;
    passes gbuffer, forward;
    requires tangent;
    parameters
    {
        group ""Anisotropy""
        {
            float _AnisotropyStrength ""Strength"" range(-1, 1) = 0;
        }
    }
}

feature Subsurface
{
    keywords _SUBSURFACE_SCREENSPACE _SUBSURFACE_PREINTEGRATED;
    options ""Screen Space"", ""Pre-integrated"";
    forward;
    stage fragment;
    passes gbuffer, forward;
}

feature Holes
{
    keywords _HOLES;
    owner engine;
    passes depth;
}

pass Depth
{
    name ""RasterDepthPass"";
    lightmode ""RasterDepthPass"";
    kind depth;
    state ""ZTest LEqual"", ""ZWrite On"", ""Cull [_CullMode|Back]"", ""ColorMask 0"";
    pragmas ""multi_compile _ INFINITY_LOD_DITHER"";
    stages coverage;
    include ""Packages/test/Prologue.hlsl"";
    include material;
    include geometry;
    include surface;
    include ""Packages/test/DepthPass.hlsl"";
}

pass GBuffer
{
    name ""RasterGBufferPass"";
    lightmode ""RasterGBufferPass"";
    kind gbuffer;
    state ""ZTest Equal"", ""ZWrite Off"";
    stencil
    {
        Ref ""[_StencilRefGBuffer|2]"";
        ReadMask 6;
        WriteMask 6;
        Comp Always;
        Pass Replace;
    }
    pragmas ""multi_compile _ _DBUFFER"";
    stages surface, shading;
    include ""Packages/test/Prologue.hlsl"";
    include material;
    include geometry;
    include surface;
    include shading;
    include ""Packages/test/GBufferPass.hlsl"";
}

pass Forward
{
    name ""RasterForwardPass"";
    lightmode ""RasterForwardPass"";
    kind forward;
    state ""ZTest Equal"", ""ZWrite Off"", ""ColorMask R 1"";
    pragmas ""multi_compile _ INFINITY_SIDEBAND"";
    stages surface, shading;
    include ""Packages/test/Prologue.hlsl"";
    include material;
    include geometry;
    include surface;
    include shading;
    include ""Packages/test/ForwardPass.hlsl"";
}

passset Opaque { Depth, GBuffer, Forward; }
";

        private const string k_ShaderText = @"
import ""Packages/test/Library.infinityshaderlib"";

shader ""InfinityPipeline/Test""
{
    category surface;
    geometry Mesh;
    surface Standard;
    shading Microfacet;
    feature NormalMap, AlphaClip, Anisotropy, Subsurface, Holes;
    passes Opaque;
    meshinstancing;
    instancing ""procedural:SetupInfinityInstance renderinglayer"";
    tag ""RenderType"" = ""Opaque"";
    inspector ""InfinityTech.Rendering.Editor.InfinityMaterialGUI"";

    preset ""Standard""
    {
        _Roughness = 0.5;
    }

    preset ""Skin""
    {
        feature Subsurface _SUBSURFACE_SCREENSPACE;
        _Roughness = 0.45;
        _SurfaceRoute = 1;
    }
}
";

        private static CompositionResult Compile(string shaderText = k_ShaderText, string libraryText = k_LibraryText)
        {
            var provider = new MemorySourceProvider().Add(k_Library, libraryText).Add(k_Shader, shaderText);
            return ShaderCompositionCompiler.Compile(k_Shader, provider);
        }

        private static string Diagnostics(CompositionResult result)
        {
            return string.Join("\n", result.diagnostics.Select(diagnostic => diagnostic.ToString()));
        }

        // Every pass block of the generated text, keyed by its Name.
        private static Dictionary<string, string> Passes(string shaderLab)
        {
            var passes = new Dictionary<string, string>();
            string[] blocks = shaderLab.Split(new[] { "        Pass\n" }, System.StringSplitOptions.None);
            for (int index = 1; index < blocks.Length; ++index)
            {
                string block = blocks[index];
                int start = block.IndexOf("Name \"") + 6;
                string name = block.Substring(start, block.IndexOf('"', start) - start);
                passes[name] = block.Substring(0, block.IndexOf("ENDHLSL"));
            }
            return passes;
        }

        private static string ConstantBuffer(string pass)
        {
            int start = pass.IndexOf("CBUFFER_START(UnityPerMaterial)");
            int end = pass.IndexOf("CBUFFER_END", start);
            return pass.Substring(start, end - start);
        }

        [Test]
        public void ValidComposition_CompilesWithoutDiagnostics()
        {
            CompositionResult result = Compile();
            Assert.IsTrue(result.succeeded, Diagnostics(result));
            Assert.AreEqual(0, result.diagnostics.Count, Diagnostics(result));
            Assert.AreEqual("InfinityPipeline/Test", result.shaderName);
            Assert.AreEqual(new[] { k_Shader, k_Library }, result.inputs.Select(input => input.path).ToArray());
        }

        [Test]
        public void UnityPerMaterial_IsIdenticalInEveryPass_AndPacksVectorsFirst()
        {
            CompositionResult result = Compile();
            Dictionary<string, string> passes = Passes(result.shaderLab);
            Assert.AreEqual(3, passes.Count);
            string reference = ConstantBuffer(passes["RasterDepthPass"]);
            foreach (string pass in passes.Values)
            {
                Assert.AreEqual(reference, ConstantBuffer(pass));
            }
            string[] members = reference.Split('\n').Select(line => line.Trim()).Where(line => line.EndsWith(";")).ToArray();
            Assert.AreEqual(new[]
            {
                "float4 _BaseColorMap_ST;",
                "float4 _BaseColor;",
                "float _Roughness;",
                "float _NormalScale;",
                "float _AlphaCutoff;",
                "float _AnisotropyStrength;"
            }, members);
        }

        [Test]
        public void StateParameters_AreProperties_ButNotConstantBufferMembers()
        {
            CompositionResult result = Compile();
            StringAssert.Contains("[Enum(Deferred, 0, Forward, 1)] _SurfaceRoute (\"Surface Route\", Float) = 0", result.shaderLab);
            StringAssert.DoesNotContain("float _SurfaceRoute;", result.shaderLab);
            StringAssert.DoesNotContain("float _CullMode;", result.shaderLab);
        }

        [Test]
        public void TextureDeclarations_ShareTheDeclaredSampler()
        {
            CompositionResult result = Compile();
            StringAssert.Contains("Texture2D _BaseColorMap;\n", result.shaderLab);
            StringAssert.Contains("SamplerState sampler_BaseColorMap;\n", result.shaderLab);
            StringAssert.Contains("#define sampler_NormalMap sampler_BaseColorMap\n", result.shaderLab);
            StringAssert.DoesNotContain("SamplerState sampler_NormalMap;", result.shaderLab);
            StringAssert.Contains("[MainTexture] _BaseColorMap (\"Base Color Map\", 2D) = \"white\" {}", result.shaderLab);
            StringAssert.Contains("[NoScaleOffset] [Normal] _NormalMap (\"Normal Map\", 2D) = \"bump\" {}", result.shaderLab);
        }

        [Test]
        public void FeatureKeywords_ReachOnlyTheirPassKinds()
        {
            Dictionary<string, string> passes = Passes(Compile().shaderLab);
            string depth = passes["RasterDepthPass"];
            string forward = passes["RasterForwardPass"];
            StringAssert.Contains("#pragma shader_feature_local _ _ALPHATEST_ON", depth);
            StringAssert.Contains("#pragma multi_compile_local _ _HOLES", depth);
            StringAssert.DoesNotContain("_NORMALMAP", depth);
            StringAssert.DoesNotContain("_ANISOTROPY", depth);
            StringAssert.Contains("#pragma shader_feature_local _ _NORMALMAP", forward);
            StringAssert.Contains("#pragma shader_feature_local_fragment _ _SUBSURFACE_SCREENSPACE _SUBSURFACE_PREINTEGRATED", forward);
            StringAssert.DoesNotContain("_HOLES", forward);
        }

        [Test]
        public void Requirements_FollowActiveStages_AndMergeConditions()
        {
            Dictionary<string, string> passes = Passes(Compile().shaderLab);
            string depth = passes["RasterDepthPass"];
            string forward = passes["RasterForwardPass"];

            // Depth runs the coverage stage only: uv0 under alpha clip, no surface inputs.
            StringAssert.Contains("#if defined(_ALPHATEST_ON)\n            #define INFINITY_VARYING_UV0 1\n            #endif", depth);
            StringAssert.DoesNotContain("INFINITY_VARYING_NORMAL_WS", depth);

            // The geometry's tangent is required under either keyword; the surface makes uv0 unconditional in forward.
            StringAssert.Contains("#if defined(_NORMALMAP) || defined(_ANISOTROPY)\n            #define INFINITY_ATTRIBUTE_TANGENT 1\n            #endif", forward);
            StringAssert.Contains("#define INFINITY_VARYING_UV0 1", forward);
            StringAssert.Contains("#if defined(_NORMALMAP) || defined(_ANISOTROPY)\n            #define INFINITY_VARYING_TANGENT_WS 1\n            #endif", forward);
            StringAssert.Contains("#define INFINITY_PASS_FORWARD 1", forward);
            StringAssert.DoesNotContain("INFINITY_MESH_INSTANCING", forward);
        }

        [Test]
        public void FragmentOnlyFeature_CannotSwitchAStageInput()
        {
            string library = k_LibraryText.Replace("requires normal, tangent when _NORMALMAP || _ANISOTROPY;", "requires normal, tangent when _NORMALMAP || _ANISOTROPY || _SUBSURFACE_SCREENSPACE;");
            CompositionResult result = Compile(k_ShaderText, library);
            Assert.IsFalse(result.succeeded);
            StringAssert.Contains("keyword _SUBSURFACE_SCREENSPACE of fragment-only feature 'Subsurface' switches a stage input", Diagnostics(result));
        }

        [Test]
        public void RenderState_ReadsDeclaredPropertiesOrWritesTheFallback()
        {
            Dictionary<string, string> passes = Passes(Compile().shaderLab);
            StringAssert.Contains("Cull [_CullMode]", passes["RasterDepthPass"]);
            StringAssert.Contains("Stencil\n            {\n                Ref 2\n                ReadMask 6\n", passes["RasterGBufferPass"]);
        }

        [Test]
        public void SubShaderTags_CarryRoutesForwardKeywordsAndTextureKeywords()
        {
            CompositionResult result = Compile();
            StringAssert.Contains("Tags { \"RenderPipeline\" = \"InfinityRenderPipeline\" \"RenderType\" = \"Opaque\" \"InfinityMeshInstancing\" = \"True\" "
                + "\"InfinityRoutes\" = \"Deferred Forward\" \"InfinityForwardKeywords\" = \"_ANISOTROPY _SUBSURFACE_SCREENSPACE _SUBSURFACE_PREINTEGRATED\" "
                + "\"InfinitySubsurfaceKeyword\" = \"_SUBSURFACE_SCREENSPACE\" \"InfinityTextureKeywords\" = \"_NormalMap:_NORMALMAP\" }", result.shaderLab);
            StringAssert.Contains("CustomEditor \"InfinityTech.Rendering.Editor.InfinityMaterialGUI\"", result.shaderLab);
            StringAssert.Contains("#pragma instancing_options procedural:SetupInfinityInstance renderinglayer", result.shaderLab);
        }

        [Test]
        public void SubsurfaceTag_IsOmitted_WhenShaderDoesNotDeclareSubsurfaceFeature()
        {
            string shader = k_ShaderText
                .Replace("feature NormalMap, AlphaClip, Anisotropy, Subsurface, Holes;", "feature NormalMap, AlphaClip, Anisotropy, Holes;")
                .Replace("feature Subsurface _SUBSURFACE_SCREENSPACE;", string.Empty);
            CompositionResult result = Compile(shader, k_LibraryText);
            Assert.IsTrue(result.succeeded, Diagnostics(result));
            StringAssert.DoesNotContain("InfinitySubsurfaceKeyword", result.shaderLab);
            Assert.IsNull(result.schema.subsurfaceKeyword);
        }

        // A feature that moves vertices: its displacement bound tags its keyword, and the geometry's vertex inputs it
        // needs follow its keyword in every pass it reaches.
        private const string k_SwayFeature = @"
feature Sway
{
    keywords _SWAY;
    displacement _SwayBound;
    passes all;
    parameters
    {
        group ""Sway""
        {
            float _SwayBound ""Bound"" = 1;
        }
    }
}
";

        private static CompositionResult CompileWithSway(string feature)
        {
            string library = k_LibraryText.Replace("requires normal, tangent when _NORMALMAP || _ANISOTROPY;",
                "requires normal, tangent when _NORMALMAP || _ANISOTROPY;\n    requires color when _SWAY;") + feature;
            string shader = k_ShaderText.Replace("feature NormalMap, AlphaClip, Anisotropy, Subsurface, Holes;", "feature NormalMap, AlphaClip, Anisotropy, Subsurface, Holes, Sway;");
            return Compile(shader, library);
        }

        [Test]
        public void DisplacementFeature_TagsItsKeyword_AndSwitchesGeometryInputsInEveryPass()
        {
            CompositionResult result = CompileWithSway(k_SwayFeature);
            Assert.IsTrue(result.succeeded, Diagnostics(result));
            StringAssert.Contains("\"InfinityVertexDisplacement\" = \"_SWAY:_SwayBound\"", result.shaderLab);
            Dictionary<string, string> passes = Passes(result.shaderLab);
            foreach (string pass in new[] { "RasterDepthPass", "RasterGBufferPass", "RasterForwardPass" })
            {
                StringAssert.Contains("#pragma shader_feature_local _ _SWAY", passes[pass], pass);
                StringAssert.Contains("#if defined(_SWAY)\n            #define INFINITY_ATTRIBUTE_COLOR 1\n            #endif", passes[pass], pass);
            }
        }

        [Test]
        public void Displacement_NamesAFloatParameter_OfAFeatureThatReachesTheVertexStage()
        {
            CompositionResult color = CompileWithSway(k_SwayFeature.Replace("displacement _SwayBound;", "displacement _BaseColor;"));
            Assert.IsFalse(color.succeeded);
            StringAssert.Contains("displacement '_BaseColor' of feature 'Sway' is not a float parameter of the shader", Diagnostics(color));

            CompositionResult fragment = CompileWithSway(k_SwayFeature.Replace("passes all;", "stage fragment;\n    passes all;"));
            Assert.IsFalse(fragment.succeeded);
            StringAssert.Contains("a fragment-only feature cannot displace vertices", Diagnostics(fragment));
        }

        [Test]
        public void Schema_ListsFeaturesPresetsAndRoutes()
        {
            MaterialSchema schema = Compile().schema;
            Assert.IsTrue(schema.routesDeferred);
            Assert.IsTrue(schema.routesForward);
            Assert.AreEqual("_SUBSURFACE_SCREENSPACE", schema.subsurfaceKeyword);
            Assert.AreEqual(new[] { "NormalMap", "AlphaClip", "Anisotropy", "Subsurface", "Holes" }, schema.features.Select(feature => feature.name).ToArray());
            PresetModel skin = schema.presets.Single(preset => preset.name == "Skin");
            Assert.AreEqual("_SUBSURFACE_SCREENSPACE", skin.keywords.Single().Value);
            Assert.AreEqual(0.45f, skin.assignments.Single(assignment => assignment.Key == "_Roughness").Value[0]);
            Assert.AreEqual("Anisotropy", schema.parameters.Single(parameter => parameter.name == "_AnisotropyStrength").feature);
        }

        [Test]
        public void Output_IsDeterministic()
        {
            Assert.AreEqual(Compile().shaderLab, Compile().shaderLab);
        }

        [Test]
        public void SyntaxError_IsReportedWithItsLocation_AndCompilationFails()
        {
            string broken = k_ShaderText.Replace("category surface;", "category surface");
            CompositionResult result = Compile(broken);
            Assert.IsFalse(result.succeeded);
            CompositionDiagnostic error = result.diagnostics.First(diagnostic => diagnostic.severity == ECompositionSeverity.Error);
            Assert.AreEqual(k_Shader, error.location.path);
            Assert.AreEqual(7, error.location.line, Diagnostics(result));
            StringAssert.Contains("expected ';'", error.message);
        }

        [Test]
        public void UnknownReferences_AreReported()
        {
            string broken = k_ShaderText.Replace("surface Standard;", "surface Missing;").Replace("passes Opaque;", "passes Opaque, Translucent;");
            CompositionResult result = Compile(broken);
            Assert.IsFalse(result.succeeded);
            string diagnostics = Diagnostics(result);
            StringAssert.Contains("unknown surface 'Missing'", diagnostics);
            StringAssert.Contains("unknown pass or passset 'Translucent'", diagnostics);
        }

        [Test]
        public void DuplicateParameters_AndKeywords_AreRejected()
        {
            string library = k_LibraryText.Replace("float _AnisotropyStrength \"Strength\"", "float _Roughness \"Strength\"")
                .Replace("keywords _HOLES;", "keywords _NORMALMAP;");
            CompositionResult result = Compile(k_ShaderText, library);
            Assert.IsFalse(result.succeeded);
            string diagnostics = Diagnostics(result);
            StringAssert.Contains("parameter _Roughness is already declared", diagnostics);
            StringAssert.Contains("keyword _NORMALMAP is already declared by feature 'NormalMap'", diagnostics);
        }

        [Test]
        public void Presets_RejectAutoFeaturesAndWrongArity()
        {
            string broken = k_ShaderText.Replace("_Roughness = 0.5;", "feature NormalMap;\n        _BaseColor = 1;");
            CompositionResult result = Compile(broken);
            Assert.IsFalse(result.succeeded);
            string diagnostics = Diagnostics(result);
            StringAssert.Contains("follows its texture and cannot be set by a preset", diagnostics);
            StringAssert.Contains("_BaseColor expects 4 value(s)", diagnostics);
        }

        [Test]
        public void RepeatedGroups_ExpandTheIndexPlaceholder()
        {
            string library = k_LibraryText.Replace("group \"Coverage\"", "group \"Layer {i}\" repeat 2\n        {\n            float _Layer{i}Height \"Height {i}\" = 0;\n        }\n        group \"Coverage\"");
            CompositionResult result = Compile(k_ShaderText, library);
            Assert.IsTrue(result.succeeded, Diagnostics(result));
            StringAssert.Contains("_Layer0Height (\"Height 0\", Float) = 0", result.shaderLab);
            StringAssert.Contains("_Layer1Height (\"Height 1\", Float) = 0", result.shaderLab);
            Assert.AreEqual("Layer 1", result.schema.parameters.Single(parameter => parameter.name == "_Layer1Height").group);
        }

        [Test]
        public void ShadingPass_WithoutShading_IsRejected()
        {
            string broken = k_ShaderText.Replace("shading Microfacet;", string.Empty).Replace("feature NormalMap, AlphaClip, Anisotropy, Subsurface, Holes;", "feature NormalMap, AlphaClip;");
            CompositionResult result = Compile(broken);
            Assert.IsFalse(result.succeeded);
            StringAssert.Contains("shades but the shader declares no shading", Diagnostics(result));
        }

        [Test]
        public void Dependencies_ResolveTheDependentShaderName()
        {
            string shader = k_ShaderText.Replace("passes Opaque;", "passes Opaque;\n    dependency \"BaseMapShader\" = \"Packages/test/Base.infinityshader\";");
            var provider = new MemorySourceProvider()
                .Add(k_Library, k_LibraryText)
                .Add(k_Shader, shader)
                .Add("Packages/test/Base.infinityshader", "shader \"Hidden/InfinityPipeline/TestBase\" { }");
            CompositionResult result = ShaderCompositionCompiler.Compile(k_Shader, provider);
            Assert.IsTrue(result.succeeded, Diagnostics(result));
            StringAssert.Contains("Dependency \"BaseMapShader\" = \"Hidden/InfinityPipeline/TestBase\"", result.shaderLab);
            Assert.AreEqual("Packages/test/Base.infinityshader", result.dependencies.Single().path);
        }

        [Test]
        public void SnapshotHashes_IgnoreLineEndingsAndByteOrderMark()
        {
            Assert.AreEqual(CompositionSnapshot.TextHash("a\nb\n"), CompositionSnapshot.TextHash("﻿a\r\nb\r\n"));
            string first = CompositionSnapshot.CompilerHash(new[] { new KeyValuePair<string, string>("b.cs", "x"), new KeyValuePair<string, string>("a.cs", "y") });
            string second = CompositionSnapshot.CompilerHash(new[] { new KeyValuePair<string, string>("a.cs", "y"), new KeyValuePair<string, string>("b.cs", "x") });
            Assert.AreEqual(first, second);
            Assert.AreEqual(64, first.Length);
        }
    }
}
