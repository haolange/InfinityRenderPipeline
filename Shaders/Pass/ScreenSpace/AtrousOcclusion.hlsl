#include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
#ifndef _AtrousOcclusion_
#define _AtrousOcclusion_

#include "Common.hlsl"
#include "../../Library/Random.hlsl"

float2 ComputeAtrousDepthGradient(int2 pixel, int2 maxPixel, float centerEyeDepth)
{
    float2 depthGrad = float2(0.0, 0.0);

    float rawRight = SRV_DepthTexture.Load(int3(clamp(pixel + int2(1, 0), 0, maxPixel), 0)).r;
    float rawLeft = SRV_DepthTexture.Load(int3(clamp(pixel - int2(1, 0), 0, maxPixel), 0)).r;
    bool validRight = !ScreenSpaceIsFarDepth(rawRight) && isfinite(rawRight);
    bool validLeft = !ScreenSpaceIsFarDepth(rawLeft) && isfinite(rawLeft);
    if (validRight && validLeft)
    {
        float dRight = ScreenSpaceLinearEyeDepth(rawRight) - centerEyeDepth;
        float dLeft = centerEyeDepth - ScreenSpaceLinearEyeDepth(rawLeft);
        if (dRight * dLeft > 0.0)
        {
            depthGrad.x = abs(dRight) < abs(dLeft) ? dRight : dLeft;
        }
    }

    float rawUp = SRV_DepthTexture.Load(int3(clamp(pixel + int2(0, 1), 0, maxPixel), 0)).r;
    float rawDown = SRV_DepthTexture.Load(int3(clamp(pixel - int2(0, 1), 0, maxPixel), 0)).r;
    bool validUp = !ScreenSpaceIsFarDepth(rawUp) && isfinite(rawUp);
    bool validDown = !ScreenSpaceIsFarDepth(rawDown) && isfinite(rawDown);
    if (validUp && validDown)
    {
        float dUp = ScreenSpaceLinearEyeDepth(rawUp) - centerEyeDepth;
        float dDown = centerEyeDepth - ScreenSpaceLinearEyeDepth(rawDown);
        if (dUp * dDown > 0.0)
        {
            depthGrad.y = abs(dUp) < abs(dDown) ? dUp : dDown;
        }
    }

    return depthGrad;
}

float ComputeAtrousFalloff(float hitDist)
{
    float effectiveRadius = lerp(2.5, 14.0, pow(saturate(hitDist), 0.75));
    float sigma = max(0.75, effectiveRadius * 0.5);
    return 1.0 / (2.0 * sigma * sigma);
}

float ComputeAtrousNormalWeight(float3 centerNormal, float3 sampleNormal, float hitDist)
{
    float normalDot = saturate(dot(centerNormal, sampleNormal));
    // Relax high-frequency masonry bumps on open surfaces while keeping true 90-degree geometric corners sharp.
    float normalFloor = lerp(0.0, 0.25, smoothstep(0.15, 0.75, hitDist)) * smoothstep(0.25, 0.55, normalDot);
    return lerp(normalFloor, 1.0, pow2(normalDot));
}

float ComputeAtrousDepthWeight(float centerEyeDepth, float sampleEyeDepth, float2 depthGrad, int2 offset, float depthSensitivity)
{
    float expectedDepth = centerEyeDepth + dot(depthGrad, float2(offset));
    float depthDiff = abs(sampleEyeDepth - expectedDepth);
    float depthTolerance = max(0.025 * centerEyeDepth, 0.01)
        + (abs(depthGrad.x * (float)offset.x) + abs(depthGrad.y * (float)offset.y)) * 0.25;
    float edgeStop = (depthDiff / depthTolerance) * depthSensitivity;
    return exp2(-edgeStop * edgeStop);
}

