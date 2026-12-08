#ifndef INFINITY_SCREEN_SPACE_RAY_TRACE
#define INFINITY_SCREEN_SPACE_RAY_TRACE
#include "../../ScreenSpaceDepth.hlsl"
#include "../../HiZ.hlsl"
#include "../../Common.hlsl"
#include "../../Random.hlsl"
#include "../../MonteCarlo.hlsl"

// A screen-space ray is clipped to the view near/far slab, then to the screen and to raw depth.
// There is no world-space maximum distance. NDC z is interpolated across that clipped segment.
// SCREEN_TRACE_BEHIND keeps walking after the ray is past a surface. SCREEN_TRACE_TOWARD allows
// rays that move toward the camera (view +Z). Both flags are uniform for a dispatch.
#define SCREEN_TRACE_BEHIND 1u
#define SCREEN_TRACE_TOWARD 2u

float GetScreenFadeBord(float2 uv, float width)
{
    return saturate(min(min(uv.x, uv.y), min(1 - uv.x, 1 - uv.y)) / max(width, 1e-5));
}

struct ScreenSpaceRay
{
    float3 start;
    float3 delta;
    float pixelLength;
    bool valid;
};

// 0 hit, 1 left the screen or the clipped segment, 2 stopped behind a surface, 3 exhausted the step budget.
#define SCREEN_TRACE_EXIT_HIT 0
#define SCREEN_TRACE_EXIT_CLIP 1
#define SCREEN_TRACE_EXIT_BEHIND 2
#define SCREEN_TRACE_EXIT_BUDGET 3

struct ScreenSpaceHit
{
    float2 uv;
    float rawDepth;
    int exitReason;
};

bool ClipRange(float start, float delta, float low, float high, inout float t0, inout float t1)
{
    bool valid = true;
    if (abs(delta) <= 1e-8)
    {
        valid = start >= low && start <= high;
    }
    else
    {
        float a = (low - start) / delta;
        float b = (high - start) / delta;
        t0 = max(t0, min(a, b));
        t1 = min(t1, max(a, b));
        valid = t1 > t0;
    }
    return valid;
}

// Leaves the origin surface by 1cm, clips to the near/far view planes, then to UV and raw depth.
bool InitScreenSpaceRay(float3 originVS, float3 directionVS, float4x4 projection, out ScreenSpaceRay ray)
{
    ray = (ScreenSpaceRay)0;
    float dirLength = length(directionVS);
    bool valid = dirLength > 1e-6;
    float3 direction = valid ? directionVS / dirLength : float3(0, 0, 1);
    float3 origin = originVS + direction * 0.01;
    float t0 = 0;
    float t1 = 1e7;
    float nearZ = -View_DepthParameters.x;
    float farZ = -View_DepthParameters.y;
    if (abs(direction.z) <= 1e-8)
    {
        valid = valid && origin.z <= nearZ && origin.z >= farZ;
    }
    else
    {
        float tNear = (nearZ - origin.z) / direction.z;
        float tFar = (farZ - origin.z) / direction.z;
        t0 = max(t0, min(tNear, tFar));
        t1 = min(t1, max(tNear, tFar));
        valid = valid && t1 > max(t0, 0);
    }
    t0 = max(t0, 0);
    float4 startClip = mul(projection, float4(origin + direction * t0, 1));
    float4 endClip = mul(projection, float4(origin + direction * t1, 1));
    valid = valid && startClip.w > 1e-5 && endClip.w > 1e-5;
    float3 start = valid ? startClip.xyz / startClip.w : 0;
    float3 end = valid ? endClip.xyz / endClip.w : 0;
    start.xy = start.xy * 0.5 + 0.5;
    end.xy = end.xy * 0.5 + 0.5;
    float u0 = 0;
    float u1 = 1;
    valid = valid && ClipRange(start.x, end.x - start.x, 0, 1, u0, u1);
    valid = valid && ClipRange(start.y, end.y - start.y, 0, 1, u0, u1);
    valid = valid && ClipRange(start.z, end.z - start.z, 0, 1, u0, u1);
    float3 clippedStart = start + (end - start) * u0;
    float3 clippedEnd = start + (end - start) * u1;
    ray.start = clippedStart;
    ray.delta = clippedEnd - clippedStart;
    ray.valid = valid;
    return valid;
}

