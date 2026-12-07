#include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
#ifndef _DBufferInclude
#define _DBufferInclude

#include "Common.hlsl"
#include "Material/SurfaceData.hlsl"

Texture2D _DBufferTextureA;
Texture2D _DBufferTextureB;
Texture2D _DBufferTextureC;

// The DBuffer decals over the material surface. The MRT blend has already premultiplied each attribute by accumulated
// coverage.
void ApplyDBuffer(float2 screenUV, inout SurfaceData surface)
{
    float4 dBufferA = InfinitySampleLevel(_DBufferTextureA, Global_point_clamp_sampler, screenUV, 0);
    float4 dBufferB = InfinitySampleLevel(_DBufferTextureB, Global_point_clamp_sampler, screenUV, 0);
    float4 dBufferC = InfinitySampleLevel(_DBufferTextureC, Global_point_clamp_sampler, screenUV, 0);

    surface.baseColor = surface.baseColor * (1.0 - dBufferA.a) + dBufferA.rgb;
    if (dBufferB.a > 0.0)
    {
        float3 decalNormalWS = normalize(dBufferB.xyz / dBufferB.a * 2.0 - 1.0);
        surface.normalWS = normalize(lerp(surface.normalWS, decalNormalWS, dBufferB.a));
    }
    surface.roughness = surface.roughness * (1.0 - dBufferC.a) + dBufferC.r;
    surface.metallic = surface.metallic * (1.0 - dBufferC.a) + dBufferC.g;
    surface.specularLevel = surface.specularLevel * (1.0 - dBufferC.a) + dBufferC.b;
}

#endif
