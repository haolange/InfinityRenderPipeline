// Surfel capture pass

#ifndef INFINITY_SURFEL_CAPTURE_PASS_INCLUDED
#define INFINITY_SURFEL_CAPTURE_PASS_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
#include "../GlobalIllumination/GlobalIlluminationCommon.hlsl"

// SurfelCapture: the global illumination material capture (GlobalIlluminationCapturePass, and the bake's material
// evaluation). One point per captured surfel, drawn procedurally into the surfel state targets at the surfel's texel. The
// fragment evaluates the surface at the surfel's capture record (texture coordinate, vertex color, its position and normal),
// its maps filtered over the surfel's footprint, and writes the diffuse reflectance (base color times one minus metallic,
// clamped to 0.95 and sRGB-encoded as the cooked values are) and the emission.

// Two uint4 per point from GlobalIlluminationCaptureFirst: (surfel index, page coordinate (PageAddress.Pack), u, v as
// float bits), (texture footprint as float bits, RGBA8 vertex color, 0, 0).
StructuredBuffer<uint4> SRV_GlobalIlluminationCapturePoints;
StructuredBuffer<SurfelRecord> SRV_GlobalIlluminationSurfels;
uint GlobalIlluminationCaptureFirst;
// xy = surfel state target size in texels.
float4 GlobalIlluminationCaptureTarget;

struct SurfelCaptureAttributes
{
    uint vertexID : SV_VertexID;
};

struct SurfelCaptureVaryings
{
    float4 positionCS : SV_POSITION;
    nointerpolation uint capturePoint : TEXCOORD0;
};

SurfelCaptureVaryings SurfelCaptureVertex(SurfelCaptureAttributes input)
{
    uint capturePoint = GlobalIlluminationCaptureFirst + input.vertexID;
    uint surfelIndex = SRV_GlobalIlluminationCapturePoints[capturePoint * 2u].x;
    float2 texel = float2(SurfelStateTexel(surfelIndex)) + 0.5;
    float2 ndc = texel / GlobalIlluminationCaptureTarget.xy * 2.0 - 1.0;
#if UNITY_UV_STARTS_AT_TOP
    ndc.y = -ndc.y;
#endif
    SurfelCaptureVaryings output;
    output.positionCS = float4(ndc, 0.5, 1.0);
    output.capturePoint = capturePoint;
    return output;
}

struct SurfelCaptureTargets
{
    float4 albedo : SV_Target0;
    float4 emission : SV_Target1;
};

SurfelCaptureTargets SurfelCaptureFragment(SurfelCaptureVaryings input)
{
    uint4 head = SRV_GlobalIlluminationCapturePoints[input.capturePoint * 2u];
    uint4 tail = SRV_GlobalIlluminationCapturePoints[input.capturePoint * 2u + 1u];
    SurfelRecord surfel = SRV_GlobalIlluminationSurfels[head.x];
    float3 normal = SurfelNormal(surfel);
    float3 tangent = normalize(abs(normal.y) < 0.99 ? cross(float3(0, 1, 0), normal) : cross(float3(1, 0, 0), normal));
    s_SurfelCaptureFootprint = asfloat(tail.x);

    SurfaceGeometry geometry = (SurfaceGeometry)0;
    geometry.positionCS = input.positionCS;
    geometry.positionWS = SurfelPosition(surfel, UnpackPageCoord(head.y));
    geometry.uv0 = float2(asfloat(head.z), asfloat(head.w));
    geometry.normalWS = normal;
    geometry.tangentWS = tangent;
    geometry.bitangentWS = cross(normal, tangent);
    geometry.color = float4(tail.y & 0xFFu, (tail.y >> 8) & 0xFFu, (tail.y >> 16) & 0xFFu, tail.y >> 24) / 255.0;
    geometry.frontFace = true;
    SurfaceData surface = EvaluateSurface(geometry);

    SurfelCaptureTargets output;
    float3 reflectance = min(saturate(surface.baseColor * (1.0 - surface.metallic)), 0.95);
    output.albedo = float4(LinearToSRGB(reflectance), 1.0);
    output.emission = float4(max(surface.emission, 0.0), 1.0);
    return output;
}

#endif
