#ifndef INFINITY_TRANSLUCENT_COORDINATES
#define INFINITY_TRANSLUCENT_COORDINATES
float _TranslucentPixelScale;

float2 TranslucentScreenPosition(float2 pixel)
{
    return _TranslucentPixelScale > 1 ? pixel * (_ScreenParams.xy / ceil(_ScreenParams.xy * 0.5)) : pixel;
}
#endif
