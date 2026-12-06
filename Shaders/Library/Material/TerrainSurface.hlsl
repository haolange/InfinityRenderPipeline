// Terrain surface

#ifndef INFINITY_TERRAIN_SURFACE_INCLUDED
#define INFINITY_TERRAIN_SURFACE_INCLUDED

#include "SurfaceData.hlsl"
#include "../Geometry/SurfaceGeometry.hlsl"

// The splat surface of Unity terrain: four TerrainLayers mixed by the control map. The engine binds every layer texture
// and the per-terrain constants (TerrainGeometry.hlsl declares the _Terrain buffer), so this component declares its
// textures itself. TerrainLayer mask map: R metallic, G occlusion, B height, A smoothness, each remapped by the layer's
// scale and offset; a layer without a mask uses its metallic slider and the smoothness of its diffuse alpha.
// _MASKMAP, _NORMALMAP and _TERRAIN_BLEND_HEIGHT follow the layers (InfinityTerrainLitGUI); the holes (_ALPHATEST_ON)
// are the engine's.
#define SURFACE_ALPHA_CUTOFF 0.5

Texture2D _Control;
SamplerState sampler_Control;
Texture2D _Splat0;
Texture2D _Splat1;
Texture2D _Splat2;
Texture2D _Splat3;
SamplerState sampler_Splat0;
Texture2D _Normal0;
Texture2D _Normal1;
Texture2D _Normal2;
Texture2D _Normal3;
SamplerState sampler_Normal0;
Texture2D _Mask0;
Texture2D _Mask1;
Texture2D _Mask2;
Texture2D _Mask3;
SamplerState sampler_Mask0;
Texture2D _TerrainHolesTexture;
SamplerState sampler_TerrainHolesTexture;

// The splat mix at a terrain UV. With normalizeWeights the layers are normalized to the control weight and the albedo is
// scaled back by it, so a terrain with more than four layers sums its passes; basemap generation accumulates unnormalized.
struct TerrainSplatMix
{
    float3 albedo;
    float3 normalTS;
    float metallic;
    float smoothness;
    float occlusion;
    float weight;
};

void TerrainLayerMasks(float4 uv01, float4 uv23, out float4 masks[4])
{
    masks[0] = 0.5;
    masks[1] = 0.5;
    masks[2] = 0.5;
    masks[3] = 0.5;
#if defined(_MASKMAP)
    masks[0] = lerp(masks[0], InfinitySampleSurface2D(_Mask0, sampler_Mask0, uv01.xy), _LayerHasMask0);
    masks[1] = lerp(masks[1], InfinitySampleSurface2D(_Mask1, sampler_Mask0, uv01.zw), _LayerHasMask1);
    masks[2] = lerp(masks[2], InfinitySampleSurface2D(_Mask2, sampler_Mask0, uv23.xy), _LayerHasMask2);
    masks[3] = lerp(masks[3], InfinitySampleSurface2D(_Mask3, sampler_Mask0, uv23.zw), _LayerHasMask3);
#endif
    masks[0] = masks[0] * _MaskMapRemapScale0 + _MaskMapRemapOffset0;
    masks[1] = masks[1] * _MaskMapRemapScale1 + _MaskMapRemapOffset1;
    masks[2] = masks[2] * _MaskMapRemapScale2 + _MaskMapRemapOffset2;
    masks[3] = masks[3] * _MaskMapRemapScale3 + _MaskMapRemapOffset3;
}

