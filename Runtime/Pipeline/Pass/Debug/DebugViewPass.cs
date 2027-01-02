#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
using System;
using System.Runtime.InteropServices;
using UnityEngine;
using Unity.Mathematics;
using UnityEngine.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Core;
using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline
{
    // GPU-RECORD: CBV_DebugViewParameters Shaders/Pass/Debug/Compute_DebugView.compute
    [StructLayout(LayoutKind.Sequential)]
    internal struct DebugViewParameters
    {
        public Vector4 resolution;
        // x = first probe-atlas slice, y = complexity heat-map range.
        public Vector4 parameters;
        public int mode;
        public float farDepth;
        public int padding0;
        public int padding1;
    }

    internal static class DebugViewPassUtilityData
    {
        internal static readonly int CBV_DebugViewParametersID = Shader.PropertyToID("CBV_DebugViewParameters");
        internal static readonly int SRV_ProbeAtlasTextureID = Shader.PropertyToID("SRV_ProbeAtlasTexture");
        internal static readonly int SRV_OptionalTextureID = Shader.PropertyToID("SRV_OptionalTexture");
        internal static readonly int SRV_ShadowAtlasTextureID = Shader.PropertyToID("SRV_ShadowAtlasTexture");
        internal static readonly int UAV_PostProcessTextureID = Shader.PropertyToID("UAV_PostProcessTexture");

        // One entry per EDebugView, indexed by its value. A view with inputs reads the first registered one.
        private static readonly DebugViewBinding[] s_Bindings = BuildBindings();

        internal static DebugViewBinding BindingOf(EDebugView view)
        {
            int index = (int)view;
            if ((uint)index >= (uint)s_Bindings.Length || s_Bindings[index].inputs == null)
            {
                throw new InvalidOperationException($"InfinityRP: DebugView '{view}' is not implemented.");
            }

            return s_Bindings[index];
        }

        private static DebugViewBinding[] BuildBindings()
        {
            var table = new DebugViewBinding[Enum.GetValues(typeof(EDebugView)).Length];
            void Set(EDebugView view, EDebugViewKernel kernel, params RGResourceKey[] inputs) => table[(int)view] = new DebugViewBinding(kernel, inputs);

            Set(EDebugView.Albedo, EDebugViewKernel.GBuffer);
            Set(EDebugView.Normal, EDebugViewKernel.GBuffer);
            Set(EDebugView.Roughness, EDebugViewKernel.GBuffer);
            Set(EDebugView.Metallic, EDebugViewKernel.GBuffer);
            Set(EDebugView.Specular, EDebugViewKernel.GBuffer);
            Set(EDebugView.SurfaceStencil, EDebugViewKernel.GBuffer);
            Set(EDebugView.MotionMagnitude, EDebugViewKernel.Motion);
            Set(EDebugView.PreTonemapLuma, EDebugViewKernel.SceneColor);
            Set(EDebugView.LightComplexity, EDebugViewKernel.LightLoop);
            Set(EDebugView.ReflectionProbeComplexity, EDebugViewKernel.LightLoop);

            Set(EDebugView.SpecularVisibility, EDebugViewKernel.Optional, InfinityShaderIDs.OcclusionBuffer);
            Set(EDebugView.AO, EDebugViewKernel.Optional, InfinityShaderIDs.OcclusionBuffer);
            Set(EDebugView.SSR, EDebugViewKernel.Optional, InfinityShaderIDs.SSRBuffer);
            Set(EDebugView.SSRTileClass, EDebugViewKernel.Optional, InfinityShaderIDs.SSRDebugBuffer);
            Set(EDebugView.SSRRayHit, EDebugViewKernel.Optional, InfinityShaderIDs.SSRDebugBuffer);
            Set(EDebugView.SSRConfidence, EDebugViewKernel.Optional, InfinityShaderIDs.SSRDebugBuffer);
            Set(EDebugView.SSGI, EDebugViewKernel.Optional, InfinityShaderIDs.SSGIBuffer);
            Set(EDebugView.TAAConfidence, EDebugViewKernel.Optional, InfinityShaderIDs.TAAConfidenceBuffer);
            Set(EDebugView.LightCookieAtlas, EDebugViewKernel.Optional, InfinityShaderIDs.LightCookieAtlas);
            // The sideband exists only while one of its readers records; the reduced diffuse source cannot supply these channels.
            Set(EDebugView.RenderingLayers, EDebugViewKernel.Optional, InfinityShaderIDs.SidebandBuffer);
            Set(EDebugView.DiffuseRatio, EDebugViewKernel.Optional, InfinityShaderIDs.SidebandBuffer);
            Set(EDebugView.MixedLightVisibility, EDebugViewKernel.Optional, InfinityShaderIDs.SidebandBuffer);
            Set(EDebugView.SubsurfaceProfile, EDebugViewKernel.Optional, InfinityShaderIDs.SidebandBuffer);
            Set(EDebugView.ContactShadows, EDebugViewKernel.Optional, InfinityShaderIDs.ContactShadowBuffer);

            Set(EDebugView.CascadeShadowAtlas, EDebugViewKernel.Shadow, InfinityShaderIDs.CascadeShadowMap);
            Set(EDebugView.LocalShadowAtlas, EDebugViewKernel.Shadow, InfinityShaderIDs.LocalShadowMap);
            Set(EDebugView.CachedShadowAtlas, EDebugViewKernel.Shadow, InfinityShaderIDs.CachedLocalShadowMap);
            Set(EDebugView.ShadowMoments, EDebugViewKernel.Shadow, InfinityShaderIDs.CascadeShadowMoments, InfinityShaderIDs.LocalShadowMoments);
            Set(EDebugView.ReflectionProbeAtlas, EDebugViewKernel.ProbeAtlas, InfinityShaderIDs.ReflectionProbeAtlas);
            Set(EDebugView.GlobalIlluminationIrradiance, EDebugViewKernel.GlobalIllumination);
            Set(EDebugView.GlobalIlluminationCells, EDebugViewKernel.GlobalIllumination);
            Set(EDebugView.GlobalIlluminationResidency, EDebugViewKernel.GlobalIllumination);
            return table;
        }
    }

    // The kernel a view records with. It also fixes which resources the pass reads and binds, so it is the bind set.
    // Values index PipelineKernels.debugView.
    internal enum EDebugViewKernel
    {
        GBuffer,
        Motion,
        SceneColor,
        Optional,
        Shadow,
        LightLoop,
        ProbeAtlas,
        GlobalIllumination
    }

    // Optional inputs are alternatives in priority order.
    internal readonly struct DebugViewBinding
    {
        internal readonly EDebugViewKernel kernel;
        internal readonly RGResourceKey[] inputs;

        internal DebugViewBinding(EDebugViewKernel kernel, RGResourceKey[] inputs)
        {
            this.kernel = kernel;
            this.inputs = inputs;
        }
    }

    internal sealed class DebugViewPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;
        private readonly GlobalIlluminationModule m_GlobalIllumination;

        internal DebugViewPass(RGBuilder graph, InfinityRenderPipelineResources resources, GlobalIlluminationModule globalIllumination)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
            m_GlobalIllumination = globalIllumination;
        }

        private struct DebugViewPassData
        {
            public RGConstantsHandle parametersHandle;
            public int2 resolution;
            public ComputeKernel kernel;
            public EDebugViewKernel kind;
            public LightLoopInputs lightLoop;
            public ReflectionInputs reflections;
            public GlobalIlluminationInputs globalIllumination;
            public RGTextureHandle depthTextureHandle;
            public ComputeShader debugViewShader;
            public RGTextureHandle gBufferAHandle;
            public RGTextureHandle gBufferBHandle;
            public RGTextureHandle motionTextureHandle;
            public RGTextureHandle sceneColorTextureHandle;
            public RGTextureHandle optionalTextureHandle;
            public RGTextureHandle debugViewTextureHandle;
        }

        // Query the recorded producers, without importing or extending the lifetime of any resource.
        // An on-demand producer is eligible before selection, but must supply its output once requested.
        private string ResolveInput(in ViewContext context, EDebugView view, out RGTextureHandle handle)
        {
            handle = default;
            bool selected = context.debugView == view;
            switch (view)
            {
                case EDebugView.None:
                    return null;
                case EDebugView.MotionMagnitude:
                    return !selected || m_RGBuilder.scoper.TryQueryTexture(InfinityShaderIDs.MotionBuffer, out handle)
                        ? null : "Motion vectors are unavailable for this camera.";
                case EDebugView.TAAConfidence:
                    if (context.temporalRequirements.activeBackend != Temporal.ETemporalBackend.Native)
                        return "Requires the Native temporal backend.";
                    if (!selected)
                        return null;
                    break;
                case EDebugView.SSRTileClass:
                case EDebugView.SSRRayHit:
                case EDebugView.SSRConfidence:
                case EDebugView.SSR:
                    if (!m_RGBuilder.scoper.TryQueryTexture(InfinityShaderIDs.SSRBuffer, out handle))
                        return "SSR did not record. Check Frame Settings and the reflection Volume.";
                    if (!selected || view == EDebugView.SSR)
                        return null;
                    break;
                case EDebugView.RenderingLayers:
                    if (!context.state.debug.rendering.lastConfiguration.enableRenderingLayers)
                        return "Rendering Layers is disabled on the pipeline asset.";
                    break;
                case EDebugView.CascadeShadowAtlas:
                    if (context.lights.ShadowAllocator.CascadeVisibleLightIndex < 0)
                        return "No directional light casts cascaded shadows.";
                    break;
                case EDebugView.LightComplexity:
                    if (context.lights.LocalLightCount == 0)
                        return "No visible local lights.";
                    break;
                case EDebugView.DiffuseRatio:
                case EDebugView.SubsurfaceProfile:
                    if (!context.features.ShouldRecord(EFrameFeature.SubsurfaceScattering))
                        return "No active subsurface scattering profile.";
                    break;
                case EDebugView.MixedLightVisibility:
                    if (!context.lights.HasMixedLights)
                        return "No visible mixed lights with baked visibility.";
                    break;
                case EDebugView.ReflectionProbeComplexity:
                case EDebugView.ReflectionProbeAtlas:
                    if (context.reflections.ProbeCount == 0)
                        return "No visible reflection probe.";
                    break;
            }

            DebugViewBinding binding = DebugViewPassUtilityData.BindingOf(view);
            if (binding.kernel == EDebugViewKernel.GlobalIllumination)
                return m_GlobalIllumination.enabled && m_GlobalIllumination.fieldPublished ? null : "No GI field has been published.";
            if (binding.kernel == EDebugViewKernel.GBuffer
                && (!m_RGBuilder.scoper.TryQueryTexture(InfinityShaderIDs.GBufferA, out _)
                    || !m_RGBuilder.scoper.TryQueryTexture(InfinityShaderIDs.GBufferB, out _)))
                return "No GBuffer was recorded.";
            if (binding.inputs.Length == 0)
                return null;
            foreach (RGResourceKey input in binding.inputs)
            {
                if (input == InfinityShaderIDs.SidebandBuffer && context.diffuseSourceOnly)
                    continue;
                if (m_RGBuilder.scoper.TryQueryTexture(input, out handle))
                    return null;
            }
            return view switch
            {
                EDebugView.AO or EDebugView.SpecularVisibility => "No occlusion buffer. Enable GTAO or RTAO.",
                EDebugView.SSGI => "SSGI did not record. Check Frame Settings and the indirect diffuse Volume.",
                EDebugView.ShadowMoments => "The current shadows do not produce moments.",
                EDebugView.LightCookieAtlas => "No visible light uses a cookie or IES profile.",
                EDebugView.ContactShadows => "No contact shadows. Check the light and Volume.",
                EDebugView.LocalShadowAtlas => "No local shadow tiles for this camera.",
                EDebugView.CascadeShadowAtlas => "No directional shadow cascades for this camera.",
                EDebugView.CachedShadowAtlas => "No cached local shadow atlas for this camera.",
                EDebugView.DiffuseRatio => "No full material sideband in this view.",
                _ => "The required input was not recorded by this camera."
            };
        }

        internal bool PrepareDisplay(in ViewContext context, out RGTextureHandle selectedInputHandle)
        {
            CameraDebugState state = context.state.debug;
            if (state.availabilityRequested && !context.clock.replay)
            {
                foreach (EDebugView candidate in CameraDebugState.views)
                {
                    if (candidate != context.debugView)
                        state.SetReason(candidate, ResolveInput(context, candidate, out _));
                }
                state.availabilityRequested = false;
                state.published = true;
            }
            string reason = ResolveInput(context, context.debugView, out selectedInputHandle);
            if (!context.clock.replay)
            {
                state.SetReason(context.debugView, reason);
                if (reason != null)
                {
                    state.notice = reason;
                    state.view = EDebugView.None;
                }
            }
            return context.debugView != EDebugView.None && reason == null;
        }

        internal void ComputeDebugView(in ViewContext context, RGTextureHandle optionalTextureHandle)
        {
            EDebugView view = context.debugView;
            RGTextureHandle postProcessTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.PostProcessBuffer);
            RGTextureHandle depthTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.DepthBuffer);
            EDebugViewKernel kind = DebugViewPassUtilityData.BindingOf(view).kernel;
            int probeCount = context.reflections.ProbeCount;
            Vector4 parameters = Vector4.zero;
            InfinityDebugDisplaySettingsLighting lightingDebug = context.state.debug.lighting;
            RGTextureHandle gBufferAHandle = default;
            RGTextureHandle gBufferBHandle = default;
            RGTextureHandle motionTextureHandle = default;
            RGTextureHandle sceneColorTextureHandle = default;
            // The field exists only once a committed frame published it.
            GlobalIlluminationInputs globalIllumination = kind == EDebugViewKernel.GlobalIllumination && m_GlobalIllumination.enabled
                ? GlobalIlluminationInputs.Query(m_RGBuilder, m_GlobalIllumination) : default;
            switch (kind)
            {
                case EDebugViewKernel.GBuffer:
                case EDebugViewKernel.GlobalIllumination:
                    gBufferAHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.GBufferA);
                    gBufferBHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.GBufferB);
                    break;
                case EDebugViewKernel.Motion:
                    motionTextureHandle = m_RGBuilder.scoper.QueryTexture(InfinityShaderIDs.MotionBuffer);
                    break;
                case EDebugViewKernel.SceneColor:
                    sceneColorTextureHandle = m_RGBuilder.scoper.QueryTexture(context.sceneColor.resolved);
                    break;
                case EDebugViewKernel.Optional:
                    // A full capture packs the history weight in G. The live view stores only the weight.
                    if (view == EDebugView.TAAConfidence && m_RGBuilder.scoper.TryQueryTexture(InfinityShaderIDs.TAAReprojectionBuffer, out _))
                        parameters.z = 1;
                    break;
                case EDebugViewKernel.LightLoop:
                    parameters.y = Mathf.Max(1, lightingDebug.complexityRange);
                    break;
                case EDebugViewKernel.ProbeAtlas:
                    // Six faces per probe; the atlas slot of list entry i is its first slice (record parameters.y).
                    parameters.x = context.reflections.FirstSlice(Mathf.Clamp(lightingDebug.reflectionProbeAtlasIndex, 0, probeCount - 1));
                    break;
            }

            var debugDescriptor = m_RGBuilder.GetTextureDescriptor(postProcessTextureHandle);
            debugDescriptor.name = "DebugDisplayTexture";
            debugDescriptor.colorFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat;
            debugDescriptor.enableRandomWrite = true;
            // The image under the debug view keeps its stage key; the view writes its own (SceneColorKeys.Display).
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.PreDebugColorBuffer, postProcessTextureHandle);
            RGTextureHandle debugViewTextureHandle = m_RGBuilder.scoper.CreateAndRegisterTexture(InfinityShaderIDs.DebugViewBuffer, debugDescriptor);

            {
                RGComputePassHandle<DebugViewPassData> passHandle = m_RGBuilder.AddComputePass<DebugViewPassData>(PipelineProfiles.Get(CustomSamplerId.ComputeDebugView));
                ref DebugViewPassData passData = ref passHandle.GetPassData();
                passData.resolution = new int2(context.dimensions.displaySize.x, context.dimensions.displaySize.y);
                passData.kernel = m_Resources.kernels.debugView[(int)kind];
                passData.kind = kind;
                passData.parametersHandle = passHandle.WriteConstants(new DebugViewParameters
                {
                    resolution = new Vector4(passData.resolution.x, passData.resolution.y, 1.0f / passData.resolution.x, 1.0f / passData.resolution.y),
                    parameters = parameters,
                    mode = (int)view,
                    farDepth = GraphicsConventions.SampledFarDepth
                });
                passData.debugViewShader = m_Resources.shaders.debugViewShader;
                switch (kind)
                {
                    case EDebugViewKernel.GBuffer:
                        passData.gBufferAHandle = passHandle.ReadTexture(gBufferAHandle);
                        passData.gBufferBHandle = passHandle.ReadTexture(gBufferBHandle);
                        // Depth marks the empty pixels; the stencil plane of the same target holds the admission bits.
                        passData.depthTextureHandle = passHandle.ReadTexture(depthTextureHandle);
                        break;
                    case EDebugViewKernel.Motion:
                        passData.motionTextureHandle = passHandle.ReadTexture(motionTextureHandle);
                        break;
                    case EDebugViewKernel.SceneColor:
                        passData.sceneColorTextureHandle = passHandle.ReadTexture(sceneColorTextureHandle);
                        break;
                    case EDebugViewKernel.Optional:
                    case EDebugViewKernel.Shadow:
                    case EDebugViewKernel.ProbeAtlas:
                        passData.optionalTextureHandle = passHandle.ReadTexture(optionalTextureHandle);
                        break;
                    case EDebugViewKernel.GlobalIllumination:
                        passData.gBufferAHandle = passHandle.ReadTexture(gBufferAHandle);
                        passData.gBufferBHandle = passHandle.ReadTexture(gBufferBHandle);
                        passData.depthTextureHandle = passHandle.ReadTexture(depthTextureHandle);
                        globalIllumination.Read(passHandle);
                        passData.globalIllumination = globalIllumination;
                        break;
                    case EDebugViewKernel.LightLoop:
                        LightLoopInputs lightLoop = LightTileMaskPass.QueryLightLoop(m_RGBuilder, context);
                        lightLoop.Read(passHandle);
                        passData.lightLoop = lightLoop;
                        ReflectionInputs reflections = ReflectionInputs.Query(m_RGBuilder, context);
                        reflections.Read(passHandle);
                        passData.reflections = reflections;
                        passData.depthTextureHandle = passHandle.ReadTexture(depthTextureHandle);
                        break;
                }

                passData.debugViewTextureHandle = passHandle.WriteTexture(debugViewTextureHandle);

                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in DebugViewPassData passData, in RGComputeEncoder cmdEncoder) =>
                {
                    ComputeShader shader = passData.debugViewShader;
                    int kernel = passData.kernel.index;
                    cmdEncoder.SetComputeConstantBufferParam(shader, DebugViewPassUtilityData.CBV_DebugViewParametersID, passData.parametersHandle);

                    switch (passData.kind)
                    {
                        case EDebugViewKernel.GBuffer:
                            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_GBufferTextureA, passData.gBufferAHandle);
                            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_GBufferTextureB, passData.gBufferBHandle);
                            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_DepthTexture, passData.depthTextureHandle);
                            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_StencilTexture, passData.depthTextureHandle, 0, RenderTextureSubElement.Stencil);
                            break;
                        case EDebugViewKernel.Motion:
                            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_MotionTexture, passData.motionTextureHandle);
                            break;
                        case EDebugViewKernel.SceneColor:
                            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_SceneColorTexture, passData.sceneColorTextureHandle);
                            break;
                        case EDebugViewKernel.Optional:
                            cmdEncoder.SetComputeTextureParam(shader, kernel, DebugViewPassUtilityData.SRV_OptionalTextureID, passData.optionalTextureHandle);
                            break;
                        case EDebugViewKernel.Shadow:
                            cmdEncoder.SetComputeTextureParam(shader, kernel, DebugViewPassUtilityData.SRV_ShadowAtlasTextureID, passData.optionalTextureHandle);
                            break;
                        case EDebugViewKernel.LightLoop:
                            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_DepthTexture, passData.depthTextureHandle);
                            passData.lightLoop.Bind(cmdEncoder, shader, kernel);
                            passData.reflections.Bind(cmdEncoder, shader, kernel);
                            break;
                        case EDebugViewKernel.ProbeAtlas:
                            cmdEncoder.SetComputeTextureParam(shader, kernel, DebugViewPassUtilityData.SRV_ProbeAtlasTextureID, passData.optionalTextureHandle);
                            break;
                        case EDebugViewKernel.GlobalIllumination:
                            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_GBufferTextureA, passData.gBufferAHandle);
                            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_GBufferTextureB, passData.gBufferBHandle);
                            cmdEncoder.SetComputeTextureParam(shader, kernel, PassShaderIDs.SRV_DepthTexture, passData.depthTextureHandle);
                            passData.globalIllumination.Bind(cmdEncoder, shader, kernel);
                            break;
                    }

                    cmdEncoder.SetComputeTextureParam(shader, kernel, DebugViewPassUtilityData.UAV_PostProcessTextureID, passData.debugViewTextureHandle);
                    cmdEncoder.DispatchCompute(shader, kernel, passData.kernel.GroupsX(passData.resolution.x), passData.kernel.GroupsY(passData.resolution.y), 1);
                });
            }
        }
    }
}
#endif
