// Wind deformation

#ifndef INFINITY_WIND_DEFORMATION_INCLUDED
#define INFINITY_WIND_DEFORMATION_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Macros.hlsl"

// The wind of the scene (WindModule, one directional and up to four spherical Unity WindZones) bending mesh surfaces with
// the _WIND feature. The pipeline binds this record for every pass; the deformation reads the material's Wind
// parameters, which the composition declares.

// The record's sphere arrays hold four zones (WindModule.MaxSpheres).
#define WIND_MAX_SPHERES 4

// C# WindUniform (Runtime/Scene/World/WindModule.cs, GPU-RECORD marker): this frame's zones and the previous frame's, so
// motion vectors see the previous deformation.
cbuffer WindUniform
{
    // Directional zone: xyz = direction times main strength, w = turbulence.
    float4 g_WindDirectional;
    // x = pulse magnitude, y = pulse frequency (Hz), z = gust wave number (radians per meter), w = time (seconds, wrapped).
    float4 g_WindParameters;
    // Spherical zones: xyz = center, w = radius.
    float4 g_WindSpheres[4];
    // x = main strength, y = turbulence, z = pulse magnitude, w = pulse frequency (Hz).
    float4 g_WindSphereParameters[4];
    // Gust wave number (radians per meter) of each spherical zone.
    float4 g_WindSphereWaveNumbers;
    float4 g_WindPreviousDirectional;
    float4 g_WindPreviousParameters;
    float4 g_WindPreviousSpheres[4];
    float4 g_WindPreviousSphereParameters[4];
    float4 g_WindPreviousSphereWaveNumbers;
    // x = spherical zones this frame, y = the previous frame's; zw unused.
    float4 g_WindCounts;
};

// One frame of the record.
struct WindFrame
{
    float4 directional;
    float4 parameters;
    float4 spheres[WIND_MAX_SPHERES];
    float4 sphereParameters[WIND_MAX_SPHERES];
    float4 sphereWaveNumbers;
    uint sphereCount;
};

WindFrame CurrentWindFrame()
{
    WindFrame frame;
    frame.directional = g_WindDirectional;
    frame.parameters = g_WindParameters;
    [unroll]
    for (uint i = 0; i < WIND_MAX_SPHERES; ++i)
    {
        frame.spheres[i] = g_WindSpheres[i];
        frame.sphereParameters[i] = g_WindSphereParameters[i];
    }
    frame.sphereWaveNumbers = g_WindSphereWaveNumbers;
    frame.sphereCount = (uint)g_WindCounts.x;
    return frame;
}

WindFrame PreviousWindFrame()
{
    WindFrame frame;
    frame.directional = g_WindPreviousDirectional;
    frame.parameters = g_WindPreviousParameters;
    [unroll]
    for (uint i = 0; i < WIND_MAX_SPHERES; ++i)
    {
        frame.spheres[i] = g_WindPreviousSpheres[i];
        frame.sphereParameters[i] = g_WindPreviousSphereParameters[i];
    }
    frame.sphereWaveNumbers = g_WindPreviousSphereWaveNumbers;
    frame.sphereCount = (uint)g_WindCounts.y;
    return frame;
}

// The phase (radians) of an oscillation of the frequency at the time, reduced to one period so sin stays in its
// accurate range over the whole wind clock.
float WindCycle(float frequency, float time)
{
    return TWO_PI * frac(frequency * time);
}

// A gust factor in [1, 1 + magnitude]: a pulse of the zone's frequency that travels along the wind (phase is the
// distance along it times the zone's wave number, in radians).
float WindGust(float magnitude, float frequency, float time, float phase)
{
    return 1.0 + magnitude * (0.5 + 0.5 * sin(WindCycle(frequency, time) - phase));
}

// The wind at a world position: direction times strength with its gusts, and the turbulence of the zones there. A
// directional zone's turbulence blows even when its main strength is zero.
float3 WindAt(WindFrame frame, float3 positionWS, out float turbulence)
{
    float time = frame.parameters.w;
    float3 wind = 0.0;
    turbulence = frame.directional.w;
    float strength = length(frame.directional.xyz);
    if (strength > 0.0)
    {
        float3 direction = frame.directional.xyz / strength;
        wind += frame.directional.xyz * WindGust(frame.parameters.x, frame.parameters.y, time, dot(positionWS, direction) * frame.parameters.z);
    }
    [loop]
    for (uint i = 0; i < frame.sphereCount; ++i)
    {
        float3 offset = positionWS - frame.spheres[i].xyz;
        float range = length(offset);
        float falloff = saturate(1.0 - range / max(frame.spheres[i].w, 1e-4));
        if (falloff > 0.0 && range > 1e-4)
        {
            float4 zone = frame.sphereParameters[i];
            wind += offset / range * (zone.x * falloff * WindGust(zone.z, zone.w, time, range * frame.sphereWaveNumbers[i]));
            turbulence += zone.y * falloff;
        }
    }
    return wind;
}

// The deformed world position of a vertex whose object pivot (the object's origin) is pivotWS, in one frame. The trunk
// leans away from the wind with the square of the height above the pivot and keeps the vertex's distance to it;
// vertex color R swings branches along the wind with a phase offset by G; B flutters leaves along the normal with the
// turbulence plus the wind strength. The displacement is clamped to _WindMaxDisplacement (MaterialRouteUtility rejects a
// negative or non-finite bound). Every pass computes it from the same inputs, precise, so the depth prepass and the
// passes that test it with ZTest Equal agree.
float3 WindDeform(WindFrame frame, float3 positionWS, float3 pivotWS, float3 normalWS, float4 color)
{
    float turbulence;
    float3 wind = WindAt(frame, pivotWS, turbulence);
    float time = frame.parameters.w;
    precise float3 local = positionWS - pivotWS;
    float radius = length(local);
    float height = max(local.y, 0.0) / max(_WindTrunkHeight, 1e-3);
    float3 lean = float3(wind.x, 0.0, wind.z) * (_WindTrunkBend * height * height);
    precise float3 leaned = local + lean;
    precise float3 bent = leaned * (radius / max(length(leaned), 1e-5));

    // The phase varies per branch (G) and per object (its pivot), so a forest does not sway in step.
    float phase = color.g * TWO_PI + dot(pivotWS, float3(0.731, 0.0, 0.517));
    float branch = sin(WindCycle(_WindBranchFrequency, time) + phase);
    float leaf = sin(WindCycle(_WindLeafFrequency, time) + 3.7 * phase + dot(positionWS, float3(1.31, 0.97, 1.13)));
    precise float3 displacement = bent - local
        + wind * (color.r * _WindBranchAmplitude * branch)
        + normalWS * (color.b * _WindLeafAmplitude * (turbulence + length(wind)) * leaf);
    float magnitude = length(displacement);
    if (magnitude > _WindMaxDisplacement)
    {
        displacement *= _WindMaxDisplacement / magnitude;
    }
    precise float3 deformed = positionWS + displacement;
    return deformed;
}

#endif
