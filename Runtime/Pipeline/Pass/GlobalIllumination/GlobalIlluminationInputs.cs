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
        public RGTextureHandle pageTableHandle, probeRedHandle, probeGreenHandle, probeBlueHandle, probeStaticHandle, probeDepthHandle;
        public RGBufferHandle pagesHandle, indexHandle, bricksHandle, cellWallsHandle;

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
                probeRedHandle = graph.ImportTexture(pools.AcquireTexture(EGlobalIlluminationTexture.ProbeRadianceRed, out _)),
                probeGreenHandle = graph.ImportTexture(pools.AcquireTexture(EGlobalIlluminationTexture.ProbeRadianceGreen, out _)),
                probeBlueHandle = graph.ImportTexture(pools.AcquireTexture(EGlobalIlluminationTexture.ProbeRadianceBlue, out _)),
                probeStaticHandle = graph.ImportTexture(pools.AcquireTexture(EGlobalIlluminationTexture.ProbeStatic, out _)),
                probeDepthHandle = graph.ImportTexture(pools.AcquireTexture(EGlobalIlluminationTexture.ProbeDepth, out _)),
                pagesHandle = graph.ImportBuffer(pools.AcquireBuffer(EGlobalIlluminationBuffer.Pages)),
                indexHandle = graph.ImportBuffer(pools.AcquireBuffer(EGlobalIlluminationBuffer.Index)),
                bricksHandle = graph.ImportBuffer(pools.AcquireBuffer(EGlobalIlluminationBuffer.Bricks)),
                cellWallsHandle = graph.ImportBuffer(pools.AcquireBuffer(EGlobalIlluminationBuffer.CellWalls)),
            };
        }

        public void Read<THandle>(THandle passHandle) where THandle : struct, IPassHandle
        {
            if (!active)
            {
                return;
            }
            passHandle.ReadTexture(pageTableHandle);
            passHandle.ReadTexture(probeRedHandle);
            passHandle.ReadTexture(probeGreenHandle);
            passHandle.ReadTexture(probeBlueHandle);
            passHandle.ReadTexture(probeStaticHandle);
            passHandle.ReadTexture(probeDepthHandle);
            passHandle.ReadBuffer(pagesHandle);
            passHandle.ReadBuffer(indexHandle);
            passHandle.ReadBuffer(bricksHandle);
            passHandle.ReadBuffer(cellWallsHandle);
        }

        /// <summary>The field's bindings for one compute kernel (a reader outside the raster passes: the debug view).</summary>
        public readonly void Bind<TCommands>(in TCommands commands, ComputeShader shader, int kernel) where TCommands : struct, IComputeCommands
        {
            commands.SetComputeTextureParam(shader, kernel, GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.PageTable], pageTableHandle);
            commands.SetComputeTextureParam(shader, kernel, GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeRadianceRed], probeRedHandle);
            commands.SetComputeTextureParam(shader, kernel, GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeRadianceGreen], probeGreenHandle);
            commands.SetComputeTextureParam(shader, kernel, GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeRadianceBlue], probeBlueHandle);
            commands.SetComputeTextureParam(shader, kernel, GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeStatic], probeStaticHandle);
            commands.SetComputeTextureParam(shader, kernel, GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeDepth], probeDepthHandle);
            commands.SetComputeBufferParam(shader, kernel, GlobalIlluminationPassUtilityData.SRV_PagesID, pagesHandle);
            commands.SetComputeBufferParam(shader, kernel, GlobalIlluminationPassUtilityData.SRV_IndexID, indexHandle);
            commands.SetComputeBufferParam(shader, kernel, GlobalIlluminationPassUtilityData.SRV_BricksID, bricksHandle);
            commands.SetComputeBufferParam(shader, kernel, GlobalIlluminationPassUtilityData.SRV_CellWallsID, cellWallsHandle);
        }

        public readonly void BindGlobal<TCommands>(in TCommands commands) where TCommands : struct, IRasterCommands
        {
            commands.SetKeyword(GlobalIlluminationInputsShaderIDs.ReceiverKeyword, active);
            if (!active)
            {
                return;
            }
            commands.SetGlobalTexture(GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.PageTable], pageTableHandle);
            commands.SetGlobalTexture(GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeRadianceRed], probeRedHandle);
            commands.SetGlobalTexture(GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeRadianceGreen], probeGreenHandle);
            commands.SetGlobalTexture(GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeRadianceBlue], probeBlueHandle);
            commands.SetGlobalTexture(GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeStatic], probeStaticHandle);
            commands.SetGlobalTexture(GlobalIlluminationPassUtilityData.SRV_TextureIDs[(int)EGlobalIlluminationTexture.ProbeDepth], probeDepthHandle);
            commands.SetGlobalBuffer(GlobalIlluminationPassUtilityData.SRV_PagesID, pagesHandle);
            commands.SetGlobalBuffer(GlobalIlluminationPassUtilityData.SRV_IndexID, indexHandle);
            commands.SetGlobalBuffer(GlobalIlluminationPassUtilityData.SRV_BricksID, bricksHandle);
            commands.SetGlobalBuffer(GlobalIlluminationPassUtilityData.SRV_CellWallsID, cellWallsHandle);
        }
    }
}