void ScreenTraceSize(Texture2D<float> surfaceDepth, float4 surfaceView, Texture2D<float> depthPyramid, float4 pyramidView,
    out uint2 fullSize, out uint mipCount)
{
    uint width, height, pyramidMips;
    depthPyramid.GetDimensions(0, width, height, pyramidMips);
    if (pyramidView.x > 0) pyramidMips = (uint)(1 + floor(log2(max(pyramidView.x, pyramidView.y))));
    surfaceDepth.GetDimensions(width, height);
    if (surfaceView.x > 0)
    {
        width = (uint)surfaceView.x;
        height = (uint)surfaceView.y;
    }
    fullSize = uint2(width, height);
    mipCount = pyramidMips + 1; // Level 0 is the original surface, before the quad reduction.
}

float LoadTraceDepth(Texture2D<float> surfaceDepth, Texture2D<float> pyramid, uint2 cell, uint level)
{
    return level == 0 ? surfaceDepth.Load(int3(cell, 0)).r : pyramid.Load(int3(cell, (int)level - 1)).r;
}

// 0 = the segment is strictly in front of the depth interval, 1 = it crosses that interval, 2 = it is strictly behind it.
// A full-resolution texel is an interval whose closest and furthest depths are the same value.
int ClassifyTraceCell(float z0, float z1, float closest, float furthest)
{
    int cls = 1;
#if UNITY_REVERSED_Z
    float closerRaw = max(z0, z1);
    float fartherRaw = min(z0, z1);
    if (fartherRaw > closest) cls = 0;
    else if (closerRaw < furthest) cls = 2;
#else
    float closerRaw = min(z0, z1);
    float fartherRaw = max(z0, z1);
    if (fartherRaw < closest) cls = 0;
    else if (closerRaw > furthest) cls = 2;
#endif
    return cls;
}

// A plane's raw depth is linear in screen position. Adjacent texels of one plane therefore form a depth step,
// and a discrete march can enter the next texel already behind it. k is a fraction of that step, not meters.
static const float kTraceRiserTolerance = 0.25;

bool DepthStepColinear(float a, float mid, float c)
{
    return abs(mid - lerp(a, c, 0.5)) <= kTraceRiserTolerance * abs(c - a) + 1e-5;
}

bool LoadTexelDepth(Texture2D<float> surface, uint2 fullSize, int2 texel, out float depth)
{
    depth = 0;
    bool inside = texel.x >= 0 && texel.y >= 0 && texel.x < (int)fullSize.x && texel.y < (int)fullSize.y;
    if (inside) depth = surface.Load(int3(texel, 0)).r;
    return inside;
}

// The segment is already behind this full-resolution texel. Accept it when the shared edge still lies on the
// depth interval of a locally planar neighbor, or (when thickness is permitted) within relativeThickness of eye depth.
bool AcceptDepthRiser(ScreenSpaceRay ray, float3 samplePos, uint2 cell, uint2 fullSize,
    Texture2D<float> surfaceDepth, float surface, float relativeThickness, bool allowThickness, out ScreenSpaceHit hit)
{
    hit = (ScreenSpaceHit)0;
    bool accepted = false;
    bool surfaceReal = !ScreenSpaceIsFarDepth(surface);
    if (surfaceReal)
    {
        float spanX = abs(ray.delta.x) * fullSize.x;
        float spanY = abs(ray.delta.y) * fullSize.y;
        bool alongX = spanX >= spanY && spanX > 1e-4;
        bool alongY = !alongX && spanY > 1e-4;
        int dir = 0;
        if (alongX) dir = ray.delta.x >= 0 ? 1 : -1;
        else if (alongY) dir = ray.delta.y >= 0 ? 1 : -1;
        float dC = surface;
        float dP = 0, dBack = 0, dForward = 0;
        int2 texel = int2(cell);
        int2 back = texel, further = texel, forward = texel;
        if (alongX)
        {
            back.x -= dir; further.x -= 2 * dir; forward.x += dir;
        }
        else if (alongY)
        {
            back.y -= dir; further.y -= 2 * dir; forward.y += dir;
        }
        bool hasP = (alongX || alongY) && LoadTexelDepth(surfaceDepth, fullSize, back, dP);
        bool hasBack = LoadTexelDepth(surfaceDepth, fullSize, further, dBack);
        bool hasForward = LoadTexelDepth(surfaceDepth, fullSize, forward, dForward);
        float2 lower, upper;
        HiZCellBounds(cell, fullSize, 0, lower, upper);
        float edge = 0, startAxis = 0, deltaAxis = 0;
        if (alongX)
        {
            edge = dir > 0 ? lower.x : upper.x;
            startAxis = ray.start.x;
            deltaAxis = ray.delta.x;
        }
        else if (alongY)
        {
            edge = dir > 0 ? lower.y : upper.y;
            startAxis = ray.start.y;
            deltaAxis = ray.delta.y;
        }
        float zBoundary = samplePos.z;
        if (abs(deltaAxis) > 1e-8)
            zBoundary = ray.start.z + ray.delta.z * clamp((edge - startAxis) / deltaAxis, 0, 1);
        bool between = hasP && zBoundary >= min(dP, dC) && zBoundary <= max(dP, dC);
        bool lineBack = hasP && hasBack && DepthStepColinear(dBack, dP, dC);
        bool lineForward = hasP && hasForward && DepthStepColinear(dP, dC, dForward);
        bool planarAccepted = between && (lineBack || lineForward);

        bool thicknessAccepted = false;
        if (allowThickness && relativeThickness > 0)
        {
            float surfaceEye = ScreenSpaceLinearEyeDepth(surface);
            float rayEye = ScreenSpaceLinearEyeDepth(samplePos.z);
            thicknessAccepted = rayEye >= surfaceEye && (rayEye - surfaceEye) <= relativeThickness * max(surfaceEye, 1e-5);
        }
        accepted = planarAccepted || thicknessAccepted;
    }
    if (accepted)
    {
        hit.uv = (float2(cell) + 0.5) / float2(fullSize);
        hit.rawDepth = surface;
        hit.exitReason = SCREEN_TRACE_EXIT_HIT;
    }
    return accepted;
}

