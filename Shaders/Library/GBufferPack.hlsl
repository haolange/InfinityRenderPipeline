#include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
#ifndef _PackDataInclude
#define _PackDataInclude

#include "Common.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
#include "GBufferNormal.hlsl"

// GBuffer A (R8G8B8A8_SRGB): base color rgb, roughness. GBuffer B (R8G8B8A8_UNorm): octahedral normal xy, metallic,
// specular level. A deferred pixel stores its Standard surface; a forward pixel stores the proxy its shading model exports
// (ExportSurfaceProxy) for the screen-space, ray-tracing and reflection consumers.
struct SurfaceProxy
{
    float3 baseColor;
    float roughness;
    float3 normalWS;
    float metallic;
    float specularLevel;
};

float DecodeGBufferRoughness(float4 gBufferA)
{
    return gBufferA.a;
}

void EncodeSurfaceProxy(SurfaceProxy proxy, out float4 gBufferA, out float4 gBufferB)
{
    gBufferA = float4(proxy.baseColor, proxy.roughness);
    gBufferB = float4(EncodeOctahedralNormal(proxy.normalWS), proxy.metallic, proxy.specularLevel);
}

SurfaceProxy DecodeSurfaceProxy(uint2 pixel, Texture2D textureA, Texture2D textureB)
{
    float4 gBufferA = textureA[pixel];
    float4 gBufferB = textureB[pixel];
    SurfaceProxy proxy;
    proxy.baseColor = gBufferA.rgb;
    proxy.roughness = gBufferA.a;
    proxy.normalWS = DecodeGBufferNormal(gBufferB);
    proxy.metallic = gBufferB.b;
    proxy.specularLevel = gBufferB.a;
    return proxy;
}

#endif
