#ifndef INFINITY_SPECULAR_VISIBILITY_INCLUDED
#define INFINITY_SPECULAR_VISIBILITY_INCLUDED

// GGX slope variance. Keep a finite peak even for a zero-roughness proxy.
float SpecularAlphaSquared(float roughness)
{
    float alpha = max(roughness * roughness, 0.0025);
    return alpha * alpha;
}

// Integral of D_GGX(N.H) sin(theta) on a view-centered slice. With t = tan(theta / 2)
// the integrand is proportional to t / (a*t*t - 2*b*t + c)^2. The constant cancels
// between visible and open arcs. Evaluate in homogeneous coordinates to include pi.
// xy = clipped arcs (+tangent, -tangent), zw = their unoccluded counterparts.
float2 IntegrateSpecularSlice(float2 horizonCosines, float2 openCosines,
    float normalView, float normalTangent, float normalPlane, float alphaSquared)
{
    float slope = 1 - alphaSquared;
    float a = 1 - slope * normalTangent * normalTangent;
    float4 b = slope * normalView * normalTangent * float4(1, -1, 1, -1);
    float c = 1 - slope * normalView * normalView;
    // a*c - b*b without cancellation around the mirror direction.
    float determinant = alphaSquared + slope * normalPlane * normalPlane;
    float root = sqrt(determinant);
    float4 endpoints = clamp(float4(max(horizonCosines, openCosines), openCosines), -1, 1);
    float4 sine = sqrt(1 - endpoints);
    float4 cosine = sqrt(1 + endpoints);
    float4 offset = a * sine - b * cosine;
    float4 rational = a * sine * offset / (offset * offset + determinant * cosine * cosine);
    float4 arc = atan2(root * sine, c * cosine - b * sine);
    float4 mass = max(0, rational + (b / root) * arc);
    return float2(mass.x + mass.y, mass.z + mass.w) / determinant;
}

// Correction relative to the cosine PDF of an existing RTAO ray. The projected
// cosine cancels the PDF, leaving GGX D times height-correlated Smith visibility.
float SpecularRayWeight(float normalView, float normalLight, float viewLight, float alphaSquared)
{
    float sum = normalView + normalLight;
    float normalHalfSquared = saturate(sum * sum / max(2 + 2 * viewLight, 1e-8));
    float denominator = (1 - normalHalfSquared) + normalHalfSquared * alphaSquared;
    float2 cosines = float2(normalView, normalLight);
    float2 smith = sqrt(alphaSquared + (1 - alphaSquared) * cosines * cosines);
    float weight = 0.5 * alphaSquared / (denominator * denominator * max(dot(smith, cosines.yx), 1e-6));
    return lerp(weight, 1, alphaSquared);
}

// A single sample cannot normalize itself. Keep its relative weight in trace G
// until the first filter combines it with another observation. Bound leverage
// at both ends so a quantized sample cannot erase the other observations.
float EncodeSpecularWeight(float weight)
{
    return weight / (1 + weight);
}

float DecodeSpecularWeight(float encoded)
{
    return clamp(encoded / max(1 - encoded, 1.0 / 255), 1.0 / 16, 16);
}

#endif
