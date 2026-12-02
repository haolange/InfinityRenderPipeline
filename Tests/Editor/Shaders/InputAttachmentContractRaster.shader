Shader "Hidden/InfinityPipeline/InputAttachmentContractRaster"
{
    SubShader
    {
        Tags { "RenderPipeline" = "InfinityRenderPipeline" }

        Pass
        {
            Name "SeedDepth"
            ZTest Always
            ZWrite On
            Cull Off
            ColorMask 0
            Stencil
            {
                Ref 0
                ReadMask 1
                WriteMask 1
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "../../../Shaders/Library/FullScreenTriangle.hlsl"

            float4 _SeedResolution;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                Varyings output;
                output.positionCS = FullScreenTrianglePosition(vertexID);
                return output;
            }

            void Frag(Varyings input, out float depth : SV_Depth)
            {
                uint2 pixel = (uint2)input.positionCS.xy;
                uint2 res = max((uint2)_SeedResolution.xy, uint2(1, 1));
                // Keep top and bottom rows at far plane so both sky and surface branches execute on every API.
                if (pixel.y == 0 || pixel.y == res.y - 1)
                {
                    depth = UNITY_RAW_FAR_CLIP_VALUE;
                    return;
                }
                float2 uv = (pixel + 0.5) / res;
                float linearT = saturate(0.2 + 0.6 * (0.6 * uv.x + 0.4 * uv.y));
                depth = linearT;
            }
            ENDHLSL
        }

        Pass
        {
            Name "MarkObjectMotion"
            ZTest Always
            ZWrite Off
            Cull Off
            Stencil
            {
                Ref 1
                ReadMask 1
                WriteMask 1
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "../../../Shaders/Library/FullScreenTriangle.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                Varyings output;
                output.positionCS = FullScreenTrianglePosition(vertexID);
                return output;
            }

            float2 Frag(Varyings input) : SV_Target0
            {
                uint2 pixel = (uint2)input.positionCS.xy;
                if (pixel.x >= 8)
                {
                    discard;
                }
                return float2(0.25, -0.5);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ProduceColor"
            ZTest Always
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "../../../Shaders/Library/FullScreenTriangle.hlsl"

            float4 _SeedResolution;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                Varyings output;
                output.positionCS = FullScreenTrianglePosition(vertexID);
                return output;
            }

            float4 Frag(Varyings input) : SV_Target0
            {
                uint2 pixel = (uint2)input.positionCS.xy;
                uint2 res = max((uint2)_SeedResolution.xy, uint2(1, 1));
                float2 uv = (pixel + 0.5) / res;
                return float4(uv.x, uv.y, 0.75, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ConsumeColorInput"
            ZTest Always
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fragment _ INFINITY_INPUT_ATTACHMENT_FETCH

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "../../../Shaders/Library/FullScreenTriangle.hlsl"
            #include "../../../Shaders/Library/InputAttachment.hlsl"

            INFINITY_INPUT_ATTACHMENT_FLOAT(0);

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                Varyings output;
                output.positionCS = FullScreenTrianglePosition(vertexID);
                return output;
            }

            float4 Frag(Varyings input) : SV_Target0
            {
                float4 color = INFINITY_LOAD_INPUT_ATTACHMENT(0, input.positionCS);
                return float4(color.rgb * 0.5 + float3(0.1, 0.2, 0.3), 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "CopyDepthSample"
            ZTest Always
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "../../../Shaders/Library/FullScreenTriangle.hlsl"

            TEXTURE2D_FLOAT(_TestDepthTex);

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                Varyings output;
                output.positionCS = FullScreenTrianglePosition(vertexID);
                return output;
            }

            float Frag(Varyings input) : SV_Target0
            {
                return _TestDepthTex.Load(int3(int2(input.positionCS.xy), 0)).r;
            }
            ENDHLSL
        }

        Pass
        {
            Name "VerifyStencil"
            ZTest Always
            ZWrite Off
            Cull Off
            Stencil
            {
                Ref 1
                ReadMask 1
                WriteMask 0
                Comp Equal
                Pass Keep
            }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "../../../Shaders/Library/FullScreenTriangle.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                Varyings output;
                output.positionCS = FullScreenTrianglePosition(vertexID);
                return output;
            }

            float Frag(Varyings input) : SV_Target0
            {
                return 1.0;
            }
            ENDHLSL
        }
    }
}
