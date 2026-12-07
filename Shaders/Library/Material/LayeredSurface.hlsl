// Layered surface

#ifndef INFINITY_LAYERED_SURFACE_INCLUDED
#define INFINITY_LAYERED_SURFACE_INCLUDED

#include "SurfaceData.hlsl"
#include "SurfaceBlend.hlsl"
#include "../Geometry/SurfaceGeometry.hlsl"

// The surface component of InfinityPipeline/LayeredSurface: two to four material layers (_LAYERS_3, _LAYERS_4), each
// painted over the layers below it by one channel of the vertex color or of the blend mask (_LAYER_BLEND_MASK): layer 1
// by R, layer 2 by G, layer 3 by B. _HEIGHT_BLEND sharpens the transitions by each layer's height (mask map B). Every
// layer reads its own UV scale and offset and one sampler, shared by its normal and mask maps. Layer mask map: R metallic,
// G occlusion, B height, A roughness.
#define SURFACE_ALPHA_CUTOFF _AlphaCutoff

SurfaceData EvaluateLayer(SurfaceGeometry geometry, Texture2D baseMap, SamplerState layerSampler, Texture2D normalMap, Texture2D maskMap,
    float4 scaleOffset, float4 color, float metallic, float roughness, float normalScale, float heightOffset, out float height)
{
    float2 uv = geometry.uv0 * scaleOffset.xy + scaleOffset.zw;
    float4 base = InfinitySampleSurface2D(baseMap, layerSampler, uv) * color;
    SurfaceData surface = InitSurfaceData(geometry.normalWS);
    surface.baseColor = base.rgb;
    surface.coverage = base.a;
    surface.metallic = metallic;
    surface.roughness = roughness;
    surface.specularLevel = _SpecularLevel;
    height = 0.5 + heightOffset;
#if defined(_LAYER_MASKMAPS)
    float4 mask = InfinitySampleSurface2D(maskMap, layerSampler, uv);
    surface.metallic *= mask.r;
    surface.occlusion = mask.g;
    surface.roughness *= mask.a;
    height = mask.b + heightOffset;
#endif
#if defined(_LAYER_NORMALMAPS)
    surface.normalWS = TangentToWorldNormal(geometry, UnpackNormalScale(InfinitySampleSurface2D(normalMap, layerSampler, uv), normalScale));
#endif
    return surface;
}

#define INFINITY_EVALUATE_LAYER(index, height) EvaluateLayer(geometry, _LayerMap##index, sampler_LayerMap##index, _LayerNormalMap##index, \
    _LayerMaskMap##index, _LayerMap##index##_ST, _LayerColor##index, _LayerMetallic##index, _LayerRoughness##index, _LayerNormalScale##index, \
    _LayerHeightOffset##index, height)

float SurfaceCoverage(SurfaceGeometry geometry)
{
    float2 uv = geometry.uv0 * _LayerMap0_ST.xy + _LayerMap0_ST.zw;
    return InfinitySampleSurface2D(_LayerMap0, sampler_LayerMap0, uv).a * _LayerColor0.a;
}

SurfaceData EvaluateSurface(SurfaceGeometry geometry)
{
    float4 heights = 0.5;
    SurfaceData layer0 = INFINITY_EVALUATE_LAYER(0, heights.x);
    SurfaceData layer1 = INFINITY_EVALUATE_LAYER(1, heights.y);
#if defined(_LAYERS_3) || defined(_LAYERS_4)
    SurfaceData layer2 = INFINITY_EVALUATE_LAYER(2, heights.z);
#endif
#if defined(_LAYERS_4)
    SurfaceData layer3 = INFINITY_EVALUATE_LAYER(3, heights.w);
#endif

#if defined(_LAYER_BLEND_MASK)
    float3 paint = InfinitySampleSurface2D(_LayerBlendMask, sampler_LayerBlendMask, geometry.uv0).rgb;
#else
    float3 paint = geometry.color.rgb;
#endif
#if !defined(_LAYERS_4)
    paint.b = 0;
#endif
#if !defined(_LAYERS_3) && !defined(_LAYERS_4)
    paint.g = 0;
#endif
    // The share of each layer that remains visible once the layers above it painted over it.
    float4 weights = float4((1 - paint.r) * (1 - paint.g) * (1 - paint.b), paint.r * (1 - paint.g) * (1 - paint.b), paint.g * (1 - paint.b), paint.b);
#if defined(_HEIGHT_BLEND)
    weights = HeightBlendWeights(weights, heights, _HeightTransition);
#endif

    // The weighted mean of the layers, one blend per layer.
    SurfaceData surface = layer0;
    float accumulated = weights.x + weights.y;
    surface = BlendSurface(surface, layer1, weights.y / max(accumulated, 1e-5));
#if defined(_LAYERS_3) || defined(_LAYERS_4)
    accumulated += weights.z;
    surface = BlendSurface(surface, layer2, weights.z / max(accumulated, 1e-5));
#endif
#if defined(_LAYERS_4)
    accumulated += weights.w;
    surface = BlendSurface(surface, layer3, weights.w / max(accumulated, 1e-5));
#endif
    // Alpha clipping reads the first layer's alpha, as SurfaceCoverage does for the depth and shadow passes.
    surface.coverage = layer0.coverage;
#if defined(_COATING)
    surface.coatMask = _CoatMask;
    surface.coatRoughness = _CoatRoughness;
#endif
    return surface;
}

#endif
