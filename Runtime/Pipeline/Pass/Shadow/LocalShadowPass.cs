using System;
using System.Collections.Generic;
using UnityEngine;
using Unity.Mathematics;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Component;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.LightPipeline;
using UnityEngine.Experimental.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    internal static class LocalShadowPassUtilityData
    {
        internal static readonly int InfinityDepthCopyOffsetID = Shader.PropertyToID("_InfinityDepthCopyOffset");
        // Viewport and Texture.Load use matching integer atlas pixel coordinates.
        internal static Vector4 DepthCopyOffset(Vector4 source, Vector4 destination) =>
            new Vector4(source.x - destination.x, source.y - destination.y, 0, 0);

        internal static readonly string TextureName = "LocalShadowMapTexture";
        internal static readonly int LocalShadowMatricesID = Shader.PropertyToID("_LocalShadowMatrices");
        internal static readonly int LocalShadowParamsID = Shader.PropertyToID("_LocalShadowParams");
    }

    internal sealed class LocalShadowPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;
        private readonly InfinityRenderPipelineAsset.Settings m_Settings;
        private readonly LocalShadowCache m_LocalShadowCache;
        private readonly MeshPassId m_ShadowMeshPass;
        private MeshViewDesc[] m_LocalViewDescs = new MeshViewDesc[16];
        private RGMeshViewHandle[] m_LocalViewsHandle = new RGMeshViewHandle[16];
        private readonly ProfilingSampler[] m_ShadowMarkers;
        private static readonly ProfilingSampler s_SaveTiles = new ProfilingSampler("SaveTiles");
        private static readonly ProfilingSampler s_LoadTiles = new ProfilingSampler("LoadTiles");

        internal static ProfilingSampler[] CreateShadowMarkers(int lightCount)
        {
            var markers = new ProfilingSampler[lightCount * 7];
            for (int light = 0; light < lightCount; ++light)
            {
                markers[light * 7] = new ProfilingSampler("Spot" + light);
                for (int face = 0; face < 6; ++face)
                    markers[light * 7 + 1 + face] = new ProfilingSampler("Point" + light + "." + (CubemapFace)face);
            }
            return markers;
        }

        private int[] m_ViewToSlice = new int[16];

        private void EnsureLocalViewCapacity(int sliceCount)
        {
            if (m_LocalViewDescs.Length >= sliceCount)
            {
                return;
            }
            int capacity = Mathf.NextPowerOfTwo(sliceCount);
            m_LocalViewDescs = new MeshViewDesc[capacity];
            m_LocalViewsHandle = new RGMeshViewHandle[capacity];
            m_ViewToSlice = new int[capacity];
        }

        internal LocalShadowPass(RGBuilder graph, InfinityRenderPipelineResources resources, in InfinityRenderPipelineAsset.Settings settings,
            LocalShadowCache localShadowCache, MeshPassId shadowMeshPass)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
            m_Settings = settings;
            m_LocalShadowCache = localShadowCache;
            m_ShadowMeshPass = shadowMeshPass;
            m_ShadowMarkers = CreateShadowMarkers(Math.Max(1, settings.maxShadowedLocalLights));
        }

        private struct LocalShadowPassData
        {
            public int sliceCount;
            public ProfilingSampler[] markers;
            public Matrix4x4[] shadowMatrices;
            public Vector4[] tileRects;
            public Vector4[] casterBias, casterLight;
            public RGMeshDrawListHandle[] meshDrawListsHandle;
            public RGRendererListHandle[] rendererListsHandle;
        }

        private struct CopyCachedLocalShadowPassData
        {
            public int shaderPass;
            public int count;
            public ProfilingSampler copyMarker;
            public Vector4[] sourceRects, destinationRects;
            public RGTextureHandle sourceHandle;
        }

        // One pooled observer per recorded pass in the current graph generation so multi-camera graphs never overwrite each other.
        private readonly List<CachedShadowProduction> m_CachedShadowProductions = new List<CachedShadowProduction>(4);
        private int m_CachedShadowProductionCount;
        private int m_LastGraphGeneration;

        private CachedShadowProduction AcquireCachedShadowProduction(LocalShadowCache cache, ShadowCacheKey[] keys, int count)
        {
            int generation = m_RGBuilder.graphGeneration;
            if (generation != m_LastGraphGeneration)
            {
                m_LastGraphGeneration = generation;
                m_CachedShadowProductionCount = 0;
            }
            CachedShadowProduction observer;
            if (m_CachedShadowProductionCount == m_CachedShadowProductions.Count)
            {
                observer = new CachedShadowProduction();
                m_CachedShadowProductions.Add(observer);
            }
            else
            {
                observer = m_CachedShadowProductions[m_CachedShadowProductionCount];
            }
            m_CachedShadowProductionCount++;
            observer.cache = cache;
            observer.keys = keys;
            observer.count = count;
            return observer;
        }

        private sealed class CachedShadowProduction : IRGPassQueueObserver
        {
            public LocalShadowCache cache;
            public ShadowCacheKey[] keys;
            public int count;
            public void OnQueueFailed() { }
            public void OnQueued() => cache.MarkProduced(keys, count);
        }

        // Identity of a cached tile's content: the shadow matrix (position, orientation, projection), caster bias and
        // the caster filters. Scene visibility is part of the exact cache key.
        private static int CachedShadowHash(in LocalShadowSlice slice, InfinityAdditionalLightData lightData)
        {
            var hash = new System.HashCode();
            for (int i = 0; i < 16; ++i)
            {
                hash.Add(slice.shadowMatrix[i]);
            }
            hash.Add(slice.casterBias);
            hash.Add(slice.atlasPixelRect.z);
            hash.Add(lightData.attachedLight.cullingMask);
            hash.Add(lightData.shadowLayer);
            return hash.ToHashCode();
        }

        internal void RasterLocalShadow(in ViewContext context)
        {
            ShadowAllocator allocator = context.lights.ShadowAllocator;
            int sliceCount = allocator.LocalSliceCount;
            if (sliceCount == 0)
            {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                InfinityDebugDisplaySettingsLighting lightingDebug = InfinityDebugDisplaySettings.current.lighting;
                lightingDebug.lastCachedShadowTiles = 0;
                lightingDebug.lastCachedShadowRenders = 0;
                lightingDebug.lastCachedShadowEvictions = m_LocalShadowCache.EvictedThisFrame;
                lightingDebug.lastCachedShadowRelocations = m_LocalShadowCache.RelocatedThisFrame;
                lightingDebug.lastLocalShadowOccupancy = allocator.LocalAtlasOccupancy;
                lightingDebug.lastLocalShadowTiles = 0;
                lightingDebug.lastLocalShadowDowngradedLights = allocator.LocalDowngradedLightCount;
                lightingDebug.lastLocalShadowDroppedLights = allocator.LocalDroppedLightCount;
                lightingDebug.lastLocalShadowTier1024 = allocator.LocalTileCount1024;
                lightingDebug.lastLocalShadowTier512 = allocator.LocalTileCount512;
                lightingDebug.lastLocalShadowTier256 = allocator.LocalTileCount256;
                lightingDebug.lastLocalShadowTier128OrSmaller = allocator.LocalTileCount128OrSmaller;
#endif
                return;
            }

            int matrixCount = sliceCount;

            TextureDescriptor shadowMapDsc = new TextureDescriptor(m_Settings.localShadowAtlasWidth, m_Settings.localShadowAtlasHeight);
            {
                shadowMapDsc.name = LocalShadowPassUtilityData.TextureName;
                shadowMapDsc.dimension = TextureDimension.Tex2D;
                shadowMapDsc.colorFormat = GraphicsFormat.None;
                shadowMapDsc.depthStencilFormat = GraphicsFormat.D32_SFloat;
                shadowMapDsc.isShadowMap = true;
                shadowMapDsc.filterMode = FilterMode.Bilinear;
            }
            RGTextureHandle shadowMapTextureHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.LocalShadowMap, shadowMapDsc);

            Matrix4x4[] shadowMatrices = m_RGBuilder.GetRecordingArray<Matrix4x4>(matrixCount);
            Vector4[] tileRects = m_RGBuilder.GetRecordingArray<Vector4>(matrixCount);
            Vector4[] casterBias = m_RGBuilder.GetRecordingArray<Vector4>(matrixCount);
            Vector4[] casterLight = m_RGBuilder.GetRecordingArray<Vector4>(matrixCount);
            RGMeshDrawListHandle[] sliceMeshDrawListsHandle = m_RGBuilder.GetRecordingArray<RGMeshDrawListHandle>(matrixCount);
            RGRendererListHandle[] sliceRendererListsHandle = m_RGBuilder.GetRecordingArray<RGRendererListHandle>(matrixCount);
            // Cache slot per slice (-1 = rendered into the frame atlas) and whether the slot re-renders this frame.
            int[] cacheSlots = m_RGBuilder.GetRecordingArray<int>(matrixCount);
            bool[] cacheRender = m_RGBuilder.GetRecordingArray<bool>(matrixCount);
            ShadowCacheKey[] cacheKeys = m_RGBuilder.GetRecordingArray<ShadowCacheKey>(matrixCount);
            for (int i = 0; i < matrixCount; ++i)
            {
                shadowMatrices[i] = Matrix4x4.identity;
                tileRects[i] = Vector4.zero;
                sliceMeshDrawListsHandle[i] = RGMeshDrawListHandle.InvalidHandle;
                sliceRendererListsHandle[i] = RGRendererListHandle.InvalidHandle;
                cacheSlots[i] = -1;
            }

            var markers = m_RGBuilder.GetRecordingArray<ProfilingSampler>(matrixCount);
            int spotCount = 0;
            int pointCount = 0;
            int markerBase = 0;
            int lastRecord = -1;
            int frame = context.frame;
            long production = 0;
            bool cacheGroupActive = false;
            ulong sceneMask = CameraSceneCulling.Mask(context.camera);
            EnsureLocalViewCapacity(sliceCount);
            int activeViewCount = 0;
            for (int slice = 0; slice < sliceCount; ++slice)
            {
                LocalShadowSlice local = allocator.LocalSlices[slice];
                shadowMatrices[slice] = local.shadowMatrix;
                tileRects[slice] = local.atlasPixelRect;
                casterBias[slice] = local.casterBias;
                if (local.recordIndex != lastRecord)
                {
                    markerBase = local.isSpot ? 7 * spotCount++ : 7 * pointCount++ + 1;
                    lastRecord = local.recordIndex;
                    production = m_LocalShadowCache.NextProduction();
                    InfinityAdditionalLightData groupData = context.lights.AdditionalData(local.visibleLightIndex);
                    ulong groupLightId = groupData.lightId;
                    int groupFaces = local.isSpot ? 1 : 6;
                    int groupResolution = (int)local.atlasPixelRect.z;
                    cacheGroupActive = !local.skipCacheSave
                        && groupData.shadowUpdateMode != EShadowUpdateMode.EveryFrame
                        && slice + groupFaces <= sliceCount
                        && m_LocalShadowCache.CanAcquireGroup(groupLightId, sceneMask, groupFaces, groupResolution, frame);
                    if (cacheGroupActive)
                    {
                        bool allValidAndAcquired = true;
                        for (int f = 0; f < groupFaces; ++f)
                        {
                            LocalShadowSlice faceSlice = allocator.LocalSlices[slice + f];
                            if (!faceSlice.valid)
                            {
                                allValidAndAcquired = false;
                                break;
                            }
                            ShadowCacheKey key = new ShadowCacheKey(groupLightId, faceSlice.face, sceneMask);
                            cacheKeys[slice + f] = key;
                            int slot = m_LocalShadowCache.Acquire(key, groupData.shadowUpdateMode, (int)faceSlice.atlasPixelRect.z,
                                CachedShadowHash(faceSlice, groupData), groupData.shadowCacheVersion, frame, out cacheRender[slice + f]);
                            if (slot < 0)
                            {
                                allValidAndAcquired = false;
                                break;
                            }
                            cacheSlots[slice + f] = slot;
                            if (cacheRender[slice + f])
                                m_LocalShadowCache.SetPendingSampling(key, new LocalShadowCache.SamplingState
                                {
                                    slice = faceSlice, gpu = allocator.LocalGPU[slice + f],
                                    faceCount = groupFaces, tileResolution = (int)faceSlice.atlasPixelRect.z, production = production
                                });
                        }
                        if (!allValidAndAcquired)
                        {
                            m_LocalShadowCache.ReleasePendingGroup(groupLightId, sceneMask, groupFaces);
                            for (int f = 0; f < groupFaces; ++f)
                            {
                                cacheSlots[slice + f] = -1;
                                cacheRender[slice + f] = false;
                            }
                            cacheGroupActive = false;
                        }
                    }
                }

                if (!local.valid)
                {
                    continue;
                }

                int lightIdx = local.visibleLightIndex;
                VisibleLight visibleLight = context.cullingResults.visibleLights[lightIdx];
                InfinityAdditionalLightData shadowLightData = context.lights.AdditionalData(lightIdx);
                Vector3 lightPosition = visibleLight.localToWorldMatrix.GetColumn(3);
                casterLight[slice] = new Vector4(lightPosition.x, lightPosition.y, lightPosition.z, 1);

                markers[slice] = m_ShadowMarkers[markerBase + local.face];
                if (cacheGroupActive && cacheSlots[slice] >= 0 && !cacheRender[slice])
                {
                    // The cached tile is current: no casters are drawn for it this frame.
                    continue;
                }

                m_LocalViewDescs[activeViewCount] = new MeshViewDesc(CameraCulling.Context(context.camera, shadowLightData, local.splitData), default, context.meshBackendPolicy);
                m_ViewToSlice[activeViewCount] = slice;
                activeViewCount++;

                if (!context.cullingResults.GetShadowCasterBounds(lightIdx, out _))
                {
                    continue;
                }
                ShadowDrawingSettings shadowDrawingSettings = new ShadowDrawingSettings(context.cullingResults, lightIdx);
                shadowDrawingSettings.useRenderingLayerMaskTest = true;
                shadowDrawingSettings.splitIndex = local.face;
                // No surface reads a shadowmask for a local light, so static casters are always drawn.
                shadowDrawingSettings.objectsFilter = ShadowObjectsFilter.AllObjects;
                sliceRendererListsHandle[slice] = m_RGBuilder.CreateShadowRendererList(shadowDrawingSettings);
            }

            if (activeViewCount > 0)
            {
                m_RGBuilder.CullMeshViews(m_LocalViewDescs.AsSpan(0, activeViewCount), m_LocalViewsHandle.AsSpan(0, activeViewCount));
                for (int i = 0; i < activeViewCount; ++i)
                {
                    sliceMeshDrawListsHandle[m_ViewToSlice[i]] = m_RGBuilder.CreateMeshDrawList(m_LocalViewsHandle[i], m_ShadowMeshPass);
                }
            }

            {
                RGRasterPassHandle<LocalShadowPassData> passHandle = m_RGBuilder.AddRasterPass<LocalShadowPassData>(PipelineProfiles.Get(CustomSamplerId.RasterLocalShadow));
                passHandle.EnablePassCulling(false);
                passHandle.SetDepthStencilAttachment(shadowMapTextureHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);

                ref LocalShadowPassData passData = ref passHandle.GetPassData();
                {
                    passData.sliceCount = sliceCount;
                    passData.shadowMatrices = shadowMatrices;
                    passData.tileRects = tileRects;
                    passData.markers = markers;
                    passData.casterBias = casterBias;
                    passData.casterLight = casterLight;
                    passData.meshDrawListsHandle = m_RGBuilder.GetRecordingArray<RGMeshDrawListHandle>(matrixCount);
                    passData.rendererListsHandle = m_RGBuilder.GetRecordingArray<RGRendererListHandle>(matrixCount);
                    for (int slice = 0; slice < matrixCount; ++slice)
                    {
                        // Current cached tiles have no draws; they are copied in from the cache afterwards.
                        passData.meshDrawListsHandle[slice] = sliceMeshDrawListsHandle[slice].IsValid
                            ? passHandle.UseMeshDrawList(sliceMeshDrawListsHandle[slice])
                            : RGMeshDrawListHandle.InvalidHandle;
                        passData.rendererListsHandle[slice] = sliceRendererListsHandle[slice].IsValid
                            ? passHandle.UseRendererList(sliceRendererListsHandle[slice])
                            : RGRendererListHandle.InvalidHandle;
                    }
                }

                passHandle.SetExecuteFunc((in LocalShadowPassData passData, in RGRasterEncoder cmdEncoder) =>
                {
                    for (int slice = 0; slice < passData.sliceCount; ++slice)
                    {
                        bool hasDraws = passData.meshDrawListsHandle[slice].IsValid;
                        bool hasRendererList = passData.rendererListsHandle[slice].IsValid;
                        if (!hasDraws && !hasRendererList)
                        {
                            continue;
                        }
                        ProfilingSampler faceMarker = passData.markers[slice];
                        using (cmdEncoder.Group(faceMarker))
                        {
                            Vector4 rect = passData.tileRects[slice];
                            DrawShadowSlice(cmdEncoder, rect, passData.casterBias[slice], passData.casterLight[slice], passData.shadowMatrices[slice],
                                passData.meshDrawListsHandle[slice], passData.rendererListsHandle[slice]);
                        }
                    }
                });
            }

            RecordCachedLocalShadows(context, sliceCount, shadowMapTextureHandle, tileRects, cacheSlots, cacheRender, cacheKeys);
        }

        private static void DrawShadowSlice(in RGRasterEncoder cmdEncoder, Vector4 rect, Vector4 casterBias, Vector4 casterLight, Matrix4x4 shadowMatrix,
            RGMeshDrawListHandle drawsHandle, RGRendererListHandle rendererListHandle)
        {
            cmdEncoder.SetViewport(new Rect(rect.x, rect.y, rect.z, rect.w));
            cmdEncoder.SetGlobalDepthBias(0, 0);
            cmdEncoder.SetGlobalVector(PassShaderIDs.ShadowCasterBias, casterBias);
            cmdEncoder.SetGlobalVector(PassShaderIDs.ShadowCasterLight, casterLight);
            cmdEncoder.SetGlobalMatrix(PassShaderIDs.ShadowCasterViewProj, shadowMatrix);
            if (drawsHandle.IsValid)
            {
                cmdEncoder.SubmitMeshDrawList(drawsHandle);
            }
            if (rendererListHandle.IsValid)
            {
                cmdEncoder.DrawRendererList(rendererListHandle);
            }
            cmdEncoder.SetGlobalDepthBias(0.0f, 0.0f);
        }

        // Cached slices. A stale tile is drawn into its (cleared) frame-atlas tile like any other slice and then saved
        // into its cache slot; a current tile is loaded from its cache slot. Drawing into the frame atlas avoids a
        // partial depth clear of the persistent atlas. Saving is the cache production: the slot commits when this
        // pass is queued and the frame is submitted.
        private void RecordCachedLocalShadows(in ViewContext context, int sliceCount, RGTextureHandle shadowMapTextureHandle, Vector4[] tileRects, int[] cacheSlots,
            bool[] cacheRender, ShadowCacheKey[] cacheKeys)
        {
            int saveCount = 0, loadCount = 0;
            for (int slice = 0; slice < sliceCount; ++slice)
            {
                if (cacheSlots[slice] < 0)
                {
                    continue;
                }
                if (cacheRender[slice])
                {
                    saveCount++;
                }
                else
                {
                    loadCount++;
                }
            }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            ShadowAllocator allocator = context.lights.ShadowAllocator;
            InfinityDebugDisplaySettingsLighting lightingDebug = InfinityDebugDisplaySettings.current.lighting;
            lightingDebug.lastCachedShadowTiles = saveCount + loadCount;
            lightingDebug.lastCachedShadowRenders = saveCount;
            lightingDebug.lastCachedShadowEvictions = m_LocalShadowCache.EvictedThisFrame;
            lightingDebug.lastCachedShadowRelocations = m_LocalShadowCache.RelocatedThisFrame;
            lightingDebug.lastLocalShadowOccupancy = allocator.LocalAtlasOccupancy;
            lightingDebug.lastLocalShadowTiles = allocator.LocalSliceCount;
            lightingDebug.lastLocalShadowDowngradedLights = allocator.LocalDowngradedLightCount;
            lightingDebug.lastLocalShadowDroppedLights = allocator.LocalDroppedLightCount;
            lightingDebug.lastLocalShadowTier1024 = allocator.LocalTileCount1024;
            lightingDebug.lastLocalShadowTier512 = allocator.LocalTileCount512;
            lightingDebug.lastLocalShadowTier256 = allocator.LocalTileCount256;
            lightingDebug.lastLocalShadowTier128OrSmaller = allocator.LocalTileCount128OrSmaller;
#endif
            if (saveCount + loadCount == 0)
            {
                return;
            }

            RGTextureHandle cacheAtlasHandle = m_RGBuilder.ImportTexture(m_LocalShadowCache.GetAtlas());
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.CachedLocalShadowMap, cacheAtlasHandle);

            int shaderPass = m_Resources.blitPasses.copyShadowDepthTile;
            var frameRects = m_RGBuilder.GetRecordingArray<Vector4>(saveCount + loadCount);
            var cacheRects = m_RGBuilder.GetRecordingArray<Vector4>(saveCount + loadCount);
            var keys = m_RGBuilder.GetRecordingArray<ShadowCacheKey>(saveCount);
            int save = 0, load = saveCount;
            for (int slice = 0; slice < sliceCount; ++slice)
            {
                if (cacheSlots[slice] < 0)
                {
                    continue;
                }
                int write = cacheRender[slice] ? save++ : load++;
                if (cacheRender[slice])
                {
                    keys[write] = cacheKeys[slice];
                }
                frameRects[write] = tileRects[slice];
                cacheRects[write] = m_LocalShadowCache.SlotPixelRect(cacheSlots[slice]);
            }
            // Depth-only resources cannot use region CopyTexture. Keep each direction in its own raster pass:
            // sampling and attaching the same physical atlas in one pass would be a feedback hazard.
            if (saveCount > 0)
            {
                CachedShadowProduction observer = AcquireCachedShadowProduction(m_LocalShadowCache, keys, saveCount);
                RecordShadowDepthCopies(shadowMapTextureHandle, cacheAtlasHandle, frameRects, cacheRects, 0, saveCount, shaderPass, observer);
            }
            if (loadCount > 0)
                RecordShadowDepthCopies(cacheAtlasHandle, shadowMapTextureHandle, cacheRects, frameRects, saveCount, loadCount, shaderPass, null);
        }

        private void RecordShadowDepthCopies(RGTextureHandle sourceHandle, RGTextureHandle destinationHandle, Vector4[] sourceRects, Vector4[] destinationRects,
            int first, int count, int shaderPass, IRGPassQueueObserver observer)
        {
            {
                RGRasterPassHandle<CopyCachedLocalShadowPassData> passHandle = m_RGBuilder.AddRasterPass<CopyCachedLocalShadowPassData>(PipelineProfiles.Get(CustomSamplerId.RasterShadowDepthTileCopy));
                passHandle.SetDepthStencilAttachment(destinationHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.Write);
                ref CopyCachedLocalShadowPassData passData = ref passHandle.GetPassData();
                passData.copyMarker = observer != null ? s_SaveTiles : s_LoadTiles;
                passData.sourceHandle = passHandle.ReadTexture(sourceHandle);
                passData.shaderPass = shaderPass;
                passData.count = count;
                passData.sourceRects = m_RGBuilder.GetRecordingArray<Vector4>(count);
                passData.destinationRects = m_RGBuilder.GetRecordingArray<Vector4>(count);
                System.Array.Copy(sourceRects, first, passData.sourceRects, 0, count);
                System.Array.Copy(destinationRects, first, passData.destinationRects, 0, count);
                if (observer != null)
                {
                    passHandle.SetQueueObserver(observer);
                }
                passHandle.SetExecuteFunc((in CopyCachedLocalShadowPassData passData, in RGRasterEncoder commands) =>
                {
                    using var copyScope = commands.Group(passData.copyMarker);
                    commands.SetGlobalTexture(PassShaderIDs.InfinitySourceDepth, passData.sourceHandle);
                    for (int i = 0; i < passData.count; ++i)
                    {
                        Vector4 rect = passData.destinationRects[i];
                        commands.SetViewport(new Rect(rect.x, rect.y, rect.z, rect.w));
                        commands.SetGlobalVector(LocalShadowPassUtilityData.InfinityDepthCopyOffsetID,
                            LocalShadowPassUtilityData.DepthCopyOffset(passData.sourceRects[i], rect));
                        commands.DrawProcedural(Matrix4x4.identity, GraphicsUtility.BlitMaterial, passData.shaderPass, MeshTopology.Triangles, 3);
                    }
                });
            }
        }
    }
}
