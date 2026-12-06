// A raster reflection volume (InfinityRasterReflectionVolume) drawn in RasterReflectionPass: the volume's cube from the
// reflection probe atlas, faded by its influence and corrected by its projection exactly like a reflection probe
// (Shaders/Library/Lighting/ReflectionProjection.hlsl), sampled at the surface's roughness, and written premultiplied into
// the raster reflection target that deferred and forward shading compose over probes and sky. ProbeModule writes the
// volume's record into the renderer's property block; a material may use a copy of this shader to shape the result.
Shader "InfinityPipeline/RasterReflection"
{
    SubShader
    {
        Tags { "RenderPipeline" = "InfinityRenderPipeline" "IgnoreProjector" = "True" "RenderType" = "Opaque" "Queue" = "Geometry+150" }

        Pass
        {
            Name "RasterReflectionPass"
            Tags { "LightMode" = "RasterReflectionPass" }
            ZTest Always
            ZWrite Off
            Cull Front
            Blend One OneMinusSrcAlpha, One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag

            #include "../Library/Common.hlsl"
            #include "../Library/GBufferPack.hlsl"
            #include "../Library/ShaderVariables.hlsl"
            #include "../Library/Lighting/ReflectionProjection.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

            // The volume's ReflectionProbeRecord, per renderer (ProbeModule, ReflectionVolumeShaderIDs).
            float4 _ReflectionVolumeWorldToBox0;
            float4 _ReflectionVolumeWorldToBox1;
            float4 _ReflectionVolumeWorldToBox2;
            float4 _ReflectionVolumeExtents;
            float4 _ReflectionVolumeCapture;
            float4 _ReflectionVolumeProjection;
            float4 _ReflectionVolumeParameters;

            Texture2D<float> SRV_DepthTexture;
            Texture2D SRV_GBufferTextureA;
            Texture2D SRV_GBufferTextureB;
            Texture2DArray<float4> SRV_ReflectionProbeAtlas;
            float4 _RasterReflectionResolution;

            struct Attributes
            {
                float3 vertex : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            ReflectionProbeRecord VolumeRecord()
            {
                ReflectionProbeRecord record;
                record.worldToBox0 = _ReflectionVolumeWorldToBox0;
                record.worldToBox1 = _ReflectionVolumeWorldToBox1;
                record.worldToBox2 = _ReflectionVolumeWorldToBox2;
                record.extents = _ReflectionVolumeExtents;
                record.capture = _ReflectionVolumeCapture;
                record.projection = _ReflectionVolumeProjection;
                record.parameters = _ReflectionVolumeParameters;
                return record;
            }

            Varyings vert(Attributes input)
            {
                Varyings output;
                float4 positionWS = mul(UNITY_MATRIX_M, float4(input.vertex, 1.0));
                output.positionCS = mul(UNITY_MATRIX_VP, positionWS);
                return output;
            }

            float4 frag(Varyings input) : SV_Target
            {
                ReflectionProbeRecord volume = VolumeRecord();
                // No slot (or no record at all, all zero): the volume reflects nothing.
                if (volume.parameters.y < 0 || volume.extents.x <= 0)
                {
                    discard;
                }

                uint2 pixelCoord = (uint2)input.positionCS.xy;
                float2 screenUV = input.positionCS.xy * _RasterReflectionResolution.zw;
                float rawDepth = SRV_DepthTexture.Load(int3(pixelCoord, 0));
                float3 positionWS = GetWorldSpacePos(GetNDCPos(screenUV, rawDepth), Matrix_InvViewFlipYJitterProj);
                float3 boxPosition = ReflectionBoxPosition(volume, positionWS);
                float coverage = ReflectionInfluenceWeight(volume, boxPosition);
                clip(coverage - 1e-4);

                SurfaceProxy surface = DecodeSurfaceProxy(pixelCoord, SRV_GBufferTextureA, SRV_GBufferTextureB);
                float3 viewDir = normalize(ViewPositionWS() - positionWS);
                float3 reflectionWS = reflect(-viewDir, surface.normalWS);
                float3 direction = ReflectionProjectDirection(volume, boxPosition, ReflectionBoxDirection(volume, reflectionWS));
                float3 radiance = SampleReflectionAtlas(SRV_ReflectionProbeAtlas, volume, direction, surface.roughness);
                return float4(radiance * coverage, coverage);
            }
            ENDHLSL
        }
    }
}
