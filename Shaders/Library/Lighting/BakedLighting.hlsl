// Baked lighting

#ifndef INFINITY_BAKED_LIGHTING_INCLUDED
#define INFINITY_BAKED_LIGHTING_INCLUDED

#include "../ShaderVariables.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"

TEXTURE2D(unity_Lightmap); SAMPLER(samplerunity_Lightmap);
TEXTURE2D(unity_LightmapInd);
TEXTURE2D(unity_ShadowMask); SAMPLER(samplerunity_ShadowMask);
// Light Probe Proxy Volume of the renderer (PerObjectData.LightProbeProxyVolume; unity_ProbeVolumeParams.x == 1).
TEXTURE3D_FLOAT(unity_ProbeVolumeSH); SAMPLER(samplerunity_ProbeVolumeSH);
// The scene has light probes, so a renderer's interpolated SH is meaningful.
int _InfinityHasProbes;
// Adaptive Probe Volumes hold data for this camera (ProbeVolumeIntegration.SetupCamera).
int _EnableProbeVolumes;

#if defined(PROBE_VOLUMES_L1) || defined(PROBE_VOLUMES_L2)
#define INFINITY_BAKED_PROBE_VOLUMES
#include "Packages/com.unity.render-pipelines.core/Runtime/Lighting/ProbeVolume/ProbeVolume.hlsl"
#endif
// The pipeline's own light field (ELightProbeSystem.GlobalIllumination); the asset selects it or Adaptive Probe Volumes,
// never both, so it takes the probe volumes' place in the order.
#if defined(GLOBAL_ILLUMINATION_L1)
#define INFINITY_BAKED_GLOBAL_ILLUMINATION
#include "../GlobalIllumination/GlobalIlluminationSampling.hlsl"
#endif

// A surface's baked indirect source in priority order: lightmap, Adaptive Probe Volumes or the Global Illumination field,
// Light Probe Proxy Volume, light probe SH. A procedurally instanced draw (the mesh pipeline) has no per-renderer lightmap,
// proxy volume or probe SH, so it reads the light field only. With no source the sky lights the surface
// (EnvironmentQuery). A position outside the field's shading pages goes on in this order.
#define BAKED_SOURCE_NONE 0
#define BAKED_SOURCE_LIGHTMAP 1
#define BAKED_SOURCE_PROBE_VOLUMES 2
#define BAKED_SOURCE_PROXY_VOLUME 3
#define BAKED_SOURCE_LIGHT_PROBES 4
#define BAKED_SOURCE_GLOBAL_ILLUMINATION 5

// Fetched once per pixel; EvaluateBakedIrradiance evaluates it for any normal, so a shading model asks for its back face
// or a second lobe without fetching again.
struct BakedLighting
{
    uint source;
    float3 positionWS;
    // Lightmap: decoded illuminance and, with directional lightmaps, the dominant-direction texel.
    float3 illuminance;
    float4 direction;
#if defined(INFINITY_BAKED_PROBE_VOLUMES)
    APVSample probeVolume;
#endif
#if defined(INFINITY_BAKED_GLOBAL_ILLUMINATION)
    GlobalIlluminationSample globalIllumination;
#endif
    // Shadowmask of a lightmapped renderer, else the probe occlusion of the mixed lights.
    float4 shadowmask;
};

float3 SampleLightProbeSH(float3 normalWS)
{
    real4 coefficients[7];
    coefficients[0] = unity_SHAr;
    coefficients[1] = unity_SHAg;
    coefficients[2] = unity_SHAb;
    coefficients[3] = unity_SHBr;
    coefficients[4] = unity_SHBg;
    coefficients[5] = unity_SHBb;
    coefficients[6] = unity_SHC;
    return max(0, SampleSH9(coefficients, normalWS));
}

