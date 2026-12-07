// Motion pass

#ifndef INFINITY_MOTION_PASS_INCLUDED
#define INFINITY_MOTION_PASS_INCLUDED

// MotionVectors: the object motion of a moving renderer or mesh instance; Force No Motion (unity_MotionVectorsParams.y
// of 0) writes zero.

Varyings SurfaceVertex(Attributes input)
{
    return GeometryVertex(input);
}

MotionOutput SurfaceFragment(Varyings input, bool frontFace : SV_IsFrontFace)
{
    SurfaceGeometry geometry = GeometryFragment(input, frontFace);
    ApplyLODDither(geometry.positionSS);
    MotionOutput output;
    output.velocity = ObjectSurfaceVelocity(input.currentPositionCS, input.previousPositionCS, unity_MotionVectorsParams);
    return output;
}

#endif
