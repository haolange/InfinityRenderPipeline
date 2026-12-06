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

            #include "../../Library/Common.hlsl"
            #include "../../Library/FullScreenTriangle.hlsl"
            #include "../../Library/Sideband.hlsl"
            #include "../../Library/ViewUniform.hlsl"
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
                LightVisibilityInputs visibility = PrepareLightVisibility(positionWS, viewDepth, sideband.BakedVisibility, pixelCoord, lightChannels, true);
                LightingResult direct = EvaluateDirectLighting(shading, visibility);
                float3 specular = EvaluateEnvironmentSpecular(shading, positionWS, pixelCoord, viewDepth, screenSpace);
                float3 indirectDiffuse = GeometryDiffuseColor(shading) * screenSpace.indirectDiffuse.rgb;
                float alpha = screenSpace.occlusion * (1.0 - saturate(screenSpace.indirectDiffuse.a));
                return float4(max(0, LightingResultTotal(direct) + specular + indirectDiffuse), alpha);
            }
            ENDHLSL
        }
    }
}
