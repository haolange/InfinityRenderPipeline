using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline
{
    // The pass families that shade surfaces with Shaders/Library/Lighting/*: each reads a different subset.
    internal enum ESurfaceLightingConsumer
    {
        // Full-screen deferred shading: screen-space signals, direct light and environment specular; the geometry draw
        // already stored indirect diffuse.
        Deferred,
        // Forward opaque materials: everything deferred reads, plus the sky SH and the renderer's baked lighting.
        Forward,
        // Translucent color stages: direct light and environment without the opaque depth's screen-space signals.
        Translucent
    }

    internal static class SurfaceLightingShaderIDs
    {
        internal static readonly GlobalKeyword OcclusionKeyword = GlobalKeyword.Create("INFINITY_AO");
        internal static readonly GlobalKeyword IndirectDiffuseKeyword = GlobalKeyword.Create("INFINITY_SSGI");
        internal static readonly GlobalKeyword ReflectionKeyword = GlobalKeyword.Create("INFINITY_SSR");
        internal static readonly GlobalKeyword ContactSunKeyword = GlobalKeyword.Create("INFINITY_CONTACT_SUN");
        internal static readonly GlobalKeyword ContactMaskKeyword = GlobalKeyword.Create("INFINITY_CONTACT_MASK");
        internal static readonly GlobalKeyword RasterReflectionKeyword = GlobalKeyword.Create("INFINITY_RASTER_REFLECTION");
        internal static readonly GlobalKeyword AnalyticShadowKeyword = GlobalKeyword.Create("INFINITY_ANALYTIC_SHADOW");
        internal static readonly int SRV_RasterReflection = Shader.PropertyToID("SRV_RasterReflection");
    }

    // Everything a surface-shading pass reads from the frame: queried once at record time for its consumer (Query),
    // declared on the pass (Read) and bound in its execute function (BindGlobal). The consumer policy is the one place
    // that decides which inputs a pass family sees, and BindGlobal sets every keyword the family declares, on or off, so
    // no keyword state leaks from an earlier pass.
    internal struct SurfaceLightingInputs
    {
        public ESurfaceLightingConsumer consumer;
        public bool hasOcclusion;
        public bool hasIndirectDiffuse;
        public bool hasReflection;
        public bool hasContactSun;
        public bool hasContactMask;
        public bool hasRasterReflection;
        public bool hasAnalyticShadow;
        public RGTextureHandle occlusionHandle;
        public RGTextureHandle ssgiTextureHandle;
        public RGTextureHandle ssgiConfidenceHandle;
        public RGTextureHandle ssrTextureHandle;
        public RGTextureHandle ssrConfidenceHandle;
        public RGTextureHandle contactShadowSunHandle;
        public RGTextureHandle contactShadowMaskHandle;
        public RGTextureHandle rasterReflectionHandle;
        public ShadowInputs shadows;
        public LightLoopInputs lightLoop;
        public ReflectionInputs reflections;
        public AnalyticShadowInputs analyticShadows;
        public RGBufferHandle lightRecordsHandle;
        public RGTextureHandle skyPrefilterHandle;
        public RGBufferHandle skySHHandle;
        public RGTextureHandle shadingLookupHandle;
        public RGTextureHandle preIntegratedSkinHandle;
        public RGBufferHandle diffusionProfilesHandle;
        // Forward and translucent fetch the field for diffuse. Deferred only needs it for uncovered specular.
        public GlobalIlluminationInputs globalIllumination;
        // The renderer's baked lighting (forward and translucent).
        public bool directionalLightmap;
        public bool shadowmask;
        public Vector4 mixedLightChannels;
        public int hasProbes;

        internal static SurfaceLightingInputs Query(RGBuilder graph, in ViewContext context, ESurfaceLightingConsumer consumer,
            GlobalIlluminationModule globalIllumination)
        {
            bool opaque = consumer != ESurfaceLightingConsumer.Translucent;
            bool contact = opaque && context.features.ShouldRecord(EFrameFeature.ContactShadow);
            var inputs = new SurfaceLightingInputs
            {
                consumer = consumer,
                hasOcclusion = opaque && (context.features.ShouldRecord(EFrameFeature.GTAO) || context.features.ShouldRecord(EFrameFeature.RTAO)),
                hasIndirectDiffuse = opaque && context.features.ShouldRecord(EFrameFeature.SSGI),
                hasReflection = opaque && context.features.ShouldRecord(EFrameFeature.SSR),
                hasContactSun = contact && context.lights.SunHasContactShadow,
                hasContactMask = contact && context.lights.ContactLightCount > 0,
                hasRasterReflection = opaque && context.reflections.RasterReflectionCount > 0 && context.features.ShouldRecord(EFrameFeature.ReflectionProbes),
                shadows = ShadowInputs.Query(graph, context),
                lightLoop = LightTileMaskPass.QueryLightLoop(graph, context),
                reflections = ReflectionInputs.Query(graph, context),
                analyticShadows = AnalyticShadowInputs.Query(graph, context),
                lightRecordsHandle = graph.scoper.QueryBuffer(LightShaderIDs.LightRecordBuffer),
                skyPrefilterHandle = graph.scoper.QueryTexture(InfinityShaderIDs.AtmosphereGGXPrefilter),
                shadingLookupHandle = graph.scoper.QueryTexture(InfinityShaderIDs.ShadingLookup),
            };
            if (consumer != ESurfaceLightingConsumer.Deferred || context.reflections.ProbesEnabled)
            {
                inputs.globalIllumination = GlobalIlluminationInputs.Query(graph, globalIllumination);
            }
            inputs.hasAnalyticShadow = inputs.analyticShadows.active && context.frameSettings.IsEnabled(EFrameSetting.AnalyticShadow);
            if (inputs.hasOcclusion)
            {
                inputs.occlusionHandle = graph.scoper.QueryTexture(InfinityShaderIDs.OcclusionBuffer);
            }
            if (inputs.hasIndirectDiffuse)
            {
                inputs.ssgiTextureHandle = graph.scoper.QueryTexture(InfinityShaderIDs.SSGIBuffer);
                inputs.ssgiConfidenceHandle = graph.scoper.QueryTexture(InfinityShaderIDs.SSGIConfidenceBuffer);
            }
            if (inputs.hasReflection)
            {
                inputs.ssrTextureHandle = graph.scoper.QueryTexture(InfinityShaderIDs.SSRBuffer);
                inputs.ssrConfidenceHandle = graph.scoper.QueryTexture(InfinityShaderIDs.SSRConfidenceBuffer);
            }
            if (inputs.hasContactSun)
            {
                inputs.contactShadowSunHandle = graph.scoper.QueryTexture(InfinityShaderIDs.ContactShadowBuffer);
            }
            if (inputs.hasContactMask)
            {
                inputs.contactShadowMaskHandle = graph.scoper.QueryTexture(InfinityShaderIDs.ContactShadowMaskBuffer);
            }
            if (inputs.hasRasterReflection)
            {
                inputs.rasterReflectionHandle = graph.scoper.QueryTexture(InfinityShaderIDs.RasterReflectionBuffer);
            }
            if (consumer != ESurfaceLightingConsumer.Deferred)
            {
                inputs.skySHHandle = graph.scoper.QueryBuffer(InfinityShaderIDs.AtmosphereSkySH);
                inputs.preIntegratedSkinHandle = graph.scoper.QueryTexture(InfinityShaderIDs.PreIntegratedSkin);
                inputs.diffusionProfilesHandle = graph.scoper.QueryBuffer(InfinityShaderIDs.DiffusionProfiles);
                inputs.directionalLightmap = LightmapSettings.lightmapsMode == LightmapsMode.CombinedDirectional;
                inputs.shadowmask = context.lights.HasMixedLights;
                inputs.mixedLightChannels = context.lights.MixedLightChannels;
                inputs.hasProbes = LightmapSettings.lightProbes != null && LightmapSettings.lightProbes.count > 0 ? 1 : 0;
            }
            return inputs;
        }

        public void Read<THandle>(THandle passHandle) where THandle : struct, IPassHandle
        {
            if (hasOcclusion)
            {
                passHandle.ReadTexture(occlusionHandle);
            }
            if (hasIndirectDiffuse)
            {
                passHandle.ReadTexture(ssgiTextureHandle);
                passHandle.ReadTexture(ssgiConfidenceHandle);
            }
            if (hasReflection)
            {
                passHandle.ReadTexture(ssrTextureHandle);
                passHandle.ReadTexture(ssrConfidenceHandle);
            }
            if (hasContactSun)
            {
                passHandle.ReadTexture(contactShadowSunHandle);
            }
            if (hasContactMask)
            {
                passHandle.ReadTexture(contactShadowMaskHandle);
            }
            if (hasRasterReflection)
            {
                passHandle.ReadTexture(rasterReflectionHandle);
            }
            shadows.Read(passHandle);
            lightLoop.Read(passHandle);
            reflections.Read(passHandle);
            analyticShadows.Read(passHandle);
            globalIllumination.Read(passHandle);
            passHandle.ReadBuffer(lightRecordsHandle);
            passHandle.ReadTexture(skyPrefilterHandle);
            passHandle.ReadTexture(shadingLookupHandle);
            if (consumer != ESurfaceLightingConsumer.Deferred)
            {
                passHandle.ReadBuffer(skySHHandle);
                passHandle.ReadTexture(preIntegratedSkinHandle);
                passHandle.ReadBuffer(diffusionProfilesHandle);
            }
        }

        public readonly void BindGlobal<TCommands>(in TCommands commands) where TCommands : struct, IRasterCommands
        {
            if (consumer != ESurfaceLightingConsumer.Translucent)
            {
                commands.SetKeyword(SurfaceLightingShaderIDs.OcclusionKeyword, hasOcclusion);
                commands.SetKeyword(SurfaceLightingShaderIDs.IndirectDiffuseKeyword, hasIndirectDiffuse);
                commands.SetKeyword(SurfaceLightingShaderIDs.ReflectionKeyword, hasReflection);
                commands.SetKeyword(SurfaceLightingShaderIDs.ContactSunKeyword, hasContactSun);
                commands.SetKeyword(SurfaceLightingShaderIDs.ContactMaskKeyword, hasContactMask);
                commands.SetKeyword(SurfaceLightingShaderIDs.RasterReflectionKeyword, hasRasterReflection);
            }
            commands.SetKeyword(SurfaceLightingShaderIDs.AnalyticShadowKeyword, hasAnalyticShadow);
            globalIllumination.BindGlobal(commands);
            if (hasOcclusion)
            {
                commands.SetGlobalTexture(PassShaderIDs.SRV_OcclusionTexture, occlusionHandle);
            }
            if (hasIndirectDiffuse)
            {
                commands.SetGlobalTexture(PassShaderIDs.SRV_SSGITexture, ssgiTextureHandle);
                commands.SetGlobalTexture(PassShaderIDs.SRV_SSGIConfidenceTexture, ssgiConfidenceHandle);
            }
            if (hasReflection)
            {
                commands.SetGlobalTexture(PassShaderIDs.SRV_SSRTexture, ssrTextureHandle);
                commands.SetGlobalTexture(PassShaderIDs.SRV_SSRConfidence, ssrConfidenceHandle);
            }
            if (hasContactSun)
            {
                commands.SetGlobalTexture(ContactShadowPassUtilityData.SRV_ContactShadowSunID, contactShadowSunHandle);
            }
            if (hasContactMask)
            {
                commands.SetGlobalTexture(ContactShadowPassUtilityData.SRV_ContactShadowMaskID, contactShadowMaskHandle);
            }
            if (hasRasterReflection)
            {
                commands.SetGlobalTexture(SurfaceLightingShaderIDs.SRV_RasterReflection, rasterReflectionHandle);
            }
            if (hasAnalyticShadow)
            {
                analyticShadows.BindGlobal(commands);
            }
            shadows.BindGlobal(commands);
            lightLoop.BindGlobal(commands);
            reflections.BindGlobal(commands);
            commands.SetGlobalBuffer(LightShaderIDs.LightRecordBuffer, lightRecordsHandle);
            commands.SetGlobalTexture(InfinityShaderIDs.AtmosphereGGXPrefilter, skyPrefilterHandle);
            commands.SetGlobalTexture(PassShaderIDs.SRV_ShadingLookup, shadingLookupHandle);
            if (consumer != ESurfaceLightingConsumer.Deferred)
            {
                commands.SetGlobalBuffer(InfinityShaderIDs.AtmosphereSkySH, skySHHandle);
                commands.SetGlobalTexture(PassShaderIDs.SRV_PreIntegratedSkin, preIntegratedSkinHandle);
                commands.SetGlobalBuffer(PassShaderIDs.SRV_DiffusionProfiles, diffusionProfilesHandle);
                commands.SetKeyword(GBufferPassUtilityData.DirectionalLightmapKeyword, directionalLightmap);
                commands.SetKeyword(GBufferPassUtilityData.ShadowmaskKeyword, shadowmask);
                commands.SetGlobalVector(GBufferPassUtilityData.MixedLightChannelsID, mixedLightChannels);
                commands.SetGlobalInt(PassShaderIDs.InfinityHasProbes, hasProbes);
            }
        }
    }
}
