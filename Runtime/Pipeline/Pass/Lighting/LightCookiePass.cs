using System.Collections.Generic;
using UnityEngine;
using InfinityTech.Core;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class LightCookiePassUtilityData
    {
        internal static readonly int Cookie_BlockID = Shader.PropertyToID("Cookie_Block");
        internal static readonly int Cookie_ChannelsID = Shader.PropertyToID("Cookie_Channels");
        internal static readonly int SRV_CookieSourceID = Shader.PropertyToID("SRV_CookieSource");
        internal static readonly int SRV_CookieCubeID = Shader.PropertyToID("SRV_CookieCube");
        internal static readonly int UAV_CookieAtlasID = Shader.PropertyToID("UAV_CookieAtlas");
        internal static readonly int UAV_CookieAtlasSourceID = Shader.PropertyToID("UAV_CookieAtlasSource");
    }

    internal sealed class LightCookiePass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;
        private readonly LightCookieAtlas m_LightCookieAtlas;
        private readonly List<CookieProduction> m_CookieProductions = new List<CookieProduction>(4);
        private int m_CookieProductionCount;
        private int m_LastGraphGeneration;

        internal LightCookiePass(RGBuilder graph, InfinityRenderPipelineResources resources, LightCookieAtlas lightCookieAtlas)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
            m_LightCookieAtlas = lightCookieAtlas;
        }

        private CookieProduction AcquireCookieProduction(int batchIndex)
        {
            int generation = m_RGBuilder.graphGeneration;
            if (generation != m_LastGraphGeneration)
            {
                m_LastGraphGeneration = generation;
                m_CookieProductionCount = 0;
            }
            CookieProduction observer;
            if (m_CookieProductionCount == m_CookieProductions.Count)
            {
                observer = new CookieProduction();
                m_CookieProductions.Add(observer);
            }
            else
            {
                observer = m_CookieProductions[m_CookieProductionCount];
            }
            m_CookieProductionCount++;
            observer.atlas = m_LightCookieAtlas;
            observer.batchIndex = batchIndex;
            return observer;
        }

        private struct LightCookiePassData
        {
            public ComputeKernel copy2D, cubeToOctahedral, downsample;
            public CookieUpload[] uploads;
            public int uploadCount;
            public RGTextureHandle atlasHandle;
        }

        private sealed class CookieProduction : IRGPassQueueObserver, IRGPassDiscardObserver
        {
            public LightCookieAtlas atlas;
            public int batchIndex;
            public void OnQueueFailed() { }
            public void OnQueued() => atlas.MarkBatchProduced(batchIndex);
            public void OnDiscarded() => atlas.RequeueBatch(batchIndex);
        }

        // Imports the cookie atlas when this camera's records reference it and uploads the textures that are new or
        // changed. Uploads queued by an earlier camera of the frame are not repeated.
        internal void ComputeLightCookies(in ViewContext context)
        {
            if (!context.features.ShouldRecord(EFrameFeature.LightCookies))
            {
                return;
            }
            context.features.ThrowIfCannotProduce(EFrameFeature.LightCookies);

            RGTextureHandle atlasHandle = m_RGBuilder.ImportTexture(m_LightCookieAtlas.GetAtlas());
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.LightCookieAtlas, atlasHandle);

            if (m_LightCookieAtlas.TakeUploads(out CookieUpload[] uploads, out int uploadCount, out int batchIndex))
            {
                {
                    RGComputePassHandle<LightCookiePassData> passHandle = m_RGBuilder.AddComputePass<LightCookiePassData>(PipelineProfiles.Get(CustomSamplerId.ComputeLightCookies));
                    ref LightCookiePassData passData = ref passHandle.GetPassData();
                    passData.copy2D = m_Resources.kernels.cookieCopy2D;
                    passData.cubeToOctahedral = m_Resources.kernels.cookieCubeToOctahedral;
                    passData.downsample = m_Resources.kernels.cookieDownsample;
                    passData.uploads = uploads;
                    passData.uploadCount = uploadCount;
                    passData.atlasHandle = passHandle.WriteTexture(atlasHandle);
                    passHandle.EnablePassCulling(false);
                    passHandle.SetQueueObserver(AcquireCookieProduction(batchIndex));
                    passHandle.SetExecuteFunc((in LightCookiePassData passData, in RGComputeEncoder cmdEncoder) =>
                    {
                        ComputeShader shader = passData.copy2D.shader;
                        ComputeKernel downsample = passData.downsample;
                        int count = passData.uploadCount;
                        CookieUpload[] recorded = passData.uploads;
                        for (int i = 0; i < count; ++i)
                        {
                            CookieUpload upload = recorded[i];
                            if (upload.source == null)
                            {
                                continue;
                            }
                            bool cube = upload.layout == ECookieLayout.Octahedral;
                            ComputeKernel kernel = cube ? passData.cubeToOctahedral : passData.copy2D;
                            int sourceSize = cube ? 2 * upload.source.width : Mathf.Max(upload.source.width, upload.source.height);
                            float lodBias = Mathf.Log(Mathf.Max(1, sourceSize) / (float)upload.size, 2);
                            cmdEncoder.SetComputeVectorParam(shader, LightCookiePassUtilityData.Cookie_BlockID, new Vector4(upload.position.x, upload.position.y, upload.size, lodBias));
                            cmdEncoder.SetComputeIntParam(shader, LightCookiePassUtilityData.Cookie_ChannelsID, (int)upload.channels);
                            cmdEncoder.SetComputeTextureParam(shader, kernel.index, cube ? LightCookiePassUtilityData.SRV_CookieCubeID : LightCookiePassUtilityData.SRV_CookieSourceID, upload.source, TextureView.Whole(upload.source));
                            cmdEncoder.SetComputeTextureParam(shader, kernel.index, LightCookiePassUtilityData.UAV_CookieAtlasID, passData.atlasHandle, 0);
                            cmdEncoder.DispatchCompute(shader, kernel.index, kernel.GroupsX(upload.size), kernel.GroupsY(upload.size), 1);

                            // The block's mips: mip m covers (position >> m, size >> m) down to one texel.
                            for (int mip = 1; (upload.size >> mip) >= 1; ++mip)
                            {
                                int size = upload.size >> mip;
                                cmdEncoder.SetComputeVectorParam(shader, LightCookiePassUtilityData.Cookie_BlockID, new Vector4(upload.position.x >> mip, upload.position.y >> mip, size, 0));
                                cmdEncoder.SetComputeTextureParam(shader, downsample.index, LightCookiePassUtilityData.UAV_CookieAtlasSourceID, passData.atlasHandle, mip - 1);
                                cmdEncoder.SetComputeTextureParam(shader, downsample.index, LightCookiePassUtilityData.UAV_CookieAtlasID, passData.atlasHandle, mip);
                                cmdEncoder.DispatchCompute(shader, downsample.index, downsample.GroupsX(size), downsample.GroupsY(size), 1);
                            }
                        }
                    });
                }
            }

            context.features.MarkProduced(EFrameFeature.LightCookies);
        }
    }
}
