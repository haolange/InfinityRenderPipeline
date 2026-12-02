#include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
#ifndef _SpatialFilter_
#define _SpatialFilter_

#define BLUR_RADIUS 8

#include "Common.hlsl"

void AccumulateSpatialSample(float2 sampleUV, float radius, float sceneDepth, float3 centerNormal,
    inout float totalOcclusion, inout float totalWeight)
{
    float rawDepth = InfinitySampleLevel(SRV_DepthTexture, Global_bilinear_clamp_sampler, sampleUV, 0).r;
    if (ScreenSpaceIsFarDepth(rawDepth) || !isfinite(rawDepth))
    {
        return;
    }

    float3 sampleNormal = DecodeAONormalSample(InfinitySampleLevel(SRV_NormalTexture, Global_point_clamp_sampler, sampleUV, 0));
    float sampleNormalLenSq = dot(sampleNormal, sampleNormal);
    if (!all(isfinite(sampleNormal)) || sampleNormalLenSq <= 1e-8)
    {
        return;
    }
    sampleNormal *= rsqrt(sampleNormalLenSq);

    float sampleDepth = ScreenSpaceLinearEyeDepth(rawDepth);
    float blurSigma = (float)BLUR_RADIUS * 0.5;
    float blurFalloff = 1.0 / (2.0 * blurSigma * blurSigma);
    float edgeStop = (sceneDepth - sampleDepth) * Sharpness / max(0.01 * sceneDepth, 0.001);
    float normalWeight = pow4(saturate(dot(centerNormal, sampleNormal)));
    float weight = exp2(-radius * radius * blurFalloff - edgeStop * edgeStop) * normalWeight;

    float occlusion = InfinitySampleLevel(SRV_OcclusionTexture, Global_bilinear_clamp_sampler, sampleUV, 0).r;
    totalWeight += weight;
    totalOcclusion += weight * occlusion;
}

void ProcessSpatialDirection(float2 screenUV, float2 deltaUV, float sceneDepth, float3 centerNormal,
    inout float totalOcclusion, inout float totalWeight)
{
    float radius = 1.0;

    [unroll]
    for (; radius <= BLUR_RADIUS / 2; radius += 1.0)
    {
        AccumulateSpatialSample(screenUV + radius * deltaUV, radius, sceneDepth, centerNormal, totalOcclusion, totalWeight);
    }

    [unroll]
    for (; radius <= BLUR_RADIUS; radius += 2.0)
    {
        AccumulateSpatialSample(screenUV + (radius + 0.5) * deltaUV, radius, sceneDepth, centerNormal, totalOcclusion, totalWeight);
    }
}

float BilateralBlurOcclusion(uint2 pixel, float2 screenUV, float2 deltaUV)
{
    float outOcclusion = 1.0;

    float rawCenterDepth = SRV_DepthTexture.Load(int3(pixel, 0)).r;
    float3 centerNormal = DecodeAONormalSample(SRV_NormalTexture.Load(int3(pixel, 0)));
    float centerNormalLenSq = dot(centerNormal, centerNormal);
    if (!ScreenSpaceIsFarDepth(rawCenterDepth) && isfinite(rawCenterDepth) && all(isfinite(centerNormal)) && centerNormalLenSq > 1e-8)
    {
        centerNormal *= rsqrt(centerNormalLenSq);
        float sceneDepth = ScreenSpaceLinearEyeDepth(rawCenterDepth);
        float totalWeight = 1.0;
        float totalOcclusion = InfinitySampleLevel(SRV_OcclusionTexture, Global_bilinear_clamp_sampler, screenUV, 0).r;
        ProcessSpatialDirection(screenUV, -deltaUV, sceneDepth, centerNormal, totalOcclusion, totalWeight);
        ProcessSpatialDirection(screenUV, deltaUV, sceneDepth, centerNormal, totalOcclusion, totalWeight);
        outOcclusion = saturate(totalOcclusion / totalWeight);
    }
    return outOcclusion;
}

#endif
