// Mesh geometry

#ifndef INFINITY_MESH_GEOMETRY_INCLUDED
#define INFINITY_MESH_GEOMETRY_INCLUDED

#include "../ShadowCaster.hlsl"
#include "SurfaceGeometry.hlsl"
#if defined(_WIND)
#include "WindDeformation.hlsl"
#endif

// The geometry component of mesh surfaces: renderers and the mesh pipeline's procedural instances (GPUScene.hlsl sets
// the instance's matrices, rendering layer and previous transform). A vertex input exists when a stage requires it
// (INFINITY_ATTRIBUTE_*) or when a required fragment input derives from it (INFINITY_VARYING_*).

#if defined(INFINITY_ATTRIBUTE_NORMAL) || defined(INFINITY_VARYING_NORMAL_WS) || defined(INFINITY_VARYING_TANGENT_WS) || defined(INFINITY_PASS_SHADOW)
#define INFINITY_MESH_NORMAL
#endif
#if defined(INFINITY_ATTRIBUTE_TANGENT) || defined(INFINITY_VARYING_TANGENT_WS)
#define INFINITY_MESH_TANGENT
#endif
#if defined(INFINITY_ATTRIBUTE_UV0) || defined(INFINITY_VARYING_UV0)
#define INFINITY_MESH_UV0
#endif
#if defined(INFINITY_ATTRIBUTE_UV1) || defined(INFINITY_VARYING_UV1)
#define INFINITY_MESH_UV1
#endif
#if defined(INFINITY_ATTRIBUTE_UV2) || defined(INFINITY_VARYING_UV2)
#define INFINITY_MESH_UV2
#endif
#if defined(INFINITY_ATTRIBUTE_UV3) || defined(INFINITY_VARYING_UV3)
#define INFINITY_MESH_UV3
#endif
#if defined(INFINITY_ATTRIBUTE_COLOR) || defined(INFINITY_VARYING_COLOR)
#define INFINITY_MESH_COLOR
#endif

