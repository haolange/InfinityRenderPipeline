#ifndef INFINITY_VFX_COMMON
#define INFINITY_VFX_COMMON
#include "VFXDefines.hlsl"
#include "../Library/ShadowCaster.hlsl"
#if defined(INFINITY_PARTICLE_LIT)
#include "../Library/MotionVectors.hlsl"
#include "../Library/Geometry/SurfaceGeometry.hlsl"
#include "../Library/Shading/SurfaceShading.hlsl"
#if VFX_BLENDMODE_ADD
#define INFINITY_TRANSLUCENT_ADDITIVE
#endif
#include "../Library/Pass/TranslucentShading.hlsl"
#elif defined(_VOLUMETRIC_FOG) || defined(_AERIAL_PERSPECTIVE)
#include "../Library/TranslucentCommon.hlsl"
#endif
#include "../Library/TranslucentCoordinates.hlsl"

#ifndef INFINITY_SG_CORE
float3 GetCurrentViewPosition() { return ViewPositionWS(); }
bool IsPerspectiveProjection() { return View_DepthParameters.z == 0; }
#endif
#if defined(HAVE_VFX_MODIFICATION) && !defined(SHADER_STAGE_COMPUTE)
float4x4 VFXGetObjectToWorldMatrix() { return GetSGVFXUnityObjectToWorld(); }
float4x4 VFXGetWorldToObjectMatrix() { return GetSGVFXUnityWorldToObject(); }
#else
float4x4 VFXGetObjectToWorldMatrix() { return UNITY_MATRIX_M; }
float4x4 VFXGetWorldToObjectMatrix() { return UNITY_MATRIX_I_M; }
#endif
float3x3 VFXGetWorldToViewRotMatrix() { return (float3x3)Matrix_WorldToView; }
float4x4 VFXGetViewToWorldMatrix() { return Matrix_ViewToWorld; }
float3 VFXGetViewWorldPosition() { return ViewPositionWS(); }
float3 VFXGetCameraWorldDirection() { return -Matrix_WorldToView[2].xyz; }
float3 VFXTransformPositionWorldToView(float3 position) { return mul(Matrix_WorldToView, float4(position, 1)).xyz; }
float3 VFXTransformPositionWorldToCameraRelative(float3 position) { return position; }
float4 VFXTransformPositionWorldToClip(float3 position) { return mul(UNITY_MATRIX_VP, float4(position, 1)); }
float4 VFXTransformPositionWorldToNonJitteredClip(float3 position) { return mul(Matrix_ViewFlipYProj, float4(position, 1)); }
float4 VFXTransformPositionWorldToPreviousClip(float3 position) { return mul(Matrix_LastViewFlipYProj, float4(position, 1)); }
float4 VFXTransformPositionObjectToClip(float3 position) { return VFXTransformPositionWorldToClip(TransformObjectToWorld(position)); }
float4 VFXTransformPositionObjectToNonJitteredClip(float3 position) { return VFXTransformPositionWorldToNonJitteredClip(TransformObjectToWorld(position)); }
float3 VFXTransformPreviousObjectToWorld(float3 position) { return mul(unity_MatrixPreviousM, float4(position, 1)).xyz; }
float4 VFXTransformPositionObjectToPreviousClip(float3 position) { return VFXTransformPositionWorldToPreviousClip(VFXTransformPreviousObjectToWorld(position)); }
float4x4 GetNonJitteredViewProjMatrix(int eye) { return Matrix_ViewFlipYProj; }
float3 GetWorldStereoOffset() { return 0; }
float2 VFXGetNormalizedScreenSpaceUV(float4 position) { return position.xy / _ScreenParams.xy; }
void VFXEncodeMotionVector(float2 velocity, out float4 output) { output = float4(velocity * 0.5, 0, 0); }
void VFXApplyShadowBias(inout float4 clip, inout float3 position, float3 normal) { clip = ShadowCasterClipPosition(position, normal); }
void VFXApplyShadowBias(inout float4 clip, inout float3 position) { clip = ShadowCasterClipPosition(position, 0); }
#if USE_SOFT_PARTICLE
Texture2D<float> _DepthTexture;
float VFXSampleDepth(float4 position) { return _DepthTexture.Load(int3(TranslucentScreenPosition(position.xy), 0)); }
#endif

// Infinity shades in scene-linear units and exposes no screen-space AO for translucent receivers.
#ifdef VFX_VARYING_PS_INPUTS
void VFXTransformPSInputs(inout VFX_VARYING_PS_INPUTS input) {}
float4 VFXApplyPreExposure(float4 color, VFX_VARYING_PS_INPUTS input)
{
#if defined(INFINITY_PARTICLE_LIT) && defined(VFX_VARYING_POSWS)
    SurfaceGeometry geometry = (SurfaceGeometry)0;
    geometry.positionWS = input.VFX_VARYING_POSWS;
    geometry.positionCS = input.VFX_VARYING_POSCS;
    geometry.viewWS = normalize(ViewPositionWS() - geometry.positionWS);
    geometry.viewDepth = -VFXTransformPositionWorldToView(geometry.positionWS).z;
    geometry.renderingLayer = asuint(unity_RenderingLayer.x);
    geometry.normalWS = geometry.viewWS;
#ifdef VFX_VARYING_NORMAL
    geometry.normalWS = normalize(input.VFX_VARYING_NORMAL);
#endif
    SurfaceData surface = InitSurfaceData(geometry.normalWS);
#if VFX_BLENDMODE_PREMULTIPLY
    // Restore straight albedo before coverage weights the entire lit result, including specular and fog.
    surface.coverage = saturate(color.a);
    surface.baseColor = color.rgb / max(surface.coverage, 1e-6);
#else
    // Straight alpha and additive outputs apply coverage in the blend unit.
    surface.baseColor = color.rgb;
    surface.coverage = 1;
#endif
    color.rgb = ShadeTranslucent(geometry, surface, float4(0,0,0,1), float4(0,0,0,1)).color.rgb;
#endif
    return color;
}
#endif
float4 VFXApplyPreExposure(float4 color, float weight) { return color; }
float4 VFXApplyAO(float4 color, float4 position) { return color; }
float4 VFXApplyFog(float4 color, float4 clip, float3 position)
{
#if !defined(INFINITY_PARTICLE_LIT) && (defined(_VOLUMETRIC_FOG) || defined(_AERIAL_PERSPECTIVE))
    float weight = 1;
#if VFX_BLENDMODE_ADD
    weight = 0;
#elif VFX_BLENDMODE_PREMULTIPLY
    weight = color.a;
#endif
    color.rgb = ApplyT0Fog(color.rgb, weight, TranslucentScreenPosition(clip.xy) / _ScreenParams.xy, length(position - ViewPositionWS()));
#endif
    return color;
}
float4 VFXTransformFinalColor(float4 color, float4 position) { return color; }
#endif
