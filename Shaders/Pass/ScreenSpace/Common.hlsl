#ifndef _OcclusionCommon_
#define _OcclusionCommon_
#include "../../Library/Common.hlsl"
#include "../../Library/ScreenSpaceReprojection.hlsl"
#include "../../Library/GBufferNormal.hlsl"
#include "../../Library/ViewUniform.hlsl"

// The OcclusionParameters record AO passes write, bound as one constant buffer.
cbuffer CBV_OcclusionParameters
{
    int NumRay;
    int NumStep;
    float Power;
    float Radius;
    float Intensity;
    float Sharpness;
    float HalfProjScale;
    float TemporalOffset;
    float TemporalDirection;
    float TemporalScale;
    float TemporalWeight;
    int GTAOHistoryValid;
    float4 Resolution;
    float4 UpsampleSize;
    uint FrameIndex;
    uint OcclusionPadding0;
    uint OcclusionPadding1;
    uint OcclusionPadding2;
};
uint AO_SpatialStep;
Texture2D<float4> SRV_GBufferA;

Texture2D SRV_HalfResDepthTexture;
Texture2D SRV_HalfResNormalTexture;
Texture2D SRV_DepthTexture;
Texture2D SRV_NormalTexture;
Texture2D SRV_OcclusionTexture;
Texture2D<float> SRV_HistoryHitDistance;
Texture2D SRV_HistoryTexture;
Texture2D<float> SRV_HistoryDepthTexture;
Texture2D SRV_HistoryGBufferTextureB;
Texture2D SRV_MotionTexture;
Texture2D<float> SRV_HitDistance;

float SourceRoughness(uint2 pixel, float4 normalSample)
{
#if !defined(AO_FULL_RES)
    uint offset = (uint)round(normalSample.a * 8);
    pixel = pixel * 2 + uint2(offset % 3, offset / 3);
#endif
    return SRV_GBufferA[min(pixel, (uint2)UpsampleSize.xy - 1)].a;
}

float2 VisibilityWeights(float weight, float normalDot, float roughness, float neighborRoughness)
{
    float difference = abs(roughness - neighborRoughness);
    float specular = saturate(1 - 4 * difference) * saturate(1 - (1 - normalDot) * lerp(16, 1, roughness));
    return weight * float2(1, specular);
}

float3 DecodeAONormalSample(float4 sampleValue)
{
#if defined(AO_FULL_RES)
    return DecodeGBufferNormal(sampleValue);
#else
    return sampleValue.xyz * 2.0 - 1.0;
#endif
}

float2 HalfResSourceUV(float2 uv)
{
#if defined(AO_FULL_RES)
    return uv;
#else
    uint2 pixel = (uint2)clamp(floor(uv * Resolution.xy), 0, Resolution.xy - 1);
    uint offset = (uint)round(SRV_NormalTexture.Load(int3(pixel, 0)).a * 8);
    return (pixel * 2 + uint2(offset % 3, offset / 3) + 0.5) * UpsampleSize.zw;
#endif
}

#endif