struct Attributes
{
    float4 positionOS : POSITION;
#if defined(INFINITY_MESH_NORMAL)
    float3 normalOS : NORMAL;
#endif
#if defined(INFINITY_MESH_TANGENT)
    float4 tangentOS : TANGENT;
#endif
#if defined(INFINITY_MESH_UV0)
    float2 uv0 : TEXCOORD0;
#endif
#if defined(INFINITY_MESH_UV1)
    float2 uv1 : TEXCOORD1;
#endif
#if defined(INFINITY_MESH_UV2)
    float2 uv2 : TEXCOORD2;
#endif
#if defined(INFINITY_MESH_UV3)
    float2 uv3 : TEXCOORD3;
#endif
#if defined(INFINITY_ATTRIBUTE_PREVIOUSPOSITION)
    // Unity writes the previous frame's skinned or deformed position here when unity_MotionVectorsParams.x > 0.
    float3 previousPositionOS : TEXCOORD4;
#endif
#if defined(INFINITY_MESH_COLOR)
    float4 color : COLOR;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct Varyings
{
    float4 positionCS : SV_POSITION;
#if defined(INFINITY_VARYING_POSITION_WS)
    float3 positionWS : TEXCOORD0;
#endif
#if defined(INFINITY_VARYING_NORMAL_WS)
    float3 normalWS : TEXCOORD1;
#endif
#if defined(INFINITY_VARYING_TANGENT_WS)
    // xyz tangent, w bitangent sign including the transform's handedness.
    float4 tangentWS : TEXCOORD2;
#endif
#if defined(INFINITY_VARYING_UV0) || defined(INFINITY_VARYING_UV1)
    float4 uv01 : TEXCOORD3;
#endif
#if defined(INFINITY_VARYING_UV2) || defined(INFINITY_VARYING_UV3)
    float4 uv23 : TEXCOORD4;
#endif
#if defined(INFINITY_VARYING_COLOR)
    float4 color : TEXCOORD5;
#endif
#if defined(INFINITY_VARYING_MOTION)
    // Unjittered current and previous clip positions in the sampled framebuffer convention (MotionVectors.hlsl).
    float4 currentPositionCS : TEXCOORD6;
    float4 previousPositionCS : TEXCOORD7;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

Varyings GeometryVertex(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);

    precise float3 positionWS = mul(UNITY_MATRIX_M, float4(input.positionOS.xyz, 1.0)).xyz;
#if defined(INFINITY_MESH_NORMAL)
    float3 normalWS = normalize(mul(input.normalOS, (float3x3)unity_WorldToObject));
#endif
#if defined(_WIND)
    // The geometry requires the normal and color under _WIND (Shaders/Composition/Geometry.infinityshaderlib). The pivot is
    // the object's origin; the normal keeps its undeformed direction.
    positionWS = WindDeform(CurrentWindFrame(), positionWS, UNITY_MATRIX_M._m03_m13_m23, normalWS, input.color);
#endif
#if defined(INFINITY_PASS_SHADOW)
    output.positionCS = ShadowCasterClipPosition(positionWS, normalWS);
#else
    output.positionCS = mul(UNITY_MATRIX_VP, float4(positionWS, 1.0));
#endif
#if defined(INFINITY_VARYING_POSITION_WS)
    output.positionWS = positionWS;
#endif
#if defined(INFINITY_VARYING_NORMAL_WS)
    output.normalWS = normalWS;
#endif
#if defined(INFINITY_VARYING_TANGENT_WS)
    output.tangentWS = float4(normalize(mul((float3x3)UNITY_MATRIX_M, input.tangentOS.xyz)), input.tangentOS.w * (unity_WorldTransformParams.w >= 0 ? 1 : -1));
#endif
#if defined(INFINITY_VARYING_UV0) || defined(INFINITY_VARYING_UV1)
    float2 uv0 = 0;
    float2 uv1 = 0;
#if defined(INFINITY_MESH_UV0)
    uv0 = input.uv0;
#endif
#if defined(INFINITY_MESH_UV1)
    uv1 = input.uv1;
#endif
    output.uv01 = float4(uv0, uv1);
#endif
#if defined(INFINITY_VARYING_UV2) || defined(INFINITY_VARYING_UV3)
    float2 uv2 = 0;
    float2 uv3 = 0;
#if defined(INFINITY_MESH_UV2)
    uv2 = input.uv2;
#endif
#if defined(INFINITY_MESH_UV3)
    uv3 = input.uv3;
#endif
    output.uv23 = float4(uv2, uv3);
#endif
#if defined(INFINITY_VARYING_COLOR)
    output.color = input.color;
#endif
#if defined(INFINITY_VARYING_MOTION)
    float3 previousPositionOS = input.positionOS.xyz;
#if defined(INFINITY_ATTRIBUTE_PREVIOUSPOSITION)
    previousPositionOS = unity_MotionVectorsParams.x > 0 ? input.previousPositionOS : previousPositionOS;
#endif
    // Homogeneous: an entity without an accepted previous transform has a zero matrix (GPUScene.hlsl), so w = 0 and the
    // velocity is the reject marker (MotionVectors.hlsl).
    float4 previousPositionWS = mul(unity_MatrixPreviousM, float4(previousPositionOS, 1.0));
#if defined(_WIND)
    // The previous frame's wind about the previous pivot.
    previousPositionWS.xyz = WindDeform(PreviousWindFrame(), previousPositionWS.xyz, unity_MatrixPreviousM._m03_m13_m23, normalWS, input.color) * previousPositionWS.w;
#endif
    output.currentPositionCS = mul(Matrix_ViewFlipYProj, float4(positionWS, 1.0));
    output.previousPositionCS = mul(Matrix_LastViewFlipYProj, previousPositionWS);
#endif
    return output;
}

SurfaceGeometry GeometryFragment(Varyings input, bool frontFace)
{
    UNITY_SETUP_INSTANCE_ID(input);
    SurfaceGeometry geometry = (SurfaceGeometry)0;
    geometry.positionCS = input.positionCS;
    geometry.positionSS = (uint2)input.positionCS.xy;
    geometry.frontFace = frontFace;
    geometry.renderingLayer = asuint(unity_RenderingLayer.x);
    geometry.normalWS = float3(0, 0, 1);
    geometry.tangentWS = float3(1, 0, 0);
    geometry.bitangentWS = float3(0, 1, 0);
    geometry.color = 1;
#if defined(INFINITY_VARYING_POSITION_WS)
    geometry.positionWS = input.positionWS;
    geometry.viewWS = normalize(ViewPositionWS() - input.positionWS);
    geometry.viewDepth = -mul(Matrix_WorldToView, float4(input.positionWS, 1.0)).z;
#endif
#if defined(INFINITY_VARYING_NORMAL_WS)
    geometry.normalWS = normalize(input.normalWS) * (frontFace ? 1 : -1);
#endif
#if defined(INFINITY_VARYING_TANGENT_WS)
    geometry.tangentWS = normalize(input.tangentWS.xyz);
    geometry.bitangentWS = cross(geometry.normalWS, geometry.tangentWS) * input.tangentWS.w * (frontFace ? 1 : -1);
#endif
#if defined(INFINITY_VARYING_UV0) || defined(INFINITY_VARYING_UV1)
    geometry.uv0 = input.uv01.xy;
    geometry.uv1 = input.uv01.zw;
#if !defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
    geometry.lightmapUV = input.uv01.zw * unity_LightmapST.xy + unity_LightmapST.zw;
#endif
#endif
#if defined(INFINITY_VARYING_UV2) || defined(INFINITY_VARYING_UV3)
    geometry.uv2 = input.uv23.xy;
    geometry.uv3 = input.uv23.zw;
#endif
#if defined(INFINITY_VARYING_COLOR)
    geometry.color = input.color;
#endif
    return geometry;
}

#endif
