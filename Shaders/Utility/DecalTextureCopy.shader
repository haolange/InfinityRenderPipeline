// Copies a clustered decal material map into one mip of one slice of its DecalTextureArray, drawn by DBufferPass once per
// mip when the map enters a slice or changes. Pass index = EDecalTextureChannel. The source is read at the level whose
// texel footprint matches the destination mip, as four bilinear taps a quarter destination texel around its center
// (about 2x2 to 3x3 source texels at that level). Base color goes through the sRGB target, a normal map is stored as its
// unpacked tangent xy, a mask as is.
Shader "InfinityPipeline/Utility/DecalTextureCopy"
{
    SubShader
    {
        Tags { "RenderPipeline" = "InfinityRenderPipeline" }
        ZTest Always ZWrite Off Blend Off Cull Off

        HLSLINCLUDE
        #include "../Library/Common.hlsl"
        #include "../Library/FullScreenTriangle.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"

        Texture2D SRV_DecalCopySource;
        // x = source level matching the destination mip, y = a quarter destination texel in uv.
        float4 _DecalCopyParameters;

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        Varyings vert(uint vertexID : SV_VertexID)
        {
            Varyings output;
            output.positionCS = FullScreenTrianglePosition(vertexID);
            output.uv = FullScreenTriangleUV(vertexID);
            return output;
        }

        float4 SampleSourceBox(float2 uv)
        {
            float level = _DecalCopyParameters.x;
            float offset = _DecalCopyParameters.y;
            return 0.25 * (SRV_DecalCopySource.SampleLevel(Global_trilinear_clamp_sampler, uv + float2(-offset, -offset), level)
                + SRV_DecalCopySource.SampleLevel(Global_trilinear_clamp_sampler, uv + float2(offset, -offset), level)
                + SRV_DecalCopySource.SampleLevel(Global_trilinear_clamp_sampler, uv + float2(-offset, offset), level)
                + SRV_DecalCopySource.SampleLevel(Global_trilinear_clamp_sampler, uv + float2(offset, offset), level));
        }
        ENDHLSL

        Pass
        {
            Name "RasterDecalCopyBaseColor"

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag

            float4 frag(Varyings input) : SV_Target
            {
                return SampleSourceBox(input.uv);
            }
            ENDHLSL
        }

        Pass
        {
            Name "RasterDecalCopyNormal"

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag

            float4 frag(Varyings input) : SV_Target
            {
                float3 normalTS = UnpackNormalScale(SampleSourceBox(input.uv), 1.0);
                return float4(normalTS.xy * 0.5 + 0.5, 0.0, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "RasterDecalCopyMask"

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag

            float4 frag(Varyings input) : SV_Target
            {
                return SampleSourceBox(input.uv);
            }
            ENDHLSL
        }
    }
}
