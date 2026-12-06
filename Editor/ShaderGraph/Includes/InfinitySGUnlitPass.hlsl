#include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
#ifndef INFINITY_SG_UNLIT_PASS
#define INFINITY_SG_UNLIT_PASS
// The T2 stage of an Infinity Unlit graph: base color plus emission, straight alpha, with the reactive mask and motion.
#include "Packages/com.infinity.render-pipeline/Shaders/Library/TranslucentCommon.hlsl"
#include "Packages/com.infinity.render-pipeline/Shaders/Library/TranslucentOutput.hlsl"
struct InfinityUnlitOutput
{
    float4 color : SV_Target0;
#if defined(INFINITY_WRITE_REACTIVE_MASK)
    float reactive : SV_Target1;
#endif
    float2 motion : INFINITY_MOTION_TARGET;
};

InfinityUnlitOutput frag(PackedVaryings packedInput)
{
    Varyings input = UnpackVaryings(packedInput);
    UNITY_SETUP_INSTANCE_ID(input);
    InfinitySurface surface = EvaluateInfinitySurface(input);
    InfinityUnlitOutput output;
    output.color = float4(surface.baseColor + surface.emission, surface.alpha);
#if defined(INFINITY_WRITE_REACTIVE_MASK)
    output.reactive = TranslucentReactive(surface.alpha);
#endif
    float4 currentClip, previousClip;
    InfinityMotionClip(input.positionWS, currentClip, previousClip);
    output.motion = SurfaceVelocity(currentClip, previousClip);
    return output;
}
#endif