// lightmapUV already carries the renderer's lightmap scale and offset. The probe volume lookup is biased along normalWS.
BakedLighting FetchBakedLighting(float2 lightmapUV, float3 positionWS, float3 normalWS, float3 viewDir, float2 positionSS, uint renderingLayer)
{
    BakedLighting baked = (BakedLighting)0;
    baked.source = BAKED_SOURCE_NONE;
    baked.positionWS = positionWS;
    baked.shadowmask = 1;
#if defined(LIGHTMAP_ON) && !defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
    baked.source = BAKED_SOURCE_LIGHTMAP;
    baked.illuminance = SampleSingleLightmap(TEXTURE2D_ARGS(unity_Lightmap, samplerunity_Lightmap), lightmapUV, float4(1, 1, 0, 0), true);
#if defined(DIRLIGHTMAP_COMBINED)
    baked.direction = SAMPLE_TEXTURE2D(unity_LightmapInd, samplerunity_Lightmap, lightmapUV);
#endif
#if defined(SHADOWS_SHADOWMASK)
    baked.shadowmask = SAMPLE_TEXTURE2D(unity_ShadowMask, samplerunity_ShadowMask, lightmapUV);
#endif
#else
#if defined(INFINITY_BAKED_PROBE_VOLUMES)
    if (_EnableProbeVolumes != 0)
    {
        baked.source = BAKED_SOURCE_PROBE_VOLUMES;
        baked.probeVolume = SampleAPV(AddNoiseToSamplingPosition(positionWS, positionSS, viewDir), normalWS, renderingLayer, viewDir);
#if defined(USE_APV_PROBE_OCCLUSION)
        baked.shadowmask = baked.probeVolume.probeOcclusion;
#endif
        return baked;
    }
#endif
#if defined(INFINITY_BAKED_GLOBAL_ILLUMINATION)
    if (SampleGlobalIllumination(positionWS, normalWS, viewDir, baked.globalIllumination))
    {
        baked.source = BAKED_SOURCE_GLOBAL_ILLUMINATION;
    }
    else
    {
#endif
#if !defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
    if (unity_ProbeVolumeParams.x == 1.0)
    {
        baked.source = BAKED_SOURCE_PROXY_VOLUME;
        baked.shadowmask = SampleProbeOcclusion(TEXTURE3D_ARGS(unity_ProbeVolumeSH, samplerunity_ProbeVolumeSH), positionWS,
            unity_ProbeVolumeWorldToObject, unity_ProbeVolumeParams.y, unity_ProbeVolumeParams.z, unity_ProbeVolumeMin.xyz, unity_ProbeVolumeSizeInv.xyz);
    }
    else if (_InfinityHasProbes != 0)
    {
        baked.source = BAKED_SOURCE_LIGHT_PROBES;
        baked.shadowmask = unity_ProbesOcclusion;
    }
#endif
#if defined(INFINITY_BAKED_GLOBAL_ILLUMINATION)
    }
#endif
#endif
    return baked;
}

bool HasBakedLighting(BakedLighting baked)
{
    return baked.source != BAKED_SOURCE_NONE;
}

// Scene-linear indirect diffuse of the baked source for a normal, in the convention diffuse color multiplies.
float3 EvaluateBakedIrradiance(BakedLighting baked, float3 normalWS)
{
    float3 irradiance = 0;
    if (baked.source == BAKED_SOURCE_LIGHTMAP)
    {
#if defined(DIRLIGHTMAP_COMBINED)
        // Enlighten's dominant direction is not unit length on purpose: half Lambert over its directionality rebalances it.
        irradiance = baked.illuminance * (dot(normalWS, baked.direction.xyz - 0.5) + 0.5) / max(1e-4, baked.direction.w);
#else
        irradiance = baked.illuminance;
#endif
    }
#if defined(INFINITY_BAKED_PROBE_VOLUMES)
    else if (baked.source == BAKED_SOURCE_PROBE_VOLUMES)
    {
        EvaluateAdaptiveProbeVolume(baked.probeVolume, normalWS, irradiance);
    }
#endif
#if defined(INFINITY_BAKED_GLOBAL_ILLUMINATION)
    else if (baked.source == BAKED_SOURCE_GLOBAL_ILLUMINATION)
    {
        irradiance = EvaluateGlobalIllumination(baked.globalIllumination, normalWS);
    }
#endif
#if !defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
    else if (baked.source == BAKED_SOURCE_PROXY_VOLUME)
    {
        irradiance = max(0, SampleProbeVolumeSH4(TEXTURE3D_ARGS(unity_ProbeVolumeSH, samplerunity_ProbeVolumeSH), baked.positionWS, normalWS,
            unity_ProbeVolumeWorldToObject, unity_ProbeVolumeParams.y, unity_ProbeVolumeParams.z, unity_ProbeVolumeMin.xyz, unity_ProbeVolumeSizeInv.xyz));
    }
    else if (baked.source == BAKED_SOURCE_LIGHT_PROBES)
    {
        irradiance = SampleLightProbeSH(normalWS);
    }
#endif
    return irradiance;
}

#endif
