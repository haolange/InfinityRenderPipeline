using System.Globalization;
using UnityEditor.ShaderGraph;

namespace UnityEditor.Rendering.Infinity.ShaderGraph
{
    // Pass descriptions shared by the Infinity sub-targets. LightMode tags, keywords and render states mirror the composed
    // passes (Shaders/Composition/Passes.infinityshaderlib) and Decal.shader; the fragment code in
    // Editor/ShaderGraph/Includes adapts the graph's outputs to the composed passes' shading (Shaders/Library/Pass/*Shading.hlsl),
    // with SHADERPASS (InfinitySGCore.hlsl) selecting the stage.
    internal static class InfinityPasses
    {
        // LightMode tags (InfinityPassIDs).
        public const string kRasterShadowPass = "RasterShadowPass";
        public const string kShadowCaster = "ShadowCaster";
        public const string kRasterDepthPass = "RasterDepthPass";
        public const string kRasterGBufferPass = "RasterGBufferPass";
        public const string kRasterEmissivePass = "RasterEmissivePass";
        public const string kRasterForwardPass = "RasterForwardPass";
        public const string kMotionVectors = "MotionVectors";
        public const string kRasterTranslucentDepthPass = "RasterTranslucentDepthPass";
        public const string kRasterTranslucentT0Pass = "RasterTranslucentT0Pass";
        public const string kRasterTranslucentT1Pass = "RasterTranslucentT1Pass";
        public const string kRasterTranslucentT2Pass = "RasterTranslucentT2Pass";
        public const string kMeta = "Meta";
        public const string kRasterDBufferPass = "RasterDBufferPass";
        public const string kRasterDirectDecalPass = "RasterDirectDecalPass";
        public const string kRasterDirectDecalReplaceAPass = "RasterDirectDecalReplaceAPass";
        public const string kRasterDirectDecalReplaceBPass = "RasterDirectDecalReplaceBPass";

        // Shader Graph's assembly cannot reference Infinity's runtime assembly. The stencil check matches this to StencilBits.Deferred.
        internal const int k_DeferredStencilBit = 2;

        private const string kCore = InfinityTarget.kIncludePath + "InfinitySGCore.hlsl";
        private const string kGraphFunctions = InfinityTarget.kIncludePath + "InfinitySGGraphFunctions.hlsl";
        private const string kShading = InfinityTarget.kIncludePath + "InfinitySGShading.hlsl";
        private const string kTranslucent = InfinityTarget.kIncludePath + "InfinitySGTranslucent.hlsl";
        private const string kVaryings = InfinityTarget.kIncludePath + "InfinitySGVaryings.hlsl";
        private const string kDepthOnly = InfinityTarget.kIncludePath + "InfinitySGDepthOnlyPass.hlsl";
        private const string kGBuffer = InfinityTarget.kIncludePath + "InfinitySGGBufferPass.hlsl";
        private const string kEmissive = InfinityTarget.kIncludePath + "InfinitySGEmissivePass.hlsl";
        private const string kForward = InfinityTarget.kIncludePath + "InfinitySGForwardPass.hlsl";
        private const string kMotion = InfinityTarget.kIncludePath + "InfinitySGMotionPass.hlsl";
        private const string kTranslucentPass = InfinityTarget.kIncludePath + "InfinitySGTranslucentPass.hlsl";
        private const string kUnlitPass = InfinityTarget.kIncludePath + "InfinitySGUnlitPass.hlsl";
        private const string kMetaPass = InfinityTarget.kIncludePath + "InfinitySGMetaPass.hlsl";
        private const string kDecalPass = InfinityTarget.kIncludePath + "InfinitySGDecalPass.hlsl";
        private const string kDirectDecalPass = InfinityTarget.kIncludePath + "InfinitySGDirectDecalPass.hlsl";
        private const string kDirectDecalNormalPass = InfinityTarget.kIncludePath + "InfinitySGDirectDecalNormalPass.hlsl";

        // --------------------------------------------------------------------------------------------------------
        // Structs

