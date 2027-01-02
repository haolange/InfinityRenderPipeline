#ifndef INFINITY_VFX_DEFINES
#define INFINITY_VFX_DEFINES
#include "../Library/ShaderVariables.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
#if defined(HAVE_VFX_MODIFICATION)
#include "Packages/com.unity.visualeffectgraph/Shaders/VFXMatricesOverride.hlsl"
#endif
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/SpaceTransforms.hlsl"
#define UNITY_ACCESS_HYBRID_INSTANCED_PROP(name, type) name
#if USE_GEOMETRY_SHADER
#define CULL_VERTEX(output) return;
#else
#define CULL_VERTEX(output) { output.VFX_VARYING_POSCS.x = VFX_NAN; return output; }
#endif
#if HAS_STRIPS
#define HAS_STRIPS_DATA 1
#endif
#define FORCE_NORMAL_OUTPUT_UNLIT_VERTEX_SHADER 1
#define CameraBuffer Texture2D
#define VFXSamplerCameraBuffer VFXSampler2D
#define VFX_WRITE_RENDERING_LAYERS 0
#define VFX_NEEDS_POSWS_INTERPOLATOR 1
#ifndef INFINITY_SG_CORE
#define SHADERPASS_DEPTHNORMALSONLY 5
#define SHADERPASS_SHADOWS 3
#define SHADERPASS_MOTION_VECTORS 4
#endif
#endif
