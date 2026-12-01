#include "Packages/com.infinity.render-pipeline/Shaders/Library/TextureView.hlsl"
#ifndef _SpatialFilter_
#define _SpatialFilter_

#define BLUR_RADIUS 8

#include "Common.hlsl"

void GetAO_Depth(float2 sampleUV, inout float occlusion, inout float depth)
{
	depth = ScreenSpaceLinearEyeDepth(InfinitySampleLevel(SRV_DepthTexture,Global_bilinear_clamp_sampler,sampleUV,0).r);
	occlusion = InfinitySampleLevel(SRV_OcclusionTexture,Global_bilinear_clamp_sampler,sampleUV,0).r;
}

float CrossBilateralWeight(float radius, float sampleDepth, float sceneDepth)
{
	float blurSigma = (float)BLUR_RADIUS * 0.5;
	float blurFalloff = 1 / (2 * blurSigma * blurSigma);
    float edgeStop = (sceneDepth - sampleDepth) * Sharpness / max(0.01 * sceneDepth, 0.001);
	return exp2(-radius * radius * blurFalloff - edgeStop * edgeStop);
}

void ProcessSample(float occlusion, float sampleDepth, float radius, float sceneDepth, inout float totalOcclusion, inout float totalWeight)
{
	float weight = CrossBilateralWeight(radius, sceneDepth, sampleDepth);
	totalWeight += weight;
	totalOcclusion += weight * occlusion;
}

void ProcessRadius(float2 screenUV, float2 deltaUV, float sceneDepth, inout float totalOcclusion, inout float totalWeight)
{
	float radius = 1;
	float sampleDepth = 0;
	float occlusion = 0;
	float2 sampleUV = 0;

	[unroll]
	for (; radius <= BLUR_RADIUS / 2; radius += 1)
	{
		sampleUV = screenUV + radius * deltaUV;
		GetAO_Depth(sampleUV, occlusion, sampleDepth);
		ProcessSample(occlusion, sampleDepth, radius, sceneDepth, totalOcclusion, totalWeight);
	}

	[unroll]
	for (; radius <= BLUR_RADIUS; radius += 2)
	{
		sampleUV = screenUV + (radius + 0.5f) * deltaUV;
		GetAO_Depth(sampleUV, occlusion, sampleDepth);
		ProcessSample(occlusion, sampleDepth, radius, sceneDepth, totalOcclusion, totalWeight);
	}
}

float BilateralBlur(float2 screenUV, float2 deltaUV)
{
	float sceneDepth;
	float totalWeight = 1;
	float totalOcclusion;
	GetAO_Depth(screenUV, totalOcclusion, sceneDepth);

	ProcessRadius(screenUV, -deltaUV, sceneDepth, totalOcclusion, totalWeight);
	ProcessRadius(screenUV, deltaUV, sceneDepth, totalOcclusion, totalWeight);

	return totalOcclusion /= totalWeight;
}

#if defined(AO_BENT_NORMAL)
void GetBentNormal_Depth(float2 sampleUV, inout float3 bentNormal, inout float depth)
{
	depth = ScreenSpaceLinearEyeDepth(InfinitySampleLevel(SRV_DepthTexture, Global_bilinear_clamp_sampler, sampleUV, 0).r);
	bentNormal = DecodeOctahedralNormal(InfinitySampleLevel(SRV_BentNormalTexture, Global_point_clamp_sampler, sampleUV, 0).rg);
}

void ProcessBentRadius(float2 screenUV, float2 deltaUV, float sceneDepth, inout float3 totalBentNormal, inout float totalWeight)
{
	float radius = 1;
	float sampleDepth = 0;
	float3 sampleBent = 0;
	float2 sampleUV = 0;

	[unroll]
	for (; radius <= BLUR_RADIUS / 2; radius += 1)
	{
		sampleUV = screenUV + radius * deltaUV;
		GetBentNormal_Depth(sampleUV, sampleBent, sampleDepth);
		float weight = CrossBilateralWeight(radius, sceneDepth, sampleDepth);
		totalWeight += weight;
		totalBentNormal += weight * sampleBent;
	}

	[unroll]
	for (; radius <= BLUR_RADIUS; radius += 2)
	{
		sampleUV = screenUV + (radius + 0.5f) * deltaUV;
		GetBentNormal_Depth(sampleUV, sampleBent, sampleDepth);
		float weight = CrossBilateralWeight(radius, sceneDepth, sampleDepth);
		totalWeight += weight;
		totalBentNormal += weight * sampleBent;
	}
}

float2 BilateralBlurBent(float2 screenUV, float2 deltaUV)
{
	float sceneDepth;
	float totalWeight = 1;
	float3 centerBent;
	GetBentNormal_Depth(screenUV, centerBent, sceneDepth);
	float3 totalBent = centerBent;

	ProcessBentRadius(screenUV, -deltaUV, sceneDepth, totalBent, totalWeight);
	ProcessBentRadius(screenUV, deltaUV, sceneDepth, totalBent, totalWeight);

	float lenSq = dot(totalBent, totalBent);
	return EncodeOctahedralNormal(lenSq > 1e-8 ? totalBent * rsqrt(lenSq) : centerBent);
}
#endif
#endif
