// Unlit pass

#ifndef INFINITY_UNLIT_PASS_INCLUDED
#define INFINITY_UNLIT_PASS_INCLUDED

#include "../TranslucentCommon.hlsl"
#include "../TranslucentOutput.hlsl"

// Unity's unlit pass and the T2 stage of unlit surfaces: base color times coverage, straight alpha
// (Blend SrcAlpha OneMinusSrcAlpha on every target). In T2 the reactive mask is written with alpha 1, so it replaces the
// destination, and motion with alpha 0, so the motion of what lies behind stays.
struct UnlitFragmentOutput
{
    float4 color : SV_Target0;
#if defined(INFINITY_PASS_TRANSLUCENT_STAGE)
#if defined(INFINITY_WRITE_REACTIVE_MASK)
    float4 reactive : SV_Target1;
#endif
    float4 motion : INFINITY_MOTION_TARGET;
#endif
};

Varyings SurfaceVertex(Attributes input)
{
    return GeometryVertex(input);
}

UnlitFragmentOutput SurfaceFragment(Varyings input, bool frontFace : SV_IsFrontFace)
{
    SurfaceGeometry geometry = GeometryFragment(input, frontFace);
    SurfaceData surface = EvaluateSurface(geometry);
#if defined(_ALPHATEST_ON)
    clip(surface.coverage - SURFACE_ALPHA_CUTOFF);
#endif
    UnlitFragmentOutput output;
    output.color = float4(surface.emission, surface.coverage);
#if defined(INFINITY_PASS_TRANSLUCENT_STAGE)
#if defined(INFINITY_WRITE_REACTIVE_MASK)
    output.reactive = float4(TranslucentReactive(surface.coverage), 0, 0, 1);
#endif
    output.motion = 0;
#endif
    return output;
}

#endif
