// Meta pass

#ifndef INFINITY_META_PASS_INCLUDED
#define INFINITY_META_PASS_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

// Meta: the lightmapper's albedo and emission of a surface, rasterized in lightmap UV space. It draws outside the
// pipeline's camera loop, so it builds its own fragment geometry: the surface at uv0, facing up. A terrain's lightmap UV
// is its main UV (INFINITY_META_LIGHTMAP_UV0).

CBUFFER_START(UnityMetaPass)
    bool4 unity_MetaVertexControl;
    bool4 unity_MetaFragmentControl;
CBUFFER_END

float unity_OneOverOutputBoost;
float unity_MaxOutputValue;
float unity_UseLinearSpace;

struct MetaAttributes
{
    float4 positionOS : POSITION;
    float2 uv0 : TEXCOORD0;
    float2 uv1 : TEXCOORD1;
    float2 uv2 : TEXCOORD2;
};

struct MetaVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv0 : TEXCOORD0;
};

MetaVaryings MetaVertex(MetaAttributes input)
{
    float4 positionOS = input.positionOS;
#if defined(INFINITY_META_LIGHTMAP_UV0)
    float2 staticUV = input.uv0;
    float2 dynamicUV = input.uv0;
#else
    float2 staticUV = input.uv1;
    float2 dynamicUV = input.uv2;
#endif
    // Static and realtime lightmap UVs; OpenGL needs the incoming position used, so z keeps a trace of it.
    if (unity_MetaVertexControl.x)
    {
        positionOS.xy = staticUV * unity_LightmapST.xy + unity_LightmapST.zw;
        positionOS.z = positionOS.z > 0 ? REAL_MIN : 0.0f;
    }
    if (unity_MetaVertexControl.y)
    {
        positionOS.xy = dynamicUV * unity_DynamicLightmapST.xy + unity_DynamicLightmapST.zw;
        positionOS.z = positionOS.z > 0 ? REAL_MIN : 0.0f;
    }
    MetaVaryings output;
    output.positionCS = mul(unity_MatrixVP, float4(positionOS.xyz, 1.0));
    output.uv0 = input.uv0;
    return output;
}

float4 MetaFragment(MetaVaryings input) : SV_Target
{
    SurfaceGeometry geometry = (SurfaceGeometry)0;
    geometry.positionCS = input.positionCS;
    geometry.uv0 = input.uv0;
    geometry.normalWS = float3(0, 1, 0);
    geometry.tangentWS = float3(1, 0, 0);
    geometry.bitangentWS = float3(0, 0, 1);
    geometry.color = 1;
    geometry.frontFace = true;
    SurfaceData surface = EvaluateSurface(geometry);

    float4 result = 0;
    if (unity_MetaFragmentControl.x)
    {
        // Albedo boost from LightmapSettings, clamped on a copy (the globals are read-only).
        result = float4(clamp(PositivePow(surface.baseColor, saturate(unity_OneOverOutputBoost)), 0, unity_MaxOutputValue), 1.0);
    }
    if (unity_MetaFragmentControl.y)
    {
        result = float4(unity_UseLinearSpace ? surface.emission : LinearToSRGB(surface.emission), 1.0);
    }
    return result;
}

#endif
