#ifndef _LightingInclude
#define _LightingInclude

#include "Lighting/LightRecord.hlsl"
#include "Lighting/LightLoopUniform.hlsl"

StructuredBuffer<LightRecord> g_LightRecordBuffer;

#include "Lighting/LightLoop.hlsl"
#include "Lighting/PointShadowFace.hlsl"

#endif
