// Thin film

#ifndef INFINITY_BSDF_THIN_FILM_INCLUDED
#define INFINITY_BSDF_THIN_FILM_INCLUDED

#include "../Common.hlsl"
#include "Fresnel.hlsl"

// Linear Rec.709 from CIE XYZ (D65), the space the shading models' reflectances live in.
static const float3x3 ThinFilmXYZToRec709 =
{
     3.2409699419, -1.5373831776, -0.4986107603,
    -0.9692436363,  1.8759675015,  0.0415550574,
     0.0556300797, -0.2039769589,  1.0569715142
};

// Spectral sensitivity of the CIE observer for an optical path difference in micrometers (Belcour and Barla 2017),
// converted from XYZ to linear Rec.709.
float3 ThinFilmSensitivity(float opticalPathDifference, float shift)
{
    float phase = 2 * Pi * opticalPathDifference * 1e-6;
    float3 value = float3(5.4856e-13, 4.4201e-13, 5.2481e-13);
    float3 position = float3(1.6810e+06, 1.7953e+06, 2.2084e+06);
    float3 variance = float3(4.3278e+09, 9.3046e+09, 6.6121e+09);
    float3 xyz = value * sqrt(2 * Pi * variance) * cos(position * phase + shift) * exp(-variance * phase * phase);
    xyz.x += 9.7470e-14 * sqrt(2 * Pi * 4.5282e+09) * cos(2.2399e+06 * phase + shift) * exp(-4.5282e+09 * phase * phase);
    return mul(ThinFilmXYZToRec709, xyz / 1.0685e-7);
}

// Reflectance of a dielectric film of normalized thickness [0, 1] over a base of reflectance baseFresnel0, seen at
// cosTheta from a medium of index outsideIor (Belcour and Barla 2017, two interference orders).
float3 ThinFilmFresnel(float outsideIor, float cosTheta, float thickness, float3 baseFresnel0)
{
    float opticalDepth = 3 * thickness;
    float filmIor = lerp(2, 1, thickness);
    float sinTheta2 = pow2(outsideIor / filmIor) * (1 - pow2(cosTheta));
    float cosThetaFilm = sqrt(saturate(1 - sinTheta2));

    float filmFresnel0 = IorToFresnel(filmIor, outsideIor);
    float reflection12 = F_Schlick(filmFresnel0, 1, cosTheta);
    float transmission121 = 1 - reflection12;
    float opticalPathDifference = opticalDepth * cosThetaFilm;
    float3 reflection23 = F_Schlick(baseFresnel0, 1, cosThetaFilm);
    float3 reflection123 = clamp(reflection12 * reflection23, 1e-5, 0.9999);
    float3 amplitude123 = sqrt(reflection123);
    float3 transmitted = pow2(transmission121) * reflection23 / (1 - reflection123);
    float3 intensity = reflection12 + transmitted;
    float3 coefficient = transmitted - transmission121;

    [unroll]
    for (int order = 1; order <= 2; ++order)
    {
        coefficient *= amplitude123;
        float3 sensitivity = 2 * ThinFilmSensitivity(order * opticalPathDifference, order * Pi);
        intensity += coefficient * sensitivity;
    }
    return max(intensity, 0);
}

#endif