TerrainSplatMix MixTerrainSplats(float2 uv, bool normalizeWeights)
{
    float4 uv01 = float4(uv * _Splat0_ST.xy + _Splat0_ST.zw, uv * _Splat1_ST.xy + _Splat1_ST.zw);
    float4 uv23 = float4(uv * _Splat2_ST.xy + _Splat2_ST.zw, uv * _Splat3_ST.xy + _Splat3_ST.zw);
    float4 masks[4];
    TerrainLayerMasks(uv01, uv23, masks);

    float2 controlUV = (uv * (_Control_TexelSize.zw - 1.0) + 0.5) * _Control_TexelSize.xy;
    float4 control = _Control.Sample(sampler_Control, controlUV);
#if defined(_TERRAIN_BLEND_HEIGHT)
    // Height blend breaks the normalization of a multi-pass terrain, so it applies to four layers at most.
    if (_NumLayersCount <= 4)
    {
        float4 heights = float4(masks[0].b, masks[1].b, masks[2].b, masks[3].b) * control;
        float maxHeight = max(max(heights.r, heights.g), max(heights.b, heights.a));
        float4 weighted = (max(heights + max(_HeightTransition, 1e-5) - maxHeight, 0) + 1e-6) * control;
        control = weighted / max(dot(weighted, 1), 1e-6);
    }
#endif

    float4 diffuse0 = InfinitySampleSurface2D(_Splat0, sampler_Splat0, uv01.xy);
    float4 diffuse1 = InfinitySampleSurface2D(_Splat1, sampler_Splat0, uv01.zw);
    float4 diffuse2 = InfinitySampleSurface2D(_Splat2, sampler_Splat0, uv23.xy);
    float4 diffuse3 = InfinitySampleSurface2D(_Splat3, sampler_Splat0, uv23.zw);
    float4 diffuseAlpha = float4(diffuse0.a, diffuse1.a, diffuse2.a, diffuse3.a);
#if !defined(_TERRAIN_BLEND_HEIGHT)
    // Diffuse alpha as density, where a layer asks for it (_DiffuseRemapScale.w of 0); 20 steps of the density mask.
    float4 density = saturate((diffuseAlpha - (1.0 - control)) * 20.0) + 0.001 * control;
    control = lerp(density, control, float4(_DiffuseRemapScale0.w, _DiffuseRemapScale1.w, _DiffuseRemapScale2.w, _DiffuseRemapScale3.w));
#endif

    TerrainSplatMix mix;
    mix.weight = dot(control, 1.0);
    if (normalizeWeights)
    {
        control /= mix.weight + 1e-5;
    }
    mix.albedo = diffuse0.rgb * _DiffuseRemapScale0.rgb * control.r + diffuse1.rgb * _DiffuseRemapScale1.rgb * control.g
        + diffuse2.rgb * _DiffuseRemapScale2.rgb * control.b + diffuse3.rgb * _DiffuseRemapScale3.rgb * control.a;

    mix.normalTS = float3(0, 0, 1);
#if defined(_NORMALMAP)
    float3 normal = control.r * UnpackNormalScale(InfinitySampleSurface2D(_Normal0, sampler_Normal0, uv01.xy), _NormalScale0)
        + control.g * UnpackNormalScale(InfinitySampleSurface2D(_Normal1, sampler_Normal0, uv01.zw), _NormalScale1)
        + control.b * UnpackNormalScale(InfinitySampleSurface2D(_Normal2, sampler_Normal0, uv23.xy), _NormalScale2)
        + control.a * UnpackNormalScale(InfinitySampleSurface2D(_Normal3, sampler_Normal0, uv23.zw), _NormalScale3);
    mix.normalTS = normalize(normal + float3(0, 0, 1e-5));
#endif

    float4 smoothness = diffuseAlpha * float4(_Smoothness0, _Smoothness1, _Smoothness2, _Smoothness3);
    float4 metallic = float4(_Metallic0, _Metallic1, _Metallic2, _Metallic3);
    float4 occlusion = 1;
#if defined(_MASKMAP)
    float4 hasMask = float4(_LayerHasMask0, _LayerHasMask1, _LayerHasMask2, _LayerHasMask3);
    smoothness = lerp(smoothness, float4(masks[0].a, masks[1].a, masks[2].a, masks[3].a), hasMask);
    metallic = lerp(metallic, float4(masks[0].r, masks[1].r, masks[2].r, masks[3].r), hasMask);
    occlusion = lerp(occlusion, float4(masks[0].g, masks[1].g, masks[2].g, masks[3].g), hasMask);
#endif
    mix.smoothness = dot(control, smoothness);
    mix.metallic = dot(control, metallic);
    mix.occlusion = dot(control, occlusion);
    return mix;
}

float SurfaceCoverage(SurfaceGeometry geometry)
{
    return _TerrainHolesTexture.Sample(sampler_TerrainHolesTexture, geometry.uv0).r;
}

SurfaceData EvaluateSurface(SurfaceGeometry geometry)
{
    TerrainSplatMix mix = MixTerrainSplats(geometry.uv0, true);
#if defined(INFINITY_TERRAIN_ADD_PASS)
    // An additional pass adds only the layers it covers.
    clip(mix.weight <= 0.005 ? -1.0 : 1.0);
#endif
    SurfaceData surface = InitSurfaceData(TangentToWorldNormal(geometry, mix.normalTS));
    surface.baseColor = mix.albedo * mix.weight;
    surface.metallic = mix.metallic;
    surface.roughness = 1 - mix.smoothness;
    surface.occlusion = mix.occlusion;
#if defined(_ALPHATEST_ON)
    surface.coverage = SurfaceCoverage(geometry);
#endif
    return surface;
}

#endif
