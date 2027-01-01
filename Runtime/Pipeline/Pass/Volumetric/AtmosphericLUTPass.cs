using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using InfinityTech.Core;
using UnityEngine;
using Unity.Mathematics;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    // GPU-RECORD: CBV_AtmosphereParameters Shaders/Pass/Volumetric/Compute_AtmosphericLUT.compute
    [StructLayout(LayoutKind.Sequential)]
    internal struct AtmosphereConstants
    {
        public Vector4 rayleighScattering;
        public Vector4 ozoneAbsorption;
        public Vector4 groundAlbedo;
        public Vector4 sunDirection;
        public Vector4 sunIlluminance;
        public float planetRadius;
        public float atmosphereHeight;
        public float rayleighHeight;
        public float mieScattering;
        public float mieAbsorption;
        public float mieHeight;
        public float mieAnisotropy;
        public float ozoneLayerCenter;
        public float ozoneLayerWidth;
        public float brightness;
        public float multiScatterStrength;
        public float drawGround;
        public float farDepth;
        public float aerialPerspectiveDistance;
        public float sunAngle;
        public int cubemapSize;
        public int shPartialCount;
        public int skyBackgroundMode;
        public int enableAerialPerspective;
        public int padding0;
        public Vector4 skyBackgroundTint;
    }

    internal static class AtmosphericLUTPassUtilityData
    {
        internal static readonly ProfilingSampler AtmoTransmittanceSampler = new ProfilingSampler("Transmittance");
        internal static readonly ProfilingSampler AtmoMultiScatterSampler = new ProfilingSampler("MultiScatter");
        internal static readonly ProfilingSampler AtmoSkyViewSampler = new ProfilingSampler("SkyView");
        internal static readonly ProfilingSampler AtmoAerialSampler = new ProfilingSampler("Aerial");
        internal static readonly ProfilingSampler AtmoSunSampler = new ProfilingSampler("Sun");
        internal static readonly ProfilingSampler AtmoCubemapSampler = new ProfilingSampler("Cubemap");
        internal static readonly ProfilingSampler AtmoSHProjectSampler = new ProfilingSampler("SHProject");
        internal static readonly ProfilingSampler AtmoSHReduceSampler = new ProfilingSampler("SHReduce");
        private static readonly ProfilingSampler[] s_GgxMips = new ProfilingSampler[16];

        internal static ProfilingSampler GgxMipSampler(int mip)
        {
            if ((uint)mip >= (uint)s_GgxMips.Length)
                throw new System.ArgumentOutOfRangeException(nameof(mip));
            return s_GgxMips[mip] ?? (s_GgxMips[mip] = new ProfilingSampler("GGXMip" + mip));
        }
        internal static readonly string TransmittanceName = "AtmosphereTransmittanceLUT";
        internal static readonly string MultiScatteringName = "AtmosphereMultiScatteringLUT";
        internal static readonly string SkyViewName = "AtmosphereSkyViewLUT";
        internal static readonly string AerialPerspectiveName = "AtmosphereAerialPerspectiveLUT";
        internal static readonly string CubemapName = "AtmosphereCubemap";
        internal static readonly string GGXPrefilterName = "AtmosphereGGXPrefilter";
        internal static readonly string SunBufferName = "AtmosphereSunBuffer";
        internal static readonly string SkySHName = "AtmosphereSkySH";
        internal static readonly string SHPartialName = "AtmosphereSHPartial";
        internal static readonly int CBV_AtmosphereParametersID = Shader.PropertyToID("CBV_AtmosphereParameters");
        internal static readonly int UAV_TransmittanceLUTID = Shader.PropertyToID("UAV_TransmittanceLUT");
        internal static readonly int UAV_MultiScatteringLUTID = Shader.PropertyToID("UAV_MultiScatteringLUT");
        internal static readonly int UAV_SkyViewLUTID = Shader.PropertyToID("UAV_SkyViewLUT");
        internal static readonly int UAV_AerialPerspectiveLUTID = Shader.PropertyToID("UAV_AerialPerspectiveLUT");
        internal static readonly int UAV_AerialTransmittanceID = Shader.PropertyToID("UAV_AerialTransmittance");
        internal static readonly int UAV_AtmosphereCubemapID = Shader.PropertyToID("UAV_AtmosphereCubemap");
        internal static readonly int UAV_SunBufferID = Shader.PropertyToID("UAV_SunBuffer");
        internal static readonly int UAV_SHPartialID = Shader.PropertyToID("UAV_SHPartial");
        internal static readonly int UAV_SHCoefficientsID = Shader.PropertyToID("UAV_SHCoefficients");
        internal static readonly int SRV_MultiScatteringLUTID = Shader.PropertyToID("SRV_MultiScatteringLUT");
        internal static readonly int SRV_AtmosphereCubemapID = Shader.PropertyToID("SRV_AtmosphereCubemap");

        internal static int GGXMipCount(int cubemapSize)
        {
            int mipCount = 1;
            int size = Mathf.Max(cubemapSize, 1);
            while (size > 1)
            {
                size >>= 1;
                mipCount++;
            }

            return mipCount;
        }
    }

    internal sealed class AtmosphericLUTPass
    {
        private readonly RGBuilder m_RGBuilder;
        private readonly InfinityRenderPipelineResources m_Resources;
        private readonly AtmosphereSharedCache m_AtmosphereSharedCache;

        internal AtmosphericLUTPass(RGBuilder graph, InfinityRenderPipelineResources resources, AtmosphereSharedCache atmosphereSharedCache)
        {
            m_RGBuilder = graph;
            m_Resources = resources;
            m_AtmosphereSharedCache = atmosphereSharedCache;
        }

        private struct AtmosphericLUTPassData
        {
            public AtmosphereParameter parameter;
            public RGConstantsHandle parametersHandle;
            public int generateShared;
            public int generateView;
            public int generateIBL;
            public int generateCustomSkyIBL;
            public int generatePreviewIBL;
            public int ggxMipCount;
            public Texture sourceCubemap;
            public Vector4 sourceHdrDecode;
            public ComputeShader atmosphericLUTShader;
            public ComputeKernel transmittanceKernel;
            public ComputeKernel multiScatteringKernel;
            public ComputeKernel skyViewKernel;
            public ComputeKernel aerialPerspectiveKernel;
            public ComputeKernel cubemapKernel;
            public ComputeKernel sunBufferKernel;
            public ComputeKernel shProjectKernel;
            public ComputeKernel shReduceKernel;
            public ComputeKernel previewStudioCubemapKernel;
            public ComputeKernel clearAtmosphereCubemapKernel;
            public ComputeKernel filterCubeToArrayKernel;
            public ComputeKernel filterArrayToArrayKernel;
            public RGTextureHandle transmittanceLUTHandle;
            public RGTextureHandle multiScatteringLUTHandle;
            public RGTextureHandle skyViewLUTHandle;
            public RGTextureHandle aerialPerspectiveLUTHandle;
            public RGTextureHandle aerialTransmittanceHandle;
            public RGTextureHandle atmosphereCubemapHandle;
            public RGTextureHandle ggxPrefilterHandle;
            public RGBufferHandle sunBufferHandle;
            public RGBufferHandle shCoefficientsHandle;
            public RGBufferHandle shPartialHandle;
        }

        private static TextureDescriptor CreateAtmosphereLUTDescriptor(int width, int height, string name)
            => TextureDescriptor.Create2D(name, width, height, EffectivePipelineConfiguration.SceneColorFormat, ETextureSizingDomain.Exact);

        private static TextureDescriptor CreateAtmosphereCubemapDescriptor(int size, string name, bool useMips)
        {
            TextureDescriptor descriptor = TextureDescriptor.Create2D(name, size, size, EffectivePipelineConfiguration.SceneColorFormat, ETextureSizingDomain.Exact);
            descriptor.dimension = TextureDimension.Tex2DArray;
            descriptor.slices = 6;
            descriptor.useMipMap = useMips;
            descriptor.filterMode = useMips ? FilterMode.Trilinear : FilterMode.Bilinear;
            return descriptor;
        }

        internal static AtmosphereConstants CreateAtmosphereConstants(AtmosphereParameter parameter, Vector4 sunDirection, Vector4 sunIlluminance)
        {
            return new AtmosphereConstants
            {
                rayleighScattering = parameter.RayleighScatteringPerMeter,
                ozoneAbsorption = parameter.OzoneAbsorptionPerMeter,
                groundAlbedo = (Vector4)parameter.groundAlbedo,
                sunDirection = sunDirection,
                sunIlluminance = sunIlluminance,
                planetRadius = parameter.planetRadius,
                atmosphereHeight = parameter.atmosphereHeight,
                rayleighHeight = parameter.rayleighHeight,
                mieScattering = parameter.MieScatteringPerMeter,
                mieAbsorption = parameter.MieAbsorptionPerMeter,
                mieHeight = parameter.mieHeight,
                mieAnisotropy = parameter.mieAnisotropy,
                ozoneLayerCenter = parameter.ozoneLayerCenter,
                ozoneLayerWidth = parameter.ozoneLayerWidth,
                brightness = parameter.brightness,
                multiScatterStrength = parameter.multiScatterStrength,
                drawGround = parameter.drawGround ? 1.0f : 0.0f,
                farDepth = GraphicsConventions.SampledFarDepth,
                aerialPerspectiveDistance = parameter.aerialPerspectiveDistance,
                sunAngle = parameter.sunAngle,
                cubemapSize = parameter.cubemapSize
            };
        }

        // One pooled observer per recorded pass in the current graph generation so multi-camera graphs never overwrite each other.
        private readonly List<AtmosphereProduction> m_AtmosphereProductions = new List<AtmosphereProduction>(4);
        private int m_AtmosphereProductionCount;
        private int m_LastGraphGeneration;

        private AtmosphereProduction AcquireAtmosphereProduction(AtmosphereSharedCache shared, AtmosphereViewCache view,
            bool generateShared, bool generateView, bool generateIBL, bool generateCustomSkyIBL, bool generatePreviewIBL)
        {
            int generation = m_RGBuilder.graphGeneration;
            if (generation != m_LastGraphGeneration)
            {
                m_LastGraphGeneration = generation;
                m_AtmosphereProductionCount = 0;
            }
            AtmosphereProduction observer;
            if (m_AtmosphereProductionCount == m_AtmosphereProductions.Count)
            {
                observer = new AtmosphereProduction();
                m_AtmosphereProductions.Add(observer);
            }
            else
            {
                observer = m_AtmosphereProductions[m_AtmosphereProductionCount];
            }
            m_AtmosphereProductionCount++;
            observer.shared = shared;
            observer.view = view;
            observer.generateShared = generateShared;
            observer.generateView = generateView;
            observer.generateIBL = generateIBL;
            observer.generateCustomSkyIBL = generateCustomSkyIBL;
            observer.generatePreviewIBL = generatePreviewIBL;
            return observer;
        }

        private sealed class AtmosphereProduction : IRGPassQueueObserver
        {
            public AtmosphereSharedCache shared;
            public AtmosphereViewCache view;
            public bool generateShared, generateView, generateIBL, generateCustomSkyIBL, generatePreviewIBL;
            public void OnQueueFailed() { }
            public void OnQueued()
            {
                if (generateShared)
                {
                    shared.MarkSharedProduced();
                }
                if (generateView)
                {
                    view.MarkProduced();
                }
                if (generateIBL)
                {
                    shared.MarkIBLProduced();
                }
                if (generateCustomSkyIBL)
                {
                    shared.MarkCustomSkyIBLProduced();
                }
                if (generatePreviewIBL)
                {
                    shared.MarkPreviewIBLProduced();
                }
            }
        }

        internal void ComputeAtmosphericLUT(in ViewContext context)
        {
            if (!context.policy.physicalAtmosphere)
            {
                ComputePreviewEnvironmentIBL(context);
                return;
            }

            AtmosphereParameter parameter = context.atmosphere;
            SkyLightState skyLight = context.skyLight;
            bool useCustomSkyIBL = skyLight.usesCubemapSource;

            LightContext.ResolveSun(context.lights, out Vector4 sunDirection, out Vector4 sunIlluminance);
            // The key quantizes the position the view LUT kernels read from ViewUniform.
            AtmosphereViewKey viewKey = AtmosphereViewKey.Create(parameter, (Vector3)sunDirection, (Vector3)sunIlluminance, context.cameraUniform.matrix_ViewToWorld.GetColumn(3),
                context.cameraUniform.matrix_WorldToView, context.cameraUniform.matrix_FlipYProj);
            AtmosphereIBLKey iblKey = useCustomSkyIBL ? default : AtmosphereIBLKey.Create(parameter, (Vector3)sunDirection, (Vector3)sunIlluminance);
            CustomSkyIBLKey customSkyKey = useCustomSkyIBL ? CustomSkyIBLKey.Create(parameter.cubemapSize, skyLight) : default;

            TextureDescriptor transmittanceDsc = CreateAtmosphereLUTDescriptor(parameter.transmittanceLUTWidth, parameter.transmittanceLUTHeight, AtmosphericLUTPassUtilityData.TransmittanceName);
            TextureDescriptor multiScatterDsc = CreateAtmosphereLUTDescriptor(parameter.multiScatteringLUTSize, parameter.multiScatteringLUTSize, AtmosphericLUTPassUtilityData.MultiScatteringName);
            TextureDescriptor skyViewDsc = CreateAtmosphereLUTDescriptor(parameter.skyViewLUTWidth, parameter.skyViewLUTHeight, AtmosphericLUTPassUtilityData.SkyViewName);
            TextureDescriptor aerialDsc = new TextureDescriptor(parameter.aerialPerspectiveSize, parameter.aerialPerspectiveSize, parameter.aerialPerspectiveSize);
            aerialDsc.name = AtmosphericLUTPassUtilityData.AerialPerspectiveName;
            aerialDsc.dimension = TextureDimension.Tex3D;
            aerialDsc.colorFormat = EffectivePipelineConfiguration.SceneColorFormat;
            aerialDsc.enableRandomWrite = true;
            aerialDsc.filterMode = FilterMode.Trilinear;
            aerialDsc.wrapMode = TextureWrapMode.Clamp;
            TextureDescriptor aerialTransmittanceDsc = aerialDsc;
            aerialTransmittanceDsc.name = "AtmosphereAerialTransmittance";
            aerialTransmittanceDsc.colorFormat = GraphicsFormat.R16_SFloat;
            TextureDescriptor cubemapDsc = CreateAtmosphereCubemapDescriptor(parameter.cubemapSize, AtmosphericLUTPassUtilityData.CubemapName, false);
            TextureDescriptor prefilterDsc = CreateAtmosphereCubemapDescriptor(parameter.cubemapSize, AtmosphericLUTPassUtilityData.GGXPrefilterName, true);
            BufferDescriptor sunDsc = new BufferDescriptor(1, sizeof(float) * 4, GraphicsBuffer.Target.Structured);
            sunDsc.name = AtmosphericLUTPassUtilityData.SunBufferName;
            BufferDescriptor shDsc = new BufferDescriptor(9, sizeof(float) * 4, GraphicsBuffer.Target.Structured);
            shDsc.name = AtmosphericLUTPassUtilityData.SkySHName;

            AtmosphereCameraState atmosphereState = context.state.GetAtmosphereState();
            m_AtmosphereSharedCache.ResolveShared(parameter, transmittanceDsc, multiScatterDsc, out TextureHandle transmittanceHandle, out TextureHandle multiScatterHandle, out bool sharedHit);
            atmosphereState.atmosphereViewCache.Resolve(viewKey, skyViewDsc, aerialDsc, aerialTransmittanceDsc, sunDsc, out TextureHandle skyViewHandle, out TextureHandle aerialHandle, out TextureHandle aerialTransmittanceHandle, out BufferHandle sunHandle, out bool viewHit);
            TextureHandle cubemapHandle;
            TextureHandle prefilterHandle;
            BufferHandle shHandle;
            bool iblHit;
            bool customIblHit;
            if (useCustomSkyIBL)
            {
                m_AtmosphereSharedCache.ResolveCustomSkyIBL(customSkyKey, cubemapDsc, prefilterDsc, shDsc, out cubemapHandle, out prefilterHandle, out shHandle, out customIblHit);
                iblHit = true;
            }
            else
            {
                m_AtmosphereSharedCache.ResolveIBL(iblKey, cubemapDsc, prefilterDsc, shDsc, out cubemapHandle, out prefilterHandle, out shHandle, out iblHit);
                customIblHit = true;
            }

            RGTextureHandle transmittanceLUTHandle = m_RGBuilder.ImportTexture(transmittanceHandle);
            RGTextureHandle multiScatteringLUTHandle = m_RGBuilder.ImportTexture(multiScatterHandle);
            RGTextureHandle skyViewLUTHandle = m_RGBuilder.ImportTexture(skyViewHandle);
            RGTextureHandle aerialPerspectiveLUTHandle = m_RGBuilder.ImportTexture(aerialHandle);
            RGTextureHandle aerialTransmittanceLUTHandle = m_RGBuilder.ImportTexture(aerialTransmittanceHandle);
            RGTextureHandle atmosphereCubemapHandle = m_RGBuilder.ImportTexture(cubemapHandle);
            RGTextureHandle ggxPrefilterHandle = m_RGBuilder.ImportTexture(prefilterHandle);
            RGBufferHandle sunBufferHandle = m_RGBuilder.ImportBuffer(sunHandle);
            RGBufferHandle shCoefficientsHandle = m_RGBuilder.ImportBuffer(shHandle);

            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.AtmosphereTransmittanceLUT, transmittanceLUTHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.AtmosphereMultiScatteringLUT, multiScatteringLUTHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.AtmosphereSkyViewLUT, skyViewLUTHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.AtmosphereAerialPerspectiveLUT, aerialPerspectiveLUTHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.AtmosphereAerialTransmittance, aerialTransmittanceLUTHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.AtmosphereCubemap, atmosphereCubemapHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.AtmosphereGGXPrefilter, ggxPrefilterHandle);
            m_RGBuilder.scoper.RegisterBuffer(InfinityShaderIDs.AtmosphereSunBuffer, sunBufferHandle);
            m_RGBuilder.scoper.RegisterBuffer(InfinityShaderIDs.AtmosphereSkySH, shCoefficientsHandle);

            int ggxMipCount = AtmosphericLUTPassUtilityData.GGXMipCount(parameter.cubemapSize);

            bool generateShared = !sharedHit;
            bool generateView = !viewHit;
            bool generateIBL = !useCustomSkyIBL && !iblHit;
            bool generateCustomSkyIBL = useCustomSkyIBL && !customIblHit;
            if (!generateShared && !generateView && !generateIBL && !generateCustomSkyIBL)
            {
                return;
            }

            int groupsX = m_Resources.kernels.atmosphereCubemap.GroupsX(parameter.cubemapSize);
            int shPartialCount = groupsX * groupsX * 6;
            RGBufferHandle shPartialHandle = default;
            if (generateIBL || generateCustomSkyIBL)
            {
                BufferDescriptor partialDsc = new BufferDescriptor(Mathf.Max(1, shPartialCount * 9), sizeof(float) * 4, GraphicsBuffer.Target.Structured);
                partialDsc.name = AtmosphericLUTPassUtilityData.SHPartialName;
                shPartialHandle = m_RGBuilder.CreateBuffer(partialDsc);
            }

            {
                RGComputePassHandle<AtmosphericLUTPassData> passHandle = m_RGBuilder.AddComputePass<AtmosphericLUTPassData>(PipelineProfiles.Get(CustomSamplerId.ComputeAtmosphericLUT));
                passHandle.SetQueueObserver(AcquireAtmosphereProduction(
                    m_AtmosphereSharedCache, atmosphereState.atmosphereViewCache,
                    generateShared, generateView, generateIBL, generateCustomSkyIBL, generatePreviewIBL: false));
                ref AtmosphericLUTPassData passData = ref passHandle.GetPassData();
                passData.parameter = parameter;
                AtmosphereConstants constants = CreateAtmosphereConstants(parameter, sunDirection, sunIlluminance);
                constants.shPartialCount = shPartialCount;
                passData.parametersHandle = passHandle.WriteConstants(constants);
                passData.generateShared = generateShared ? 1 : 0;
                passData.generateView = generateView ? 1 : 0;
                passData.generateIBL = generateIBL ? 1 : 0;
                passData.generateCustomSkyIBL = generateCustomSkyIBL ? 1 : 0;
                passData.generatePreviewIBL = 0;
                passData.ggxMipCount = ggxMipCount;
                passData.sourceCubemap = useCustomSkyIBL ? skyLight.cubemap : null;
                passData.sourceHdrDecode = CubeFilterUtilityData.LinearHDRDecode;
                passData.atmosphericLUTShader = m_Resources.shaders.atmosphericLUTShader;
                passData.transmittanceKernel = m_Resources.kernels.transmittanceLUT;
                passData.multiScatteringKernel = m_Resources.kernels.multiScatteringLUT;
                passData.skyViewKernel = m_Resources.kernels.skyViewLUT;
                passData.aerialPerspectiveKernel = m_Resources.kernels.aerialPerspectiveLUT;
                passData.cubemapKernel = m_Resources.kernels.atmosphereCubemap;
                passData.sunBufferKernel = m_Resources.kernels.sunBuffer;
                passData.shProjectKernel = m_Resources.kernels.atmosphereSHProject;
                passData.shReduceKernel = m_Resources.kernels.atmosphereSHReduce;
                passData.clearAtmosphereCubemapKernel = m_Resources.kernels.clearAtmosphereCubemap;
                passData.filterCubeToArrayKernel = m_Resources.kernels.filterCubeToArray;
                passData.filterArrayToArrayKernel = m_Resources.kernels.filterArrayToArray;

                if (generateShared)
                {
                    passData.transmittanceLUTHandle = passHandle.WriteTexture(transmittanceLUTHandle);
                    passData.multiScatteringLUTHandle = passHandle.WriteTexture(multiScatteringLUTHandle);
                }
                else if (generateView || generateIBL)
                {
                    passData.transmittanceLUTHandle = passHandle.ReadTexture(transmittanceLUTHandle);
                    passData.multiScatteringLUTHandle = passHandle.ReadTexture(multiScatteringLUTHandle);
                }

                if (generateView)
                {
                    passData.skyViewLUTHandle = passHandle.WriteTexture(skyViewLUTHandle);
                    passData.aerialPerspectiveLUTHandle = passHandle.WriteTexture(aerialPerspectiveLUTHandle);
                    passData.aerialTransmittanceHandle = passHandle.WriteTexture(aerialTransmittanceLUTHandle);
                    passData.sunBufferHandle = passHandle.WriteBuffer(sunBufferHandle);
                }

                if (generateIBL || generateCustomSkyIBL)
                {
                    passData.atmosphereCubemapHandle = passHandle.WriteTexture(atmosphereCubemapHandle);
                    passData.ggxPrefilterHandle = passHandle.WriteTexture(ggxPrefilterHandle);
                    passData.shCoefficientsHandle = passHandle.WriteBuffer(shCoefficientsHandle);
                    passData.shPartialHandle = passHandle.WriteBuffer(shPartialHandle);
                }

                passHandle.EnablePassCulling(false);
                passHandle.EnableAsyncCompute(true);
                passHandle.SetExecuteFunc((in AtmosphericLUTPassData passData, in RGComputeEncoder cmdEncoder) =>
                {
                    ComputeShader shader = passData.atmosphericLUTShader;
                    cmdEncoder.SetComputeConstantBufferParam(shader, AtmosphericLUTPassUtilityData.CBV_AtmosphereParametersID, passData.parametersHandle);

                    if (passData.generateShared != 0)
                    {
                        using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoTransmittanceSampler))
                        {
                            cmdEncoder.SetComputeTextureParam(shader, passData.transmittanceKernel.index, AtmosphericLUTPassUtilityData.UAV_TransmittanceLUTID, passData.transmittanceLUTHandle);
                            cmdEncoder.DispatchCompute(shader, passData.transmittanceKernel.index, passData.transmittanceKernel.GroupsX(passData.parameter.transmittanceLUTWidth), passData.transmittanceKernel.GroupsY(passData.parameter.transmittanceLUTHeight), 1);
                        }

                        using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoMultiScatterSampler))
                        {
                            cmdEncoder.SetComputeTextureParam(shader, passData.multiScatteringKernel.index, PassShaderIDs.SRV_TransmittanceLUT, passData.transmittanceLUTHandle);
                            cmdEncoder.SetComputeTextureParam(shader, passData.multiScatteringKernel.index, AtmosphericLUTPassUtilityData.UAV_MultiScatteringLUTID, passData.multiScatteringLUTHandle);
                            cmdEncoder.DispatchCompute(shader, passData.multiScatteringKernel.index, passData.multiScatteringKernel.GroupsX(passData.parameter.multiScatteringLUTSize), passData.multiScatteringKernel.GroupsY(passData.parameter.multiScatteringLUTSize), 1);
                        }
                    }

                    if (passData.generateView != 0)
                    {
                        using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoSkyViewSampler))
                        {
                            cmdEncoder.SetComputeTextureParam(shader, passData.skyViewKernel.index, PassShaderIDs.SRV_TransmittanceLUT, passData.transmittanceLUTHandle);
                            cmdEncoder.SetComputeTextureParam(shader, passData.skyViewKernel.index, AtmosphericLUTPassUtilityData.SRV_MultiScatteringLUTID, passData.multiScatteringLUTHandle);
                            cmdEncoder.SetComputeTextureParam(shader, passData.skyViewKernel.index, AtmosphericLUTPassUtilityData.UAV_SkyViewLUTID, passData.skyViewLUTHandle);
                            cmdEncoder.DispatchCompute(shader, passData.skyViewKernel.index, passData.skyViewKernel.GroupsX(passData.parameter.skyViewLUTWidth), passData.skyViewKernel.GroupsY(passData.parameter.skyViewLUTHeight), 1);
                        }

                        using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoAerialSampler))
                        {
                            cmdEncoder.SetComputeTextureParam(shader, passData.aerialPerspectiveKernel.index, PassShaderIDs.SRV_TransmittanceLUT, passData.transmittanceLUTHandle);
                            cmdEncoder.SetComputeTextureParam(shader, passData.aerialPerspectiveKernel.index, AtmosphericLUTPassUtilityData.SRV_MultiScatteringLUTID, passData.multiScatteringLUTHandle);
                            cmdEncoder.SetComputeTextureParam(shader, passData.aerialPerspectiveKernel.index, AtmosphericLUTPassUtilityData.UAV_AerialPerspectiveLUTID, passData.aerialPerspectiveLUTHandle);
                            cmdEncoder.SetComputeTextureParam(shader, passData.aerialPerspectiveKernel.index, AtmosphericLUTPassUtilityData.UAV_AerialTransmittanceID, passData.aerialTransmittanceHandle);
                            cmdEncoder.DispatchCompute(shader, passData.aerialPerspectiveKernel.index, passData.aerialPerspectiveKernel.GroupsX(passData.parameter.aerialPerspectiveSize), passData.aerialPerspectiveKernel.GroupsY(passData.parameter.aerialPerspectiveSize), passData.aerialPerspectiveKernel.GroupsZ(passData.parameter.aerialPerspectiveSize));
                        }

                        using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoSunSampler))
                        {
                            cmdEncoder.SetComputeTextureParam(shader, passData.sunBufferKernel.index, PassShaderIDs.SRV_TransmittanceLUT, passData.transmittanceLUTHandle);
                            cmdEncoder.SetComputeBufferParam(shader, passData.sunBufferKernel.index, AtmosphericLUTPassUtilityData.UAV_SunBufferID, passData.sunBufferHandle);
                            cmdEncoder.DispatchCompute(shader, passData.sunBufferKernel.index, 1, 1, 1);
                        }
                    }

                    if (passData.generateIBL != 0 || passData.generateCustomSkyIBL != 0 || passData.generatePreviewIBL != 0)
                    {
                        int cubemapGroups = passData.cubemapKernel.GroupsX(passData.parameter.cubemapSize);
                        if (passData.generatePreviewIBL != 0 || passData.generateCustomSkyIBL != 0)
                        {
                            using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoCubemapSampler))
                            {
                                if (passData.sourceCubemap != null)
                                {
                                    CubeFilterUtilityData.FilterCubeToArray(cmdEncoder, passData.filterCubeToArrayKernel, passData.sourceCubemap, 1.0f,
                                        passData.sourceHdrDecode, passData.atmosphereCubemapHandle, passData.parameter.cubemapSize, 0, 0.0f, 0, 1);
                                }
                                else if (passData.generatePreviewIBL != 0)
                                {
                                    cmdEncoder.SetComputeTextureParam(shader, passData.previewStudioCubemapKernel.index, AtmosphericLUTPassUtilityData.UAV_AtmosphereCubemapID, passData.atmosphereCubemapHandle);
                                    cmdEncoder.DispatchCompute(shader, passData.previewStudioCubemapKernel.index, cubemapGroups, cubemapGroups, 6);
                                }
                                else
                                {
                                    cmdEncoder.SetComputeTextureParam(shader, passData.clearAtmosphereCubemapKernel.index, AtmosphericLUTPassUtilityData.UAV_AtmosphereCubemapID, passData.atmosphereCubemapHandle);
                                    cmdEncoder.DispatchCompute(shader, passData.clearAtmosphereCubemapKernel.index, cubemapGroups, cubemapGroups, 6);
                                }
                            }
                        }
                        else
                        {
                            using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoCubemapSampler))
                            {
                                cmdEncoder.SetComputeTextureParam(shader, passData.cubemapKernel.index, PassShaderIDs.SRV_TransmittanceLUT, passData.transmittanceLUTHandle);
                                cmdEncoder.SetComputeTextureParam(shader, passData.cubemapKernel.index, AtmosphericLUTPassUtilityData.SRV_MultiScatteringLUTID, passData.multiScatteringLUTHandle);
                                cmdEncoder.SetComputeTextureParam(shader, passData.cubemapKernel.index, AtmosphericLUTPassUtilityData.UAV_AtmosphereCubemapID, passData.atmosphereCubemapHandle);
                                cmdEncoder.DispatchCompute(shader, passData.cubemapKernel.index, cubemapGroups, cubemapGroups, 6);
                            }
                        }

                        using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoSHProjectSampler))
                        {
                            cmdEncoder.SetComputeTextureParam(shader, passData.shProjectKernel.index, AtmosphericLUTPassUtilityData.SRV_AtmosphereCubemapID, passData.atmosphereCubemapHandle);
                            cmdEncoder.SetComputeBufferParam(shader, passData.shProjectKernel.index, AtmosphericLUTPassUtilityData.UAV_SHPartialID, passData.shPartialHandle);
                            cmdEncoder.DispatchCompute(shader, passData.shProjectKernel.index, cubemapGroups, cubemapGroups, 6);
                        }

                        using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoSHReduceSampler))
                        {
                            cmdEncoder.SetComputeBufferParam(shader, passData.shReduceKernel.index, AtmosphericLUTPassUtilityData.UAV_SHPartialID, passData.shPartialHandle);
                            cmdEncoder.SetComputeBufferParam(shader, passData.shReduceKernel.index, AtmosphericLUTPassUtilityData.UAV_SHCoefficientsID, passData.shCoefficientsHandle);
                            cmdEncoder.DispatchCompute(shader, passData.shReduceKernel.index, 1, 1, 1);
                        }

                        for (int mip = 0; mip < passData.ggxMipCount; ++mip)
                        {
                            ProfilingSampler ggxMarker = AtmosphericLUTPassUtilityData.GgxMipSampler(mip);
                            using (cmdEncoder.Profile(ggxMarker))
                            {
                                float roughness = passData.ggxMipCount > 1 ? mip / (float)(passData.ggxMipCount - 1) : 0.0f;
                                CubeFilterUtilityData.FilterArrayToArray(cmdEncoder, passData.filterArrayToArrayKernel, passData.atmosphereCubemapHandle, passData.ggxPrefilterHandle,
                                    passData.parameter.cubemapSize, mip, roughness, 0, 32);
                            }
                        }
                    }
                });
            }
        }

        private void ComputePreviewEnvironmentIBL(in ViewContext context)
        {
            AtmosphereParameter parameter = context.atmosphere;
            PreviewEnvironmentSource previewSource = context.previewEnvironment;
            PreviewIBLKey previewKey = PreviewIBLKey.Create(parameter.cubemapSize, previewSource);

            TextureDescriptor cubemapDsc = CreateAtmosphereCubemapDescriptor(parameter.cubemapSize, AtmosphericLUTPassUtilityData.CubemapName, false);
            TextureDescriptor prefilterDsc = CreateAtmosphereCubemapDescriptor(parameter.cubemapSize, AtmosphericLUTPassUtilityData.GGXPrefilterName, true);
            BufferDescriptor shDsc = new BufferDescriptor(9, sizeof(float) * 4, GraphicsBuffer.Target.Structured)
            {
                name = AtmosphericLUTPassUtilityData.SkySHName
            };

            m_AtmosphereSharedCache.ResolvePreviewIBL(previewKey, cubemapDsc, prefilterDsc, shDsc,
                out TextureHandle cubemapHandle, out TextureHandle prefilterHandle, out BufferHandle shHandle, out bool previewHit);

            RGTextureHandle atmosphereCubemapHandle = m_RGBuilder.ImportTexture(cubemapHandle);
            RGTextureHandle ggxPrefilterHandle = m_RGBuilder.ImportTexture(prefilterHandle);
            RGBufferHandle shCoefficientsHandle = m_RGBuilder.ImportBuffer(shHandle);

            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.AtmosphereCubemap, atmosphereCubemapHandle);
            m_RGBuilder.scoper.RegisterTexture(InfinityShaderIDs.AtmosphereGGXPrefilter, ggxPrefilterHandle);
            m_RGBuilder.scoper.RegisterBuffer(InfinityShaderIDs.AtmosphereSkySH, shCoefficientsHandle);

            if (previewHit)
            {
                return;
            }

            int ggxMipCount = AtmosphericLUTPassUtilityData.GGXMipCount(parameter.cubemapSize);
            int groupsX = m_Resources.kernels.atmosphereCubemap.GroupsX(parameter.cubemapSize);
            int shPartialCount = groupsX * groupsX * 6;
            BufferDescriptor partialDsc = new BufferDescriptor(Mathf.Max(1, shPartialCount * 9), sizeof(float) * 4, GraphicsBuffer.Target.Structured)
            {
                name = AtmosphericLUTPassUtilityData.SHPartialName
            };
            RGBufferHandle shPartialHandle = m_RGBuilder.CreateBuffer(partialDsc);

            RGComputePassHandle<AtmosphericLUTPassData> passHandle = m_RGBuilder.AddComputePass<AtmosphericLUTPassData>(PipelineProfiles.Get(CustomSamplerId.ComputeAtmosphericLUT));
            passHandle.SetQueueObserver(AcquireAtmosphereProduction(
                m_AtmosphereSharedCache, null,
                generateShared: false, generateView: false, generateIBL: false, generateCustomSkyIBL: false, generatePreviewIBL: true));

            ref AtmosphericLUTPassData passData = ref passHandle.GetPassData();
            passData.parameter = parameter;
            AtmosphereConstants constants = CreateAtmosphereConstants(parameter, Vector4.zero, Vector4.zero);
            constants.shPartialCount = shPartialCount;
            passData.parametersHandle = passHandle.WriteConstants(constants);
            passData.generateShared = 0;
            passData.generateView = 0;
            passData.generateIBL = 0;
            passData.generateCustomSkyIBL = 0;
            passData.generatePreviewIBL = 1;
            passData.ggxMipCount = ggxMipCount;
            passData.sourceCubemap = previewSource.cubemap;
            passData.sourceHdrDecode = previewSource.hdrDecodeValues;
            passData.atmosphericLUTShader = m_Resources.shaders.atmosphericLUTShader;
            passData.cubemapKernel = m_Resources.kernels.atmosphereCubemap;
            passData.shProjectKernel = m_Resources.kernels.atmosphereSHProject;
            passData.shReduceKernel = m_Resources.kernels.atmosphereSHReduce;
            passData.previewStudioCubemapKernel = m_Resources.kernels.previewStudioCubemap;
            passData.filterCubeToArrayKernel = m_Resources.kernels.filterCubeToArray;
            passData.filterArrayToArrayKernel = m_Resources.kernels.filterArrayToArray;
            passData.atmosphereCubemapHandle = passHandle.WriteTexture(atmosphereCubemapHandle);
            passData.ggxPrefilterHandle = passHandle.WriteTexture(ggxPrefilterHandle);
            passData.shCoefficientsHandle = passHandle.WriteBuffer(shCoefficientsHandle);
            passData.shPartialHandle = passHandle.WriteBuffer(shPartialHandle);

            passHandle.EnablePassCulling(false);
            passHandle.EnableAsyncCompute(true);
            passHandle.SetExecuteFunc((in AtmosphericLUTPassData passData, in RGComputeEncoder cmdEncoder) =>
            {
                ComputeShader shader = passData.atmosphericLUTShader;
                cmdEncoder.SetComputeConstantBufferParam(shader, AtmosphericLUTPassUtilityData.CBV_AtmosphereParametersID, passData.parametersHandle);
                int cubemapGroups = passData.cubemapKernel.GroupsX(passData.parameter.cubemapSize);

                if (passData.sourceCubemap != null)
                {
                    using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoCubemapSampler))
                    {
                        CubeFilterUtilityData.FilterCubeToArray(cmdEncoder, passData.filterCubeToArrayKernel, passData.sourceCubemap, 1.0f,
                            passData.sourceHdrDecode, passData.atmosphereCubemapHandle, passData.parameter.cubemapSize, 0, 0.0f, 0, 1);
                    }
                }
                else
                {
                    using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoCubemapSampler))
                    {
                        cmdEncoder.SetComputeTextureParam(shader, passData.previewStudioCubemapKernel.index, AtmosphericLUTPassUtilityData.UAV_AtmosphereCubemapID, passData.atmosphereCubemapHandle);
                        cmdEncoder.DispatchCompute(shader, passData.previewStudioCubemapKernel.index, cubemapGroups, cubemapGroups, 6);
                    }
                }

                using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoSHProjectSampler))
                {
                    cmdEncoder.SetComputeTextureParam(shader, passData.shProjectKernel.index, AtmosphericLUTPassUtilityData.SRV_AtmosphereCubemapID, passData.atmosphereCubemapHandle);
                    cmdEncoder.SetComputeBufferParam(shader, passData.shProjectKernel.index, AtmosphericLUTPassUtilityData.UAV_SHPartialID, passData.shPartialHandle);
                    cmdEncoder.DispatchCompute(shader, passData.shProjectKernel.index, cubemapGroups, cubemapGroups, 6);
                }

                using (cmdEncoder.Profile(AtmosphericLUTPassUtilityData.AtmoSHReduceSampler))
                {
                    cmdEncoder.SetComputeBufferParam(shader, passData.shReduceKernel.index, AtmosphericLUTPassUtilityData.UAV_SHPartialID, passData.shPartialHandle);
                    cmdEncoder.SetComputeBufferParam(shader, passData.shReduceKernel.index, AtmosphericLUTPassUtilityData.UAV_SHCoefficientsID, passData.shCoefficientsHandle);
                    cmdEncoder.DispatchCompute(shader, passData.shReduceKernel.index, 1, 1, 1);
                }

                for (int mip = 0; mip < passData.ggxMipCount; ++mip)
                {
                    ProfilingSampler ggxMarker = AtmosphericLUTPassUtilityData.GgxMipSampler(mip);
                    using (cmdEncoder.Profile(ggxMarker))
                    {
                        float roughness = passData.ggxMipCount > 1 ? mip / (float)(passData.ggxMipCount - 1) : 0.0f;
                        CubeFilterUtilityData.FilterArrayToArray(cmdEncoder, passData.filterArrayToArrayKernel, passData.atmosphereCubemapHandle, passData.ggxPrefilterHandle,
                            passData.parameter.cubemapSize, mip, roughness, 0, 32);
                    }
                }
            });
        }
    }
}
