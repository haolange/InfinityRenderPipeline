Shader "InfinityPipeline/InfinityLit"
{
	Properties
	{
        [Header (Color)]
        [Toggle (_UseAlbedoTex)]UseBaseColorTex ("UseBaseColorTex", Range(0, 1)) = 0
        [NoScaleOffset]_MainTex ("BaseColorTexture", 2D) = "white" {}
		_BaseColor ("BaseColor", Color) = (1, 1, 1, 1)
        _BaseColorTile ("BaseColorTile", Range(0, 1024)) = 1
        _EmissionColor ("Emission", Color) = (0, 0, 0, 1)

		[Header (Microface)]
        _Roughness ("Roughness", Range(0, 1)) = 0
        _Reflectance ("Reflectance", Range(0, 1)) = 0
        _SpecularLevel ("SpecularLevel", Range(0, 1)) = 0.5

        [Header (Normal)]
        [NoScaleOffset]_NormalTexture ("NormalTexture", 2D) = "bump" {}
        _NormalTile ("NormalTile", Range(0, 100)) = 1

        [Header (Iridescence)]
        [Toggle (_Iridescence)] Iridescence ("Iridescence", Range(0, 1)) = 0
        _Iridescence_Distance ("Iridescence_Distance", Range(0, 1)) = 1

		[Header(PixelDepthOffset)]
        _PixelDepthOffset ("PixelDepthOffset", Range(-1, 1)) = 0

		[Header(Surface Route)]
		[Enum(Deferred, 0, Forward, 1)] _SurfaceRoute ("Surface Route", Float) = 0
		// Written by MaterialRouteUtility.ApplyPassState from the route: Deferred 2, Forward 0.
		[HideInInspector] _StencilRefGBuffer ("Stencil Ref GBuffer", Float) = 2
		[Enum(None, 0, T0, 1, T1, 2, T2, 3)] _TranslucentStage ("Translucent Stage", Float) = 0
		_RefractionStrength ("Refraction Strength", Range(0, 0.2)) = 0.04

		[Header(RenderState)]
		//[HideInInspector]
		_ZTest("ZTest", Int) = 4
		_ZWrite("ZWrite", Int) = 1
	}

	SubShader
	{
		Tags{"RenderPipeline" = "InfinityRenderPipeline" "IgnoreProjector" = "True" "RenderType" = "Opaque" "InfinityMeshInstancing" = "True"}

		//ShadowPass
		Pass
		{
			Name "RasterShadowPass"
			Tags { "LightMode" = "RasterShadowPass" }
			ZTest LEqual ZWrite On Cull Back
			ColorMask 0

			HLSLPROGRAM
            #include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
            #include "../Library/ShadowCaster.hlsl"
			#pragma multi_compile_instancing
            #pragma instancing_options procedural:SetupInfinityInstance
			#pragma multi_compile _ INFINITY_LOD_DITHER
			#pragma enable_debug_symbols

			#include "../Library/ShaderVariables.hlsl"
            #include "../Library/MotionVectors.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
			#include "../Library/GPUScene.hlsl"
            #include "../Library/NativeMotion.hlsl"
			#include "../Library/InfinityLitMaterial.hlsl"

			struct Attributes
			{
				float2 uv : TEXCOORD0;
				float4 vertex : POSITION;
                float3 normal : NORMAL;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct Varyings
			{
				float2 uv : TEXCOORD0;
				float4 vertex : SV_POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			Varyings vert(Attributes In)
			{
				Varyings Out = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(In);
				UNITY_TRANSFER_INSTANCE_ID(In, Out);

				Out.uv = In.uv;
				float4 WorldPos = mul(UNITY_MATRIX_M, float4(In.vertex.xyz, 1.0));
				Out.vertex = ShadowCasterClipPosition(WorldPos.xyz, normalize(mul(In.normal, (float3x3)unity_WorldToObject)));
				return Out;
			}

			float4 frag(Varyings In) : SV_Target
			{
				UNITY_SETUP_INSTANCE_ID(In);
#if defined(INFINITY_LOD_DITHER) && defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
				LODDitheringTransition(uint2(In.vertex.xy), MeshInstanceFade(unity_InstanceID));
#endif
				return 0;
			}
			ENDHLSL
		}

		// Unity CreateShadowRendererList looks up LightMode ShadowCaster.
		Pass
		{
			Name "ShadowCaster"
			Tags { "LightMode" = "ShadowCaster" }
			ZTest LEqual ZWrite On Cull Back
			ColorMask 0

			HLSLPROGRAM
            #include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
            #include "../Library/ShadowCaster.hlsl"
			#pragma multi_compile_instancing
            #pragma instancing_options procedural:SetupInfinityInstance

			#include "../Library/ShaderVariables.hlsl"
            #include "../Library/MotionVectors.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
			#include "../Library/GPUScene.hlsl"
            #include "../Library/NativeMotion.hlsl"
			#include "../Library/InfinityLitMaterial.hlsl"

			struct Attributes
			{
				float2 uv : TEXCOORD0;
				float4 vertex : POSITION;
                float3 normal : NORMAL;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct Varyings
			{
				float2 uv : TEXCOORD0;
				float4 vertex : SV_POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			Varyings vert(Attributes In)
			{
				Varyings Out = (Varyings)0;
				UNITY_SETUP_INSTANCE_ID(In);
				UNITY_TRANSFER_INSTANCE_ID(In, Out);
				Out.uv = In.uv;
				float4 WorldPos = mul(UNITY_MATRIX_M, float4(In.vertex.xyz, 1.0));
				Out.vertex = ShadowCasterClipPosition(WorldPos.xyz, normalize(mul(In.normal, (float3x3)unity_WorldToObject)));
				return Out;
			}

			float4 frag(Varyings In) : SV_Target
			{
				return 0;
			}
			ENDHLSL
		}

		//DepthPass
		Pass
		{
			Name "RasterDepthPass"
			Tags { "LightMode" = "RasterDepthPass" }
			ZTest LEqual ZWrite On Cull Back
			ColorMask 0

			HLSLPROGRAM
            #include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_instancing
            #pragma instancing_options procedural:SetupInfinityInstance
			#pragma multi_compile _ INFINITY_LOD_DITHER
			#pragma enable_debug_symbols

			#include "../Library/ShaderVariables.hlsl"
            #include "../Library/MotionVectors.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
			#include "../Library/GPUScene.hlsl"
            #include "../Library/NativeMotion.hlsl"
			#include "../Library/InfinityLitMaterial.hlsl"

			struct Attributes
			{
				float2 uv : TEXCOORD0;
				float4 vertex : POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct Varyings
			{
				float2 uv : TEXCOORD0;
				float4 vertex : SV_POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			Varyings vert(Attributes In)
			{
				Varyings Out = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(In);
				UNITY_TRANSFER_INSTANCE_ID(In, Out);

				Out.uv = In.uv;
				float4 WorldPos = mul(UNITY_MATRIX_M, float4(In.vertex.xyz, 1.0));
				Out.vertex = mul(UNITY_MATRIX_VP, WorldPos);
				return Out;
			}

			float4 frag(Varyings In) : SV_Target
			{
				UNITY_SETUP_INSTANCE_ID(In);
#if defined(INFINITY_LOD_DITHER) && defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
				LODDitheringTransition(uint2(In.vertex.xy), MeshInstanceFade(unity_InstanceID));
#endif
				return 0;
			}
			ENDHLSL
		}

		//GBufferPass
		Pass
		{
			Name "RasterGBufferPass"
			Tags { "LightMode" = "RasterGBufferPass" }
			ZTest Equal ZWrite Off Cull Back
			Stencil
			{
				Ref [_StencilRefGBuffer]
				ReadMask 6
				WriteMask 6
				Comp Always
				Pass Replace
			}

			HLSLPROGRAM
            #include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_instancing
            #pragma instancing_options procedural:SetupInfinityInstance
			#pragma multi_compile _ INFINITY_LOD_DITHER
			#pragma enable_debug_symbols
			#pragma multi_compile _ _DBUFFER
			#pragma multi_compile _ _CLUSTERED_DECALS
			#pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ PROBE_VOLUMES_L1 PROBE_VOLUMES_L2
            #pragma multi_compile _ INFINITY_SIDEBAND

			#include "../Library/Common.hlsl"
			#include "../Library/Lightmap.hlsl"
			#include "../Library/GBufferPack.hlsl"
			#include "../Library/GeometryColor.hlsl"
			#include "../Library/DBuffer.hlsl"
			#include "../Library/DecalCluster.hlsl"
			#include "../Library/BSDF.hlsl"
			#include "../Library/ImageBasedLighting.hlsl"
			#include "../Library/ShaderVariables.hlsl"

			StructuredBuffer<float4> _AtmosphereSkySH;
			Texture2DArray<float4> _AtmosphereGGXPrefilter;
			float _AtmosphereIBLMaxMip;
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
			#include "../Library/GPUScene.hlsl"
            #include "../Library/NativeMotion.hlsl"
			#include "../Library/InfinityLitMaterial.hlsl"
			Texture2D _MainTex;
			SamplerState sampler_MainTex;
			Texture2D _NormalTexture;
			SamplerState sampler_NormalTexture;

			struct Attributes
			{
				float2 uv0 : TEXCOORD0;
				float2 uv1 : TEXCOORD1;
				float3 normalOS : NORMAL;
				float4 vertexOS : POSITION;
				float4 tangentOS : TANGENT;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct Varyings
			{
				float2 uv0 : TEXCOORD0;
				float2 uv1 : TEXCOORD1;
				float3 normalWS : TEXCOORD2;
                float3 tangentWS : TEXCOORD3;
                float3 bitangentWS : TEXCOORD4;
				float4 vertexWS : TEXCOORD5;
				float4 vertexCS : SV_POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			Varyings vert(Attributes In)
			{
				Varyings Out = (Varyings)0;
				UNITY_SETUP_INSTANCE_ID(In);
				UNITY_TRANSFER_INSTANCE_ID(In, Out);

				Out.uv0 = In.uv0;
#if defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
				Out.uv1 = 0;
#else
				Out.uv1 = In.uv1 * unity_LightmapST.xy + unity_LightmapST.zw;
#endif
				Out.vertexWS = mul(UNITY_MATRIX_M, float4(In.vertexOS.xyz, 1.0));
				Out.vertexCS = mul(UNITY_MATRIX_VP, Out.vertexWS);
				Out.normalWS = normalize(mul(In.normalOS, (float3x3)unity_WorldToObject));
				Out.tangentWS = normalize(mul(unity_ObjectToWorld, float4(In.tangentOS.xyz, 0)).xyz);
                Out.bitangentWS = normalize(cross(Out.normalWS, Out.tangentWS) * In.tangentOS.w);
				return Out;
			}

			GBufferFragmentOutput frag(Varyings In)
			{
				UNITY_SETUP_INSTANCE_ID(In);
#if defined(INFINITY_LOD_DITHER) && defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
				LODDitheringTransition(uint2(In.vertexCS.xy), MeshInstanceFade(unity_InstanceID));
#endif

				float4 albedoMap = InfinitySampleSurface2D(_MainTex, sampler_MainTex, In.uv0 * _BaseColorTile);
				float3 normalMap = UnpackNormal(InfinitySampleSurface2D(_NormalTexture, sampler_NormalTexture, In.uv0 * _NormalTile));

				float3 vnormalWS = normalize(In.normalWS.xyz);
				float3 positionWS = In.vertexWS.xyz;
				float3 cameraDirWS = normalize(_WorldSpaceCameraPos - positionWS);
				float3x3 tangentMatrix = float3x3(In.tangentWS, In.bitangentWS, vnormalWS);
				float3 pnormalWS = normalize(mul(normalMap, tangentMatrix));

				float3 surfaceAlbedo = albedoMap.rgb * _BaseColor.rgb;
				float surfaceSpecular = _SpecularLevel;
				float surfaceReflctance = _Reflectance;
				float surfaceRoughness = _Roughness;

				#if defined(_DBUFFER)
				float2 screenUV = In.vertexCS.xy * rcp(_ScreenParams.xy);
				ApplyDBuffer(screenUV, surfaceAlbedo, pnormalWS, surfaceRoughness, surfaceReflctance, surfaceSpecular);
				#endif
                uint lightChannels = asuint(unity_RenderingLayer.x);
#if defined(_CLUSTERED_DECALS)
                float clusterViewDepth = -mul(unity_MatrixV, float4(positionWS, 1)).z;
                ApplyClusteredDecals((uint2)In.vertexCS.xy, clusterViewDepth, positionWS, lightChannels, surfaceAlbedo, pnormalWS, surfaceRoughness, surfaceReflctance, surfaceSpecular);
#endif

                float4 bakedDiffuse = 0;
                float4 shadowMask = 1;
#if defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
                float3 probeDiffuse = 0;
                bool hasProbe = SampleAdaptiveProbeVolume(positionWS, pnormalWS, cameraDirWS, In.vertexCS.xy, lightChannels, probeDiffuse, shadowMask);
                bakedDiffuse = float4(probeDiffuse, hasProbe ? 1 : 0);
#else
                SampleBakedLighting(In.uv1, positionWS, pnormalWS, cameraDirWS, In.vertexCS.xy, lightChannels, bakedDiffuse, shadowMask);
#endif

				SurfaceData surface;
				surface.Normal = pnormalWS;
				surface.Albedo = surfaceAlbedo;
				surface.Specular = surfaceSpecular;
				surface.Roughness = surfaceRoughness;
				surface.Metallic = surfaceReflctance;

                GBufferFragmentOutput output = (GBufferFragmentOutput)0;
				EncodeSurfaceGBuffer(surface, output.gBufferA, output.gBufferB);
                float3 diffuseColor = surfaceAlbedo * (1.0 - surfaceReflctance);
                // InfinityLit has no occlusion input: the material occlusion is 1.
                WriteGeometryColor(diffuseColor, 1.0, bakedDiffuse, shadowMask, pnormalWS, _AtmosphereSkySH,
                    lightChannels, 0u, output);
                return output;
			}
			ENDHLSL
		}

		//ForwardPlus
		Pass
		{
			Name "RasterForwardPass"
			Tags { "LightMode" = "RasterForwardPass" }
			ZTest Equal ZWrite Off Cull Back
			ColorMask R 1

			HLSLPROGRAM
            #pragma multi_compile _ INFINITY_SIDEBAND
            #pragma multi_compile _ INFINITY_FORWARD_SSGI
            #pragma multi_compile _ INFINITY_FORWARD_SSR
            #include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
            #pragma multi_compile _ INFINITY_FORWARD_AO
            #pragma multi_compile _ INFINITY_FORWARD_BENT_NORMAL
            #pragma multi_compile _ INFINITY_FORWARD_CONTACT_SUN
            #pragma multi_compile _ INFINITY_FORWARD_CONTACT_MASK
            #pragma multi_compile _ INFINITY_FORWARD_ANALYTIC_SHADOW
            #pragma multi_compile _ INFINITY_CASCADE_SHADOW_MOMENTS
            #pragma multi_compile _ INFINITY_LOCAL_SHADOW_MAP
            #pragma multi_compile _ INFINITY_LOCAL_SHADOW_MOMENTS
            #pragma multi_compile _ INFINITY_CASCADE_MOMENTS_RG
            #pragma multi_compile _ INFINITY_LOCAL_MOMENTS_RG
            #pragma multi_compile _ INFINITY_LIGHT_COOKIES
            #pragma multi_compile _ INFINITY_REFLECTION_PROBES
            #include "../Library/SurfaceLighting.hlsl"
			#pragma multi_compile_instancing
            #pragma instancing_options procedural:SetupInfinityInstance
			#pragma multi_compile _ INFINITY_LOD_DITHER
			#pragma enable_debug_symbols
			#pragma multi_compile _ _DBUFFER
			#pragma multi_compile _ _CLUSTERED_DECALS
			#pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ PROBE_VOLUMES_L1 PROBE_VOLUMES_L2

			#include "../Library/Common.hlsl"
			#include "../Library/BSDF.hlsl"
			#include "../Library/Lightmap.hlsl"
			#include "../Library/DBuffer.hlsl"
			#include "../Library/DecalCluster.hlsl"
			#include "../Library/Lighting.hlsl"
			#include "../Library/ShadingModel.hlsl"
			#include "../Library/GBufferPack.hlsl"
			#include "../Library/ForwardOutput.hlsl"
			#include "../Library/ImageBasedLighting.hlsl"
			#include "../Library/ShaderVariables.hlsl"
            #include "../Library/MotionVectors.hlsl"

			StructuredBuffer<float4> _AtmosphereSkySH;
			Texture2DArray<float4> _AtmosphereGGXPrefilter;
			float _AtmosphereIBLMaxMip;
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
			#include "../Library/GPUScene.hlsl"
            #include "../Library/NativeMotion.hlsl"
			#include "../Library/InfinityLitMaterial.hlsl"
			Texture2D _MainTex;
			SamplerState sampler_MainTex;
			Texture2D _NormalTexture;
			SamplerState sampler_NormalTexture;


			struct Attributes
			{
				float2 uv0 : TEXCOORD0;
				float2 uv1 : TEXCOORD1;
				float3 normalOS : NORMAL;
				float4 vertexOS : POSITION;
				float4 tangentOS : TANGENT;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct Varyings
			{
				float2 uv0 : TEXCOORD0;
				float2 uv1 : TEXCOORD1;
				float3 normalWS : TEXCOORD2;
                float3 tangentWS : TEXCOORD3;
                float3 bitangentWS : TEXCOORD4;
				float4 vertexWS : TEXCOORD5;
				float4 vertexCS : SV_POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			Varyings vert(Attributes In)
			{
				Varyings Out = (Varyings)0;
				UNITY_SETUP_INSTANCE_ID(In);
				UNITY_TRANSFER_INSTANCE_ID(In, Out);

				Out.uv0 = In.uv0;
				#if defined(LIGHTMAP_ON)
				Out.uv1 = In.uv1 * unity_LightmapST.xy + unity_LightmapST.zw;
				#endif
				Out.vertexWS = mul(UNITY_MATRIX_M, float4(In.vertexOS.xyz, 1.0));
				Out.vertexCS = mul(UNITY_MATRIX_VP, Out.vertexWS);
				Out.normalWS = normalize(mul(In.normalOS, (float3x3)unity_WorldToObject));
				Out.tangentWS = normalize(mul(unity_ObjectToWorld, float4(In.tangentOS.xyz, 0)).xyz);
                Out.bitangentWS = normalize(cross(Out.normalWS, Out.tangentWS) * In.tangentOS.w);
				return Out;
			}

			ForwardFragmentOutput frag(Varyings In)
			{
				UNITY_SETUP_INSTANCE_ID(In);
#if defined(INFINITY_LOD_DITHER) && defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
				LODDitheringTransition(uint2(In.vertexCS.xy), MeshInstanceFade(unity_InstanceID));
#endif

				float4 albedoMap = InfinitySampleSurface2D(_MainTex, sampler_MainTex, In.uv0 * _BaseColorTile);
				float3 normalMap = UnpackNormal(InfinitySampleSurface2D(_NormalTexture, sampler_NormalTexture, In.uv0 * _NormalTile));

				float3 vnormalWS = normalize(In.normalWS.xyz);
				float3 positionWS = In.vertexWS.xyz;
				float3 cameraDirWS = normalize(_WorldSpaceCameraPos - positionWS);
				float3x3 tangentMatrix = float3x3(In.tangentWS, In.bitangentWS, vnormalWS);
				float3 pnormalWS = normalize(mul(normalMap, tangentMatrix));

				float3 surfaceAlbedo = albedoMap.rgb * _BaseColor.rgb;
				float surfaceSpecular = _SpecularLevel;
				float surfaceReflctance = _Reflectance;
				float surfaceRoughness = _Roughness;
#if defined(_DBUFFER)
				ApplyDBuffer(In.vertexCS.xy * rcp(_ScreenParams.xy), surfaceAlbedo, pnormalWS, surfaceRoughness, surfaceReflctance, surfaceSpecular);
#endif
#if defined(_CLUSTERED_DECALS)
				float clusterViewDepth = -mul(unity_MatrixV, float4(positionWS, 1)).z;
				ApplyClusteredDecals((uint2)In.vertexCS.xy, clusterViewDepth, positionWS, asuint(unity_RenderingLayer.x), surfaceAlbedo, pnormalWS, surfaceRoughness, surfaceReflctance, surfaceSpecular);
#endif
				MicrofaceContext microfaceContext = InitMicrofaceContext(surfaceSpecular, surfaceRoughness, surfaceReflctance, surfaceAlbedo);

                uint2 positionSS = (uint2)In.vertexCS.xy;
                uint lightChannels = asuint(unity_RenderingLayer.x);
                float4 baked = 0;
                float4 mask = 1;
#if defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
                float3 probeDiffuse = 0;
                bool hasProbe = SampleAdaptiveProbeVolume(positionWS, pnormalWS, cameraDirWS, In.vertexCS.xy, lightChannels, probeDiffuse, mask);
                baked = float4(probeDiffuse, hasProbe ? 1 : 0);
#else
                SampleBakedLighting(In.uv1, positionWS, pnormalWS, cameraDirWS, In.vertexCS.xy, lightChannels, baked, mask);
#endif
                float viewDepth = -mul(unity_MatrixV, float4(positionWS, 1)).z;
                float occlusion = ForwardIndirectOcclusion(positionSS, viewDepth, positionWS, pnormalWS, lightChannels);
                float3 indirectDiffuse = ForwardIndirectDiffuse(positionSS, microfaceContext.AlbedoColor, IndirectIrradiance(baked, pnormalWS, _AtmosphereSkySH), occlusion);
                float3 reflectionWS = reflect(-cameraDirWS, pnormalWS);
                float3 sky = SampleGGXCubemapArray(_AtmosphereGGXPrefilter, reflectionWS, microfaceContext.RoughnessClamp, _AtmosphereIBLMaxMip);
                float3 environmentBRDF = EnvBRDFApprox(microfaceContext.SpecularColor, microfaceContext.RoughnessClamp, saturate(dot(pnormalWS, cameraDirWS))).rgb;
                float3 environmentSpecular = ForwardEnvironmentSpecular(positionSS,
                    BlendReflectionProbesWithSky(positionWS, reflectionWS, microfaceContext.RoughnessClamp, positionSS, viewDepth, sky),
                    environmentBRDF, occlusion, microfaceContext.RoughnessClamp, pnormalWS, cameraDirWS, reflectionWS);
                float3 directDiffuse;
                float3 direct = EvaluateSurfaceLights(positionWS, pnormalWS, cameraDirWS, microfaceContext, SelectMixedLightVisibility(mask), viewDepth, lightChannels, positionSS, directDiffuse);
                ForwardFragmentOutput output = WriteForwardColor(_EmissionColor.rgb + indirectDiffuse + direct + environmentSpecular, indirectDiffuse + directDiffuse);
                return output;
			}
			ENDHLSL
		}

		Pass
		{
			Name "RasterEmissivePass"
			Tags { "LightMode" = "RasterEmissivePass" }
			ZTest Equal
			ZWrite Off
			Cull Back
			Blend One One
			// ShaderLab render state uses the literal value of StencilBits.Deferred.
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
			#pragma multi_compile_instancing
			#pragma instancing_options procedural:SetupInfinityInstance
			#pragma multi_compile _ INFINITY_LOD_DITHER

			#include "../Library/ShaderVariables.hlsl"
			#include "../Library/InfinityLitMaterial.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
			#include "../Library/GPUScene.hlsl"

			struct Attributes
			{
				float4 vertexOS : POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct Varyings
			{
				float4 vertexCS : SV_POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			Varyings vert(Attributes In)
			{
				Varyings Out = (Varyings)0;
				UNITY_SETUP_INSTANCE_ID(In);
				UNITY_TRANSFER_INSTANCE_ID(In, Out);
				float4 worldPos = mul(UNITY_MATRIX_M, float4(In.vertexOS.xyz, 1.0));
				Out.vertexCS = mul(UNITY_MATRIX_VP, worldPos);
				return Out;
			}

			float4 frag(Varyings In) : SV_Target
			{
				UNITY_SETUP_INSTANCE_ID(In);
#if defined(INFINITY_LOD_DITHER) && defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
				LODDitheringTransition(uint2(In.vertexCS.xy), MeshInstanceFade(unity_InstanceID));
#endif
				return float4(_EmissionColor.rgb, 0);
			}
			ENDHLSL
		}

		//MotionBuffer
		Pass
		{
			Name "RasterMotionPass"
			Tags { "LightMode" = "RasterMotionPass" }
			ZTest Equal ZWrite Off Cull Back
            Stencil
			{
                Ref 1
                ReadMask 1
                WriteMask 1
                Comp Always
                Pass Replace
            }

			HLSLPROGRAM
            #include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_instancing
            #pragma instancing_options procedural:SetupInfinityInstance
			#pragma multi_compile _ INFINITY_LOD_DITHER
			#pragma enable_debug_symbols

			#include "../Library/ShaderVariables.hlsl"
            #include "../Library/MotionVectors.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
			#include "../Library/GPUScene.hlsl"
            #include "../Library/NativeMotion.hlsl"
			#include "../Library/InfinityLitMaterial.hlsl"

			struct Attributes
			{
				float4 vertex : POSITION;
				uint vertexId : SV_VertexID;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct Varyings
			{
				float4 vertex : SV_POSITION;
				float4 clipPos : TEXCOORD0;
				float4 clipPosOld : TEXCOORD1;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			Varyings vert(Attributes In)
			{
				Varyings Out = (Varyings)0;
				UNITY_SETUP_INSTANCE_ID(In);
				UNITY_TRANSFER_INSTANCE_ID(In, Out);

				float4 WorldPos = mul(UNITY_MATRIX_M, float4(In.vertex.xyz, 1));
				Out.vertex = mul(UNITY_MATRIX_VP, WorldPos);

				Out.clipPos = mul(Matrix_ViewFlipYProj, WorldPos);
				Out.clipPosOld = mul(Matrix_LastViewFlipYProj, NativePreviousPosition(In.vertex, In.vertexId));
				return Out;
			}

            MotionOutput frag(Varyings In)
            {
                UNITY_SETUP_INSTANCE_ID(In);
#if defined(INFINITY_LOD_DITHER) && defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
                LODDitheringTransition(uint2(In.vertex.xy), MeshInstanceFade(unity_InstanceID));
#endif
                MotionOutput output;
                output.velocity = SurfaceVelocity(In.clipPos, In.clipPosOld);
                return output;
            }

			ENDHLSL
		}

		Pass
		{
			Name "RasterTranslucentDepthPass"
			Tags { "LightMode" = "RasterTranslucentDepthPass" }
			ZTest LEqual ZWrite On Cull Back
			ColorMask 0

			HLSLPROGRAM
            #include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_instancing
            #pragma instancing_options procedural:SetupInfinityInstance

			#include "../Library/ShaderVariables.hlsl"
            #include "../Library/MotionVectors.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
			#include "../Library/GPUScene.hlsl"
            #include "../Library/NativeMotion.hlsl"

			struct Attributes
			{
				float4 vertex : POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct Varyings
			{
				float4 vertex : SV_POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			Varyings vert(Attributes In)
			{
				Varyings Out = (Varyings)0;
				UNITY_SETUP_INSTANCE_ID(In);
				UNITY_TRANSFER_INSTANCE_ID(In, Out);
				float4 worldPos = mul(UNITY_MATRIX_M, float4(In.vertex.xyz, 1.0));
				Out.vertex = mul(UNITY_MATRIX_VP, worldPos);
				return Out;
			}

			float4 frag(Varyings In) : SV_Target
			{
				return 0;
			}
			ENDHLSL
		}

		Pass
		{
			Name "RasterTranslucentT0Pass"
			Tags { "LightMode" = "RasterTranslucentT0Pass" }
			ZTest LEqual ZWrite Off Cull Back
			Blend 0 SrcAlpha OneMinusSrcAlpha
			Blend 1 One Zero
			Blend 2 One Zero

			HLSLPROGRAM
            #include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
            #pragma multi_compile _ INFINITY_WRITE_REACTIVE_MASK
            #include "../Library/TranslucentOutput.hlsl"
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_instancing
            #pragma instancing_options procedural:SetupInfinityInstance
			#pragma multi_compile _ _VOLUMETRIC_FOG
			#pragma multi_compile _ _AERIAL_PERSPECTIVE

			#include "../Library/ShaderVariables.hlsl"
            #include "../Library/MotionVectors.hlsl"
			#include "../Library/TranslucentCommon.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
			#include "../Library/GPUScene.hlsl"
            #include "../Library/NativeMotion.hlsl"
			#include "../Library/InfinityLitMaterial.hlsl"
			Texture2D _MainTex;
			SamplerState sampler_MainTex;

			struct Attributes
			{
				float2 uv : TEXCOORD0;
				float4 vertex : POSITION;
				uint vertexId : SV_VertexID;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct Varyings
			{
				float2 uv : TEXCOORD0;
				float3 worldPos : TEXCOORD1;
				float4 clipPos : TEXCOORD2;
				float4 clipPosOld : TEXCOORD3;
				float4 vertex : SV_POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct FragOutput
			{
				float4 color : SV_Target0;

#if defined(INFINITY_WRITE_REACTIVE_MASK)
				float reactive : SV_Target1;
#endif
				float2 motion : INFINITY_MOTION_TARGET;
			};

			Varyings vert(Attributes In)
			{
				Varyings Out = (Varyings)0;
				UNITY_SETUP_INSTANCE_ID(In);
				UNITY_TRANSFER_INSTANCE_ID(In, Out);
				Out.uv = In.uv;
				float4 worldPos = mul(UNITY_MATRIX_M, float4(In.vertex.xyz, 1.0));
				Out.worldPos = worldPos.xyz;
				Out.vertex = mul(UNITY_MATRIX_VP, worldPos);
				Out.clipPos = mul(Matrix_ViewFlipYProj, worldPos);
				Out.clipPosOld = mul(Matrix_LastViewFlipYProj, NativePreviousPosition(In.vertex, In.vertexId));
				return Out;
			}

			FragOutput frag(Varyings In)
			{
				float2 screenUV = In.vertex.xy / _ScreenParams.xy;
				float linearDepth = length(In.worldPos - _WorldSpaceCameraPos);
				float3 albedo = InfinitySampleSurface2D(_MainTex, sampler_MainTex, In.uv).rgb * _BaseColor.rgb;
				FragOutput o;
				o.color = ApplyT0Fog(albedo, _BaseColor.a, screenUV, linearDepth);
#if defined(INFINITY_WRITE_REACTIVE_MASK)
				o.reactive = TranslucentReactive(_BaseColor.a);
#endif
				o.motion = SurfaceVelocity(In.clipPos, In.clipPosOld);
				return o;
			}
			ENDHLSL
		}

		Pass
		{
			Name "RasterTranslucentT1Pass"
			Tags { "LightMode" = "RasterTranslucentT1Pass" }
			ZTest LEqual ZWrite Off Cull Back
			Blend 0 SrcAlpha OneMinusSrcAlpha
			Blend 1 One Zero
			Blend 2 One Zero

			HLSLPROGRAM
            #include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
            #pragma multi_compile _ INFINITY_WRITE_REACTIVE_MASK
            #include "../Library/TranslucentOutput.hlsl"
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_instancing
            #pragma instancing_options procedural:SetupInfinityInstance
			#pragma multi_compile _ _REFRACTION_PYRAMID

			#include "../Library/ShaderVariables.hlsl"
            #include "../Library/MotionVectors.hlsl"
			#include "../Library/TranslucentCommon.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
			#include "../Library/GPUScene.hlsl"
            #include "../Library/NativeMotion.hlsl"
			#include "../Library/InfinityLitMaterial.hlsl"
			Texture2D _MainTex;
			SamplerState sampler_MainTex;

			struct Attributes
			{
				float2 uv : TEXCOORD0;
				float3 normal : NORMAL;
				float4 vertex : POSITION;
				uint vertexId : SV_VertexID;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct Varyings
			{
				float2 uv : TEXCOORD0;
				float3 normalWS : TEXCOORD1;
				float4 clipPos : TEXCOORD2;
				float4 clipPosOld : TEXCOORD3;
				float4 vertex : SV_POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct FragOutput
			{
				float4 color : SV_Target0;

#if defined(INFINITY_WRITE_REACTIVE_MASK)
				float reactive : SV_Target1;
#endif
				float2 motion : INFINITY_MOTION_TARGET;
			};

			Varyings vert(Attributes In)
			{
				Varyings Out = (Varyings)0;
				UNITY_SETUP_INSTANCE_ID(In);
				UNITY_TRANSFER_INSTANCE_ID(In, Out);
				Out.uv = In.uv;
				float4 worldPos = mul(UNITY_MATRIX_M, float4(In.vertex.xyz, 1.0));
				Out.normalWS = normalize(mul((float3x3)UNITY_MATRIX_M, In.normal));
				Out.vertex = mul(UNITY_MATRIX_VP, worldPos);
				Out.clipPos = mul(Matrix_ViewFlipYProj, worldPos);
				Out.clipPosOld = mul(Matrix_LastViewFlipYProj, NativePreviousPosition(In.vertex, In.vertexId));
				return Out;
			}

			FragOutput frag(Varyings In)
			{
				float2 screenUV = In.vertex.xy / _ScreenParams.xy;
				float glassDepth = InfinitySampleLevel(_TranslucentDepthTexture,Global_point_clamp_sampler,screenUV,0).r;
				float thickness = saturate(abs(LinearEyeDepth(In.vertex.z, _ZBufferParams) - LinearEyeDepth(glassDepth, _ZBufferParams)) * 0.05);
				float4 refracted = SampleRefractionPyramid(screenUV, normalize(In.normalWS), _RefractionStrength * (0.25 + thickness), _Roughness);
				float3 albedo = InfinitySampleSurface2D(_MainTex, sampler_MainTex, In.uv).rgb * _BaseColor.rgb;
				float3 color = lerp(albedo, refracted.rgb * albedo, saturate(_BaseColor.a));
				FragOutput o;
				o.color = float4(color, _BaseColor.a);
#if defined(INFINITY_WRITE_REACTIVE_MASK)
				o.reactive = TranslucentReactive(_BaseColor.a);
#endif
				o.motion = SurfaceVelocity(In.clipPos, In.clipPosOld);
				return o;
			}
			ENDHLSL
		}

		Pass
		{
			Name "RasterTranslucentT2Pass"
			Tags { "LightMode" = "RasterTranslucentT2Pass" }
			ZTest LEqual ZWrite Off Cull Back
			Blend 0 SrcAlpha OneMinusSrcAlpha
			Blend 1 One Zero
			Blend 2 One Zero

			HLSLPROGRAM
            #include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
            #pragma multi_compile _ INFINITY_WRITE_REACTIVE_MASK
            #include "../Library/TranslucentOutput.hlsl"
			#pragma target 4.5
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_instancing
            #pragma instancing_options procedural:SetupInfinityInstance

			#include "../Library/ShaderVariables.hlsl"
            #include "../Library/MotionVectors.hlsl"
			#include "../Library/TranslucentCommon.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/UnityInstancing.hlsl"
			#include "../Library/GPUScene.hlsl"
            #include "../Library/NativeMotion.hlsl"
			#include "../Library/InfinityLitMaterial.hlsl"
			Texture2D _MainTex;
			SamplerState sampler_MainTex;

			struct Attributes
			{
				float2 uv : TEXCOORD0;
				float4 vertex : POSITION;
				uint vertexId : SV_VertexID;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct Varyings
			{
				float2 uv : TEXCOORD0;
				float4 clipPos : TEXCOORD1;
				float4 clipPosOld : TEXCOORD2;
				float4 vertex : SV_POSITION;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct FragOutput
			{
				float4 color : SV_Target0;

#if defined(INFINITY_WRITE_REACTIVE_MASK)
				float reactive : SV_Target1;
#endif
				float2 motion : INFINITY_MOTION_TARGET;
			};

			Varyings vert(Attributes In)
			{
				Varyings Out = (Varyings)0;
				UNITY_SETUP_INSTANCE_ID(In);
				UNITY_TRANSFER_INSTANCE_ID(In, Out);
				Out.uv = In.uv;
				float4 worldPos = mul(UNITY_MATRIX_M, float4(In.vertex.xyz, 1.0));
				Out.vertex = mul(UNITY_MATRIX_VP, worldPos);
				Out.clipPos = mul(Matrix_ViewFlipYProj, worldPos);
				Out.clipPosOld = mul(Matrix_LastViewFlipYProj, NativePreviousPosition(In.vertex, In.vertexId));
				return Out;
			}

			FragOutput frag(Varyings In)
			{
				float3 albedo = InfinitySampleSurface2D(_MainTex, sampler_MainTex, In.uv).rgb * _BaseColor.rgb;
				FragOutput o;
				o.color = float4(albedo, _BaseColor.a);
#if defined(INFINITY_WRITE_REACTIVE_MASK)
				o.reactive = TranslucentReactive(_BaseColor.a);
#endif
				o.motion = SurfaceVelocity(In.clipPos, In.clipPosOld);
				return o;
			}
			ENDHLSL
		}

		//BakeLighting
		Pass
		{
			Name "Meta"
			Tags { "LightMode" = "Meta" }

			Cull Off

			HLSLPROGRAM
            #include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
			#pragma vertex vert
			#pragma fragment frag

			#include "../Library/ShaderVariables.hlsl"
            #include "../Library/MotionVectors.hlsl"
			#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

			#include "../Library/InfinityLitMaterial.hlsl"

			CBUFFER_START(UnityMetaPass)
				bool4 unity_MetaVertexControl;
				bool4 unity_MetaFragmentControl;
			CBUFFER_END

			float unity_OneOverOutputBoost;
			float unity_MaxOutputValue;
			float unity_UseLinearSpace;
			Texture2D _MainTex;
			SamplerState sampler_MainTex;

			struct MetaInput
			{
				float3 Albedo;
				float3 Emission;
				float3 SpecularColor;
			};

			struct Attributes
			{
				float4 positionOS   : POSITION;
				float3 normalOS     : NORMAL;
				float2 uv0          : TEXCOORD0;
				float2 uv1          : TEXCOORD1;
				float2 uv2          : TEXCOORD2;
			};

			struct Varyings
			{
				float4 pos:SV_POSITION;
				float2 uv:TEXCOORD1;
			};

			float4 MetaVertexPosition(float4 positionOS, float2 uv1, float2 uv2, float4 uv1ST, float4 uv2ST)
			{
				if (unity_MetaVertexControl.x)
				{
					positionOS.xy = uv1 * uv1ST.xy + uv1ST.zw;
					// OpenGL right now needs to actually use incoming vertex position,
					// so use it in a very dummy way
					positionOS.z = positionOS.z > 0 ? REAL_MIN : 0.0f;
				}
				if (unity_MetaVertexControl.y)
				{
					positionOS.xy = uv2 * uv2ST.xy + uv2ST.zw;
					// OpenGL right now needs to actually use incoming vertex position,
					// so use it in a very dummy way
					positionOS.z = positionOS.z > 0 ? REAL_MIN : 0.0f;
				}
				return mul(unity_MatrixVP, float4(positionOS.xyz, 1.0));
			}

			float4 MetaFragment(MetaInput input)
			{
				float4 res = 0;
				if (unity_MetaFragmentControl.x)
				{
					res = float4(input.Albedo, 1.0);

					// Albedo boost from LightmapSettings (globals are read-only; clamp a copy).
					float oneOverOutputBoost = saturate(unity_OneOverOutputBoost);
					res.rgb = clamp(PositivePow(res.rgb, oneOverOutputBoost), 0, unity_MaxOutputValue);
				}
				if (unity_MetaFragmentControl.y)
				{
					float3 emission;
					if (unity_UseLinearSpace)
						emission = input.Emission;
					else
						emission = LinearToSRGB(input.Emission);

					res = float4(emission, 1.0);
				}
				return res;
			}

			Varyings vert(Attributes In)
			{
				Varyings Out;

				Out.uv = In.uv0;
				//Out.pos = mul(unity_MatrixVP, float4(In.positionOS.xyz, 1.0));
				Out.pos = MetaVertexPosition(In.positionOS, In.uv1, In.uv2, unity_LightmapST, unity_DynamicLightmapST);
				return Out;
			}

			float4 frag(Varyings In) : SV_Target
			{
				MetaInput Out;
				Out.Albedo = _MainTex.Sample(sampler_MainTex,In.uv).rgb * _BaseColor.rgb;
				Out.Emission = _EmissionColor.rgb;
				Out.SpecularColor = 0.04;
				return MetaFragment(Out);
			}
			ENDHLSL
		}
	}
	CustomEditor "InfinityTech.Rendering.Editor.InfinityLitGUI"
}