        public static readonly StructDescriptor Varyings = new StructDescriptor()
        {
            name = "Varyings",
            packFields = true,
            populateWithCustomInterpolators = true,
            fields = new FieldDescriptor[]
            {
                StructFields.Varyings.positionCS,
                StructFields.Varyings.positionWS,
                StructFields.Varyings.positionPredisplacementWS,
                StructFields.Varyings.normalWS,
                StructFields.Varyings.tangentWS,
                StructFields.Varyings.texCoord0,
                StructFields.Varyings.texCoord1,
                StructFields.Varyings.texCoord2,
                StructFields.Varyings.texCoord3,
                StructFields.Varyings.texCoord4,
                StructFields.Varyings.texCoord5,
                StructFields.Varyings.texCoord6,
                StructFields.Varyings.texCoord7,
                StructFields.Varyings.color,
                StructFields.Varyings.screenPosition,
                StructFields.Varyings.vertexID,
                StructFields.Varyings.instanceID,
                StructFields.Varyings.cullFace,
            }
        };

        public static readonly StructCollection Structs = new StructCollection
        {
            { UnityEditor.ShaderGraph.Structs.Attributes },
            { Varyings },
            { UnityEditor.ShaderGraph.Structs.SurfaceDescriptionInputs },
            { UnityEditor.ShaderGraph.Structs.VertexDescriptionInputs },
        };

        public static readonly DependencyCollection FieldDependencies = new DependencyCollection
        {
            { UnityEditor.ShaderGraph.FieldDependencies.Default },
        };

        // Motion, lightmap UVs and translucency are reconstructed from the world position in the fragment stage.
        private static readonly FieldCollection PositionFields = new FieldCollection
        {
            StructFields.Varyings.positionWS,
        };

        private static readonly FieldCollection ShadowFields = new FieldCollection
        {
            StructFields.Attributes.normalOS,
            StructFields.Varyings.positionWS,
        };

        private static readonly FieldCollection SurfaceFields = new FieldCollection
        {
            StructFields.Attributes.normalOS,
            StructFields.Attributes.tangentOS,
            StructFields.Attributes.uv1,
            StructFields.Varyings.positionWS,
            StructFields.Varyings.normalWS,
            StructFields.Varyings.tangentWS,
            StructFields.Varyings.texCoord1,
        };

        private static readonly FieldCollection MetaFields = new FieldCollection
        {
            StructFields.Attributes.uv1,
            StructFields.Attributes.uv2,
        };

        // --------------------------------------------------------------------------------------------------------
        // Block masks

        public static readonly BlockFieldDescriptor[] VertexBlocks =
        {
            BlockFields.VertexDescription.Position,
            BlockFields.VertexDescription.Normal,
            BlockFields.VertexDescription.Tangent,
        };

        public static readonly BlockFieldDescriptor[] AlphaBlocks =
        {
            BlockFields.SurfaceDescription.Alpha,
            BlockFields.SurfaceDescription.AlphaClipThreshold,
        };

        public static readonly BlockFieldDescriptor[] LitBlocks =
        {
            BlockFields.SurfaceDescription.BaseColor,
            BlockFields.SurfaceDescription.NormalTS,
            BlockFields.SurfaceDescription.Metallic,
            InfinityBlockFields.SurfaceDescription.Roughness,
            InfinityBlockFields.SurfaceDescription.SpecularLevel,
            BlockFields.SurfaceDescription.Occlusion,
            BlockFields.SurfaceDescription.Emission,
            BlockFields.SurfaceDescription.Alpha,
            BlockFields.SurfaceDescription.AlphaClipThreshold,
        };

        public static readonly BlockFieldDescriptor[] MetaBlocks =
        {
            BlockFields.SurfaceDescription.BaseColor,
            BlockFields.SurfaceDescription.Metallic,
            BlockFields.SurfaceDescription.Emission,
            BlockFields.SurfaceDescription.Alpha,
            BlockFields.SurfaceDescription.AlphaClipThreshold,
        };

