#ifndef _Occlusion_
#define _Occlusion_

#include "Common.hlsl"
#include "../../Library/SpecularVisibility.hlsl"

float GTAO_Noise(uint2 pixelPosition)
{
    return frac(52.9829189 * frac(dot(pixelPosition, float2( 0.06711056, 0.00583715))));
}

float GTAO_Offsets(uint2 pixelPosition)
{
    return 0.25 * (float)((pixelPosition.y - pixelPosition.x) & 3);
}

// Evaluate the unobstructed integral for the same projected normal and slice.
// Finite angular sampling alone must not narrow the specular cone.
float2 IntegrateVisibilityArc(float2 horizons, float angle)
{
    float sine, cosine;
    sincos(angle, sine, cosine);
    float2 arc = -cos(2 * horizons - angle) + cosine + 2 * horizons * sine;
    return float2(0.25 * (arc.x + arc.y), cosine + angle * sine);
}

float2 GTAO(float roughness, int numRay, int numStep, float radius, float halfProjScale, float temporalOffset, float temporalDirection, float2 screenUV, uint2 pixelPosition, float3 viewPos, float3 viewDir, float3 viewNormal, float4 resolution, float4x4 matrix_InvProj, Texture2D DepthTexture, float4 textureView, SamplerState DepthSampler)
{
    // The squared distance falloff reaches zero at radius / sqrt(2).
    // Stratify quadratically so thin contacts are sampled even at low step counts.
    float inverseRangeSquared = 2 / (radius * radius);
    float projectionDepth = ViewIsOrthographic() ? 1 : max(-viewPos.z, 1e-5);
    float projectedRadius = min(radius * abs(halfProjScale) / projectionDepth, 512);
    float stepRadius = projectedRadius * 0.70710678 / (numStep * numStep);
    float noiseOffset = frac(GTAO_Offsets(pixelPosition) + temporalOffset);
    float noiseDirection = GTAO_Noise(pixelPosition) + temporalDirection;

    float2 integrals = 0;
    float2 specularMass = 0;
    float normalView = saturate(dot(viewNormal, viewDir));
    float alphaSquared = SpecularAlphaSquared(roughness);
    float vdirXYDot = dot(viewDir.xy, viewDir.xy);

    [loop]
    for (int i = 0; i < numRay; ++i)
    {
        float angle = (i + noiseDirection) * (Pi / (float)numRay);
        float3 sliceDir = float3(float2(cos(angle), sin(angle)), 0);

        half wallDarkeningCorrection = dot(viewNormal, cross(viewDir, sliceDir)) * vdirXYDot;
        wallDarkeningCorrection = wallDarkeningCorrection * wallDarkeningCorrection;

        float3 planeNormal = normalize(cross(sliceDir, viewDir));
        float3 planeTangent = cross(viewDir, planeNormal);
        float normalPlane = dot(viewNormal, planeNormal);
        float normalTangent = dot(viewNormal, planeTangent);
        float2 openCosines = float2(-normalTangent, normalTangent)
            * rsqrt(max(1e-12, normalView * normalView + normalTangent * normalTangent));
        float2 horizonCosines = -1;

        [loop]
        for (int j = 0; j < numStep; ++j)
        {
            float sampleIndex = j + noiseOffset;
            float sampleRadius = stepRadius * sampleIndex * sampleIndex;
            float2 uvOffset = (sliceDir.xy * resolution.zw) * max(sampleRadius, 1 + j);
            float4 uvSlice = screenUV.xyxy + float4(uvOffset.xy, -uvOffset);

            float3 positiveOffset = GetViewSpacePos(GetNDCPos(HalfResSourceUV(uvSlice.xy), DepthTexture.SampleLevel(DepthSampler, InfinityTextureUV(uvSlice.xy, textureView, 0), 0).r), matrix_InvProj) - viewPos;
            float3 negativeOffset = GetViewSpacePos(GetNDCPos(HalfResSourceUV(uvSlice.zw), DepthTexture.SampleLevel(DepthSampler, InfinityTextureUV(uvSlice.zw, textureView, 0), 0).r), matrix_InvProj) - viewPos;

            float2 distanceSquared = float2(dot(positiveOffset, positiveOffset), dot(negativeOffset, negativeOffset));
            float2 inverseLength = rsqrt(distanceSquared + 0.001);

            float2 falloff = saturate(distanceSquared * inverseRangeSquared);
            float2 sampleCosines = float2(dot(positiveOffset, viewDir), dot(negativeOffset, viewDir)) * inverseLength;

            float2 updatedCosines = max(horizonCosines, lerp(sampleCosines, horizonCosines, falloff));
            bool2 inside = bool2(all(uvSlice.xy >= 0) && all(uvSlice.xy < 1),
                                 all(uvSlice.zw >= 0) && all(uvSlice.zw < 1));
            horizonCosines = inside ? updatedCosines : horizonCosines;
        }

        float3 sliceNormal = viewNormal - planeNormal * normalPlane;
        specularMass += IntegrateSpecularSlice(horizonCosines, openCosines,
            normalView, normalTangent, normalPlane, alphaSquared);
        float sliceLength = length(sliceNormal) + 0.0001;
        float projectedCosine = clamp(dot(sliceNormal, viewDir) / sliceLength, -1, 1);
        float normalAngle = -sign(dot(sliceNormal, planeTangent)) * acos(projectedCosine);
        float2 horizons = acos(clamp(horizonCosines, -1, 1));
        horizons.x = normalAngle + max(-horizons.x - normalAngle, -Half_Pi);
        horizons.y = normalAngle + min(horizons.y - normalAngle, Half_Pi);

        integrals += (sliceLength + wallDarkeningCorrection) * IntegrateVisibilityArc(horizons, normalAngle);
    }

    float visibility = saturate(integrals.x / (float)numRay);
    float diffuseFraction = saturate(integrals.x / max(integrals.y, 1e-6));
    float specularFraction = saturate(specularMass.x / max(specularMass.y, 1e-6));
    return float2(visibility, lerp(specularFraction, diffuseFraction, alphaSquared));
}

#endif
