#include "TextureView.hlsl"
#include "FullScreenTriangle.hlsl"
#include "ShaderVariables.hlsl"

Texture2D<float> _InfinitySourceDepth;
Texture2D<float> _TranslucentHalfDepth;
Texture2D<float4> _TranslucentHalfColor;

float4 HalfVertex(uint vertexID : SV_VertexID) : SV_POSITION
{
    return FullScreenTrianglePosition(vertexID);
}

float HalfDepth(float4 position : SV_POSITION) : SV_Depth
{
    uint2 pixel = (uint2)position.xy;
    uint2 last = (uint2)_ScreenParams.xy - 1;
    uint2 origin = pixel * 2;
    float a = _InfinitySourceDepth[origin];
    float b = _InfinitySourceDepth[min(origin + uint2(1, 0), last)];
    float c = _InfinitySourceDepth[min(origin + uint2(0, 1), last)];
    float d = _InfinitySourceDepth[min(origin + 1, last)];
    // Both depth conventions retain one extreme on each checkerboard parity.
    return ((pixel.x ^ pixel.y) & 1) ? max(max(a, b), max(c, d)) : min(min(a, b), min(c, d));
}

float TranslucentEyeDepth(float raw)
{
    if (View_DepthParameters.z > 0)
        return lerp(View_DepthParameters.x, View_DepthParameters.y, View_DepthParameters.w > 0 ? 1 - raw : raw);
    return LinearEyeDepth(raw, _ZBufferParams);
}

struct HalfComposite
{
    float4 color : SV_Target0;
#if defined(INFINITY_WRITE_REACTIVE_MASK)
    float reactive : SV_Target1;
#endif
};

HalfComposite ResolveHalf(float4 position : SV_POSITION)
{
    uint2 size;
    InfinityGetDimensions(_TranslucentHalfColor, size.x, size.y);
    float2 uv = position.xy / _ScreenParams.xy;
    float2 coord = uv * size - 0.5;
    int2 base = (int2)floor(coord);
    float2 fraction = frac(coord);
    float reference = TranslucentEyeDepth(_InfinitySourceDepth[(uint2)position.xy]);
    float nearest = 1e30;
    float farthest = 0;
    float4 closestColor = 0;
    float4 filtered = 0;
    [unroll]
    for (int index = 0; index < 4; ++index)
    {
        int2 delta = int2(index & 1, index >> 1);
        int2 pixel = clamp(base + delta, 0, int2(size) - 1);
        float difference = abs(TranslucentEyeDepth(_TranslucentHalfDepth[pixel]) - reference);
        float4 sampleColor = _TranslucentHalfColor[pixel];
        float2 weight = lerp(1 - fraction, fraction, delta);
        filtered += weight.x * weight.y * sampleColor;
        if (difference < nearest)
        {
            nearest = difference;
            closestColor = sampleColor;
        }
        farthest = max(farthest, difference);
    }
    HalfComposite output;
    output.color = farthest < reference * 0.1 ? filtered : closestColor;
#if defined(INFINITY_WRITE_REACTIVE_MASK)
    output.reactive = saturate(max(output.color.a, max(output.color.r, max(output.color.g, output.color.b))));
#endif
    return output;
}
