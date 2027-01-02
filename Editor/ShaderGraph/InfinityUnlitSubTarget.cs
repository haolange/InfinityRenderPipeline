using System;
using UnityEngine;
using UnityEditor.ShaderGraph;

namespace UnityEditor.Rendering.Infinity.ShaderGraph
{
    // An unlit graph: an emissive translucent surface drawn in the T2 stage, with motion vectors and reactive mask like
    // InfinityPipeline/Unlit.
    internal sealed class InfinityUnlitSubTarget : InfinitySubTarget
    {
        private static readonly GUID kSourceCodeGuid = new GUID("364e95d048654395820f179db1a6c842"); // InfinityUnlitSubTarget.cs

        public InfinityUnlitSubTarget()
        {
            displayName = "Unlit";
        }

        public override bool IsActive() => true;

        public override void Setup(ref TargetSetupContext context)
        {
            base.Setup(ref context);
            context.AddAssetDependency(kSourceCodeGuid, AssetCollection.Flags.SourceDependency);
            if (!context.HasCustomEditorForRenderPipeline(InfinityTarget.kPipelineAssetType) && string.IsNullOrEmpty(target.customEditorGUI))
                context.AddCustomEditorForRenderPipeline("InfinityTech.Rendering.Editor.InfinityShaderGraphUnlitGUI", InfinityTarget.kPipelineAssetType);
            var subShader = new SubShaderDescriptor
            {
                pipelineTag = InfinityTarget.kPipelineTag,
                renderType = $"{RenderType.Transparent}",
                renderQueue = $"{UnityEditor.ShaderGraph.RenderQueue.Transparent}",
                generatesPreview = true,
                passes = new PassCollection
                {
                    InfinityPasses.RasterTranslucentT2UnlitPass(target),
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
            context.AddBlock(BlockFields.SurfaceDescription.Emission);
            context.AddBlock(BlockFields.SurfaceDescription.Alpha);
            context.AddBlock(BlockFields.SurfaceDescription.AlphaClipThreshold, target.alphaClip);
        }

        public override void GetPropertiesGUI(ref TargetPropertyGUIContext context, Action onChange, Action<string> registerUndo)
        {
            target.GetTranslucencyPropertiesGUI(ref context, onChange, registerUndo, false);
        }
    }
}
