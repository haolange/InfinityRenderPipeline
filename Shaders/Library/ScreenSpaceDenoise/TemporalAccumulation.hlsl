#ifndef INFINITY_SCREEN_SPACE_TEMPORAL_ACCUMULATION
#define INFINITY_SCREEN_SPACE_TEMPORAL_ACCUMULATION
// Temporal accumulation shared by the screen-space signals (SSR, SSGI).
// Validity comes from shared HistoryDepthBuffer and HistoryGBufferB rather than per-effect history-age textures.

struct NeighborhoodMoments
{
    float4 mean;
    float4 minimum;
    float4 maximum;
};

// Mean and stddev of the samples, widened to include the center so the clip box never excludes the current value.
NeighborhoodMoments ResolveNeighborhoodMoments(float4 sum, float4 sumSquares, float count, float4 center, float clampScale)
{
    NeighborhoodMoments moments;
    moments.mean = sum / count;
    float4 stddev = sqrt(max(0, sumSquares / count - moments.mean * moments.mean));
    moments.minimum = min(moments.mean - clampScale * stddev, center);
    moments.maximum = max(moments.mean + clampScale * stddev, center);
    return moments;
}

// Variance clipping (Salvi 2016): moves the history toward the box center until it lies inside, instead of clamping
// each channel independently, which shifts hue.
float4 ClipHistoryToNeighborhood(float4 history, NeighborhoodMoments moments)
{
    float4 center = 0.5 * (moments.maximum + moments.minimum);
    float4 extents = max(0.5 * (moments.maximum - moments.minimum), 1e-5);
    float4 offset = history - center;
    float4 unit = abs(offset / extents);
    float maxUnit = max(max(unit.x, unit.y), max(unit.z, unit.w));
    return maxUnit > 1 ? center + offset / maxUnit : history;
}

// Normalized distance of a history candidate from the neighborhood, used to choose between reprojection candidates.
float NeighborhoodDistance(float4 value, NeighborhoodMoments moments)
{
    float4 extents = max(0.5 * (moments.maximum - moments.minimum), 1e-4);
    float4 unit = abs(value - moments.mean) / extents;
    return max(max(unit.x, unit.y), max(unit.z, unit.w));
}

float ScreenSpaceKarisLuma(float3 rgb)
{
    return dot(max(rgb, 0.0), float3(0.25, 0.5, 0.25));
}

float ScreenSpaceLuma(float3 rgb)
{
    return dot(max(rgb, 0.0), float3(0.2126, 0.7152, 0.0722));
}

float CompressRadianceLuma(float3 rgb)
{
    float y = ScreenSpaceKarisLuma(rgb);
    return y * rcp(1.0 + y);
}

// Karis-compressed YCoCg: Yc = Y/(1+Y) stays in [0, 1) and bijects valid non-negative RGB.
float3 CompressRadianceYCoCg(float3 rgb)
{
    float3 c = max(rgb, 0.0);
    float y = ScreenSpaceKarisLuma(c);
    float scale = rcp(1.0 + y);
    float co = 0.5 * (c.r - c.b);
    float cg = 0.5 * c.g - 0.25 * (c.r + c.b);
    return float3(y, co, cg) * scale;
}

// Inverse Karis-compressed YCoCg: clamps negative gamut corners and rescales if clamping raised luma above Y.
float3 DecompressRadianceYCoCg(float3 ycocg)
{
    float yc = clamp(ycocg.x, 0.0, 1.0 - 1e-4);
    float invScale = rcp(1.0 - yc);
    float y = yc * invScale;
    float co = ycocg.y * invScale;
    float cg = ycocg.z * invScale;
    float tmp = y - cg;
    float3 rgb = max(float3(tmp + co, y + cg, tmp - co), 0.0);
    float reconY = ScreenSpaceKarisLuma(rgb);
    if (reconY > 1e-6 && reconY > y)
    {
        rgb *= (y / reconY);
    }
    return rgb;
}

// Compressed luma lives in [0, 1), so variance <= 0.25 and stddev <= 0.5; encode stddev * 2 into R8_UNorm.
float EncodeCompressedVariance(float compressedVariance)
{
    return saturate(sqrt(max(compressedVariance, 0.0)) * 2.0);
}

float DecodeCompressedStdDev(float encoded)
{
    return saturate(encoded) * 0.5;
}
#endif
