#ifndef _PointShadowFaceInclude
#define _PointShadowFaceInclude

// The cube face of a point light toward L (from the light), in the local shadow order +X, -X, +Y, -Y, +Z, -Z.
int SelectPointShadowFace(float3 L)
{
    float3 a = abs(L);
    int face = 0;
    if (a.x >= a.y && a.x >= a.z)
    {
        face = L.x >= 0.0 ? 0 : 1;
    }
    else if (a.y >= a.z)
    {
        face = L.y >= 0.0 ? 2 : 3;
    }
    else face = L.z >= 0.0 ? 4 : 5;
    return face;
}

#endif
