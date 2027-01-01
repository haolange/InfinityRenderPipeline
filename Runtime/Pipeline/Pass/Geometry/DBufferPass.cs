using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.Decal;

namespace InfinityTech.Rendering.Pipeline
{
    // What a clustered-decal receiver reads: the records, the cluster index and the texture arrays of the decal maps.
    internal struct ClusteredDecalInputs
    {
        public bool active;
        public RGBufferHandle recordsHandle;
        public RGBufferHandle clusterHeadersHandle;
        public RGBufferHandle clusterIndicesHandle;
        public RGTextureHandle baseColorArrayHandle;
        public RGTextureHandle normalArrayHandle;
        public RGTextureHandle maskArrayHandle;

        public static ClusteredDecalInputs Query(RGBuilder graph, in ViewContext context)
        {
            bool active = context.decals.ClusteredDecalCount > 0;
            if (!active)
            {
                return default;
            }
            return new ClusteredDecalInputs
            {
                active = true,
                recordsHandle = graph.scoper.QueryBuffer(DecalShaderIDs.DecalRecordBuffer),
                clusterHeadersHandle = graph.scoper.QueryBuffer(DecalShaderIDs.DecalClusterHeaderBuffer),
                clusterIndicesHandle = graph.scoper.QueryBuffer(DecalShaderIDs.DecalClusterIndexBuffer),
                baseColorArrayHandle = graph.scoper.QueryTexture(DecalShaderIDs.DecalTextureArrays[(int)EDecalTextureChannel.BaseColor]),
                normalArrayHandle = graph.scoper.QueryTexture(DecalShaderIDs.DecalTextureArrays[(int)EDecalTextureChannel.Normal]),
                maskArrayHandle = graph.scoper.QueryTexture(DecalShaderIDs.DecalTextureArrays[(int)EDecalTextureChannel.Mask])
            };
        }

        public void Read<THandle>(THandle passHandle) where THandle : struct, IPassHandle
        {
            if (!active)
            {
                return;
            }
            passHandle.ReadBuffer(recordsHandle);
            passHandle.ReadBuffer(clusterHeadersHandle);
            passHandle.ReadBuffer(clusterIndicesHandle);
            passHandle.ReadTexture(baseColorArrayHandle);
            passHandle.ReadTexture(normalArrayHandle);
            passHandle.ReadTexture(maskArrayHandle);
        }

        public void BindGlobal<TCommands>(in TCommands commands) where TCommands : struct, IRasterCommands
        {
            if (!active)
            {
                return;
            }
            commands.SetGlobalBuffer(DecalShaderIDs.DecalRecords, recordsHandle);
            commands.SetGlobalBuffer(DecalShaderIDs.DecalClusterHeaders, clusterHeadersHandle);
            commands.SetGlobalBuffer(DecalShaderIDs.DecalClusterIndices, clusterIndicesHandle);
            commands.SetGlobalTexture(DecalTextureArray.ArrayIDs[(int)EDecalTextureChannel.BaseColor], baseColorArrayHandle);
            commands.SetGlobalTexture(DecalTextureArray.ArrayIDs[(int)EDecalTextureChannel.Normal], normalArrayHandle);
            commands.SetGlobalTexture(DecalTextureArray.ArrayIDs[(int)EDecalTextureChannel.Mask], maskArrayHandle);
        }
    }

    internal static class DBufferPassUtilityData
    {
        internal static readonly string DBufferAName = "DBufferTextureA";
        internal static readonly string DBufferBName = "DBufferTextureB";
        internal static readonly string DBufferCName = "DBufferTextureC";
        internal static readonly int SRV_DecalCopySourceID = Shader.PropertyToID("SRV_DecalCopySource");
        internal static readonly int DecalCopyParametersID = Shader.PropertyToID("_DecalCopyParameters");
    }