        public static readonly BlockFieldDescriptor[] ColorBlocks =
        {
            BlockFields.SurfaceDescription.BaseColor,
            BlockFields.SurfaceDescription.Emission,
            BlockFields.SurfaceDescription.Alpha,
            BlockFields.SurfaceDescription.AlphaClipThreshold,
        };

        public static readonly BlockFieldDescriptor[] DecalBlocks =
        {
            BlockFields.SurfaceDescription.BaseColor,
            BlockFields.SurfaceDescription.NormalTS,
            BlockFields.SurfaceDescription.Metallic,
            InfinityBlockFields.SurfaceDescription.Roughness,
            BlockFields.SurfaceDescription.Occlusion,
            BlockFields.SurfaceDescription.Alpha,
        };

        // --------------------------------------------------------------------------------------------------------
        // Pragmas and keywords (raw multi_compile lines, as the composed passes declare them)

        // The mesh pipeline draws Lit graphs as procedural instances (Shaders/Library/GPUScene.hlsl).
        private static readonly PragmaCollection Instanced = new PragmaCollection
        {
            { Pragma.Target(ShaderModel.Target45) },
            { Pragma.MultiCompileInstancing },
            { new PragmaDescriptor { value = "instancing_options procedural:SetupInfinityInstance renderinglayer" } },
            { Pragma.Vertex("vert") },
            { Pragma.Fragment("frag") },
        };

        private static readonly PragmaCollection InstancedDithered = new PragmaCollection
        {
            { Instanced },
            { new PragmaDescriptor { value = "multi_compile _ INFINITY_LOD_DITHER" } },
        };

        private static readonly PragmaCollection NotInstanced = new PragmaCollection
        {
            { Pragma.Target(ShaderModel.Target45) },
            { Pragma.Vertex("vert") },
            { Pragma.Fragment("frag") },
        };

        private static readonly PragmaCollection BakedLightingKeywords = new PragmaCollection
        {
            { new PragmaDescriptor { value = "multi_compile _ LIGHTMAP_ON" } },
            { new PragmaDescriptor { value = "multi_compile _ DIRLIGHTMAP_COMBINED" } },
            { new PragmaDescriptor { value = "multi_compile _ SHADOWS_SHADOWMASK" } },
            { new PragmaDescriptor { value = "multi_compile _ PROBE_VOLUMES_L1 PROBE_VOLUMES_L2 GLOBAL_ILLUMINATION_L1" } },
        };

        private static readonly string[] LightingKeywords =
        {
            "multi_compile _ INFINITY_ANALYTIC_SHADOW", "multi_compile _ INFINITY_CASCADE_SHADOW_MOMENTS", "multi_compile _ INFINITY_LOCAL_SHADOW_MAP",
            "multi_compile _ INFINITY_LOCAL_SHADOW_MOMENTS", "multi_compile _ INFINITY_CASCADE_MOMENTS_RG", "multi_compile _ INFINITY_LOCAL_MOMENTS_RG",
            "multi_compile _ INFINITY_LIGHT_COOKIES", "multi_compile _ INFINITY_REFLECTION_PROBES",
        };

        private static readonly string[] ScreenSpaceKeywords =
        {
            "multi_compile _ INFINITY_AO", "multi_compile _ INFINITY_SSGI", "multi_compile _ INFINITY_SSR",
            "multi_compile _ INFINITY_CONTACT_SUN", "multi_compile _ INFINITY_CONTACT_MASK", "multi_compile _ INFINITY_RASTER_REFLECTION",
        };

        private static string[] Concat(params string[][] groups)
        {
            var lines = new System.Collections.Generic.List<string>();
            foreach (string[] group in groups) lines.AddRange(group);
            return lines.ToArray();
        }

        private static PragmaCollection With(PragmaCollection pragmas, params string[] lines)
        {
            var result = new PragmaCollection { pragmas };
            foreach (string line in lines) result.Add(new PragmaDescriptor { value = line });
            return result;
        }

        // --------------------------------------------------------------------------------------------------------
        // Defines

