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
uint AO_HitDistChannel;

Texture2D SRV_HalfResDepthTexture;
Texture2D SRV_HalfResNormalTexture;
Texture2D SRV_DepthTexture;
Texture2D SRV_NormalTexture;
Texture2D SRV_OcclusionTexture;
Texture2D<float2> SRV_OcclusionPackedTexture;
Texture2D SRV_HistoryTexture;
Texture2D<float> SRV_HistoryDepthTexture;
Texture2D SRV_HistoryGBufferTextureB;
Texture2D SRV_MotionTexture;
#if defined(AO_HIT_DISTANCE)
Texture2D SRV_HitDistance;
#endif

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