    // Decal data of the camera: the clustered records and maps (uploaded before the geometry passes), the DBuffer and the
    // direct GBuffer decals. Owns the material of Shaders/Utility/DecalTextureCopy.shader.
    internal sealed class DBufferPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineAsset.Settings m_Settings;
        private readonly DecalTextureArray m_Textures;
        private readonly List<DecalTextureProduction> m_TextureProductions = new List<DecalTextureProduction>(4);
        private int m_TextureProductionCount;
        private int m_LastGraphGeneration;
        private readonly Material m_CopyMaterial;

        internal DBufferPass(RGBuilder graph, InfinityRenderPipelineResources resources, in InfinityRenderPipelineAsset.Settings settings, DecalTextureArray textures)
        {
            m_RGBuilder = graph;
            m_Settings = settings;
            m_Textures = textures;
            Shader copyShader = resources.shaders.decalTextureCopyShader;
            if (copyShader == null)
            {
                throw new InvalidOperationException("The decal texture copy shader is not assigned.");
            }
            m_CopyMaterial = CoreUtils.CreateEngineMaterial(copyShader);
        }

        private DecalTextureProduction AcquireTextureProduction(int batchIndex)
        {
            int generation = m_RGBuilder.graphGeneration;
            if (generation != m_LastGraphGeneration)
            {
                m_LastGraphGeneration = generation;
                m_TextureProductionCount = 0;
            }
            DecalTextureProduction observer;
            if (m_TextureProductionCount == m_TextureProductions.Count)
            {
                observer = new DecalTextureProduction();
                m_TextureProductions.Add(observer);
            }
            else
            {
                observer = m_TextureProductions[m_TextureProductionCount];
            }
            m_TextureProductionCount++;
            observer.textures = m_Textures;
            observer.batchIndex = batchIndex;
            return observer;
        }

        public void Dispose()
        {
            CoreUtils.Destroy(m_CopyMaterial);
        }

        private struct DecalUploadPassData
        {
            public DecalContext context;
        }

        private struct DecalTextureCopyPassData
        {
            public Material material;
            public int shaderPass;
            public Texture source;
            public Vector4 parameters;
        }

        // The copies of one camera are produced once its last copy pass is queued, or requeued if its scope is discarded.
        private sealed class DecalTextureProduction : IRGPassQueueObserver, IRGPassDiscardObserver
        {
            public DecalTextureArray textures;
            public int batchIndex;
            public void OnQueueFailed() { }
            public void OnQueued() => textures.MarkBatchProduced(batchIndex);
            public void OnDiscarded() => textures.RequeueBatch(batchIndex);
        }

        private struct DBufferPassData
        {
            public RGRendererListHandle rendererListHandle;
            public RGTextureHandle depthTextureHandle;
        }

        private struct DirectDecalPassData
        {
            public RGRendererListHandle rendererListHandle;
            public RGTextureHandle depthTextureHandle;
        }

        internal void UploadDecalData(DecalContext context)
        {
            if (context.ClusteredDecalCount == 0)
            {
                return;
            }
            using var featureScope = m_RGBuilder.Profile(ProfilingSampler.Get(EFeatureProfileId.DecalAtlas));
            RGTransferPassHandle<DecalUploadPassData> passHandle = m_RGBuilder.AddTransferPass<DecalUploadPassData>(PipelineProfiles.Get(CustomSamplerId.UploadDecalData));
            passHandle.GetPassData().context = context;
            m_RGBuilder.scoper.RegisterBuffer(DecalShaderIDs.DecalRecordBuffer, passHandle.WriteBuffer(m_RGBuilder.ImportBuffer(context.RecordBuffer, "DecalRecordBuffer")));
            m_RGBuilder.scoper.RegisterBuffer(DecalShaderIDs.DecalClusterHeaderBuffer, passHandle.WriteBuffer(m_RGBuilder.ImportBuffer(context.ClusterHeaderBuffer, "DecalClusterHeaderBuffer")));
            m_RGBuilder.scoper.RegisterBuffer(DecalShaderIDs.DecalClusterIndexBuffer, passHandle.WriteBuffer(m_RGBuilder.ImportBuffer(context.ClusterIndexBuffer, "DecalClusterIndexBuffer")));
            passHandle.SetExecuteFunc((in DecalUploadPassData data, in RGTransferEncoder commands) => data.context.Upload(commands));
            UploadDecalTextures();
        }

