#ifndef INFINITY_GLOBAL_ILLUMINATION_RECORDS_INCLUDED
#define INFINITY_GLOBAL_ILLUMINATION_RECORDS_INCLUDED

// GPU records of global illumination (Runtime/GlobalIllumination/Core/GlobalIlluminationRecords.cs).

struct ProbePageRecord
{
    uint coordPacked;
    uint indexBase;
    uint surfelBase;
    uint surfelCount;
    uint runBase;
    uint runCount;
    uint cellRangeBase;
    uint dependencyBase;
    uint seamBase;
    uint seamCount;
    uint brickBase;
    uint flags;
};

struct ProbeBrickRecord
{
    uint sourceBase;
    uint packed;
    uint boundaryLow;
    uint boundaryHigh;
};

struct SurfelRecord
{
    uint positionXY;
    uint positionZRadius;
    uint normalOct;
    uint ownerFlags;
    uint probeRef0;
    uint probeRef1;
    uint probeRef2;
    uint probeRef3;
    uint probeWeights;
    uint skyTransfer;
};

struct SurfelCaptureRecord
{
    float u;
    float v;
    float uvDensity;
    uint vertexColor;
};

struct SurfelVisibilityRun
{
    uint lightIndex;
    uint offset;
    uint countState;
    uint pageSlot;
};

struct ProbeSeamRecord
{
    uint destinationTexel;
    uint source;
};

struct ReflectionCaptureRecord
{
    float centerX;
    float centerY;
    float centerZ;
    float influenceRadius;
    float boxMinX;
    float boxMinY;
    float boxMinZ;
    uint bindingBase;
    float boxMaxX;
    float boxMaxY;
    float boxMaxZ;
    uint resolution;
};

struct ReflectionBinding
{
    uint surfelReference;
    uint detail;
};

struct GlobalIlluminationShadowView
{
    float4x4 worldToShadow;
    float4 tileRect;
    float4 parameters;
};

#define PROBE_PAGE_SHADING_RESIDENT 1u
#define PROBE_PAGE_TRANSPORT_RESIDENT 2u
#define SURFEL_DISABLED (1u << 24)
#define SURFEL_RESIDENT_PROBE_REF (1u << 31)
#define SURFEL_SKY_TRANSFER_SCALE 0.3257
#define SURFEL_RADIUS_RANGE 4.0
#define VISIBILITY_RUN_WEIGHT (1u << 20)
#define VISIBILITY_RUN_CONSTANT (1u << 21)
#define PROBE_SOURCE_SKY 0xFFFFFFFFu
#define PROBE_SOURCE_ABSORB 0xFFFFFFFEu

#endif
