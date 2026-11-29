#ifndef INFINITY_SCREEN_SPACE_RADIANCE
#define INFINITY_SCREEN_SPACE_RADIANCE
#include "ColorUtility.hlsl"

float4 LoadScreenSpaceRadiance(Texture2D<float4> colorTexture, Texture2D<float> confidenceTexture, int2 pixel, int mip)
{
    return float4(colorTexture.Load(int3(pixel, mip)).rgb, confidenceTexture.Load(int3(pixel, mip)));
}

float4 SampleScreenSpaceRadiance(Texture2D<float4> colorTexture, Texture2D<float> confidenceTexture, SamplerState samplerState, float2 uv, int mip)
{
    return float4(colorTexture.SampleLevel(samplerState, uv, mip).rgb, confidenceTexture.SampleLevel(samplerState, uv, mip));
}

void StoreScreenSpaceRadiance(RWTexture2D<float4> colorTexture, RWTexture2D<float> confidenceTexture, uint2 pixel, float4 colorAndConfidence)
{
    colorTexture[pixel] = float4(ClampPackedHDRColor(colorAndConfidence.rgb), 1);
    confidenceTexture[pixel] = colorAndConfidence.a;
}

#endif