        // Imports the texture arrays of the clustered decal maps and copies the maps that entered a slice or changed (once
        // per frame across cameras) into every mip of their slices: one raster pass per mip, bound to that mip and slice.
        private void UploadDecalTextures()
        {
            for (int channel = 0; channel < DecalTextureArray.ChannelCount; ++channel)
            {
                RGTextureHandle arrayHandle = m_RGBuilder.ImportTexture(m_Textures.GetArray((EDecalTextureChannel)channel));
                m_RGBuilder.scoper.RegisterTexture(DecalShaderIDs.DecalTextureArrays[channel], arrayHandle);
            }
            if (!m_Textures.TakeUploads(out DecalTextureUpload[] uploads, out int uploadCount, out int batchIndex))
            {
                return;
            }

            int resolution = m_Textures.Resolution;
            int mipCount = m_Textures.MipCount;
            RGRasterPassHandle<DecalTextureCopyPassData> lastPassHandle = default;
            bool recorded = false;
            for (int i = 0; i < uploadCount; ++i)
            {
                DecalTextureUpload upload = uploads[i];
                // A map destroyed since it was acquired leaves its slice for the next acquisition.
                if (upload.source == null)
                {
                    continue;
                }
                RGTextureHandle arrayHandle = m_RGBuilder.scoper.QueryTexture(DecalShaderIDs.DecalTextureArrays[(int)upload.key.channel]);
                float sourceSize = Mathf.Max(upload.source.width, upload.source.height);
                for (int mip = 0; mip < mipCount; ++mip)
                {
                    int size = Mathf.Max(1, resolution >> mip);
                    RGRasterPassHandle<DecalTextureCopyPassData> passHandle = m_RGBuilder.AddRasterPass<DecalTextureCopyPassData>(PipelineProfiles.Get(CustomSamplerId.RasterDecalTextureCopy));
                    passHandle.EnablePassCulling(false);
                    passHandle.EnableNativeRenderPass(false);
                    passHandle.SetColorAttachment(arrayHandle, 0, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store, mip, upload.slice);
                    ref DecalTextureCopyPassData passData = ref passHandle.GetPassData();
                    passData.material = m_CopyMaterial;
                    passData.shaderPass = (int)upload.key.channel;
                    passData.source = upload.source;
                    // The source level whose texel footprint matches this mip, and a quarter texel of this mip in uv.
                    passData.parameters = new Vector4(Mathf.Max(0.0f, Mathf.Log(sourceSize / size, 2.0f)), 0.25f / size, 0.0f, 0.0f);
                    passHandle.SetExecuteFunc((in DecalTextureCopyPassData data, in RGRasterEncoder cmdEncoder) =>
                    {
                        cmdEncoder.SetGlobalTexture(DBufferPassUtilityData.SRV_DecalCopySourceID, data.source, TextureView.Whole(data.source));
                        cmdEncoder.SetGlobalVector(DBufferPassUtilityData.DecalCopyParametersID, data.parameters);
                        cmdEncoder.DrawProcedural(Matrix4x4.identity, data.material, data.shaderPass, MeshTopology.Triangles, 3);
                    });
                    lastPassHandle = passHandle;
                    recorded = true;
                }
            }
            // Passes queue in order, so the last copy pass being queued means every copy of this camera is.
            if (recorded)
            {
                lastPassHandle.SetQueueObserver(AcquireTextureProduction(batchIndex));
            }
        }

