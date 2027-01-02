using System;
using UnityEngine;
using UnityEditor.ShaderGraph;

namespace UnityEditor.Rendering.Infinity.ShaderGraph
{
    // A Standard surface as a graph: every LightMode of InfinityPipeline/Surface, with the surface route and translucent
    // stage as material properties so MaterialRouteUtility enables the same passes it enables for composed surfaces. The
    // subshader carries the routing tags and the mesh pipeline's instancing tag.
    internal sealed class InfinityLitSubTarget : InfinitySubTarget
    {
        private static readonly GUID kSourceCodeGuid = new GUID("2b18117aefbe4a0eacbeab9537b5274d"); // InfinityLitSubTarget.cs
        public const string kMaterialGUI = "InfinityTech.Rendering.Editor.InfinityShaderGraphLitGUI";

        public InfinityLitSubTarget()
        {
            displayName = "Lit";
        }

        public override bool IsActive() => true;

        public override void Setup(ref TargetSetupContext context)
        {
            base.Setup(ref context);
            context.AddAssetDependency(kSourceCodeGuid, AssetCollection.Flags.SourceDependency);
            if (!context.HasCustomEditorForRenderPipeline(InfinityTarget.kPipelineAssetType) && string.IsNullOrEmpty(target.customEditorGUI))
                context.AddCustomEditorForRenderPipeline(kMaterialGUI, InfinityTarget.kPipelineAssetType);

            var subShader = new SubShaderDescriptor
            {
                pipelineTag = InfinityTarget.kPipelineTag,
                renderType = target.renderType,
                renderQueue = target.renderQueue,
                customTags = InfinityTarget.kLitSubShaderTags,
                generatesPreview = true,
                passes = new PassCollection
                {
                    InfinityPasses.RasterShadowPass(target),
                    InfinityPasses.ShadowCaster(target),
                    InfinityPasses.RasterDepthPass(target),
                    InfinityPasses.RasterGBufferPass(target),
                    InfinityPasses.RasterEmissivePass(target),
                    InfinityPasses.RasterForwardPass(target),
                    InfinityPasses.MotionVectors(target),
                    InfinityPasses.RasterTranslucentDepthPass(target),
                    InfinityPasses.RasterTranslucentT0Pass(target),
                    InfinityPasses.RasterTranslucentT1Pass(target),
                    InfinityPasses.RasterTranslucentT2Pass(target),
                    InfinityPasses.Meta(target),
                }
            };
            target.AddSurface(ref context, subShader);
        }

        public override void GetFields(ref TargetFieldContext context)
        {
        }

        public override void GetActiveBlocks(ref TargetActiveBlockContext context)
        {
            context.AddBlock(BlockFields.SurfaceDescription.BaseColor);
            context.AddBlock(BlockFields.SurfaceDescription.NormalTS);
            context.AddBlock(BlockFields.SurfaceDescription.Metallic);
            context.AddBlock(InfinityBlockFields.SurfaceDescription.Roughness);
            context.AddBlock(InfinityBlockFields.SurfaceDescription.SpecularLevel);
            context.AddBlock(BlockFields.SurfaceDescription.Occlusion);
            context.AddBlock(BlockFields.SurfaceDescription.Emission);
            context.AddBlock(BlockFields.SurfaceDescription.Alpha, target.translucent || target.alphaClip);
            context.AddBlock(BlockFields.SurfaceDescription.AlphaClipThreshold, target.alphaClip);
        }

        public override void CollectShaderProperties(PropertyCollector collector, GenerationMode generationMode)
        {
            InfinityTarget.AddMaterialFloat(collector, "_SurfaceRoute", (float)target.surfaceRoute);
            InfinityTarget.AddMaterialFloat(collector, "_TranslucentStage", (float)target.translucentStage);
            InfinityTarget.AddMaterialFloat(collector, "_RefractionStrength", 0.04f);
            // MaterialRouteUtility.ApplyPassState rewrites it with the route: Deferred 2, Forward 0.
            InfinityTarget.AddMaterialFloat(collector, "_StencilRefGBuffer", target.surfaceRoute == InfinitySurfaceRoute.Deferred ? InfinityPasses.k_DeferredStencilBit : 0);
        }

        public override void GetPropertiesGUI(ref TargetPropertyGUIContext context, Action onChange, Action<string> registerUndo)
        {
            target.GetRoutePropertiesGUI(ref context, onChange, registerUndo);
        }
    }
}