bool WriteTraceHit(Texture2D<float> surfaceDepth, uint2 fullSize, float2 uv, out ScreenSpaceHit hit)
{
    hit = (ScreenSpaceHit)0;
    uint2 texel = min((uint2)(uv * float2(fullSize)), fullSize - 1);
    float surface = surfaceDepth.Load(int3(texel, 0)).r;
    bool found = !ScreenSpaceIsFarDepth(surface);
    if (found)
    {
        hit.uv = (float2(texel) + 0.5) / float2(fullSize);
        hit.rawDepth = surface;
    }
    return found;
}

bool RefineTraceCrossing(ScreenSpaceRay ray, float t0, float t1, uint binarySteps, bool startBehind, bool allowThickness,
    float relativeThickness, Texture2D<float> surfaceDepth, uint2 fullSize, out ScreenSpaceHit hit)
{
    float lo = t0;
    float hi = t1;
    // Zero binary steps keep the texel under the crossing sample.
    [loop]
    for (uint i = 0; i < binarySteps; ++i)
    {
        float mid = 0.5 * (lo + hi);
        float3 samplePos = ray.start + ray.delta * mid;
        uint2 texel = min((uint2)(samplePos.xy * float2(fullSize)), fullSize - 1);
        float surface = surfaceDepth.Load(int3(texel, 0)).r;
        int cls = ClassifyTraceCell(samplePos.z, samplePos.z, surface, surface);
        bool beforeSurface = startBehind ? (cls == 2) : (cls == 0);
        if (beforeSurface) lo = mid;
        else hi = mid;
    }
    // The last segment must still cross the texel it landed on. A silhouette whose depth only
    // overlapped the long stride is not a hit; the march then follows the trace-behind rule.
    float3 endPos = ray.start + ray.delta * hi;
    float3 startPos = ray.start + ray.delta * lo;
    uint2 endTexel = min((uint2)(endPos.xy * float2(fullSize)), fullSize - 1);
    float endSurface = surfaceDepth.Load(int3(endTexel, 0)).r;
    int endClass = ClassifyTraceCell(startPos.z, endPos.z, endSurface, endSurface);
    bool crossed = endClass == 1;
    hit = (ScreenSpaceHit)0;
    if (crossed) crossed = WriteTraceHit(surfaceDepth, fullSize, endPos.xy, hit);
    if (!crossed && endClass == 2)
    {
        float subThickness = relativeThickness;
        if (relativeThickness > 0 && !ScreenSpaceIsFarDepth(endSurface))
        {
            float subDelta = abs(ScreenSpaceLinearEyeDepth(endPos.z) - ScreenSpaceLinearEyeDepth(startPos.z));
            float surfaceEye = ScreenSpaceLinearEyeDepth(endSurface);
            subThickness = max(relativeThickness, min(0.25, subDelta / max(surfaceEye, 1e-4)));
        }
        crossed = AcceptDepthRiser(ray, endPos, endTexel, fullSize, surfaceDepth, endSurface, subThickness, allowThickness, hit);
    }
    return crossed;
}

