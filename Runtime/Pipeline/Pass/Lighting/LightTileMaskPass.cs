using System.Runtime.InteropServices;
using UnityEngine;
using InfinityTech.Core;
using Unity.Mathematics;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Rendering.Pipeline
{
    // GPU-RECORD: CBV_LightTileParameters Shaders/Pass/Lighting/Compute_LightTileMask.compute
    [StructLayout(LayoutKind.Sequential)]
    internal struct LightTileParameters
    {
        public Vector4 tileCount;
        public uint itemCount;
        public uint wordCount;
        public uint padding0;
        public uint padding1;
    }

    internal static class LightTileMaskPassUtilityData
    {
        internal static readonly int CBV_LightTileParametersID = Shader.PropertyToID("CBV_LightTileParameters");
        internal const string MaskBufferName = "LightTileMasks";
        internal static readonly int UAV_LightTileMasksID = Shader.PropertyToID("UAV_LightTileMasks");
    }

    // The camera's light-loop constants as Shaders/Library/Lighting/LightLoopUniform.hlsl reads them, uploaded once per
    // camera before its graph (ResolveLightLoopUniform) and bound globally for raster and compute passes.
    // GPU-RECORD: LightLoopUniform Shaders/Library/Lighting/LightLoopUniform.hlsl
    [StructLayout(LayoutKind.Sequential)]
    internal struct LightLoopUniform
    {
        public Vector4 tileParameters;
        public Vector4 zBinParameters;
        public int directionalCount;
        public int localCount;
        public int sunRecordIndex;
        public int padding0;
    }

    // Resources of the shared light loop (Shaders/Library/Lighting/LightLoop.hlsl) and light cookies
    // (Lighting/LightCookie.hlsl). Query once at record time, declare reads with Read, then bind.
    internal struct LightLoopInputs
    {
        public RGBufferHandle zBinsHandle;
        public RGBufferHandle tileMasksHandle;
        public RGBufferHandle cookiesHandle;
        public RGTextureHandle cookieAtlasHandle;
        public bool hasCookies;
        public bool hasCookieAtlas;

        public void Read<THandle>(THandle passHandle) where THandle : struct, IPassHandle
        {
            passHandle.ReadBuffer(zBinsHandle);
            passHandle.ReadBuffer(tileMasksHandle);
            if (hasCookies)
            {
                passHandle.ReadBuffer(cookiesHandle);
            }
            if (hasCookieAtlas)
            {
                passHandle.ReadTexture(cookieAtlasHandle);
            }
        }

        public void Bind<TCommands>(in TCommands commands, ComputeShader shader, int kernel) where TCommands : struct, IComputeCommands
        {
            if (hasCookies)
            {
                commands.SetKeyword(LightShaderIDs.LightCookiesKeyword, hasCookieAtlas);
                commands.SetComputeBufferParam(shader, kernel, LightShaderIDs.LightCookies, cookiesHandle);
                if (hasCookieAtlas)
                {
                    commands.SetComputeTextureParam(shader, kernel, LightShaderIDs.LightCookieAtlas, cookieAtlasHandle);
                }
            }
            commands.SetComputeBufferParam(shader, kernel, LightShaderIDs.LightZBins, zBinsHandle);
            commands.SetComputeBufferParam(shader, kernel, LightShaderIDs.LightTileMasks, tileMasksHandle);
        }

        public void BindGlobal<TCommands>(in TCommands commands) where TCommands : struct, IRasterCommands
        {
            if (hasCookies)
            {
                commands.SetKeyword(LightShaderIDs.LightCookiesKeyword, hasCookieAtlas);
                commands.SetGlobalBuffer(LightShaderIDs.LightCookies, cookiesHandle);
                if (hasCookieAtlas)
                {
                    commands.SetGlobalTexture(LightShaderIDs.LightCookieAtlas, cookieAtlasHandle);
                }
            }
            commands.SetGlobalBuffer(LightShaderIDs.LightZBins, zBinsHandle);
            commands.SetGlobalBuffer(LightShaderIDs.LightTileMasks, tileMasksHandle);
        }
    }

    internal sealed class LightTileMaskPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;

        internal LightTileMaskPass(RGBuilder graph, InfinityRenderPipelineResources resources)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
        }

        private struct LightTileMaskPassData
        {
            public RGConstantsHandle parametersHandle;
            public int wordCount;
            public int2 tileCount;
            public ComputeKernel kernel;
            public RGBufferHandle tileRectsHandle;
            public RGBufferHandle tileMasksHandle;
        }

        // The camera's light-loop constants, from the light context built after culling.
        internal static LightLoopUniform ResolveLightLoopUniform(in ViewContext context)
        {
            LightContext lightContext = context.lights;
            return new LightLoopUniform
            {
                tileParameters = lightContext.TileParams,
                zBinParameters = lightContext.ZBinParams,
                directionalCount = lightContext.DirectionalLightCount,
                localCount = lightContext.LocalLightCount,
                sunRecordIndex = lightContext.SunRecordIndex
            };
        }

        // The light loop's buffers for this camera: the GPU tile masks when local lights are visible, otherwise a
        // one-word empty mask (the z-bins are all empty, so no pixel reads past it). Pass includeCookies: false for
        // consumers that do not include LightCookie.hlsl (e.g. ContactShadowPass).
        internal static LightLoopInputs QueryLightLoop(RGBuilder graph, in ViewContext context, bool includeCookies = true)
        {
            LightContext lightContext = context.lights;
            bool hasCookieAtlas = includeCookies && context.features.ShouldRecord(EFrameFeature.LightCookies);
            RGTextureHandle cookieAtlasHandle = hasCookieAtlas ? graph.scoper.QueryTexture(InfinityShaderIDs.LightCookieAtlas) : default;
            return new LightLoopInputs
            {
                cookiesHandle = includeCookies ? graph.scoper.QueryBuffer(LightShaderIDs.LightCookieBuffer) : default,
                cookieAtlasHandle = cookieAtlasHandle,
                hasCookies = includeCookies,
                hasCookieAtlas = hasCookieAtlas,
                zBinsHandle = graph.scoper.QueryBuffer(LightShaderIDs.LightZBinBuffer),
                tileMasksHandle = lightContext.HasLocalLightList()
                    ? graph.scoper.QueryBuffer(InfinityShaderIDs.LightTileMaskBuffer)
                    : graph.scoper.QueryBuffer(LightShaderIDs.EmptyLightTileMaskBuffer),
            };
        }

        // Builds the tile bitmasks (tiles x words) from the lights' tile rectangles.
        internal void ComputeLightTileMask(in ViewContext context)
        {
            LightContext lightContext = context.lights;
            if (!lightContext.HasLocalLightList())
            {
                return;
            }

            // Visible local lights make the list a required producer: a blocked feature fails at record time.
            context.features.ThrowIfCannotProduce(EFrameFeature.LocalLightList);

            int2 tileCount = lightContext.TileCount;
            int wordCount = lightContext.TileWordCount;
            RGBufferHandle tileMasksHandle = m_RGBuilder.scoper.CreateBuffer(InfinityShaderIDs.LightTileMaskBuffer, new BufferDescriptor
            {
                name = LightTileMaskPassUtilityData.MaskBufferName,
                count = math.max(1, tileCount.x * tileCount.y * wordCount),
                stride = sizeof(uint),
                target = GraphicsBuffer.Target.Structured
            });

            {
                RGComputePassHandle<LightTileMaskPassData> passHandle = m_RGBuilder.AddComputePass<LightTileMaskPassData>(PipelineProfiles.Get(CustomSamplerId.ComputeLightTileMask));
                ref LightTileMaskPassData passData = ref passHandle.GetPassData();
                passData.parametersHandle = passHandle.WriteConstants(new LightTileParameters
                {
                    tileCount = new Vector4(tileCount.x, tileCount.y, 0, 0),
                    itemCount = (uint)lightContext.LocalLightCount,
                    wordCount = (uint)wordCount
                });
                passData.wordCount = wordCount;
                passData.tileCount = tileCount;
                passData.kernel = m_Resources.kernels.lightTileMask;
                passData.tileRectsHandle = passHandle.ReadBuffer(m_RGBuilder.scoper.QueryBuffer(LightShaderIDs.LightTileRectBuffer));
                passData.tileMasksHandle = passHandle.WriteBuffer(tileMasksHandle);

                passHandle.EnablePassCulling(false);
                passHandle.EnableAsyncCompute(true);
                passHandle.SetExecuteFunc((in LightTileMaskPassData passData, in RGComputeEncoder cmdEncoder) =>
                {
                    ComputeKernel kernel = passData.kernel;
                    ComputeShader shader = kernel.shader;
                    int total = passData.tileCount.x * passData.tileCount.y * passData.wordCount;
                    cmdEncoder.SetComputeConstantBufferParam(shader, LightTileMaskPassUtilityData.CBV_LightTileParametersID, passData.parametersHandle);
                    cmdEncoder.SetComputeBufferParam(shader, kernel.index, LightShaderIDs.LightTileRects, passData.tileRectsHandle);
                    cmdEncoder.SetComputeBufferParam(shader, kernel.index, LightTileMaskPassUtilityData.UAV_LightTileMasksID, passData.tileMasksHandle);
                    cmdEncoder.DispatchCompute(shader, kernel.index, kernel.GroupsX(total), 1, 1);
                });
            }
            context.features.MarkProduced(EFrameFeature.LocalLightList);
        }
    }
}