        public static readonly KeywordDescriptor AlphaTestOn = new KeywordDescriptor
        {
            displayName = "Alpha Clipping",
            referenceName = "_ALPHATEST_ON",
            type = KeywordType.Boolean,
            definition = KeywordDefinition.ShaderFeature,
            scope = KeywordScope.Local,
            stages = KeywordShaderStage.Fragment,
        };

        // An additive translucent stage keeps the whole scene behind it (TranslucentShading.hlsl).
        private static readonly KeywordDescriptor TranslucentAdditive = new KeywordDescriptor
        {
            displayName = "Additive Translucency",
            referenceName = "INFINITY_TRANSLUCENT_ADDITIVE",
            type = KeywordType.Boolean,
            definition = KeywordDefinition.Predefined,
            scope = KeywordScope.Local,
            stages = KeywordShaderStage.Fragment,
        };

        private static DefineCollection Defines(InfinityTarget target)
        {
            var defines = new DefineCollection();
            if (target.alphaClip) defines.Add(AlphaTestOn, 1);
            if (target.translucent && target.blendMode == InfinityBlendMode.Additive) defines.Add(TranslucentAdditive, 1);
            return defines;
        }

        // --------------------------------------------------------------------------------------------------------
        // Render states

        private static Cull FaceCull(InfinityTarget target)
        {
            switch (target.renderFace)
            {
                case InfinityRenderFace.Back: return Cull.Front;
                case InfinityRenderFace.Both: return Cull.Off;
                default: return Cull.Back;
            }
        }

        private static RenderStateCollection DepthOnlyStates(InfinityTarget target) => new RenderStateCollection
        {
            { RenderState.ZTest(ZTest.LEqual) },
            { RenderState.ZWrite(ZWrite.On) },
            { RenderState.Cull(FaceCull(target)) },
            { RenderState.ColorMask("ColorMask 0") },
        };

        // A deferred pixel writes stencil bit 1 (_StencilRefGBuffer 2), a forward pixel clears bits 1 and 2 (0).
        private static RenderStateCollection GBufferStates(InfinityTarget target) => new RenderStateCollection
        {
            { RenderState.ZTest(ZTest.Equal) },
            { RenderState.ZWrite(ZWrite.Off) },
            { RenderState.Cull(FaceCull(target)) },
            { RenderState.Stencil(new StencilDescriptor { Ref = "[_StencilRefGBuffer]", ReadMask = "6", WriteMask = "6", Comp = "Always", Pass = "Replace" }) },
        };

        private static RenderStateCollection EmissiveStates(InfinityTarget target)
        {
            RenderStateCollection states = EqualDepthStates(target);
            states.Add(RenderState.Blend("Blend One One"));
            string deferredStencilBit = k_DeferredStencilBit.ToString(CultureInfo.InvariantCulture);
            states.Add(RenderState.Stencil(new StencilDescriptor
            {
                Ref = deferredStencilBit,
                ReadMask = deferredStencilBit,
                WriteMask = "0",
                Comp = "Equal",
                Pass = "Keep"
            }));
            return states;
        }

        private static RenderStateCollection EqualDepthStates(InfinityTarget target) => new RenderStateCollection
        {
            { RenderState.ZTest(ZTest.Equal) },
            { RenderState.ZWrite(ZWrite.Off) },
            { RenderState.Cull(FaceCull(target)) },
        };

        // Forward shading overwrites Scene Color and, with a sideband, only its diffuse share in R.
        private static RenderStateCollection ForwardStates(InfinityTarget target)
        {
            RenderStateCollection states = EqualDepthStates(target);
            states.Add(RenderState.ColorMask("ColorMask R 1"));
            return states;
        }

        private static RenderStateCollection MotionStates(InfinityTarget target)
        {
            RenderStateCollection states = EqualDepthStates(target);
            states.Add(RenderState.Stencil(new StencilDescriptor { Ref = "1", ReadMask = "1", WriteMask = "1", Comp = "Always", Pass = "Replace" }));
            return states;
        }

