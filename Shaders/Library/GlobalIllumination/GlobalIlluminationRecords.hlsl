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
    uint runtimeSurfelFirst;
    uint clusterCount;
};

struct ProbeSourceRecord
{
    uint reference;
    uint rays;
};

struct SurfelClusterRecord
{
    uint members;
    uint parent;
    uint radiance;
};

struct CellWallRecord
{
    uint normal0;
    uint offset0;
    uint normal1;
    uint offset1;
    uint normal2;
    uint offset2;
    uint readableLow;
    uint readableHigh;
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
#define PROBE_BRICK_WALLS (1u << 30)
#define CELL_WALL_OFFSET_BIAS 16.0
#define SURFEL_DISABLED (1u << 24)
#define SURFEL_RESIDENT_PROBE_REF (1u << 31)
#define SURFEL_SKY_TRANSFER_SCALE 0.3257
#define SURFEL_RADIUS_RANGE 4.0
// A runtime surfel slot (uint2): x = key (0: free); y = generation (bits 26-31) and the staged frame (the module's solve
// index) in which a trace or gather last used it (bits 0-25).
#define RUNTIME_SURFEL_GENERATION_SHIFT 26
#define RUNTIME_SURFEL_FRAME_MASK 0x3FFFFFFu
#define VISIBILITY_RUN_WEIGHT (1u << 20)
#define VISIBILITY_RUN_CONSTANT (1u << 21)
// ProbeSourceReference.Sky and Absorb.
#define PROBE_SOURCE_SKY 0x80000001u
#define PROBE_SOURCE_ABSORB 0x80000000u
// SurfelRecord.ownerFlags bits 0-23: SurfelOwner of the renderer and submesh the surfel lies on.
#define SURFEL_OWNER_MASK 0xFFFFFFu

#endif
