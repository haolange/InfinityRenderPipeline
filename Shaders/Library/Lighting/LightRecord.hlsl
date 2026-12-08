#ifndef INFINITY_LIGHT_RECORD
#define INFINITY_LIGHT_RECORD
// Light record. Must match C# LightRecord (Runtime/RendererCore/LightPipeline/LightElement.cs, GPU-RECORD marker).
// There is no shape enum: a shape is a combination of flags and shape parameters.
//   directional                       LIGHT_FLAG_DIRECTIONAL; shape.w = tan(sun half angle)
//   punctual / sphere / line / tube   no spot or planar flag; shape.x = radius, shape.z = length along right
//   cone / pyramid / box spot         LIGHT_FLAG_SPOT_*; cone angles in forward.w / right.w, pyramid tangents and box
//                                     size in area.xy; cone and pyramid may carry a spherical source (shape.x)
//   rect                              LIGHT_FLAG_PLANAR, area.xy = size, area.zw = barn door cos / length
//   disk                              LIGHT_FLAG_PLANAR, area.xy = 0, shape.x = radius
//   disk + cone                       LIGHT_FLAG_PLANAR | LIGHT_FLAG_SPOT_CONE, shape.x = radius, shape.y = shifted apex offset

#define LIGHT_FLAG_SHADOW 1
#define LIGHT_FLAG_CONTACT 2
#define LIGHT_FLAG_VOLUMETRIC 4
#define LIGHT_FLAG_SHADOWMASK 8
#define LIGHT_FLAG_BAKED 16
#define LIGHT_FLAG_DIRECTIONAL 32
#define LIGHT_FLAG_SPOT_CONE 64
#define LIGHT_FLAG_SPOT_PYRAMID 128
#define LIGHT_FLAG_SPOT_BOX 256
#define LIGHT_FLAG_PLANAR 512

#define SHADOW_FILTER_HARD 0
#define SHADOW_FILTER_PCF 1
#define SHADOW_FILTER_PCSS 2
#define SHADOW_FILTER_VSM 3
#define SHADOW_FILTER_EVSM 4

struct LightRecord
{
    float4 radiance;
    float4 positionRange;
    float4 forward;
    float4 right;
    float4 shape;
    float4 area;
    float4 weights;
    float4 misc;
    float4 shadowAtlasRect;
    int lightLayer;
    int flags;
    int shadowMatrixIndex;
    int shadowSliceCount;
    int shadowFilter;
    int visibleLightIndex;
    int bakedVisibilitySlot;
    int cookieIndex;
};

bool LightHasFlag(LightRecord light, int flag) { return (light.flags & flag) != 0; }
bool IsDirectionalLight(LightRecord light) { return LightHasFlag(light, LIGHT_FLAG_DIRECTIONAL); }
bool IsPlanarLight(LightRecord light) { return LightHasFlag(light, LIGHT_FLAG_PLANAR); }
bool IsRectLight(LightRecord light) { return IsPlanarLight(light) && light.area.x > 0 && light.area.y > 0; }

// Unit vector from a surface toward a directional light.
float3 DirectionalLightL(LightRecord light) { return -light.forward.xyz; }
float3 LightUp(LightRecord light) { return cross(light.forward.xyz, light.right.xyz); }

float LightDiffuseWeight(LightRecord light) { return light.weights.x; }
float LightSpecularWeight(LightRecord light) { return light.weights.y; }
float LightShadowStrength(LightRecord light) { return light.misc.x; }
// 1 inside a local light's shadow distance (its own, or the asset's), falling to 0 as the light's nearest point reaches it
// (ShadowAllocator.ShadowDistanceFade); 1 for directional lights.
// It fades the realtime shadow, never the authored LightShadowStrength: toward baked visibility on surfaces (1 for a
// local light, which reads no shadowmask), toward unshadowed in volumes.
float LightShadowDistanceFade(LightRecord light) { return light.misc.y; }
// A packed local shadow's shadow distance (InfinityAdditionalLightData.ResolveShadowDistance); 0 for other records.
float LightShadowDistance(LightRecord light) { return light.misc.w; }

// Contact (screen-space traced) shadows of local lights: record.misc.z is the light's bit in the contact mask, -1
// without one. The mask holds 24 light bits and the occlusion strength in bits 24..31 (ContactShadowAllocation.cs).
#define CONTACT_SHADOW_LIGHT_MASK 0x00FFFFFFu
int LightContactShadowBit(LightRecord light) { return (int)light.misc.z; }

float ContactShadowFromMask(LightRecord light, uint contactMask)
{
    int bit = LightContactShadowBit(light);
    float shadow = 1.0;
    if (bit >= 0)
    {
        if (((contactMask >> (uint)bit) & 1u) != 0u)
            shadow = 1.0 - (contactMask >> 24) / 255.0;
    }
    return shadow;
}

// Realtime radiance; zero when the direct contribution is baked into the lightmaps.
float3 LightRadiance(LightRecord light)
{
    return LightHasFlag(light, LIGHT_FLAG_BAKED) ? 0 : light.radiance.rgb;
}

float3 VolumeLightRadiance(LightRecord light)
{
    return LightHasFlag(light, LIGHT_FLAG_VOLUMETRIC) ? light.radiance.rgb * light.weights.z : 0;
}

float VolumeShadowWeight(LightRecord light, float shadow)
{
    return lerp(1.0, shadow, light.weights.w);
}

// Windowed inverse-square falloff (Karis 2013). Box spots are collimated and use only the range window.
float DistanceAttenuation(float distance, float range)
{
    float invRange = rcp(max(range, 1e-4));
    float d = saturate(1.0 - pow(distance * invRange, 4.0));
    return d * d * rcp(max(distance * distance, 1e-4));
}

float RangeWindow(float distance, float range)
{
    float d = saturate(1.0 - pow(distance * rcp(max(range, 1e-4)), 4.0));
    return d * d;
}

// Angular window of the spot shapes; 1 for lights without a spot flag. positionWS is the shaded point.
float SpotWindow(LightRecord light, float3 positionWS)
{
    float3 fromLight = positionWS - light.positionRange.xyz;
    float3 forward = light.forward.xyz;
    float window = 1;
    if (LightHasFlag(light, LIGHT_FLAG_SPOT_CONE))
    {
        if (IsPlanarLight(light) && dot(fromLight, forward) <= 0)
        {
            window = 0;
        }
        else
        {
            float3 fromApex = fromLight + forward * light.shape.y;
            float cosAngle = dot(normalize(fromApex), forward);
            float angular = saturate((cosAngle - light.forward.w) * light.right.w);
            window = angular * angular;
        }
    }
    else
    {
        float z = dot(fromLight, forward);
        if (LightHasFlag(light, LIGHT_FLAG_SPOT_PYRAMID))
        {
            float x = dot(fromLight, light.right.xyz);
            float y = dot(fromLight, LightUp(light));
            window = z > 0 && abs(x) <= z * light.area.x && abs(y) <= z * light.area.y ? 1 : 0;
        }
        else if (LightHasFlag(light, LIGHT_FLAG_SPOT_BOX))
        {
            float x = dot(fromLight, light.right.xyz);
            float y = dot(fromLight, LightUp(light));
            window = z > 0 && abs(x) <= 0.5 * light.area.x && abs(y) <= 0.5 * light.area.y ? 1 : 0;
        }
    }
    return window;
}
#endif