// Ascend to a coarser Hi-Z mip only once the step leaves the parent cell boundary; jump +2 when crossing a 4x4
// grandparent cell after consecutive empty advances so long open rays converge at low step budgets without grid bands.
int NextHiZLevelAfterAdvance(int level, uint2 cell, uint2 nextCell, int maxLevel, uint consecutiveEmpty)
{
    int nextLevel;
    if (consecutiveEmpty >= 2u && any((cell >> 2) != (nextCell >> 2)))
    {
        nextLevel = min(level + 2, maxLevel);
    }
    else
    {
        bool crossedParent = any((cell >> 1) != (nextCell >> 1));
        nextLevel = crossedParent ? min(level + 1, maxLevel) : level;
    }
    return nextLevel;
}

// Geometric mip floor: keeps level 0 near the ray origin and scales minimum cell width with traveled L1
// distance so the remaining clipped screen segment always completes within the remaining iteration budget.
int ComputeHiZMinLevel(float traveledL1, float log2TotalL1, uint remainingIterations, int maxLevel)
{
    float clampedTraveled = max(traveledL1, 1.0);
    float effectiveSteps = max(1.0, (float)remainingIterations - 1.0);
    float growth = exp2(max(0.0, log2TotalL1 - log2(clampedTraveled)) / effectiveSteps) - 1.0;
    float requiredCell = clampedTraveled * growth;
    int minLevel;
    if (requiredCell <= 1.0)
    {
        minLevel = 0;
    }
    else
    {
        minLevel = min(maxLevel, (int)ceil(log2(requiredCell)));
    }
    return minLevel;
}

void AdvanceHiZCell(ScreenSpaceRay ray, uint2 cell, uint2 fullSize, float nextT, int maxLevel, uint consecutiveEmpty,
    bool allowAscend, inout float entryT, inout float t, inout bool walking, inout int level, inout int exitReason)
{
    entryT = nextT;
    t = nextT + (ray.pixelLength >= 1 ? 1e-3 / ray.pixelLength : 1);
    walking = t < 1;
    if (!walking)
    {
        exitReason = SCREEN_TRACE_EXIT_CLIP;
        return;
    }
    if (allowAscend)
    {
        uint2 nextCell = HiZCell(saturate(ray.start.xy + ray.delta.xy * t), fullSize, (uint)level);
        level = NextHiZLevelAfterAdvance(level, cell, nextCell, maxLevel, consecutiveEmpty);
    }
}

// Resolves a coarse Hi-Z cell overlap at level == minLevel > 0 against full-resolution depth without
// accepting silhouette bounding intervals as hits. Uses jittered intra-cell sampling to avoid coarse grid
// bands, symmetric front-face (0->2) and toward back-face (2->0) crossing detection, midpoint probing
// for narrow geometry inside large coarse cells, and binary refinement onto a full-resolution surface texel.
bool ResolveCoarseHiZCrossing(ScreenSpaceRay ray, float entryT, float nextT, float prevSampleT, bool prevInFront,
    int level, float jitter, bool toward, float relativeThickness, Texture2D<float> surfaceDepth, uint2 fullSize,
    out float sampleT, out int pointClass, out ScreenSpaceHit hit)
{
    hit = (ScreenSpaceHit)0;
    float cellSpan = max(nextT - entryT, 0.0);
    float cellEndT = nextT >= 1.0 ? 1.0 : max(entryT, nextT - min(0.5 * cellSpan, 0.25 / max(ray.pixelLength, 1.0)));
    sampleT = nextT >= 1.0 ? 1.0 : lerp(entryT, cellEndT, 1.0 - saturate(jitter));
    float3 samplePos = ray.start + ray.delta * sampleT;
    uint2 texel = min((uint2)(saturate(samplePos.xy) * float2(fullSize)), fullSize - 1);
    float surface = surfaceDepth.Load(int3(texel, 0)).r;
    pointClass = ClassifyTraceCell(samplePos.z, samplePos.z, surface, surface);
    bool surfaceReal = !ScreenSpaceIsFarDepth(surface);
    uint refineSteps = min((uint)max(level, 1), 8u);
    bool found = false;

    if (pointClass == 1 && surfaceReal)
    {
        found = WriteTraceHit(surfaceDepth, fullSize, saturate(samplePos.xy), hit);
    }
    else if (pointClass == 2)
    {
        if (prevInFront && surfaceReal)
        {
            found = RefineTraceCrossing(ray, prevSampleT, sampleT, refineSteps, false, true, relativeThickness, surfaceDepth, fullSize, hit);
        }
        else if (!prevInFront && surfaceReal)
        {
            float prevZ = ray.start.z + ray.delta.z * prevSampleT;
            if (ClassifyTraceCell(prevZ, samplePos.z, surface, surface) == 1)
            {
                float midT = 0.5 * (prevSampleT + sampleT);
                float3 midPos = ray.start + ray.delta * midT;
                uint2 midTexel = min((uint2)(saturate(midPos.xy) * float2(fullSize)), fullSize - 1);
                float midSurface = surfaceDepth.Load(int3(midTexel, 0)).r;
                if (ClassifyTraceCell(midPos.z, midPos.z, midSurface, midSurface) == 0)
                {
                    found = RefineTraceCrossing(ray, midT, sampleT, refineSteps, false, true, relativeThickness, surfaceDepth, fullSize, hit);
                }
            }
        }
        if (!found)
        {
            found = AcceptDepthRiser(ray, samplePos, texel, fullSize, surfaceDepth, surface, relativeThickness, !toward || prevInFront, hit);
        }
    }
    else if (pointClass == 0)
    {
        if (toward && !prevInFront)
        {
            found = RefineTraceCrossing(ray, prevSampleT, sampleT, refineSteps, true, false, relativeThickness, surfaceDepth, fullSize, hit);
        }
        else if (prevInFront && level >= 4)
        {
            float midT = 0.5 * (prevSampleT + sampleT);
            float3 midPos = ray.start + ray.delta * midT;
            uint2 midTexel = min((uint2)(saturate(midPos.xy) * float2(fullSize)), fullSize - 1);
            float midSurface = surfaceDepth.Load(int3(midTexel, 0)).r;
            if (ClassifyTraceCell(midPos.z, midPos.z, midSurface, midSurface) == 2 && !ScreenSpaceIsFarDepth(midSurface))
            {
                found = RefineTraceCrossing(ray, prevSampleT, midT, refineSteps, false, true, relativeThickness, surfaceDepth, fullSize, hit);
                if (!found && toward)
                {
                    found = RefineTraceCrossing(ray, midT, sampleT, refineSteps, true, false, relativeThickness, surfaceDepth, fullSize, hit);
                }
            }
        }
    }
    return found;
}

