using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class GlobalIlluminationInputsShaderIDs
    {
        // The receivers' variant of BakedLighting.hlsl; the asset's light probe system decides it, never per camera.
        internal static readonly GlobalKeyword ReceiverKeyword = GlobalKeyword.Create("GLOBAL_ILLUMINATION_L1");
        internal static readonly int SRV_PageTable = Shader.PropertyToID("SRV_GlobalIlluminationPageTable");
        internal static readonly int SRV_Pages = Shader.PropertyToID("SRV_GlobalIlluminationPages");
        internal static readonly int SRV_Index = Shader.PropertyToID("SRV_GlobalIlluminationIndex");
        internal static readonly int SRV_Bricks = Shader.PropertyToID("SRV_GlobalIlluminationBricks");
    }

    /// <summary>
    /// The global illumination field a surface pass samples through FetchBakedLighting: declared on the pass (Read) and
    /// bound in its execute function (BindGlobal), which also sets the receiver keyword on or off. Inactive until a committed
    /// frame has uploaded the field (GlobalIlluminationModule.fieldPublished): never when the asset does not select Global
    /// Illumination, the device lacks a format or the module is off. The constants are the global GlobalIlluminationUniform
    /// the render call uploaded.
    /// </summary>
    internal struct GlobalIlluminationInputs
    {
        public bool active;
        public RGTextureHandle pageTableHandle, probeL0Handle, probeL1XHandle, probeL1YHandle, probeL1ZHandle, probeStaticHandle, probeDepthHandle;
        public RGBufferHandle pagesHandle, indexHandle, bricksHandle;

        internal static GlobalIlluminationInputs Query(RGBuilder graph, GlobalIlluminationModule module)
        {
            GlobalIlluminationPools pools = module.pools;
            if (!module.fieldPublished)
            {
                return default;
            }
            return new GlobalIlluminationInputs
            {
                active = true,
                pageTableHandle = graph.ImportTexture(pools.AcquireTexture(EGlobalIlluminationTexture.PageTable, out _)),
                probeL0Handle = graph.ImportTexture(pools.AcquireTexture(EGlobalIlluminationTexture.ProbeL0, out _)),
                probeL1XHandle = graph.ImportTexture(pools.AcquireTexture(EGlobalIlluminationTexture.ProbeL1X, out _)),
                probeL1YHandle = graph.ImportTexture(pools.AcquireTexture(EGlobalIlluminationTexture.ProbeL1Y, out _)),
                probeL1ZHandle = graph.ImportTexture(pools.AcquireTexture(EGlobalIlluminationTexture.ProbeL1Z, out _)),
                probeStaticHandle = graph.ImportTexture(pools.AcquireTexture(EGlobalIlluminationTexture.ProbeStatic, out _)),
                probeDepthHandle = graph.ImportTexture(pools.AcquireTexture(EGlobalIlluminationTexture.ProbeDepth, out _)),
                pagesHandle = graph.ImportBuffer(pools.AcquireBuffer(EGlobalIlluminationBuffer.Pages)),
                indexHandle = graph.ImportBuffer(pools.AcquireBuffer(EGlobalIlluminationBuffer.Index)),
                bricksHandle = graph.ImportBuffer(pools.AcquireBuffer(EGlobalIlluminationBuffer.Bricks)),
            };
        }

        public void Read<THandle>(THandle passHandle) where THandle : struct, IPassHandle
        {
            if (!active)
            {
                return;
            }
            passHandle.ReadTexture(pageTableHandle);
            passHandle.ReadTexture(probeL0Handle);
            passHandle.ReadTexture(probeL1XHandle);
            passHandle.ReadTexture(probeL1YHandle);
            passHandle.ReadTexture(probeL1ZHandle);
            passHandle.ReadTexture(probeStaticHandle);
            passHandle.ReadTexture(probeDepthHandle);
            passHandle.ReadBuffer(pagesHandle);
            passHandle.ReadBuffer(indexHandle);
            passHandle.ReadBuffer(bricksHandle);
        }

        public readonly void BindGlobal<TCommands>(in TCommands commands) where TCommands : struct, IRasterCommands
        {
            commands.SetKeyword(GlobalIlluminationInputsShaderIDs.ReceiverKeyword, active);
            if (!active)
            {
                return;
            }
            commands.SetGlobalTexture(GlobalIlluminationInputsShaderIDs.SRV_PageTable, pageTableHandle);
            commands.SetGlobalTexture(GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeL0], probeL0Handle);
            commands.SetGlobalTexture(GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeL1X], probeL1XHandle);
            commands.SetGlobalTexture(GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeL1Y], probeL1YHandle);
            commands.SetGlobalTexture(GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeL1Z], probeL1ZHandle);
            commands.SetGlobalTexture(GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeStatic], probeStaticHandle);
            commands.SetGlobalTexture(GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeDepth], probeDepthHandle);
            commands.SetGlobalBuffer(GlobalIlluminationInputsShaderIDs.SRV_Pages, pagesHandle);
            commands.SetGlobalBuffer(GlobalIlluminationInputsShaderIDs.SRV_Index, indexHandle);
            commands.SetGlobalBuffer(GlobalIlluminationInputsShaderIDs.SRV_Bricks, bricksHandle);
        }
    }
}
