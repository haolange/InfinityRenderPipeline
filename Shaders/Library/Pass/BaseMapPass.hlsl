// Base map pass

#ifndef INFINITY_BASE_MAP_PASS_INCLUDED
#define INFINITY_BASE_MAP_PASS_INCLUDED

// TerrainLitBasemapGen: the engine renders each group of four layers into the basemaps with Blend One [_DstBlend],
// so the splat mix accumulates unnormalized. _MainTex takes albedo and smoothness, _MetallicTex metallic and occlusion
// (TerrainBaseSurface.hlsl reads both).

struct BaseMapAttributes
{
    float4 positionOS : POSITION;
    float2 uv0 : TEXCOORD0;
};

struct BaseMapVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv0 : TEXCOORD0;
};

// Basemap generation runs on Unity's native projection, outside the pipeline's camera pass.
BaseMapVaryings BaseMapVertex(BaseMapAttributes input)
{
    BaseMapVaryings output;
    output.positionCS = mul(unity_MatrixVP, input.positionOS);
    output.uv0 = input.uv0;
    return output;
}

float4 BaseMapColorFragment(BaseMapVaryings input) : SV_Target
{
    TerrainSplatMix mix = MixTerrainSplats(input.uv0, false);
    return float4(mix.albedo, mix.smoothness);
}

float4 BaseMapMetallicFragment(BaseMapVaryings input) : SV_Target
{
    TerrainSplatMix mix = MixTerrainSplats(input.uv0, false);
    return float4(mix.metallic, mix.occlusion, 0, 0);
}

#endif