        // Translucent stages blend color in target 0 and overwrite reactive and motion. Lit stages write color premultiplied
        // by coverage (ShadeTranslucent), so Alpha and Premultiply both blend One OneMinusSrcAlpha and Additive adds it;
        // the unlit stage writes straight color and alpha.
        private static RenderStateCollection TranslucentStates(InfinityTarget target, bool premultipliedOutput)
        {
            string color;
            switch (target.blendMode)
            {
                case InfinityBlendMode.Additive: color = premultipliedOutput ? "Blend 0 One One, Zero One" : "Blend 0 SrcAlpha One, Zero One"; break;
                case InfinityBlendMode.Premultiply: color = "Blend 0 One OneMinusSrcAlpha"; break;
                default: color = premultipliedOutput ? "Blend 0 One OneMinusSrcAlpha" : "Blend 0 SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha"; break;
            }
            return new RenderStateCollection
            {
                { RenderState.ZTest(ZTest.LEqual) },
                { RenderState.ZWrite(ZWrite.Off) },
                { RenderState.Cull(FaceCull(target)) },
                { RenderState.Blend(color) },
                { RenderState.Blend("Blend 1 One Zero") },
                { RenderState.Blend("Blend 2 One Zero") },
            };
        }

        private static readonly RenderStateCollection MetaStates = new RenderStateCollection
        {
            { RenderState.Cull(Cull.Off) },
        };

        private static readonly RenderStateCollection DecalStates = new RenderStateCollection
        {
            { RenderState.ZTest(ZTest.Always) },
            { RenderState.ZWrite(ZWrite.Off) },
            { RenderState.Cull(Cull.Front) },
            { RenderState.Blend("Blend 0 SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha") },
            { RenderState.Blend("Blend 1 SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha") },
            { RenderState.Blend("Blend 2 SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha") },
        };

        // --------------------------------------------------------------------------------------------------------
        // Includes

        private static IncludeCollection Includes(string pregraph, string pass)
        {
            var includes = new IncludeCollection
            {
                { kCore, IncludeLocation.Pregraph },
            };
            if (pregraph != null) includes.Add(pregraph, IncludeLocation.Pregraph);
            // Last pre-graph include: the Shader Graph hooks see every resource the pass declared.
            includes.Add(kGraphFunctions, IncludeLocation.Pregraph);
            includes.Add(kVaryings, IncludeLocation.Postgraph);
            includes.Add(pass, IncludeLocation.Postgraph);
            return includes;
        }

        // Custom interpolators: copied into SurfaceDescriptionInputs, and from the vertex description in BuildVaryings
        // (InfinitySGVaryings.hlsl calls CustomInterpolatorPassThroughFunc).
        private static readonly CustomInterpSubGen.Collection CustomInterpolators = new CustomInterpSubGen.Collection
        {
            CustomInterpSubGen.Descriptor.MakeBlock(CustomInterpSubGen.Splice.k_spliceCopyToSDI, "output", "input"),
            CustomInterpSubGen.Descriptor.MakeFunc(CustomInterpSubGen.Splice.k_splicePreSurface, "CustomInterpolatorPassThroughFunc", "Varyings", "VertexDescription", "CUSTOMINTERPOLATOR_VARYPASSTHROUGH_FUNC", "FEATURES_GRAPH_VERTEX"),
        };

        // --------------------------------------------------------------------------------------------------------
        // Passes

        private static PassDescriptor Pass(string lightMode, string referenceName, BlockFieldDescriptor[] pixelBlocks, FieldCollection requiredFields,
            RenderStateCollection renderStates, PragmaCollection pragmas, DefineCollection defines, IncludeCollection includes, bool useInPreview)
        {
            return new PassDescriptor
            {
                displayName = lightMode,
                referenceName = referenceName,
                lightMode = lightMode,
                useInPreview = useInPreview,
                passTemplatePath = InfinityTarget.kTemplatePath,
                sharedTemplateDirectories = InfinityTarget.kSharedTemplateDirectories,
                validVertexBlocks = VertexBlocks,
                validPixelBlocks = pixelBlocks,
                structs = Structs,
                requiredFields = requiredFields,
                fieldDependencies = FieldDependencies,
                renderStates = renderStates,
                pragmas = pragmas,
                defines = defines,
                keywords = new KeywordCollection(),
                includes = includes,
                customInterpolators = CustomInterpolators,
            };
        }

