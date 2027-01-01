#include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
#ifndef _SpatialFilter_
#define _SpatialFilter_

#define BLUR_RADIUS 8

#include "Common.hlsl"

void AccumulateSpatialSample(float2 sampleUV, float tapRadius, float blurFalloff, float sceneDepth, float depthSlope, float3 centerNormal, float roughness,
    inout float2 totalOcclusion, inout float2 totalWeight)
{
    float rawDepth = InfinitySampleLevel(SRV_DepthTexture, Global_point_clamp_sampler, sampleUV, 0).r;
    if (ScreenSpaceIsFarDepth(rawDepth) || !isfinite(rawDepth))
    {
        return;
    }

    float4 source = InfinitySampleLevel(SRV_NormalTexture, Global_point_clamp_sampler, sampleUV, 0);
    float3 sampleNormal = DecodeAONormalSample(source);
    float sampleNormalLenSq = dot(sampleNormal, sampleNormal);
    if (!all(isfinite(sampleNormal)) || sampleNormalLenSq <= 1e-8)
    {
        return;
    }
    sampleNormal *= rsqrt(sampleNormalLenSq);

    float sampleDepth = ScreenSpaceLinearEyeDepth(rawDepth);
    float depthDiff = abs(sceneDepth - sampleDepth);
    float depthTolerance = max(0.025 * sceneDepth, 0.01) + depthSlope * tapRadius * 1.5;
    float depthSensitivity = lerp(0.0, 2.5, saturate(Sharpness));
    float edgeStop = (depthDiff / depthTolerance) * depthSensitivity;
    float normalWeight = pow2(saturate(dot(centerNormal, sampleNormal)));
    float weight = exp2(-tapRadius * tapRadius * blurFalloff - edgeStop * edgeStop) * normalWeight;

    uint2 pixel = min((uint2)(saturate(sampleUV) * Resolution.xy), (uint2)Resolution.xy - 1);
    float2 weights = VisibilityWeights(weight, dot(centerNormal, sampleNormal), roughness, SourceRoughness(pixel, source));
    totalWeight += weights;
    totalOcclusion += weights * InfinitySampleLevel(SRV_OcclusionTexture, Global_point_clamp_sampler, sampleUV, 0).rg;
}

void ProcessSpatialDirection(float2 screenUV, float2 deltaUV, float blurFalloff, float sceneDepth, float depthSlope, float3 centerNormal, float roughness,
    inout float2 totalOcclusion, inout float2 totalWeight)
{
    static const int taps[6] = { 1, 2, 3, 4, 5, 8 };

    [unroll]
    for (int i = 0; i < 6; ++i)
    {
        float tapRadius = (float)taps[i];
        AccumulateSpatialSample(screenUV + tapRadius * deltaUV, tapRadius, blurFalloff, sceneDepth, depthSlope, centerNormal, roughness, totalOcclusion, totalWeight);
    }
}

float2 BilateralBlurOcclusion(uint2 pixel, float2 screenUV, float2 deltaUV)
{
    float2 outOcclusion = 1.0;

    float rawCenterDepth = SRV_DepthTexture.Load(int3(pixel, 0)).r;
    float4 centerSample = SRV_NormalTexture.Load(int3(pixel, 0));
    float3 centerNormal = DecodeAONormalSample(centerSample);
    float centerNormalLenSq = dot(centerNormal, centerNormal);
    if (!ScreenSpaceIsFarDepth(rawCenterDepth) && isfinite(rawCenterDepth) && all(isfinite(centerNormal)) && centerNormalLenSq > 1e-8)
    {
        centerNormal *= rsqrt(centerNormalLenSq);
        float sceneDepth = ScreenSpaceLinearEyeDepth(rawCenterDepth);

        int2 axis = deltaUV.x > 0.0 ? int2(1, 0) : int2(0, 1);
        int2 maxPixel = max((int2)Resolution.xy - 1, 0);
        float rawPos = SRV_DepthTexture.Load(int3(clamp(int2(pixel) + axis, 0, maxPixel), 0)).r;
        float rawNeg = SRV_DepthTexture.Load(int3(clamp(int2(pixel) - axis, 0, maxPixel), 0)).r;
        bool validPos = !ScreenSpaceIsFarDepth(rawPos) && isfinite(rawPos);
        bool validNeg = !ScreenSpaceIsFarDepth(rawNeg) && isfinite(rawNeg);
        float dPos = validPos ? (ScreenSpaceLinearEyeDepth(rawPos) - sceneDepth) : 0.0;
        float dNeg = validNeg ? (sceneDepth - ScreenSpaceLinearEyeDepth(rawNeg)) : 0.0;
        // Zero out slope across discontinuities or isolated ridges so silhouettes never leak.
        float depthSlope = (validPos && validNeg && dPos * dNeg > 0.0) ? min(abs(dPos), abs(dNeg)) : 0.0;

        float blurSigma = (float)BLUR_RADIUS * 0.5;
        float blurFalloff = 1.0 / (2.0 * blurSigma * blurSigma);
        float2 totalWeight = 1.0;
        float2 totalOcclusion = SRV_OcclusionTexture.Load(int3(pixel, 0)).rg;
        float roughness = SourceRoughness(pixel, centerSample);
        ProcessSpatialDirection(screenUV, -deltaUV, blurFalloff, sceneDepth, depthSlope, centerNormal, roughness, totalOcclusion, totalWeight);
        ProcessSpatialDirection(screenUV, deltaUV, blurFalloff, sceneDepth, depthSlope, centerNormal, roughness, totalOcclusion, totalWeight);
        outOcclusion = saturate(totalOcclusion / totalWeight);
    }
    return outOcclusion;
}

#endif
