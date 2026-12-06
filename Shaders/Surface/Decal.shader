// A decal projected through its DecalComponent box (object space -0.5..0.5, projecting along -Y) onto the opaque surface
// behind each pixel. Its look (Shaders/Library/Material/DecalLook.hlsl) is the same on every path: base map and color, a
// tangent normal map in the projector frame, a mask map (R metallic, G occlusion, B material opacity, A roughness) and
// three affect choices. _DecalTarget picks the drawn pass (DecalTargetUtility): the DBuffer before the GBuffer, or the
// GBuffer blend after it, with the Replace Normal clip-replace. A clustered decal is not drawn: DecalContext reads these
// properties into its record and the arrays of DecalTextureArray hold its maps.
Shader "InfinityPipeline/Decal"
{
    Properties
    {
        [NoScaleOffset] _BaseMap ("Base Map", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
        [Normal][NoScaleOffset] _NormalMap ("Normal Map", 2D) = "bump" {}
        _NormalScale ("Normal Scale", Range(0, 2)) = 1
        [NoScaleOffset] _MaskMap ("Mask Map", 2D) = "white" {}
        _Roughness ("Roughness", Range(0, 1)) = 0.5
        _Metallic ("Metallic", Range(0, 1)) = 0
        _SpecularLevel ("Specular Level", Range(0, 1)) = 0.5
        [ToggleUI] _AffectBaseColor ("Affect Base Color", Float) = 1
        [ToggleUI] _AffectNormal ("Affect Normal", Float) = 1
        [ToggleUI] _AffectMaterial ("Affect Material", Float) = 1
        [HideInInspector] _DecalTarget ("Decal Target", Float) = 0
        [HideInInspector] _DecalReplaceNormal ("Replace Normal", Float) = 0
        [HideInInspector] _DecalReplaceMaskA ("Replace Mask A", Float) = 15
        [HideInInspector] _DecalReplaceMaskB ("Replace Mask B", Float) = 15
    }

    SubShader
    {
        Tags { "RenderPipeline" = "InfinityRenderPipeline" "IgnoreProjector" = "True" "RenderType" = "Opaque" "Queue" = "Geometry+100" "InfinityTextureKeywords" = "_NormalMap:_NORMALMAP _MaskMap:_MASKMAP" }

        HLSLINCLUDE
        #include "../Library/Common.hlsl"
        #include "../Library/GBufferPack.hlsl"
        #include "../Library/ShaderVariables.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
        #include "../Library/DecalProjection.hlsl"
        #include "../Library/Material/DecalLook.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float _NormalScale;
            float _Roughness;
            float _Metallic;
            float _SpecularLevel;
            float _AffectBaseColor;
            float _AffectNormal;
            float _AffectMaterial;
            float _DecalTarget;
            float _DecalReplaceNormal;
        CBUFFER_END
        Texture2D _BaseMap;
        SamplerState sampler_BaseMap;
        Texture2D _NormalMap;
        SamplerState sampler_NormalMap;
        Texture2D _MaskMap;
        SamplerState sampler_MaskMap;
        Texture2D _DepthTexture;

        struct Attributes
        {
            float3 vertex : POSITION;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
        };

        Varyings vert(Attributes input)
        {
            Varyings output;
            float4 positionWS = mul(UNITY_MATRIX_M, float4(input.vertex, 1.0));
            output.positionCS = mul(UNITY_MATRIX_VP, positionWS);
            return output;
        }

        // The decal's look at the opaque surface behind the pixel; pixels outside the box are clipped.
        DecalLook ProjectDecal(float4 positionCS)
        {
            float2 screenUV = positionCS.xy * rcp(_ScreenParams.xy);
            float sceneDepth = _DepthTexture.Load(int3(positionCS.xy, 0)).r;
            float3 positionWS = GetWorldSpacePos(GetNDCPos(screenUV, sceneDepth), Matrix_InvViewFlipYJitterProj);
            float3 objectPosition = mul(unity_WorldToObject, float4(positionWS, 1.0)).xyz;
            clip(0.5 - abs(objectPosition));

            float2 uv = DecalProjectedUV(objectPosition);
            float3 rightWS = normalize(mul((float3x3)UNITY_MATRIX_M, float3(1, 0, 0)));
            float3 upWS = normalize(mul((float3x3)UNITY_MATRIX_M, float3(0, 1, 0)));
            float3 forwardWS = normalize(mul((float3x3)UNITY_MATRIX_M, float3(0, 0, 1)));
            float4 baseSample = InfinitySampleSurface2D(_BaseMap, sampler_BaseMap, uv);
            float4 maskSample = 1.0;
        #if defined(_MASKMAP)
            maskSample = InfinitySampleSurface2D(_MaskMap, sampler_MaskMap, uv);
        #endif
            float3 normalTS = float3(0.0, 0.0, 1.0);
        #if defined(_NORMALMAP)
            normalTS = UnpackNormalScale(InfinitySampleSurface2D(_NormalMap, sampler_NormalMap, uv), _NormalScale);
        #endif
            float fade = DecalAngleFade(positionWS, upWS, _WorldSpaceCameraPos);
            return ComposeDecalLook(_BaseColor, baseSample, maskSample, normalTS, rightWS, forwardWS, upWS,
                _Roughness, _Metallic, _SpecularLevel, fade, DecalAffectMask(_AffectBaseColor, _AffectNormal, _AffectMaterial));
        }

        SurfaceProxy EvaluateDirectReplaceProxy(float4 positionCS)
        {
            DecalLook look = ProjectDecal(positionCS);
            clip(look.coverage - 0.5);

            SurfaceProxy proxy;
            proxy.baseColor = look.baseColor;
            proxy.normalWS = look.normalWS;
            proxy.roughness = look.roughness;
            proxy.metallic = look.metallic;
            proxy.specularLevel = look.specularLevel;
            return proxy;
        }
        ENDHLSL

        // Each target blends by its own alpha: base color, normal and material weights (DBuffer.hlsl reads them back).
        Pass
        {
            Name "RasterDBufferPass"
            Tags { "LightMode" = "RasterDBufferPass" }
            ZTest Always ZWrite Off Cull Front
            Blend 0 SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            Blend 1 SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            Blend 2 SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local_fragment _NORMALMAP
            #pragma shader_feature_local_fragment _MASKMAP

            void frag(Varyings input, out float4 dBufferA : SV_Target0, out float4 dBufferB : SV_Target1, out float4 dBufferC : SV_Target2)
            {
                DecalLook look = ProjectDecal(input.positionCS);
                clip(max(look.baseColorWeight, max(look.normalWeight, look.materialWeight)) - 1e-4);
                dBufferA = float4(look.baseColor, look.baseColorWeight);
                dBufferB = float4(look.normalWS * 0.5 + 0.5, look.normalWeight);
                dBufferC = float4(look.roughness, look.metallic, look.specularLevel, look.materialWeight);
            }
            ENDHLSL
        }

        // GBuffer target. Each output alpha is a weight, so it blends channels that are not stored in alpha: base color by
        // its weight, metallic by the material weight. Normal, roughness and specular stay until the clip-replace pass.
        Pass
        {
            Name "RasterDirectDecalPass"
            Tags { "LightMode" = "RasterDirectDecalPass" }
            ZTest Always ZWrite Off Cull Front
            Blend 0 SrcAlpha OneMinusSrcAlpha
            Blend 1 SrcAlpha OneMinusSrcAlpha
            ColorMask RGB 0
            ColorMask B 1

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local_fragment _MASKMAP

            void frag(Varyings input, out float4 gBufferA : SV_Target0, out float4 gBufferB : SV_Target1)
            {
                DecalLook look = ProjectDecal(input.positionCS);
                clip(max(look.baseColorWeight, look.materialWeight) - 1e-4);
                gBufferA = float4(look.baseColor, look.baseColorWeight);
                gBufferB = float4(0.0, 0.0, look.metallic, look.materialWeight);
            }
            ENDHLSL
        }

        // Hard replace of the GBuffer channels the decal affects, including the octahedral normal, where it covers at least
        // half: DecalTargetUtility writes the channel masks from the affect choices (A: base color RGB, roughness A; B:
        // normal RG, metallic B, specular level A). Split into two single-target passes because Unity 6.6 ShaderLab rejects
        // ColorMask [prop] <target>. The mask's material opacity cannot weight a hard replace; soft edges stay on DBuffer.
        Pass
        {
            Name "RasterDirectDecalReplaceAPass"
            Tags { "LightMode" = "RasterDirectDecalReplaceAPass" }
            ZTest Always ZWrite Off Cull Front
            Blend Off
            ColorMask [_DecalReplaceMaskA]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local_fragment _NORMALMAP
            #pragma shader_feature_local_fragment _MASKMAP

            float4 frag(Varyings input) : SV_Target0
            {
                float4 gBufferA, gBufferB;
                EncodeSurfaceProxy(EvaluateDirectReplaceProxy(input.positionCS), gBufferA, gBufferB);
                return gBufferA;
            }
            ENDHLSL
        }

        Pass
        {
            Name "RasterDirectDecalReplaceBPass"
            Tags { "LightMode" = "RasterDirectDecalReplaceBPass" }
            ZTest Always ZWrite Off Cull Front
            Blend Off
            ColorMask [_DecalReplaceMaskB]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local_fragment _NORMALMAP
            #pragma shader_feature_local_fragment _MASKMAP

            float4 frag(Varyings input) : SV_Target0
            {
                float4 gBufferA, gBufferB;
                EncodeSurfaceProxy(EvaluateDirectReplaceProxy(input.positionCS), gBufferA, gBufferB);
                return gBufferB;
            }
            ENDHLSL
        }
    }

    CustomEditor "InfinityTech.Rendering.Editor.InfinityDecalGUI"
}
