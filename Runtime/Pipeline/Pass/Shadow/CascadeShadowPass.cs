using System;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.LightPipeline;
using UnityEngine.Experimental.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class CascadeShadowPassUtilityData
    {
        internal static readonly ProfilingSampler[] CascadeMarkers =
        {
            new ProfilingSampler("Cascade0"), new ProfilingSampler("Cascade1"),
            new ProfilingSampler("Cascade2"), new ProfilingSampler("Cascade3")
        };

        internal static readonly string TextureName = "CascadeShadowMapTexture";

        // _ShadowFilterParams of ShadowSampling.hlsl.
        internal static Vector4 FilterParams(in ShadowFilterSettings settings) =>
            new Vector4(settings.pcfRadius, settings.pcssBlockerSamples, settings.pcssFilterSamples, settings.pcssMaxPenumbra);


    }

    internal sealed class CascadeShadowPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineAsset.Settings m_Settings;
        private readonly MeshPassId m_ShadowMeshPass;
        private MeshViewDesc[] m_CascadeViewDescs = new MeshViewDesc[ShadowAllocator.CascadeCount];
        private RGMeshViewHandle[] m_CascadeViewsHandle = new RGMeshViewHandle[ShadowAllocator.CascadeCount];
        private int[] m_ViewToCascade = new int[ShadowAllocator.CascadeCount];

        private void EnsureCascadeViewCapacity(int cascadeCount)
        {
            if (m_CascadeViewDescs.Length >= cascadeCount)
            {
                return;
            }
            m_CascadeViewDescs = new MeshViewDesc[cascadeCount];
            m_CascadeViewsHandle = new RGMeshViewHandle[cascadeCount];
            m_ViewToCascade = new int[cascadeCount];
        }

        internal CascadeShadowPass(RGBuilder graph, in InfinityRenderPipelineAsset.Settings settings, MeshPassId shadowMeshPass)
        {
            m_RGBuilder = graph;
            m_Settings = settings;
            m_ShadowMeshPass = shadowMeshPass;
        }

        private struct CascadeShadowPassData
        {
            public int cascadeCount;
            public int shadowMapResolution;
            public Matrix4x4[] shadowMatrices;
            public Vector4[] tileRects;
            public bool[] valid;
            public Vector4[] casterBias;
            public Vector4 casterLight;
            public RGMeshDrawListHandle[] meshDrawListsHandle;
            public RGRendererListHandle[] rendererListsHandle;
        }

        // Surfaces take a light's static shadows from the shadowmask only when its record has a baked-visibility slot, and
        // only in Shadowmask mode. Every other light draws all its casters.
        internal static bool TakesStaticShadowsFromBake(in LightRecord record, ShadowmaskMode shadowmaskMode)
            => shadowmaskMode == ShadowmaskMode.Shadowmask && (record.flags & LightRecordFlags.MixedShadowmask) != 0;

        internal void RasterCascadeShadow(in ViewContext context)
        {
            int cascadeCount = ShadowAllocator.CascadeCount;
            ShadowAllocator allocator = context.lights.ShadowAllocator;
            int lightIndex = allocator.CascadeVisibleLightIndex;
            int shadowMapResolution = lightIndex >= 0 ? Mathf.Max(1, m_Settings.cascadeShadowMapResolution) : 1;

            TextureDescriptor shadowMapDsc = new TextureDescriptor(shadowMapResolution * 2, shadowMapResolution * 2);
            {
                shadowMapDsc.name = CascadeShadowPassUtilityData.TextureName;
                shadowMapDsc.dimension = TextureDimension.Tex2D;
                shadowMapDsc.colorFormat = GraphicsFormat.None;
                shadowMapDsc.depthStencilFormat = GraphicsFormat.D32_SFloat;
                shadowMapDsc.isShadowMap = true;
                shadowMapDsc.filterMode = FilterMode.Bilinear;
            }
            RGTextureHandle shadowMapTextureHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.CascadeShadowMap, shadowMapDsc);

            Matrix4x4[] shadowMatrices = m_RGBuilder.GetRecordingArray<Matrix4x4>(cascadeCount);
            Vector4[] tileRects = m_RGBuilder.GetRecordingArray<Vector4>(cascadeCount);
            RGMeshDrawListHandle[] cascadeMeshDrawListsHandle = m_RGBuilder.GetRecordingArray<RGMeshDrawListHandle>(cascadeCount);
            RGRendererListHandle[] cascadeRendererListsHandle = m_RGBuilder.GetRecordingArray<RGRendererListHandle>(cascadeCount);

            for (int cascade = 0; cascade < cascadeCount; ++cascade)
            {
                CascadeShadowSlice slice = allocator.CascadeSlices[cascade];
                shadowMatrices[cascade] = slice.shadowMatrix;
                tileRects[cascade] = slice.atlasPixelRect;
                cascadeRendererListsHandle[cascade] = RGRendererListHandle.InvalidHandle;
            }

            if (lightIndex >= 0)
            {
                InfinityAdditionalLightData shadowLightData = context.lights.AdditionalData(lightIndex);
                bool excludeStatic = TakesStaticShadowsFromBake(context.lights.Records[allocator.CascadeRecordIndex], context.shadowmaskMode);
                bool hasNativeCasters = context.cullingResults.GetShadowCasterBounds(lightIndex, out _);

                EnsureCascadeViewCapacity(cascadeCount);

                int activeCount = 0;
                for (int cascade = 0; cascade < cascadeCount; ++cascade)
                {
                    CascadeShadowSlice slice = allocator.CascadeSlices[cascade];
                    if (!slice.valid)
                    {
                        continue;
                    }
                    m_CascadeViewDescs[activeCount] = new MeshViewDesc(CameraCulling.Context(context.camera, shadowLightData, slice.splitData), default, context.meshBackendPolicy);
                    m_ViewToCascade[activeCount] = cascade;
                    activeCount++;
                }

                if (activeCount > 0)
                {
                    m_RGBuilder.CullMeshViews(m_CascadeViewDescs.AsSpan(0, activeCount), m_CascadeViewsHandle.AsSpan(0, activeCount));
                }

                for (int i = 0; i < activeCount; ++i)
                {
                    int cascade = m_ViewToCascade[i];
                    CascadeShadowSlice slice = allocator.CascadeSlices[cascade];
                    cascadeMeshDrawListsHandle[cascade] = m_RGBuilder.CreateMeshDrawList(m_CascadeViewsHandle[i], m_ShadowMeshPass);
                    if (!hasNativeCasters)
                    {
                        continue;
                    }
                    ShadowDrawingSettings shadowDrawingSettings = new ShadowDrawingSettings(context.cullingResults, lightIndex);
                    shadowDrawingSettings.useRenderingLayerMaskTest = true;
                    shadowDrawingSettings.splitIndex = slice.cullingSplitIndex;
                    shadowDrawingSettings.objectsFilter = excludeStatic ? ShadowObjectsFilter.DynamicOnly : ShadowObjectsFilter.AllObjects;
                    cascadeRendererListsHandle[cascade] = m_RGBuilder.CreateShadowRendererList(shadowDrawingSettings);
                }
            }

            {
                RGRasterPassHandle<CascadeShadowPassData> passHandle = m_RGBuilder.AddRasterPass<CascadeShadowPassData>(PipelineProfiles.Get(CustomSamplerId.RasterCascadeShadow));
                passHandle.EnablePassCulling(false);
                passHandle.SetDepthStencilAttachment(shadowMapTextureHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);

                ref CascadeShadowPassData passData = ref passHandle.GetPassData();
                {
                    passData.cascadeCount = cascadeCount;
                    passData.valid = m_RGBuilder.GetRecordingArray<bool>(cascadeCount);
                    for (int i = 0; i < cascadeCount; i++)
                    {
                        passData.valid[i] = allocator.CascadeSlices[i].valid;
                    }
                    passData.shadowMapResolution = shadowMapResolution;
                    passData.shadowMatrices = shadowMatrices;
                    passData.tileRects = tileRects;
                    passData.casterBias = m_RGBuilder.GetRecordingArray<Vector4>(cascadeCount);
                    for (int i = 0; i < cascadeCount; i++)
                    {
                        passData.casterBias[i] = allocator.CascadeSlices[i].casterBias;
                    }
                    if (lightIndex >= 0)
                    {
                        passData.casterLight = -context.cullingResults.visibleLights[lightIndex].light.transform.forward;
                    }

                    passData.meshDrawListsHandle = m_RGBuilder.GetRecordingArray<RGMeshDrawListHandle>(cascadeCount);
                    passData.rendererListsHandle = m_RGBuilder.GetRecordingArray<RGRendererListHandle>(cascadeCount);
                    for (int cascade = 0; cascade < cascadeCount; ++cascade)
                    {
                        passData.meshDrawListsHandle[cascade] = cascadeMeshDrawListsHandle[cascade].IsValid
                            ? passHandle.UseMeshDrawList(cascadeMeshDrawListsHandle[cascade])
                            : RGMeshDrawListHandle.InvalidHandle;
                        passData.rendererListsHandle[cascade] = cascadeRendererListsHandle[cascade].IsValid
                            ? passHandle.UseRendererList(cascadeRendererListsHandle[cascade])
                            : RGRendererListHandle.InvalidHandle;
                    }
                }

                passHandle.SetExecuteFunc((in CascadeShadowPassData passData, in RGRasterEncoder cmdEncoder) =>
                {
                    int halfRes = passData.shadowMapResolution;

                    for (int cascade = 0; cascade < passData.cascadeCount; ++cascade)
                    {
                        if (!passData.valid[cascade])
                        {
                            continue;
                        }
                        ProfilingSampler cascadeMarker = CascadeShadowPassUtilityData.CascadeMarkers[cascade];
                        using (cmdEncoder.Group(cascadeMarker))
                        {
                            Vector4 rect = passData.tileRects[cascade];
                            cmdEncoder.SetViewport(new Rect(rect.x, rect.y, rect.z, rect.w));
                            cmdEncoder.SetGlobalDepthBias(0, 0);
                            cmdEncoder.SetGlobalVector(PassShaderIDs.ShadowCasterBias, passData.casterBias[cascade]);
                            cmdEncoder.SetGlobalVector(PassShaderIDs.ShadowCasterLight, passData.casterLight);
                            cmdEncoder.SetGlobalMatrix(PassShaderIDs.ShadowCasterViewProj, passData.shadowMatrices[cascade]);

                            if (passData.meshDrawListsHandle != null && cascade < passData.meshDrawListsHandle.Length && passData.meshDrawListsHandle[cascade].IsValid)
                            {
                                cmdEncoder.SubmitMeshDrawList(passData.meshDrawListsHandle[cascade]);
                            }

                            if (passData.rendererListsHandle != null && cascade < passData.rendererListsHandle.Length && passData.rendererListsHandle[cascade].IsValid)
                            {
                                cmdEncoder.DrawRendererList(passData.rendererListsHandle[cascade]);
                            }

                            cmdEncoder.SetGlobalDepthBias(0.0f, 0.0f);
                        }
                    }

                    cmdEncoder.SetViewport(new Rect(0, 0, halfRes * 2, halfRes * 2));
                });
            }
        }
    }
}
