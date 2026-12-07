#ifndef INFINITY_SG_MOTION_PASS
#define INFINITY_SG_MOTION_PASS
// MotionVectors of an Infinity Lit graph: jitter-free surface velocity.
MotionOutput frag(PackedVaryings packedInput)
{
    Varyings input = UnpackVaryings(packedInput);
    UNITY_SETUP_INSTANCE_ID(input);
    ApplyLODDither((uint2)input.positionCS.xy);
    EvaluateInfinitySurface(input);
    float4 currentClip, previousClip;
    InfinityMotionClip(input.positionWS, currentClip, previousClip);
    MotionOutput output;
    output.velocity = ObjectSurfaceVelocity(currentClip, previousClip, unity_MotionVectorsParams);
    return output;
}
#endif