bool TraceScreenSpaceHiZ(float3 originVS, float3 directionVS, uint budget, float jitter, uint flags,
    float4x4 projection, Texture2D<float> surfaceDepth, float4 surfaceView, Texture2D<float> closestPyramid, float4 closestView,
    Texture2D<float> furthestPyramid, float relativeThickness, out ScreenSpaceHit hit)
{
    hit = (ScreenSpaceHit)0;
    bool found = false;
    int exitReason = SCREEN_TRACE_EXIT_CLIP;
    bool allow = (flags & SCREEN_TRACE_TOWARD) != 0 || directionVS.z <= 0;
    ScreenSpaceRay ray;
    bool valid = allow && InitScreenSpaceRay(originVS, directionVS, projection, ray);
    if (valid)
    {
        uint2 fullSize;
        uint mipCount;
        ScreenTraceSize(surfaceDepth, surfaceView, closestPyramid, closestView, fullSize, mipCount);
        int maxLevel = (int)mipCount - 1;
        ray.pixelLength = max(abs(ray.delta.x) * fullSize.x, abs(ray.delta.y) * fullSize.y);
        float l1PixelLength = abs(ray.delta.x) * fullSize.x + abs(ray.delta.y) * fullSize.y;
        float log2TotalL1 = log2(max(l1PixelLength, 1.0));
        bool behind = (flags & SCREEN_TRACE_BEHIND) != 0;
        // Depth increases toward the camera under reversed Z.
        bool toward = UNITY_REVERSED_Z ? ray.delta.z > 1e-6 : ray.delta.z < -1e-6;
        // A ray with almost no screen motion still has a depth segment, so it starts at the origin.
        float t = ray.pixelLength >= 1 ? min(1, (1.01 + saturate(jitter)) / ray.pixelLength) : 0;
        float entryT = t;
        float prevSampleT = t;
        bool prevInFront = !toward;
        int level = min(2, maxLevel);
        uint maxIterations = max(budget, 1u) * 4u;
        uint fineAllowance = min(maxIterations >> 2, 32u);
        uint pacingTrigger = max(8u, maxIterations >> 1);
        uint consecutiveSkip = 0u;
        uint stallCount = 0u;
        bool walking = true;
        // Trace-behind does not stop on a cell the ray has passed. Remember that full-resolution event so a later
        // budget or screen exit is not mistaken for a ray that was still in front of every surface.
        bool passedSurface = false;
        exitReason = SCREEN_TRACE_EXIT_BUDGET;
        [loop]
        for (uint iteration = 0; iteration < maxIterations && walking && !found; ++iteration)
        {
            float3 samplePos = ray.start + ray.delta * min(t, 1);
            walking = all(samplePos.xy >= 0) && all(samplePos.xy < 1);
            if (!walking)
            {
                exitReason = SCREEN_TRACE_EXIT_CLIP;
            }
            else
            {
                uint remainingIterations = maxIterations - iteration;
                int minLevel = 0;
                if (stallCount >= fineAllowance || remainingIterations <= pacingTrigger)
                {
                    minLevel = ComputeHiZMinLevel(t * l1PixelLength, log2TotalL1, remainingIterations, maxLevel);
                }
                if (level < minLevel)
                {
                    level = minLevel;
                }
                uint2 cell = HiZCell(samplePos.xy, fullSize, (uint)level);
                float2 lower, upper;
                HiZCellBounds(cell, fullSize, (uint)level, lower, upper);
                float2 boundary = float2(ray.delta.x >= 0 ? upper.x : lower.x, ray.delta.y >= 0 ? upper.y : lower.y);
                float tx = abs(ray.delta.x) > 1e-8 ? (boundary.x - samplePos.x) / ray.delta.x : 1e7;
                float ty = abs(ray.delta.y) > 1e-8 ? (boundary.y - samplePos.y) / ray.delta.y : 1e7;
                float nextT = min(1, t + max(1e-7, min(tx, ty)));
                // Bias the cell lookup past the boundary while keeping the depth interval contiguous.
                samplePos.z = ray.start.z + ray.delta.z * entryT;
                float endZ = ray.start.z + ray.delta.z * nextT;
                float closest = LoadTraceDepth(surfaceDepth, closestPyramid, cell, (uint)level);
                float furthest = level == 0 ? closest : LoadTraceDepth(surfaceDepth, furthestPyramid, cell, (uint)level);
                int cls = ClassifyTraceCell(samplePos.z, endZ, closest, furthest);
                if (cls == 0)
                {
                    // Guard against skipping a surface crossed between the previous point sample and this cell's entry.
                    if (toward && !prevInFront && prevSampleT < entryT)
                    {
                        found = RefineTraceCrossing(ray, prevSampleT, entryT, min((uint)max(level, 1), 8u), true, false, relativeThickness, surfaceDepth, fullSize, hit);
                        if (found)
                        {
                            walking = false;
                            exitReason = SCREEN_TRACE_EXIT_HIT;
                        }
                    }
                    if (!found)
                    {
                        // Strictly in front of every surface in this cell: advance at coarse level for both away and toward rays.
                        consecutiveSkip++;
                        prevInFront = true;
                        prevSampleT = nextT;
                        AdvanceHiZCell(ray, cell, fullSize, nextT, maxLevel, consecutiveSkip, true, entryT, t, walking, level, exitReason);
                    }
                }
                else if (cls == 1)
                {
                    consecutiveSkip = 0u;
                    stallCount++;
                    if (level > minLevel)
                    {
                        level--;
                    }
                    else if (level == 0)
                    {
                        if (!ScreenSpaceIsFarDepth(closest))
                        {
                            hit.uv = (float2(cell) + 0.5) / float2(fullSize);
                            hit.rawDepth = closest;
                            found = true;
                            walking = false;
                            exitReason = SCREEN_TRACE_EXIT_HIT;
                        }
                        else
                        {
                            prevInFront = true;
                            prevSampleT = nextT;
                            AdvanceHiZCell(ray, cell, fullSize, nextT, maxLevel, 0u, false, entryT, t, walking, level, exitReason);
                        }
                    }
                    else
                    {
                        float coarseSampleT;
                        int pointClass;
                        found = ResolveCoarseHiZCrossing(ray, entryT, nextT, prevSampleT, prevInFront, level, jitter,
                            toward, relativeThickness, surfaceDepth, fullSize, coarseSampleT, pointClass, hit);
                        if (found)
                        {
                            walking = false;
                            exitReason = SCREEN_TRACE_EXIT_HIT;
                        }
                        else if (!toward && pointClass == 2 && !behind)
                        {
                            walking = false;
                            exitReason = SCREEN_TRACE_EXIT_BEHIND;
                        }
                        else
                        {
                            if (!toward && pointClass == 2)
                            {
                                passedSurface = true;
                            }
                            prevInFront = (pointClass == 0);
                            prevSampleT = coarseSampleT;
                            AdvanceHiZCell(ray, cell, fullSize, nextT, maxLevel, 0u, false, entryT, t, walking, level, exitReason);
                        }
                    }
                }
                else
                {
                    // cls == 2: ray segment is strictly behind furthest in this cell.
                    if (prevInFront && prevSampleT < entryT)
                    {
                        found = RefineTraceCrossing(ray, prevSampleT, entryT, min((uint)max(level, 1), 8u), false, true, relativeThickness, surfaceDepth, fullSize, hit);
                        if (found)
                        {
                            walking = false;
                            exitReason = SCREEN_TRACE_EXIT_HIT;
                        }
                    }
                    if (!found)
                    {
                        if (level > minLevel)
                        {
                            bool skipCoarse = !prevInFront && (behind || toward);
                            if (!skipCoarse && (behind || toward) && !ScreenSpaceIsFarDepth(furthest))
                            {
                                float furthestEye = ScreenSpaceLinearEyeDepth(furthest);
                                float nearRaw = UNITY_REVERSED_Z ? max(samplePos.z, endZ) : min(samplePos.z, endZ);
                                float nearEye = ScreenSpaceLinearEyeDepth(nearRaw);
                                skipCoarse = relativeThickness > 0 && (nearEye - furthestEye) > relativeThickness * max(furthestEye, 1e-5);
                            }
                            if (skipCoarse)
                            {
                                if (!toward) passedSurface = true;
                                prevInFront = false;
                                prevSampleT = nextT;
                                consecutiveSkip++;
                                AdvanceHiZCell(ray, cell, fullSize, nextT, maxLevel, consecutiveSkip, true, entryT, t, walking, level, exitReason);
                            }
                            else
                            {
                                consecutiveSkip = 0u;
                                stallCount++;
                                level--;
                            }
                        }
                        else
                        {
                            uint2 riserTexel = level == 0 ? cell : min((uint2)(saturate(samplePos.xy) * float2(fullSize)), fullSize - 1);
                            float riserSurface = level == 0 ? closest : surfaceDepth.Load(int3(riserTexel, 0)).r;
                            ScreenSpaceHit riser = (ScreenSpaceHit)0;
                            bool accepted = AcceptDepthRiser(ray, samplePos, riserTexel, fullSize, surfaceDepth, riserSurface, relativeThickness, !toward || prevInFront, riser);
                            if (accepted)
                            {
                                hit = riser;
                                found = true;
                                walking = false;
                                exitReason = SCREEN_TRACE_EXIT_HIT;
                            }
                            else if (!behind && !toward)
                            {
                                walking = false;
                                exitReason = SCREEN_TRACE_EXIT_BEHIND;
                            }
                            else
                            {
                                if (!toward) passedSurface = true;
                                prevInFront = false;
                                prevSampleT = nextT;
                                consecutiveSkip++;
                                AdvanceHiZCell(ray, cell, fullSize, nextT, maxLevel, consecutiveSkip, true, entryT, t, walking, level, exitReason);
                            }
                        }
                    }
                }
            }
        }
        if (!found && passedSurface) exitReason = SCREEN_TRACE_EXIT_BEHIND;
    }
    hit.exitReason = found ? SCREEN_TRACE_EXIT_HIT : exitReason;
    return found;
}

