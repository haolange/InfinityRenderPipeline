using System.Collections.Generic;
using UnityEngine;
using InfinityTech.Core;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.Reflection;

namespace InfinityTech.Rendering.Pipeline
{
    internal struct ReflectionInputs
    {
        public RGBufferHandle probesHandle;
        public RGBufferHandle clusterHeadersHandle;
        public RGBufferHandle clusterIndicesHandle;
        public RGTextureHandle probeAtlasHandle;
        public RGBufferHandle momentsHandle;
        public bool hasProbeAtlas;

        public static ReflectionInputs Query(RGBuilder graph, in ViewContext context)
        {
            bool hasProbeAtlas = context.features.ShouldRecord(EFrameFeature.ReflectionProbes);
            RGTextureHandle probeAtlasHandle = hasProbeAtlas ? graph.scoper.QueryTexture(InfinityShaderIDs.ReflectionProbeAtlas) : default;
            return new ReflectionInputs
            {
                probesHandle = graph.scoper.QueryBuffer(ReflectionShaderIDs.ReflectionProbeBuffer),
                clusterHeadersHandle = graph.scoper.QueryBuffer(ReflectionShaderIDs.ProbeClusterHeaderBuffer),
                clusterIndicesHandle = graph.scoper.QueryBuffer(ReflectionShaderIDs.ProbeClusterIndexBuffer),
                probeAtlasHandle = probeAtlasHandle,
                momentsHandle = hasProbeAtlas ? graph.scoper.QueryBuffer(ReflectionShaderIDs.ProbeMomentsBuffer) : default,
                hasProbeAtlas = hasProbeAtlas
            };
        }

        public void Read<THandle>(THandle passHandle) where THandle : struct, IPassHandle
        {
            passHandle.ReadBuffer(probesHandle);
            passHandle.ReadBuffer(clusterHeadersHandle);
            passHandle.ReadBuffer(clusterIndicesHandle);
            if (hasProbeAtlas)
            {
                passHandle.ReadTexture(probeAtlasHandle);
                passHandle.ReadBuffer(momentsHandle);
            }
        }

        public void Bind<TCommands>(in TCommands commands, ComputeShader shader, int kernel) where TCommands : struct, IComputeCommands
        {
            commands.SetKeyword(ReflectionShaderIDs.ReflectionProbesKeyword, hasProbeAtlas);
            commands.SetComputeBufferParam(shader, kernel, ReflectionShaderIDs.ReflectionProbes, probesHandle);
            commands.SetComputeBufferParam(shader, kernel, ReflectionShaderIDs.ProbeClusterHeaders, clusterHeadersHandle);
            commands.SetComputeBufferParam(shader, kernel, ReflectionShaderIDs.ProbeClusterIndices, clusterIndicesHandle);
            if (hasProbeAtlas)
            {
                commands.SetComputeTextureParam(shader, kernel, ReflectionShaderIDs.ReflectionProbeAtlas, probeAtlasHandle);
            }
        }

        public void BindGlobal<TCommands>(in TCommands commands) where TCommands : struct, IRasterCommands
        {
            commands.SetKeyword(ReflectionShaderIDs.ReflectionProbesKeyword, hasProbeAtlas);
            commands.SetGlobalBuffer(ReflectionShaderIDs.ReflectionProbes, probesHandle);
            commands.SetGlobalBuffer(ReflectionShaderIDs.ProbeClusterHeaders, clusterHeadersHandle);
            commands.SetGlobalBuffer(ReflectionShaderIDs.ProbeClusterIndices, clusterIndicesHandle);
            if (hasProbeAtlas)
            {
                commands.SetGlobalTexture(ReflectionShaderIDs.ReflectionProbeAtlas, probeAtlasHandle);
                commands.SetGlobalBuffer(ReflectionShaderIDs.ProbeMoments, momentsHandle);
            }
        }
    }

#if UNITY_6000_7_OR_NEWER
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal static class ReflectionProbePassUtilityData
    {
        internal static readonly ProfilingSampler FilterProbeArraySampler = new ProfilingSampler("FilterArray");
        internal static readonly ProfilingSampler FilterProbeCubeSampler = new ProfilingSampler("FilterCube");
        // Importance samples per texel of a probe mip; the source mips carry the low frequencies.
        internal const int FilterSampleCount = 32;
        internal static readonly int RasterReflectionResolutionID = Shader.PropertyToID("_RasterReflectionResolution");
    }