        internal void RasterDBuffer(in ViewContext context)
        {
            if (context.decals.DBufferDecalCount == 0 || !context.features.ShouldRecord(EFrameFeature.DBuffer))
            {
                return;
            }

            int width = context.dimensions.internalSize.x;
            int height = context.dimensions.internalSize.y;

            TextureDescriptor dBufferADsc = new TextureDescriptor(width, height, ETextureSizingDomain.Internal);
            {
                dBufferADsc.name = DBufferPassUtilityData.DBufferAName;
                dBufferADsc.dimension = TextureDimension.Tex2D;
                dBufferADsc.colorFormat = GraphicsFormat.R8G8B8A8_SRGB;
                dBufferADsc.clearColor = Color.clear;
            }
            RGTextureHandle dBufferAHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.DBufferA, dBufferADsc);

            TextureDescriptor dBufferBDsc = new TextureDescriptor(width, height, ETextureSizingDomain.Internal);
            {
                dBufferBDsc.name = DBufferPassUtilityData.DBufferBName;
                dBufferBDsc.dimension = TextureDimension.Tex2D;
                dBufferBDsc.colorFormat = GraphicsFormat.R8G8B8A8_UNorm;
                dBufferBDsc.clearColor = Color.clear;
            }
            RGTextureHandle dBufferBHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.DBufferB, dBufferBDsc);

            TextureDescriptor dBufferCDsc = new TextureDescriptor(width, height, ETextureSizingDomain.Internal);
            {
                dBufferCDsc.name = DBufferPassUtilityData.DBufferCName;
                dBufferCDsc.dimension = TextureDimension.Tex2D;
                dBufferCDsc.colorFormat = GraphicsFormat.R8G8B8A8_UNorm;
                dBufferCDsc.clearColor = Color.clear;
            }
            RGTextureHandle dBufferCHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.DBufferC, dBufferCDsc);

            RGTextureHandle depthTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer);

            RGRendererListHandle dBufferRendererListHandle = m_RGBuilder.CreateRendererList(CameraRendererLists.Create(context.cullingResults, context.camera, InfinityPassIDs.RasterDBufferPass,
                new RenderQueueRange(2000, 2449), SortingCriteria.RendererPriority | SortingCriteria.CommonOpaque, PerObjectData.None, m_Settings.enableInstanceBatch));

            {
                RGRasterPassHandle<DBufferPassData> passHandle = m_RGBuilder.AddRasterPass<DBufferPassData>(PipelineProfiles.Get(CustomSamplerId.RasterDBuffer));
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(dBufferAHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                passHandle.SetColorAttachment(dBufferBHandle, 1, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                passHandle.SetColorAttachment(dBufferCHandle, 2, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                passHandle.SetDepthStencilAttachment(depthTextureHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);

                ref DBufferPassData passData = ref passHandle.GetPassData();
                {
                    passData.rendererListHandle = passHandle.UseRendererList(dBufferRendererListHandle);
                    // Decals sample the stored depth, so the graph must order the depth store before this pass: the
                    // sampled declaration keeps it out of the depth pass's native group.
                    passData.depthTextureHandle = passHandle.ReadTexture(depthTextureHandle);
                }

                passHandle.SetExecuteFunc((in DBufferPassData passData, in RGRasterEncoder cmdEncoder) =>
                {
                    cmdEncoder.SetGlobalTexture(InfinityShaderIDs.DepthBuffer, passData.depthTextureHandle, RenderTextureSubElement.Depth);
                    cmdEncoder.DrawRendererList(passData.rendererListHandle);
                });
            }

            context.features.MarkProduced(EFrameFeature.DBuffer);
        }

        // Direct decals sample stored GBuffer depth. The MRT binding still requires a read-only depth attachment.
        internal void RasterDirectDecals(in ViewContext context)
        {
            if (context.decals.DirectDecalCount == 0 || !context.features.ShouldRecord(EFrameFeature.DBuffer))
            {
                return;
            }

            using var featureScope = m_RGBuilder.Profile(ProfilingSampler.Get(EFeatureProfileId.DirectDecals));
            RGTextureHandle gBufferAHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.GBufferA);
            RGTextureHandle gBufferBHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.GBufferB);
            RGTextureHandle depthTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer);

            RGRendererListHandle directRendererListHandle = m_RGBuilder.CreateRendererList(CameraRendererLists.Create(context.cullingResults, context.camera, InfinityPassIDs.RasterDirectDecalPass,
                new RenderQueueRange(2000, 2449), SortingCriteria.RendererPriority | SortingCriteria.CommonOpaque, PerObjectData.None, m_Settings.enableInstanceBatch));

            {
                RGRasterPassHandle<DirectDecalPassData> passHandle = m_RGBuilder.AddRasterPass<DirectDecalPassData>(PipelineProfiles.Get(CustomSamplerId.RasterDirectDecals));
                passHandle.EnablePassCulling(false);
                passHandle.EnableNativeRenderPass(false);
                passHandle.SetColorAttachment(gBufferAHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                passHandle.SetColorAttachment(gBufferBHandle, 1, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                passHandle.SetDepthStencilAttachment(depthTextureHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);

                ref DirectDecalPassData passData = ref passHandle.GetPassData();
                passData.rendererListHandle = passHandle.UseRendererList(directRendererListHandle);
                passData.depthTextureHandle = passHandle.ReadTexture(depthTextureHandle);

                passHandle.SetExecuteFunc((in DirectDecalPassData passData, in RGRasterEncoder cmdEncoder) =>
                {
                    cmdEncoder.SetGlobalTexture(InfinityShaderIDs.DepthBuffer, passData.depthTextureHandle, RenderTextureSubElement.Depth);
                    cmdEncoder.DrawRendererList(passData.rendererListHandle);
                });
            }

            if (context.decals.DirectNormalDecalCount == 0)
            {
                return;
            }

            // Unity 6.6 ShaderLab rejects per-target ColorMask [prop] <rt>, so Replace Normal records one pass per GBuffer.
            RecordDirectDecalReplacePass(context, CustomSamplerId.RasterDirectDecalReplaceA, InfinityPassIDs.RasterDirectDecalReplaceAPass, gBufferAHandle, depthTextureHandle);
            RecordDirectDecalReplacePass(context, CustomSamplerId.RasterDirectDecalReplaceB, InfinityPassIDs.RasterDirectDecalReplaceBPass, gBufferBHandle, depthTextureHandle);
        }

        private void RecordDirectDecalReplacePass(in ViewContext context, CustomSamplerId samplerId, ShaderTagId passTag, RGTextureHandle colorTargetHandle, RGTextureHandle depthTextureHandle)
        {
            RGRendererListHandle rendererListHandle = m_RGBuilder.CreateRendererList(CameraRendererLists.Create(context.cullingResults, context.camera, passTag,
                new RenderQueueRange(2000, 2449), SortingCriteria.RendererPriority | SortingCriteria.CommonOpaque, PerObjectData.None, m_Settings.enableInstanceBatch));

            RGRasterPassHandle<DirectDecalPassData> passHandle = m_RGBuilder.AddRasterPass<DirectDecalPassData>(PipelineProfiles.Get(samplerId));
            passHandle.EnablePassCulling(false);
            passHandle.EnableNativeRenderPass(false);
            passHandle.SetColorAttachment(colorTargetHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
            passHandle.SetDepthStencilAttachment(depthTextureHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);

            ref DirectDecalPassData passData = ref passHandle.GetPassData();
            passData.rendererListHandle = passHandle.UseRendererList(rendererListHandle);
            passData.depthTextureHandle = passHandle.ReadTexture(depthTextureHandle);

            passHandle.SetExecuteFunc((in DirectDecalPassData passData, in RGRasterEncoder cmdEncoder) =>
            {
                cmdEncoder.SetGlobalTexture(InfinityShaderIDs.DepthBuffer, passData.depthTextureHandle, RenderTextureSubElement.Depth);
                cmdEncoder.DrawRendererList(passData.rendererListHandle);
            });
        }
    }
}