        public static PassDescriptor RasterShadowPass(InfinityTarget target) =>
            Pass(kRasterShadowPass, "SHADERPASS_SHADOWS", AlphaBlocks, ShadowFields, DepthOnlyStates(target), InstancedDithered, Defines(target), Includes(null, kDepthOnly), false);

        public static PassDescriptor ShadowCaster(InfinityTarget target) =>
            Pass(kShadowCaster, "SHADERPASS_SHADOWS", AlphaBlocks, ShadowFields, DepthOnlyStates(target), Instanced, Defines(target), Includes(null, kDepthOnly), false);

        public static PassDescriptor RasterDepthPass(InfinityTarget target) =>
            Pass(kRasterDepthPass, "SHADERPASS_DEPTH", AlphaBlocks, PositionFields, DepthOnlyStates(target), InstancedDithered, Defines(target), Includes(null, kDepthOnly), true);

        public static PassDescriptor RasterGBufferPass(InfinityTarget target) =>
            Pass(kRasterGBufferPass, "SHADERPASS_GBUFFER", LitBlocks, SurfaceFields, GBufferStates(target),
                With(new PragmaCollection { InstancedDithered, BakedLightingKeywords }, "multi_compile _ _DBUFFER", "multi_compile _ _CLUSTERED_DECALS", "multi_compile _ INFINITY_SIDEBAND"),
                Defines(target), Includes(kShading, kGBuffer), true);

        public static PassDescriptor RasterEmissivePass(InfinityTarget target) =>
            Pass(kRasterEmissivePass, "SHADERPASS_EMISSIVE", LitBlocks, SurfaceFields, EmissiveStates(target), InstancedDithered, Defines(target), Includes(null, kEmissive), false);

        public static PassDescriptor RasterForwardPass(InfinityTarget target) =>
            Pass(kRasterForwardPass, "SHADERPASS_FORWARD", LitBlocks, SurfaceFields, ForwardStates(target),
                With(new PragmaCollection { InstancedDithered, BakedLightingKeywords },
                    Concat(new[] { "multi_compile _ _DBUFFER", "multi_compile _ _CLUSTERED_DECALS", "multi_compile _ INFINITY_SIDEBAND" }, ScreenSpaceKeywords, LightingKeywords)),
                Defines(target), Includes(kShading, kForward), true);

        public static PassDescriptor MotionVectors(InfinityTarget target) =>
            Pass(kMotionVectors, "SHADERPASS_MOTION", AlphaBlocks, PositionFields, MotionStates(target), InstancedDithered, Defines(target), Includes(null, kMotion), false);

        public static PassDescriptor RasterTranslucentDepthPass(InfinityTarget target) =>
            Pass(kRasterTranslucentDepthPass, "SHADERPASS_TRANSLUCENT_DEPTH", AlphaBlocks, PositionFields, DepthOnlyStates(target), Instanced, Defines(target), Includes(null, kDepthOnly), false);

        public static PassDescriptor RasterTranslucentT0Pass(InfinityTarget target) =>
            Pass(kRasterTranslucentT0Pass, "SHADERPASS_TRANSLUCENT_T0", LitBlocks, SurfaceFields, TranslucentStates(target, true),
                With(new PragmaCollection { Instanced, BakedLightingKeywords },
                    Concat(new[] { "multi_compile _ INFINITY_WRITE_REACTIVE_MASK", "multi_compile _ _VOLUMETRIC_FOG", "multi_compile _ _AERIAL_PERSPECTIVE" }, LightingKeywords)),
                Defines(target), Includes(kShading, kTranslucentPass), false);

