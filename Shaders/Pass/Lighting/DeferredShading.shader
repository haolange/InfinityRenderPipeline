Shader "InfinityPipeline/DeferredShading"
{
    SubShader
    {
        Tags { "RenderPipeline" = "InfinityRenderPipeline" }
        Pass
        {
            Name "RasterDeferredShading"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend One SrcAlpha
            Stencil
            {
                Ref 2
                ReadMask 2
                WriteMask 0
                Comp Equal
                Pass Keep
            }

            HLSLPROGRAM
            #include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ INFINITY_SIDEBAND
            #pragma multi_compile _ INFINITY_AO
            #pragma multi_compile _ INFINITY_SSGI
            #pragma multi_compile _ INFINITY_SSR
            #pragma multi_compile _ INFINITY_CONTACT_SUN
            #pragma multi_compile _ INFINITY_CONTACT_MASK
            #pragma multi_compile _ INFINITY_RASTER_REFLECTION
            #pragma multi_compile _ INFINITY_ANALYTIC_SHADOW
            #pragma multi_compile _ INFINITY_CASCADE_SHADOW_MOMENTS
            #pragma multi_compile _ INFINITY_LOCAL_SHADOW_MAP
            #pragma multi_compile _ INFINITY_LOCAL_SHADOW_MOMENTS
            #pragma multi_compile _ INFINITY_CASCADE_MOMENTS_RG
            #pragma multi_compile _ INFINITY_LOCAL_MOMENTS_RG
            #pragma multi_compile _ INFINITY_LIGHT_COOKIES
            #pragma multi_compile _ INFINITY_REFLECTION_PROBES
            #pragma multi_compile _ GLOBAL_ILLUMINATION_L1

            #include "../../Library/Common.hlsl"
            #include "../../Library/FullScreenTriangle.hlsl"
            #include "../../Library/Sideband.hlsl"
            #include "../../Library/ViewUniform.hlsl"
            #include "../../Library/ScreenSpaceDepth.hlsl"
            #include "../../Library/Shading/SurfaceShading.hlsl"
            #include "../../Library/Lighting/LightIntegration.hlsl"

            // GPU-RECORD: CBV_DeferredShadingParameters Shaders/Pass/Lighting/DeferredShading.shader
            cbuffer CBV_DeferredShadingParameters
            {
                float4 DeferredShading_Resolution;
                int DeferredShading_HasRenderingLayers;
                int DeferredShading_Padding0;
                int DeferredShading_Padding1;
                int DeferredShading_Padding2;
            };

            Texture2D SRV_GBufferTextureA;
            Texture2D SRV_GBufferTextureB;
            Texture2D<float> SRV_DepthTexture;
#if defined(INFINITY_SIDEBAND)
            Texture2D<float4> SRV_Sideband;
#endif

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings vert(uint vertexID : SV_VertexID)
            {
                Varyings output;
                output.positionCS = FullScreenTrianglePosition(vertexID);
                return output;
            }

            // One depth neighbour of a pixel: its position minus positionWS and its eye depth. A neighbour outside the
            // render area or on the far plane is missing: zero offset, eye depth 1e9 (ScreenSpaceAxisTangent).
            void LoadDepthNeighbour(uint2 pixelCoord, int2 direction, float3 positionWS, out float3 offset, out float eyeDepth)
            {
                int2 neighbour = clamp((int2)pixelCoord + direction, 0, (int2)DeferredShading_Resolution.xy - 1);
                float neighbourDepth = SRV_DepthTexture[neighbour];
                offset = 0;
                eyeDepth = 1e9;
                if (any(neighbour != (int2)pixelCoord) && !ScreenSpaceIsFarDepth(neighbourDepth))
                {
                    float2 neighbourUV = (neighbour + 0.5) * DeferredShading_Resolution.zw;
                    offset = GetWorldSpacePos(GetNDCPos(neighbourUV, neighbourDepth), Matrix_InvViewFlipYJitterProj) - positionWS;
                    eyeDepth = ScreenSpaceLinearEyeDepth(neighbourDepth);
                }
            }

            // The receiver plane of the depth buffer around the pixel; proxyNormal where it is degenerate.
            float3 DepthFacetNormalWS(uint2 pixelCoord, float rawDepth, float3 positionWS, float3 proxyNormal)
            {
                float3 left, right, down, up;
                float leftEye, rightEye, downEye, upEye;
                LoadDepthNeighbour(pixelCoord, int2(-1, 0), positionWS, left, leftEye);
                LoadDepthNeighbour(pixelCoord, int2(1, 0), positionWS, right, rightEye);
                LoadDepthNeighbour(pixelCoord, int2(0, -1), positionWS, down, downEye);
                LoadDepthNeighbour(pixelCoord, int2(0, 1), positionWS, up, upEye);
                float centerEye = ScreenSpaceLinearEyeDepth(rawDepth);
                return FacetNormalWS(ScreenSpaceAxisTangent(left, leftEye, right, rightEye, centerEye),
                    ScreenSpaceAxisTangent(down, downEye, up, upEye, centerEye), proxyNormal);
            }

            // Blend One SrcAlpha over the geometry draw's indirect diffuse: rgb is direct light, environment specular and
            // SSGI, alpha the factor that keeps the occluded indirect diffuse (screen occlusion times one minus the SSGI
            // confidence), so the pixel's result equals the Surface model's ComposeIndirectDiffuse in forward.
            float4 frag(Varyings input) : SV_Target
            {
                uint2 pixelCoord = (uint2)input.positionCS.xy;
                float2 screenUV = (pixelCoord + 0.5) * DeferredShading_Resolution.zw;
                float rawDepth = SRV_DepthTexture[pixelCoord];
                float3 ndcPos = GetNDCPos(screenUV, rawDepth);
                float3 positionWS = GetWorldSpacePos(ndcPos, Matrix_InvViewFlipYJitterProj);
                float3 viewDir = normalize(ViewPositionWS() - positionWS);
                float viewDepth = -GetViewSpacePos(ndcPos, Matrix_InvFlipYJitterProj).z;

                SurfaceProxy proxy = DecodeSurfaceProxy(pixelCoord, SRV_GBufferTextureA, SRV_GBufferTextureB);
#if defined(INFINITY_SIDEBAND)
                SidebandData sideband = UnpackSideband(SRV_Sideband[pixelCoord]);
#else
                SidebandData sideband = DefaultSideband();
#endif
                uint lightChannels = DeferredShading_HasRenderingLayers != 0 ? sideband.LightChannels : SIDEBAND_LIGHT_CHANNELS_ALL;

                ShadingData shading = PrepareShading(SurfaceFromProxy(proxy), viewDir);
                ScreenSpaceLighting screenSpace = LoadScreenSpaceLighting(pixelCoord, viewDepth, positionWS, proxy.normalWS, lightChannels);
                float3 receiverNormalWS = DepthFacetNormalWS(pixelCoord, rawDepth, positionWS, proxy.normalWS);
                LightVisibilityInputs visibility = PrepareLightVisibility(positionWS, receiverNormalWS, viewDepth, sideband.BakedVisibility, pixelCoord,
                    lightChannels, true);
                LightingResult direct = EvaluateDirectLighting(shading, visibility);
                ReflectionReceiver receiver = CreateReflectionReceiver(positionWS, receiverNormalWS, proxy.normalWS, viewDir);
                float3 specular = EvaluateEnvironmentSpecular(shading, receiver, pixelCoord, viewDepth, screenSpace);
                float3 indirectDiffuse = GeometryDiffuseColor(shading) * screenSpace.indirectDiffuse.rgb;
                bool hasBakedLighting = sideband.DiffuseRatio > 0;
                float alpha = DiffuseVisibility(screenSpace, hasBakedLighting) * (1.0 - saturate(screenSpace.indirectDiffuse.a));
                return float4(max(0, LightingResultTotal(direct) + specular + indirectDiffuse), alpha);
            }
            ENDHLSL
        }
    }
}
