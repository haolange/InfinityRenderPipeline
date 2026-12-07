#ifndef INFINITY_SG_SHADING
#define INFINITY_SG_SHADING
// Pre-graph include of the lit color passes (GBuffer, Forward, lit translucent stages): the Surface shading model with
// no optical feature, the Standard surface every Infinity Lit graph is. Its environment queries back the graph's baked
// GI and reflection probe nodes (InfinitySGGraphFunctions.hlsl).
#define INFINITY_SG_BAKED_LIGHTING 1
#include "Packages/com.infinity.render-pipeline/Shaders/Library/Shading/SurfaceShading.hlsl"
#endif
