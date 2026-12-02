#ifndef INFINITY_TEMPORAL_COLOR_SOURCE
#define INFINITY_TEMPORAL_COLOR_SOURCE
#include "TextureView.hlsl"
#include "ScreenSpaceDepth.hlsl"
#include "ScreenSpaceReprojection.hlsl"
#include "ScreenSpaceRadiance.hlsl"
Texture2D SRV_TemporalColor;
Texture2D<float4> SRV_TemporalColorMips;
Texture2D<float> SRV_TemporalColorMipConfidence;
Texture2D<float> SRV_HistoryDepthTexture;

// The TemporalColorParameters record BindTemporalColorView binds as one constant buffer.
cbuffer CBV_TemporalColorParameters
{
    float4 TemporalColorResolution;
    int TemporalColorValid;
    int TemporalColorMipCount;
    int TemporalColorHistoryDepthValid;
    int TemporalColorPadding1;
};

float4 SampleTemporalColorMip(float2 uv, uint level)
{
    float4 value = 0;
    if (level == 0)
    {
        value = InfinitySampleLevel(SRV_TemporalColor,Global_bilinear_clamp_sampler,uv,0);
        value = value.a >= 1 && all(isfinite(value.rgb)) ? float4(value.rgb,1) : 0;
    }
    else value = SampleScreenSpaceRadiance(SRV_TemporalColorMips, SRV_TemporalColorMipConfidence, Global_bilinear_clamp_sampler,
        InfinityTextureUV(uv, SRV_TemporalColorMips_InfinityView, level - 1), level - 1);
    return value;
}
// The previous frame's color at a hit, found by reprojecting the hit with its motion and rejecting disoccluded
// pixels against the previous frame's depth buffer.
float3 SampleTemporalHitColorWithReprojection(float2 hitUV, float hitDepth, float2 motion, float mip,
    float4x4 inverseVP, float4x4 previousVP, float4x4 motionVP, float4x4 previousMotionVP,
    out float confidence, out float2 previousUV)
{
    float3 color = 0;
    confidence = 0;
    previousUV = 0;
    if (TemporalColorValid != 0 && all(isfinite(motion)))
    {
        float previousDepth;
        ReprojectSurface(hitUV,hitDepth,motion,inverseVP,previousVP,motionVP,previousMotionVP,previousUV,previousDepth);
        // Unified temporal color is reconstructed on the unjittered display grid.
        float2 colorUV = previousUV - View_JitterUV.zw;
        if (all(previousUV >= 0) && all(previousUV < 1) && all(colorUV >= 0) && all(colorUV < 1))
        {
            bool depthMatch = true;
            if (TemporalColorHistoryDepthValid != 0)
            {
                float historyRawDepth = InfinitySampleLevel(SRV_HistoryDepthTexture, Global_point_clamp_sampler, previousUV, 0);
                float expectedEyeDepth = ScreenSpaceLinearEyeDepth(previousDepth);
                float historyEyeDepth = ScreenSpaceLinearEyeDepth(historyRawDepth);
                depthMatch = !ScreenSpaceIsFarDepth(historyRawDepth) &&
                    abs(historyEyeDepth - expectedEyeDepth) <= max(expectedEyeDepth * 0.1, 0.05);
            }
            if (depthMatch)
            {
                float lod = clamp(mip,0,TemporalColorMipCount-1);
                float4 value = lerp(SampleTemporalColorMip(colorUV,(uint)floor(lod)),
                    SampleTemporalColorMip(colorUV,(uint)ceil(lod)),frac(lod));
                if (value.a > 0) color = value.rgb / value.a;
                confidence = saturate(value.a);
            }
        }
    }
    return color;
}

float3 SampleTemporalHitColor(float2 hitUV, float hitDepth, float2 motion, float mip,
    float4x4 inverseVP, float4x4 previousVP, float4x4 motionVP, float4x4 previousMotionVP, out float confidence)
{
    float2 previousUV;
    return SampleTemporalHitColorWithReprojection(hitUV, hitDepth, motion, mip,
        inverseVP, previousVP, motionVP, previousMotionVP, confidence, previousUV);
}
#endif
