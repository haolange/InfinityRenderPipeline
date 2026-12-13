#ifndef INFINITY_SKY_ROTATION_INCLUDED
#define INFINITY_SKY_ROTATION_INCLUDED

// The active Sky Light's yaw about +Y, applied to a world direction before the sky is read (SkyLightState.rotationRadians):
// the one rotation every sky reader uses, the cameras' (ViewUniform.hlsl) and the global illumination solver's.
float3 RotateSkyDirectionYaw(float3 directionWS, float sinYaw, float cosYaw)
{
    return float3(directionWS.x * cosYaw - directionWS.z * sinYaw, directionWS.y, directionWS.x * sinYaw + directionWS.z * cosYaw);
}

#endif