// 2D march along the clipped segment. The stride is max(1, pixelLength / steps) pixels.
// A crossing is refined with binarySteps samples, then snapped to the surface texel.
bool TraceScreenSpaceLinear(float3 originVS, float3 directionVS, uint steps, uint binarySteps, float jitter, uint flags,
    float4x4 projection, Texture2D<float> surfaceDepth, float4 surfaceView, Texture2D<float> closestPyramid, float4 closestView,
    Texture2D<float> furthestPyramid, float relativeThickness, out ScreenSpaceHit hit)
{
    hit = (ScreenSpaceHit)0;
    bool found = false;
    int exitReason = SCREEN_TRACE_EXIT_CLIP;
    bool allow = (flags & SCREEN_TRACE_TOWARD) != 0 || directionVS.z <= 0;
    ScreenSpaceRay ray;
    bool valid = allow && InitScreenSpaceRay(originVS, directionVS, projection, ray);
    if (valid)
    {
        uint2 fullSize;
        uint mipCount;
        ScreenTraceSize(surfaceDepth, surfaceView, closestPyramid, closestView, fullSize, mipCount);
        // Both pyramids stay referenced in this kernel. The march itself reads full-resolution depth.
        float pyramidsLive = closestPyramid.Load(int3(0, 0, 0)) + furthestPyramid.Load(int3(0, 0, 0));
        ray.pixelLength = max(abs(ray.delta.x) * fullSize.x, abs(ray.delta.y) * fullSize.y);
        ray.pixelLength = isfinite(pyramidsLive) ? ray.pixelLength : 0;
        bool behind = (flags & SCREEN_TRACE_BEHIND) != 0;
        bool toward = UNITY_REVERSED_Z ? ray.delta.z > 1e-6 : ray.delta.z < -1e-6;
        steps = max(steps, 1u);
        // No screen motion still has a depth segment: test that one texel, then the march has nothing to do.
        if (ray.pixelLength < 1)
        {
            float z1 = ray.start.z + ray.delta.z;
            uint2 texel = min((uint2)(ray.start.xy * float2(fullSize)), fullSize - 1);
            float surface = surfaceDepth.Load(int3(texel, 0)).r;
            int cls = ClassifyTraceCell(ray.start.z, z1, surface, surface);
            if (cls == 1)
            {
                hit.uv = (float2(texel) + 0.5) / float2(fullSize);
                hit.rawDepth = surface;
                found = true;
                exitReason = SCREEN_TRACE_EXIT_HIT;
            }
            else exitReason = (!toward && cls == 2) ? SCREEN_TRACE_EXIT_BEHIND : SCREEN_TRACE_EXIT_CLIP;
        }
        float pixelT = ray.pixelLength >= 1 ? 1.0 / ray.pixelLength : 1;
        float stride = max(pixelT, 1.0 / steps);
        float t = min(1, pixelT * 1.01 + stride * saturate(jitter));
        float previous = 0;
        bool prevInFront = true;
        bool walking = !found && ray.pixelLength >= 1;
        bool passedSurface = false;
        if (walking) exitReason = SCREEN_TRACE_EXIT_BUDGET;
        [loop]
        for (uint i = 0; i < steps && walking && !found; ++i)
        {
            float3 samplePos = ray.start + ray.delta * t;
            walking = all(samplePos.xy >= 0) && all(samplePos.xy <= 1) && samplePos.z >= 0 && samplePos.z <= 1;
            if (!walking)
            {
                exitReason = SCREEN_TRACE_EXIT_CLIP;
            }
            else
            {
                uint2 texel = min((uint2)(samplePos.xy * float2(fullSize)), fullSize - 1);
                float surface = surfaceDepth.Load(int3(texel, 0)).r;
                float z0 = ray.start.z + ray.delta.z * previous;
                int cls = ClassifyTraceCell(z0, samplePos.z, surface, surface);
                bool crossedSurface = (cls == 1) || (cls == 2 && !toward && prevInFront && !ScreenSpaceIsFarDepth(surface));
                if (crossedSurface)
                    found = RefineTraceCrossing(ray, previous, t, binarySteps, toward, !toward, relativeThickness, surfaceDepth, fullSize, hit);
                if (!found && !toward && cls == 2 && relativeThickness > 0)
                {
                    float adaptiveThickness = relativeThickness;
                    if (!ScreenSpaceIsFarDepth(surface))
                    {
                        float stepEyeDelta = abs(ScreenSpaceLinearEyeDepth(samplePos.z) - ScreenSpaceLinearEyeDepth(z0));
                        float surfaceEye = ScreenSpaceLinearEyeDepth(surface);
                        adaptiveThickness = max(relativeThickness, min(0.25, stepEyeDelta / max(surfaceEye, 1e-4)));
                    }
                    ScreenSpaceHit riser = (ScreenSpaceHit)0;
                    if (AcceptDepthRiser(ray, samplePos, texel, fullSize, surfaceDepth, surface, adaptiveThickness, !toward, riser))
                    {
                        hit = riser;
                        found = true;
                    }
                }
                if (found) exitReason = SCREEN_TRACE_EXIT_HIT;
                if (!found && !toward && cls == 2) passedSurface = true;
                if (!found && !toward && cls == 2 && !behind)
                {
                    walking = false;
                    exitReason = SCREEN_TRACE_EXIT_BEHIND;
                }
                prevInFront = (cls == 0);
                previous = t;
                t += stride;
                walking = walking && t <= 1;
                if (!found && !walking && exitReason != SCREEN_TRACE_EXIT_BEHIND) exitReason = SCREEN_TRACE_EXIT_CLIP;
            }
        }
        if (!found && passedSurface) exitReason = SCREEN_TRACE_EXIT_BEHIND;
    }
    hit.exitReason = found ? SCREEN_TRACE_EXIT_HIT : exitReason;
    return found;
}
#endif
