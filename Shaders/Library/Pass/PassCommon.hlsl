// Pass common

#ifndef INFINITY_PASS_COMMON_INCLUDED
#define INFINITY_PASS_COMMON_INCLUDED

// The prologue of every composed pass (Shaders/Composition/Passes.infinityshaderlib): the engine's per-draw constants,
// instancing and the mesh pipeline's procedural instance setup. The shading model, the material block, the geometry and
// surface components and the pass entry follow, in that order.

#include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
#include "../Common.hlsl"
#include "../ShaderVariables.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
#include "../GPUScene.hlsl"
#include "../MotionVectors.hlsl"

// The lightmapper's meta pass and terrain basemap generation draw outside the camera loop: no temporal mip bias.
#if defined(INFINITY_PASS_META) || defined(INFINITY_PASS_BASEMAP)
#undef InfinitySampleSurface2D
#define InfinitySampleSurface2D(Tex, Sampler, UV) (Tex).Sample(Sampler, UV)
#endif

// LOD cross-fade of a mesh-pipeline draw (INFINITY_LOD_DITHER); other draws and passes without the keyword skip it.
void ApplyLODDither(uint2 positionSS)
{
#if defined(INFINITY_LOD_DITHER) && defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
    LODDitheringTransition(positionSS, MeshInstanceFade(unity_InstanceID));
#endif
}

#endif