float2 EvaluateAtrousOcclusionPass(uint2 pixel, uint step, bool storeHistory, out float distance)
{
    distance = 1;
    float2 outOcclusion = 1.0;
    float rawCenterDepth = SRV_DepthTexture.Load(int3(pixel, 0)).r;
    float4 centerSample = SRV_NormalTexture.Load(int3(pixel, 0));
    float3 centerNormal = DecodeAONormalSample(centerSample);
    float centerNormalLenSq = dot(centerNormal, centerNormal);
    if (!ScreenSpaceIsFarDepth(rawCenterDepth) && isfinite(rawCenterDepth) && all(isfinite(centerNormal)) && centerNormalLenSq > 1e-8)
    {
        centerNormal *= rsqrt(centerNormalLenSq);
        float centerEyeDepth = ScreenSpaceLinearEyeDepth(rawCenterDepth);
        int2 maxPixel = max((int2)Resolution.xy - 1, 0);
        float2 depthGrad = ComputeAtrousDepthGradient(int2(pixel), maxPixel, centerEyeDepth);
        float depthSensitivity = lerp(0.0, 2.5, saturate(Sharpness));

        float hitDist = saturate(SRV_HitDistance.Load(int3(pixel, 0)));
        float blurFalloff = ComputeAtrousFalloff(hitDist);
        float roughness = SourceRoughness(pixel, centerSample);
        // Without a temporal pass, step one is the first reader of raw one-ray weights.
        bool resolveRay = !storeHistory && step == 1 && NumRay == 1;
        float2 centerVisibility = saturate(SRV_OcclusionTexture.Load(int3(pixel, 0)).rg);
        float2 visWeight = 0.25;
        if (resolveRay)
        {
            visWeight.g *= DecodeSpecularWeight(centerVisibility.g);
            centerVisibility.g = centerVisibility.r;
        }
        float2 visSum = visWeight * centerVisibility;
        float hitSum = 0.25 * hitDist;
        float hitWeight = 0.25;
        int stride = (int)max(step, 1u);

        [unroll]
        for (int oy = -1; oy <= 1; ++oy)
        [unroll]
        for (int ox = -1; ox <= 1; ++ox)
        {
            if (ox == 0 && oy == 0)
            {
                continue;
            }
            int2 offset = int2(ox, oy) * stride;
            int2 samplePixel = clamp(int2(pixel) + offset, 0, maxPixel);
            float rawSampleDepth = SRV_DepthTexture.Load(int3(samplePixel, 0)).r;
            if (ScreenSpaceIsFarDepth(rawSampleDepth) || !isfinite(rawSampleDepth))
            {
                continue;
            }
            float4 neighborSample = SRV_NormalTexture.Load(int3(samplePixel, 0));
            float3 sampleNormal = DecodeAONormalSample(neighborSample);
            float sampleNormalLenSq = dot(sampleNormal, sampleNormal);
            if (!all(isfinite(sampleNormal)) || sampleNormalLenSq <= 1e-8)
            {
                continue;
            }
            sampleNormal *= rsqrt(sampleNormalLenSq);

            float2 sampleVis = SRV_OcclusionTexture.Load(int3(samplePixel, 0)).rg;
            if (!all(isfinite(sampleVis)))
            {
                continue;
            }

            float sampleEyeDepth = ScreenSpaceLinearEyeDepth(rawSampleDepth);
            float kernelW = (ox == 0 ? 0.5 : 0.25) * (oy == 0 ? 0.5 : 0.25);
            float depthW = ComputeAtrousDepthWeight(centerEyeDepth, sampleEyeDepth, depthGrad, offset, depthSensitivity);
            float normalW = ComputeAtrousNormalWeight(centerNormal, sampleNormal, hitDist);
            float spatialW = exp2(-dot(float2(offset), float2(offset)) * blurFalloff);

            float neighborRoughness = SourceRoughness(samplePixel, neighborSample);
            float2 vw = VisibilityWeights(kernelW * spatialW * depthW * normalW, dot(centerNormal, sampleNormal), roughness, neighborRoughness);
            if (storeHistory)
            {
                // Keep the distance free from the normal-dependent visibility weights.
                hitSum += kernelW * depthW * SRV_HitDistance.Load(int3(samplePixel, 0));
                hitWeight += kernelW * depthW;
            }
            if (resolveRay)
            {
                vw.g *= DecodeSpecularWeight(sampleVis.g);
                sampleVis.g = sampleVis.r;
            }
            visSum += vw * saturate(sampleVis);
            visWeight += vw;
        }

        outOcclusion = saturate(visSum / visWeight);
        if (storeHistory)
        {
            outOcclusion.r = DitherUNorm8(outOcclusion.r, pixel, FrameIndex);
            outOcclusion.g = DitherUNorm8(outOcclusion.g, pixel, FrameIndex + 7u);
            distance = DitherUNorm8(saturate(hitSum / hitWeight), pixel, FrameIndex + 17u);
        }
    }
    return outOcclusion;
}

#endif
