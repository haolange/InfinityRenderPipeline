// Terrain geometry

#ifndef INFINITY_TERRAIN_GEOMETRY_INCLUDED
#define INFINITY_TERRAIN_GEOMETRY_INCLUDED

#include "../ShadowCaster.hlsl"
#include "SurfaceGeometry.hlsl"

// The geometry component of Unity terrain. The engine owns these bindings, so this component declares them itself (the
// one exception to composed components declaring no parameters): the per-terrain _Terrain constants, the instanced
// patch data and the heightmap and normal map. With instancing the vertex is a patch vertex placed from the heightmap;
// without it the engine supplies a regular mesh.
#if defined(UNITY_INSTANCING_ENABLED) && defined(_TERRAIN_INSTANCED_PERPIXEL_NORMAL)
#define INFINITY_TERRAIN_PERPIXEL_NORMAL
#endif

CBUFFER_START(_Terrain)
    float _NormalScale0, _NormalScale1, _NormalScale2, _NormalScale3;
    float _Metallic0, _Metallic1, _Metallic2, _Metallic3;
    float _Smoothness0, _Smoothness1, _Smoothness2, _Smoothness3;
    float4 _DiffuseRemapScale0, _DiffuseRemapScale1, _DiffuseRemapScale2, _DiffuseRemapScale3;
    float4 _MaskMapRemapOffset0, _MaskMapRemapOffset1, _MaskMapRemapOffset2, _MaskMapRemapOffset3;
    float4 _MaskMapRemapScale0, _MaskMapRemapScale1, _MaskMapRemapScale2, _MaskMapRemapScale3;
    float4 _Control_ST;
    float4 _Control_TexelSize;
    float _DiffuseHasAlpha0, _DiffuseHasAlpha1, _DiffuseHasAlpha2, _DiffuseHasAlpha3;
    float _LayerHasMask0, _LayerHasMask1, _LayerHasMask2, _LayerHasMask3;
    float4 _Splat0_ST, _Splat1_ST, _Splat2_ST, _Splat3_ST;
    float _HeightTransition;
    float _NumLayersCount;
#if defined(UNITY_INSTANCING_ENABLED)
    // (1 / width, 1 / height, 1 / (width - 1), 1 / (height - 1)) and (scale.x, scale.y / kMaxHeight, scale.z, 0).
    float4 _TerrainHeightmapRecipSize;
    float4 _TerrainHeightmapScale;
#endif
CBUFFER_END

#if defined(UNITY_INSTANCING_ENABLED)
Texture2D _TerrainHeightmapTexture;
Texture2D _TerrainNormalmapTexture;
SamplerState sampler_TerrainNormalmapTexture;

UNITY_INSTANCING_BUFFER_START(Terrain)
    // (xBase, yBase, skipScale, unused) of the patch.
    UNITY_DEFINE_INSTANCED_PROP(float4, _TerrainPatchInstanceData)
UNITY_INSTANCING_BUFFER_END(Terrain)
#endif

struct Attributes
{
    float4 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float2 uv0 : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct Varyings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS : TEXCOORD1;
    // xy: terrain UV (control map and lightmap source).
    float2 uv0 : TEXCOORD2;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

// A patch vertex placed from the heightmap, its normal and its terrain UV.
void TerrainInstancing(inout float3 positionOS, inout float3 normalOS, inout float2 uv)
{
#if defined(UNITY_INSTANCING_ENABLED)
    float4 instanceData = UNITY_ACCESS_INSTANCED_PROP(Terrain, _TerrainPatchInstanceData);
    float2 sampleCoords = (positionOS.xy + instanceData.xy) * instanceData.z;
    float height = UnpackHeightmap(_TerrainHeightmapTexture.Load(int3(sampleCoords, 0)));
    positionOS.xz = sampleCoords * _TerrainHeightmapScale.xz;
    positionOS.y = height * _TerrainHeightmapScale.y;
#if defined(INFINITY_TERRAIN_PERPIXEL_NORMAL)
    normalOS = float3(0, 1, 0);
#else
    normalOS = _TerrainNormalmapTexture.Load(int3(sampleCoords, 0)).rgb * 2 - 1;
#endif
    uv = sampleCoords * _TerrainHeightmapRecipSize.zw;
#endif
}

Varyings GeometryVertex(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    float3 positionOS = input.positionOS.xyz;
    float3 normalOS = input.normalOS;
    float2 uv = input.uv0;
    TerrainInstancing(positionOS, normalOS, uv);

    precise float3 positionWS = mul(UNITY_MATRIX_M, float4(positionOS, 1.0)).xyz;
    float3 normalWS = normalize(mul(normalOS, (float3x3)unity_WorldToObject));
#if defined(INFINITY_PASS_SHADOW)
    float4 positionCS = ShadowCasterClipPosition(positionWS, normalWS);
    // Pancake casters behind the near plane onto it, so terrain beyond the slice still casts.
#if UNITY_REVERSED_Z
    positionCS.z = min(positionCS.z, positionCS.w * UNITY_NEAR_CLIP_VALUE);
#else
    positionCS.z = max(positionCS.z, positionCS.w * UNITY_NEAR_CLIP_VALUE);
#endif
    output.positionCS = positionCS;
#else
    output.positionCS = mul(UNITY_MATRIX_VP, float4(positionWS, 1.0));
#endif
    output.positionWS = positionWS;
    output.normalWS = normalWS;
    output.uv0 = uv;
    return output;
}

SurfaceGeometry GeometryFragment(Varyings input, bool frontFace)
{
    UNITY_SETUP_INSTANCE_ID(input);
    SurfaceGeometry geometry = (SurfaceGeometry)0;
    geometry.positionCS = input.positionCS;
    geometry.positionSS = (uint2)input.positionCS.xy;
    geometry.positionWS = input.positionWS;
    geometry.viewWS = normalize(ViewPositionWS() - input.positionWS);
    geometry.viewDepth = -mul(Matrix_WorldToView, float4(input.positionWS, 1.0)).z;
    geometry.frontFace = frontFace;
    geometry.renderingLayer = asuint(unity_RenderingLayer.x);
    geometry.uv0 = input.uv0;
    geometry.lightmapUV = input.uv0 * unity_LightmapST.xy + unity_LightmapST.zw;
    geometry.color = 1;
#if defined(INFINITY_TERRAIN_PERPIXEL_NORMAL)
    float2 sampleCoords = (input.uv0 / _TerrainHeightmapRecipSize.zw + 0.5) * _TerrainHeightmapRecipSize.xy;
    float3 normalOS = normalize(_TerrainNormalmapTexture.Sample(sampler_TerrainNormalmapTexture, sampleCoords).rgb * 2 - 1);
    geometry.normalWS = normalize(mul(normalOS, (float3x3)unity_WorldToObject));
#else
    geometry.normalWS = normalize(input.normalWS);
#endif
    // A terrain neither rotates nor scales, so its object axes are world axes. The splat normal maps follow Unity's
    // terrain frame: tangent -(Z x N), bitangent N x (Z x N).
    float3 tangentWS = normalize(cross(float3(0, 0, 1), geometry.normalWS) + 1e-6);
    geometry.tangentWS = -tangentWS;
    geometry.bitangentWS = cross(geometry.normalWS, tangentWS);
    return geometry;
}

#endif