    internal sealed class ReflectionProbePass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;
        private readonly ReflectionProbeAtlas m_ReflectionProbeAtlas;
        private readonly List<ReflectionProbeProduction> m_ReflectionProbeProductions = new List<ReflectionProbeProduction>(4);
        private int m_ReflectionProbeProductionCount;
        private int m_LastGraphGeneration;

        internal ReflectionProbePass(RGBuilder graph, InfinityRenderPipelineResources resources, ReflectionProbeAtlas reflectionProbeAtlas)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
            m_ReflectionProbeAtlas = reflectionProbeAtlas;
        }

        private ReflectionProbeProduction AcquireReflectionProbeProduction(int batchIndex)
        {
            int generation = m_RGBuilder.graphGeneration;
            if (generation != m_LastGraphGeneration)
            {
                m_LastGraphGeneration = generation;
                m_ReflectionProbeProductionCount = 0;
            }
            ReflectionProbeProduction observer;
            if (m_ReflectionProbeProductionCount == m_ReflectionProbeProductions.Count)
            {
                observer = new ReflectionProbeProduction();
                m_ReflectionProbeProductions.Add(observer);
            }
            else
            {
                observer = m_ReflectionProbeProductions[m_ReflectionProbeProductionCount];
            }
            m_ReflectionProbeProductionCount++;
            observer.atlas = m_ReflectionProbeAtlas;
            observer.batchIndex = batchIndex;
            return observer;
        }

        private struct ReflectionUploadPassData
        {
            public ReflectionContext context;
        }

        private struct ReflectionProbeFilterPassData
        {
            public ComputeKernel filterCubeToArray;
            public ComputeKernel filterArrayToArray;
            public ComputeKernel projectProbeCube;
            public ComputeKernel projectProbeArray;
            public RGBufferHandle momentsHandle;
            public ProbeCubeUpload[] uploads;
            public int uploadCount;
            public int resolution;
            public int mipCount;
            public RGTextureHandle atlasHandle;
        }

        private struct RasterReflectionPassData
        {
            public Vector4 resolution;
            public RGRendererListHandle rendererListHandle;
            public RGTextureHandle depthTextureHandle;
            public RGTextureHandle gBufferAHandle;
            public RGTextureHandle gBufferBHandle;
            public RGTextureHandle atlasHandle;
        }

        private sealed class ReflectionProbeProduction : IRGPassQueueObserver, IRGPassDiscardObserver
        {
            public ReflectionProbeAtlas atlas;
            public int batchIndex;
            public void OnQueueFailed() { }
            public void OnQueued() => atlas.MarkBatchProduced(batchIndex);
            public void OnDiscarded() => atlas.RequeueBatch(batchIndex);
        }

        internal void UploadReflectionData(ReflectionContext context)
        {
            RGTransferPassHandle<ReflectionUploadPassData> passHandle = m_RGBuilder.AddTransferPass<ReflectionUploadPassData>(PipelineProfiles.Get(CustomSamplerId.UploadReflectionData));
            passHandle.GetPassData().context = context;
            m_RGBuilder.scoper.RegisterBuffer(ReflectionShaderIDs.ReflectionProbeBuffer, passHandle.WriteBuffer(m_RGBuilder.ImportBuffer(context.ProbeBuffer, "ReflectionProbeBuffer")));
            m_RGBuilder.scoper.RegisterBuffer(ReflectionShaderIDs.ProbeClusterHeaderBuffer, passHandle.WriteBuffer(m_RGBuilder.ImportBuffer(context.ClusterHeaderBuffer, "ProbeClusterHeaderBuffer")));
            m_RGBuilder.scoper.RegisterBuffer(ReflectionShaderIDs.ProbeClusterIndexBuffer, passHandle.WriteBuffer(m_RGBuilder.ImportBuffer(context.ClusterIndexBuffer, "ProbeClusterIndexBuffer")));
            passHandle.SetExecuteFunc((in ReflectionUploadPassData data, in RGTransferEncoder commands) => data.context.Upload(commands));
        }

        // Imports the probe atlas when probes reach this camera's screen and GGX-filters the cubes that are new, changed
        // or realtime (once per frame across cameras). Cluster headers/indices are uploaded by UploadReflectionData.
        internal void ComputeReflectionProbes(in ViewContext context)
        {
            if (!context.features.ShouldRecord(EFrameFeature.ReflectionProbes))
            {
                return;
            }
            context.features.ThrowIfCannotProduce(EFrameFeature.ReflectionProbes);

            RGTextureHandle atlasHandle = m_RGBuilder.ImportTexture(m_ReflectionProbeAtlas.GetAtlas());
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.ReflectionProbeAtlas, atlasHandle);

            RGBufferHandle momentsHandle = m_RGBuilder.ImportBuffer(m_ReflectionProbeAtlas.GetMoments());
            m_RGBuilder.scoper.RegisterBuffer(ReflectionShaderIDs.ProbeMomentsBuffer, momentsHandle);
            if (m_ReflectionProbeAtlas.TakeUploads(out ProbeCubeUpload[] uploads, out int uploadCount, out int batchIndex))
            {
                RGComputePassHandle<ReflectionProbeFilterPassData> passHandle = m_RGBuilder.AddComputePass<ReflectionProbeFilterPassData>(PipelineProfiles.Get(CustomSamplerId.ComputeReflectionProbes));
                ref ReflectionProbeFilterPassData passData = ref passHandle.GetPassData();
                passData.momentsHandle = passHandle.WriteBuffer(momentsHandle);
                passData.projectProbeCube = m_Resources.kernels.projectProbeCube;
                passData.projectProbeArray = m_Resources.kernels.projectProbeArray;
                passData.filterCubeToArray = m_Resources.kernels.filterCubeToArray;
                passData.filterArrayToArray = m_Resources.kernels.filterArrayToArray;
                // Produced arrays can also be written by a different scope of this frame graph.
                for (int index = 0; index < uploadCount; ++index)
                {
                    RTHandle arrayHandle = uploads[index].arrayHandle;
                    if (arrayHandle != null)
                    {
                        passHandle.ReadTexture(m_RGBuilder.ImportTexture(arrayHandle));
                    }
                }
                passData.uploads = uploads;
                passData.uploadCount = uploadCount;
                passData.resolution = m_ReflectionProbeAtlas.Resolution;
                passData.mipCount = m_ReflectionProbeAtlas.MipCount;
                passData.atlasHandle = passHandle.WriteTexture(atlasHandle);
                passHandle.EnablePassCulling(false);
                passHandle.SetQueueObserver(AcquireReflectionProbeProduction(batchIndex));
                passHandle.SetExecuteFunc((in ReflectionProbeFilterPassData passData, in RGComputeEncoder cmdEncoder) =>
                {
                    int count = passData.uploadCount;
                    ProbeCubeUpload[] recorded = passData.uploads;
                    for (int i = 0; i < count; ++i)
                    {
                        ProbeCubeUpload upload = recorded[i];
                        if (upload.source == null)
                        {
                            continue;
                        }
                        // Intensity and HDR decode stay in the record (params.x), so a changed intensity needs no refilter. A
                        // produced cube (ReflectionCubeSource) is a 6-slice array.
                        bool produced = upload.arrayHandle != null;
                        using var filterScope = cmdEncoder.Profile(produced
                            ? ReflectionProbePassUtilityData.FilterProbeArraySampler
                            : ReflectionProbePassUtilityData.FilterProbeCubeSampler);
                        CubeFilterUtilityData.ProjectProbe(cmdEncoder, produced ? passData.projectProbeArray : passData.projectProbeCube,
                            upload, passData.momentsHandle);
                        for (int mip = 0; mip < passData.mipCount; ++mip)
                        {
                            float roughness = CubeFilterUtilityData.MipRoughness(mip, passData.mipCount);
                            if (produced)
                            {
                                CubeFilterUtilityData.FilterArrayToArray(cmdEncoder, passData.filterArrayToArray, upload.source, passData.atlasHandle,
                                    passData.resolution, mip, roughness, upload.slot * 6, ReflectionProbePassUtilityData.FilterSampleCount);
                                continue;
                            }
                            CubeFilterUtilityData.FilterCubeToArray(cmdEncoder, passData.filterCubeToArray, upload.source, 1.0f,
                                CubeFilterUtilityData.LinearHDRDecode, passData.atlasHandle, passData.resolution, mip, roughness, upload.slot * 6,
                                ReflectionProbePassUtilityData.FilterSampleCount);
                        }
                    }
                });
            }

            context.features.MarkProduced(EFrameFeature.ReflectionProbes);
        }

        // Raster reflection volumes with an atlas slot draw their meshes (InfinityPipeline/RasterReflection) into the raster
        // reflection target: depth, the GBuffer surface proxy and the probe atlas their cubes were filtered into this frame.
        internal void RasterReflections(in ViewContext context)
        {
            if (context.reflections.RasterReflectionCount == 0 || !context.features.ShouldRecord(EFrameFeature.ReflectionProbes))
            {
                return;
            }

            int width = context.dimensions.internalSize.x;
            int height = context.dimensions.internalSize.y;
            var rasterDescriptor = new TextureDescriptor(width, height, ETextureSizingDomain.Internal)
            {
                name = "RasterReflectionTexture",
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R16G16B16A16_SFloat,
                clearColor = Color.clear
            };
            RGTextureHandle rasterReflectionHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.RasterReflectionBuffer, rasterDescriptor);
            RGTextureHandle depthTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer);
            RGTextureHandle gBufferAHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.GBufferA);
            RGTextureHandle gBufferBHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.GBufferB);
            RGTextureHandle atlasHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.ReflectionProbeAtlas);

            RGRendererListHandle rendererListHandle = m_RGBuilder.CreateRendererList(CameraRendererLists.Create(
                context.cullingResults, context.camera, InfinityPassIDs.RasterReflectionPass,
                new RenderQueueRange(2000, 2999), SortingCriteria.RendererPriority | SortingCriteria.CommonOpaque,
                PerObjectData.None, false));

            {
                RGRasterPassHandle<RasterReflectionPassData> passHandle = m_RGBuilder.AddRasterPass<RasterReflectionPassData>(PipelineProfiles.Get(CustomSamplerId.RasterReflections));
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(rasterReflectionHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                passHandle.SetDepthStencilAttachment(depthTextureHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);

                ref RasterReflectionPassData passData = ref passHandle.GetPassData();
                passData.resolution = new Vector4(width, height, 1.0f / width, 1.0f / height);
                passData.rendererListHandle = passHandle.UseRendererList(rendererListHandle);
                passData.depthTextureHandle = passHandle.ReadTexture(depthTextureHandle);
                passData.gBufferAHandle = passHandle.ReadTexture(gBufferAHandle);
                passData.gBufferBHandle = passHandle.ReadTexture(gBufferBHandle);
                passData.atlasHandle = passHandle.ReadTexture(atlasHandle);

                passHandle.SetExecuteFunc((in RasterReflectionPassData passData, in RGRasterEncoder cmdEncoder) =>
                {
                    cmdEncoder.SetGlobalVector(ReflectionProbePassUtilityData.RasterReflectionResolutionID, passData.resolution);
                    cmdEncoder.SetGlobalTexture(PassShaderIDs.SRV_DepthTexture, passData.depthTextureHandle);
                    cmdEncoder.SetGlobalTexture(PassShaderIDs.SRV_GBufferTextureA, passData.gBufferAHandle);
                    cmdEncoder.SetGlobalTexture(PassShaderIDs.SRV_GBufferTextureB, passData.gBufferBHandle);
                    cmdEncoder.SetGlobalTexture(ReflectionShaderIDs.ReflectionProbeAtlas, passData.atlasHandle);
                    cmdEncoder.DrawRendererList(passData.rendererListHandle);
                });
            }
        }
    }
}
