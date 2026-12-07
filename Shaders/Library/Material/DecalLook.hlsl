// Decal look

#ifndef INFINITY_DECAL_LOOK_INCLUDED
#define INFINITY_DECAL_LOOK_INCLUDED

#include "SurfaceData.hlsl"

// Which surface attributes a decal changes (InfinityPipeline/Decal _AffectBaseColor, _AffectNormal, _AffectMaterial;
// DecalRecord.layerAndAffect.y for clustered decals).
#define DECAL_AFFECT_BASE_COLOR 1u
#define DECAL_AFFECT_NORMAL     2u
#define DECAL_AFFECT_MATERIAL   4u

// The look of a decal at one point, shared by the drawn passes of InfinityPipeline/Decal (DBuffer, direct GBuffer) and by
// clustered decals: each path encodes or blends the same values. Each weight is the decal's coverage where it affects
// that attribute, zero where it does not.
struct DecalLook
{
    // Base color darkened by the mask occlusion (G).
    float3 baseColor;
    // The decal normal in world space: the tangent normal in the projector frame.
    float3 normalWS;
    float roughness;
    float metallic;
    float specularLevel;
    // Opacity times base map alpha times the angle fade, before the affect choices.
    float coverage;
    float baseColorWeight;
    float normalWeight;
    // Coverage times the mask's material opacity (B).
    float materialWeight;
};

uint DecalAffectMask(float affectBaseColor, float affectNormal, float affectMaterial)
{
    return (affectBaseColor > 0.5 ? DECAL_AFFECT_BASE_COLOR : 0u)
        | (affectNormal > 0.5 ? DECAL_AFFECT_NORMAL : 0u)
        | (affectMaterial > 0.5 ? DECAL_AFFECT_MATERIAL : 0u);
}

// baseColor: linear color with opacity in alpha. baseSample and maskSample are white without their maps (mask: R metallic
// scale, G occlusion, B material opacity, A roughness scale); normalTS is (0, 0, 1) without a normal map. The projector
// frame maps tangent x to its right axis, y to its forward axis (object +Z, the projected v) and z to its up axis.
DecalLook ComposeDecalLook(float4 baseColor, float4 baseSample, float4 maskSample, float3 normalTS,
    float3 rightWS, float3 forwardWS, float3 upWS, float roughness, float metallic, float specularLevel, float fade, uint affectMask)
{
    DecalLook look;
    look.baseColor = baseColor.rgb * baseSample.rgb * maskSample.g;
    look.normalWS = normalize(normalTS.x * rightWS + normalTS.y * forwardWS + normalTS.z * upWS);
    look.roughness = roughness * maskSample.a;
    look.metallic = metallic * maskSample.r;
    look.specularLevel = specularLevel;
    look.coverage = saturate(baseColor.a * baseSample.a * fade);
    look.baseColorWeight = (affectMask & DECAL_AFFECT_BASE_COLOR) != 0u ? look.coverage : 0.0;
    look.normalWeight = (affectMask & DECAL_AFFECT_NORMAL) != 0u ? look.coverage : 0.0;
    look.materialWeight = (affectMask & DECAL_AFFECT_MATERIAL) != 0u ? look.coverage * maskSample.b : 0.0;
    return look;
}

// The decal over the material surface: each attribute moves toward the decal by its weight.
void BlendDecalLook(DecalLook look, inout SurfaceData surface)
{
    surface.baseColor = lerp(surface.baseColor, look.baseColor, look.baseColorWeight);
    if (look.normalWeight > 0.0)
    {
        surface.normalWS = normalize(lerp(surface.normalWS, look.normalWS, look.normalWeight));
    }
    surface.roughness = lerp(surface.roughness, look.roughness, look.materialWeight);
    surface.metallic = lerp(surface.metallic, look.metallic, look.materialWeight);
    surface.specularLevel = lerp(surface.specularLevel, look.specularLevel, look.materialWeight);
}

#endif