        public static PassDescriptor RasterTranslucentT1Pass(InfinityTarget target) =>
            Pass(kRasterTranslucentT1Pass, "SHADERPASS_TRANSLUCENT_T1", LitBlocks, SurfaceFields, TranslucentStates(target, true),
                With(new PragmaCollection { Instanced, BakedLightingKeywords },
                    Concat(new[] { "multi_compile _ INFINITY_WRITE_REACTIVE_MASK", "multi_compile _ _REFRACTION_PYRAMID" }, LightingKeywords)),
                Defines(target), Includes(kShading, kTranslucentPass), false);

        public static PassDescriptor RasterTranslucentT2Pass(InfinityTarget target) =>
            Pass(kRasterTranslucentT2Pass, "SHADERPASS_TRANSLUCENT_T2", LitBlocks, SurfaceFields, TranslucentStates(target, true),
                With(new PragmaCollection { Instanced, BakedLightingKeywords }, Concat(new[] { "multi_compile _ INFINITY_WRITE_REACTIVE_MASK" }, LightingKeywords)),
                Defines(target), Includes(kShading, kTranslucentPass), true);

        public static PassDescriptor RasterTranslucentT2UnlitPass(InfinityTarget target) =>
            Pass(kRasterTranslucentT2Pass, "SHADERPASS_TRANSLUCENT_T2", ColorBlocks, PositionFields, TranslucentStates(target, false), With(Instanced, "multi_compile _ INFINITY_WRITE_REACTIVE_MASK"),
                Defines(target), Includes(kTranslucent, kUnlitPass), true);

        public static PassDescriptor Meta(InfinityTarget target) =>
            Pass(kMeta, "SHADERPASS_META", MetaBlocks, MetaFields, MetaStates, NotInstanced, Defines(target), Includes(null, kMetaPass), false);

        public static PassDescriptor RasterDBufferPass(InfinityTarget target) =>
            Pass(kRasterDBufferPass, "SHADERPASS_DBUFFER", DecalBlocks, PositionFields, DecalStates, NotInstanced, new DefineCollection(), Includes(null, kDecalPass), false);

        private static readonly RenderStateCollection DirectDecalStates = new RenderStateCollection
        {
            { RenderState.ZTest(ZTest.Always) },
            { RenderState.ZWrite(ZWrite.Off) },
            { RenderState.Cull(Cull.Front) },
            { RenderState.Blend("Blend 0 SrcAlpha OneMinusSrcAlpha") },
            { RenderState.Blend("Blend 1 SrcAlpha OneMinusSrcAlpha") },
            { RenderState.ColorMask("ColorMask RGB 0") },
            { RenderState.ColorMask("ColorMask B 1") },
        };

        private static readonly RenderStateCollection DirectDecalNormalStates = new RenderStateCollection
        {
            { RenderState.ZTest(ZTest.Always) },
            { RenderState.ZWrite(ZWrite.Off) },
            { RenderState.Cull(Cull.Front) },
            { RenderState.Blend("Blend Off") },
        };

        public static PassDescriptor RasterDirectDecalPass(InfinityTarget target) =>
            Pass(kRasterDirectDecalPass, "SHADERPASS_DIRECT_DECAL", DecalBlocks, PositionFields, DirectDecalStates, NotInstanced, new DefineCollection(), Includes(null, kDirectDecalPass), false);

        public static PassDescriptor RasterDirectDecalReplaceAPass(InfinityTarget target) =>
            Pass(kRasterDirectDecalReplaceAPass, "SHADERPASS_DIRECT_DECAL_REPLACE_A", DecalBlocks, PositionFields, DirectDecalNormalStates, NotInstanced, new DefineCollection(), Includes(null, kDirectDecalNormalPass), false);

        public static PassDescriptor RasterDirectDecalReplaceBPass(InfinityTarget target) =>
            Pass(kRasterDirectDecalReplaceBPass, "SHADERPASS_DIRECT_DECAL_REPLACE_B", DecalBlocks, PositionFields, DirectDecalNormalStates, NotInstanced, new DefineCollection(), Includes(null, kDirectDecalNormalPass), false);
    }
}
