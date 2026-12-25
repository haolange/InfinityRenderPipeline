using System;
using UnityEngine;
using UnityEditor.ShaderGraph;

namespace UnityEditor.Rendering.Infinity.ShaderGraph
{
    // InfinityPipeline/Decal as a graph: the DBuffer, direct GBuffer and Replace Normal passes projected through the decal
    // box (object space -0.5..0.5, projecting along -Y). The graph sees the projected position, uv0 = object xz + 0.5 and
    // the projector's tangent frame. _DecalTarget and _DecalReplaceNormal pick the passes (DecalTargetUtility), set in
    // InfinityDecalGUI. A graph decal cannot be clustered: clustered decals take InfinityPipeline/Decal's look.
    internal sealed class InfinityDecalSubTarget : InfinitySubTarget
    {
        private static readonly GUID kSourceCodeGuid = new GUID("e8aaf6db0f084cab919a993eb4d01e68"); // InfinityDecalSubTarget.cs
        public const string kMaterialGUI = "InfinityTech.Rendering.Editor.InfinityDecalGUI";

        public InfinityDecalSubTarget()
        {
            displayName = "Decal";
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
                renderType = $"{RenderType.Opaque}",
                renderQueue = "Geometry+100",
                generatesPreview = false,
                passes = new PassCollection
                {
                    InfinityPasses.RasterDBufferPass(target),
                    InfinityPasses.RasterDirectDecalPass(target),
                    InfinityPasses.RasterDirectDecalReplaceAPass(target),
                    InfinityPasses.RasterDirectDecalReplaceBPass(target),
                }
            };
            context.AddSubShader(subShader);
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
            context.AddBlock(BlockFields.SurfaceDescription.Occlusion);
            context.AddBlock(BlockFields.SurfaceDescription.Alpha);
        }

        // The drawn target, read by DecalContext and DecalTargetUtility: DBuffer by default.
        public override void CollectShaderProperties(PropertyCollector collector, GenerationMode generationMode)
        {
            InfinityTarget.AddMaterialFloat(collector, "_DecalTarget", 0);
            InfinityTarget.AddMaterialFloat(collector, "_DecalReplaceNormal", 0);
        }

        public override void GetPropertiesGUI(ref TargetPropertyGUIContext context, Action onChange, Action<string> registerUndo)
        {
        }
    }
}
