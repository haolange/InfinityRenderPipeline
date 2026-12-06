// Surface data

#ifndef INFINITY_SURFACE_DATA_INCLUDED
#define INFINITY_SURFACE_DATA_INCLUDED

// The material stage's result: what a surface component writes, what decals, layers and terrain splats blend, and what a
// shading model prepares its ShadingData from. An optical feature's fields exist only in the variants whose material
// local keyword enables it, so a blend or decal never touches state a variant does not have.
struct SurfaceData
{
    float3 baseColor;
    float metallic;
    // Perceptual roughness in [0, 1].
    float roughness;
    // Dielectric reflectance at normal incidence, 0.08 * specularLevel (0.5 gives 0.04).
    float specularLevel;
    float3 normalWS;
    // Material occlusion; it scales indirect diffuse only.
    float occlusion;
    float3 emission;
    // Opacity of a translucent surface and the alpha clip input.
    float coverage;
    // Share of a translucent surface's diffuse replaced by the refracted scene behind it, tinted by the base color.
    float transmittance;
#if defined(_ANISOTROPY)
    // [-1, 1]: positive stretches the highlight along tangentWS, negative across it.
    float anisotropy;
    float3 tangentWS;
#endif
#if defined(_COATING)
    float coatMask;
    float coatRoughness;
#endif
#if defined(_SHEEN)
    float3 sheenColor;
    float sheenRoughness;
#endif
#if defined(_SUBSURFACE_SCREENSPACE) || defined(_SUBSURFACE_PREINTEGRATED)
    // Diffusion profile of the pipeline asset, 1..15.
    uint diffusionProfile;
#endif
#if defined(_SUBSURFACE_PREINTEGRATED)
    // Surface curvature (1 / radius, world units) for the pre-integrated table.
    float curvature;
#endif
#if defined(_TRANSMISSION)
    // Diffuse transmission tint of a thin sheet lit from behind.
    float3 transmissionColor;
#endif
#if defined(_MULTILOBE)
    // A second GGX lobe at secondLobeRoughnessScale of the roughness, mixed in by secondLobeMix.
    float secondLobeRoughnessScale;
    float secondLobeMix;
#endif
#if defined(_IRIDESCENCE)
    // Thin-film strength and normalized film thickness in [0, 1].
    float iridescence;
    float iridescenceThickness;
#endif
#if defined(INFINITY_SHADING_FIBER)
    // Fiber direction from root to tip, cuticle tilt in radians, multiple-scattering and transmission weights.
    float3 fiberTangentWS;
    float fiberShift;
    float fiberScatter;
    float fiberTransmission;
#endif
};

// The neutral surface every component starts from: a mid-grey dielectric facing normalWS.
SurfaceData InitSurfaceData(float3 normalWS)
{
    SurfaceData surface = (SurfaceData)0;
    surface.baseColor = 0.5;
    surface.roughness = 0.5;
    surface.specularLevel = 0.5;
    surface.normalWS = normalWS;
    surface.occlusion = 1;
    surface.coverage = 1;
    return surface;
}

#endif
