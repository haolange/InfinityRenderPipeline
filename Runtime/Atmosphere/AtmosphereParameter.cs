using System;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Rendering.Atmosphere;

namespace InfinityTech.Rendering.Pipeline
{
    public struct AtmosphereParameter : IEquatable<AtmosphereParameter>
    {
        public float planetRadius;
        public float atmosphereHeight;
        public Color rayleighScattering;
        public float rayleighHeight;
        public float mieScattering;
        public float mieAbsorption;
        public float mieHeight;
        public float mieAnisotropy;
        public Color ozoneAbsorption;
        public float ozoneLayerCenter;
        public float ozoneLayerWidth;
        public Color groundAlbedo;
        public float brightness;
        public float multiScatterStrength;
        public float sunAngle;
        public bool drawGround;
        public int transmittanceLUTWidth;
        public int transmittanceLUTHeight;
        public int multiScatteringLUTSize;
        public int skyViewLUTWidth;
        public int skyViewLUTHeight;
        public int aerialPerspectiveSize;
        public float aerialPerspectiveDistance;
        public int cubemapSize;

        // Hillaire coefficients are stored per kilometer. Integration and Unity world units are meters.
        public const float ScatterPerKmToPerMeter = 0.001f;

        public const float EarthPlanetRadius = 6360000.0f;
        public const float EarthAtmosphereHeight = 60000.0f;
        public static readonly Color EarthRayleighScattering = new Color(0.00580f, 0.01356f, 0.03310f, 1.0f);
        public const float EarthRayleighHeight = 8000.0f;
        public const float EarthMieScattering = 0.003996f;
        public const float EarthMieAbsorption = 0.000444f;
        public const float EarthMieHeight = 1200.0f;
        public const float EarthMieAnisotropy = 0.8f;
        public static readonly Color EarthOzoneAbsorption = new Color(0.000650f, 0.001881f, 0.000085f, 1.0f);
        public const float EarthOzoneLayerCenter = 25000.0f;
        public const float EarthOzoneLayerWidth = 15000.0f;
        public static readonly Color EarthGroundAlbedo = new Color(0.3f, 0.3f, 0.3f, 1.0f);
        public const float EarthBrightness = 1.0f;
        public const float EarthMultiScatterStrength = 1.0f;
        public static readonly float EarthSunAngle = 0.5f / 180.0f * Mathf.PI;

        public const float AtmosphereHeightMin = 10000.0f;
        public const float AtmosphereHeightMax = 120000.0f;
        public const float ScatterScaleMin = 0.1f;
        public const float ScatterScaleMax = 10.0f;
        public const float DensityHeightMin = 100.0f;
        public const float DensityHeightMax = 20000.0f;
        public static readonly float SunAngleMin = 0.1f / 180.0f * Mathf.PI;
        public static readonly float SunAngleMax = 5.0f / 180.0f * Mathf.PI;

        private const string InvalidRangeHint = "Open AtmosphericalProfile Inspector and restore Earth physical ranges.";

        public Vector4 RayleighScatteringPerMeter => (Vector4)rayleighScattering * ScatterPerKmToPerMeter;
        public float MieScatteringPerMeter => mieScattering * ScatterPerKmToPerMeter;
        public float MieAbsorptionPerMeter => mieAbsorption * ScatterPerKmToPerMeter;
        public Vector4 OzoneAbsorptionPerMeter => (Vector4)ozoneAbsorption * ScatterPerKmToPerMeter;

        public static AtmosphereParameter FromProfile(AtmosphericalProfile profile)
        {
            if (profile == null)
            {
                throw new ArgumentNullException(nameof(profile), "InfinityRP: AtmosphericalProfile is required. Atmosphere lives only on the profile.");
            }

            return new AtmosphereParameter
            {
                planetRadius = profile.radius,
                atmosphereHeight = profile.thickness,
                rayleighScattering = profile.rayleighScatter * profile.rayleighStrength,
                rayleighHeight = profile.rayleighHeight,
                mieScattering = profile.mieStrength,
                mieAbsorption = profile.mieAbsorption,
                mieHeight = profile.mieHeight,
                mieAnisotropy = profile.mieAnisotropy,
                ozoneAbsorption = profile.ozoneAbsorption * profile.ozoneStrength,
                ozoneLayerCenter = profile.ozoneLayerCenter,
                ozoneLayerWidth = profile.ozoneLayerWidth,
                groundAlbedo = profile.groundAlbedo,
                brightness = profile.brightness,
                multiScatterStrength = profile.multiScatterStrength,
                sunAngle = profile.sunAngle,
                drawGround = profile.drawGround,
                transmittanceLUTWidth = profile.transmittanceLUTWidth,
                transmittanceLUTHeight = profile.transmittanceLUTHeight,
                multiScatteringLUTSize = profile.multiScatteringLUTSize,
                skyViewLUTWidth = profile.skyViewLUTWidth,
                skyViewLUTHeight = profile.skyViewLUTHeight,
                aerialPerspectiveSize = profile.aerialPerspectiveSize,
                aerialPerspectiveDistance = profile.aerialPerspectiveDistance,
                cubemapSize = profile.cubemapSize
            };
        }

        public void ThrowIfInvalid()
        {
            if (planetRadius <= 0.0f || atmosphereHeight <= 0.0f
                || transmittanceLUTWidth <= 0 || transmittanceLUTHeight <= 0
                || multiScatteringLUTSize <= 0
                || skyViewLUTWidth <= 0 || skyViewLUTHeight <= 0
                || aerialPerspectiveSize <= 0 || aerialPerspectiveDistance <= 0.0f
                || cubemapSize <= 0)
            {
                throw new InvalidOperationException("InfinityRP: AtmosphericalProfile deserialized invalid or zero fields. Open the AtmosphericalProfile Inspector.");
            }

            ThrowIfOutOfRange(IsAtmosphereHeightInRange(atmosphereHeight), "atmosphereHeight", "[10000, 120000] m");
            ThrowIfOutOfRange(IsRayleighScatterInRange(rayleighScattering), "rayleighScattering", "[0.1x, 10x] of Earth Hillaire");
            ThrowIfOutOfRange(IsMieScatteringInRange(mieScattering), "mieScattering", "[0.1x, 10x] of 0.003996");
            ThrowIfOutOfRange(IsMieAbsorptionInRange(mieAbsorption), "mieAbsorption", "[0.1x, 10x] of 0.000444");
            ThrowIfOutOfRange(IsDensityHeightInRange(rayleighHeight), "rayleighHeight", "[100, 20000] m");
            ThrowIfOutOfRange(IsDensityHeightInRange(mieHeight), "mieHeight", "[100, 20000] m");
            ThrowIfOutOfRange(IsOzoneAbsorptionInRange(ozoneAbsorption), "ozoneAbsorption", "rgb > 0");
            ThrowIfOutOfRange(ozoneLayerCenter > 0.0f, "ozoneLayerCenter", "> 0");
            ThrowIfOutOfRange(ozoneLayerWidth > 0.0f, "ozoneLayerWidth", "> 0");
            ThrowIfOutOfRange(IsSunAngleInRange(sunAngle), "sunAngle", "[0.1, 5] degrees");
        }

        public static bool IsAtmosphereHeightInRange(float height)
        {
            return height >= AtmosphereHeightMin && height <= AtmosphereHeightMax;
        }

        public static bool IsRayleighScatterInRange(Color scatter)
        {
            return ChannelInEarthScale(scatter.r, EarthRayleighScattering.r)
                && ChannelInEarthScale(scatter.g, EarthRayleighScattering.g)
                && ChannelInEarthScale(scatter.b, EarthRayleighScattering.b);
        }

        public static bool IsMieScatteringInRange(float mieScattering)
        {
            return ChannelInEarthScale(mieScattering, EarthMieScattering);
        }

        public static bool IsMieAbsorptionInRange(float mieAbsorption)
        {
            return ChannelInEarthScale(mieAbsorption, EarthMieAbsorption);
        }

        public static bool IsDensityHeightInRange(float height)
        {
            return height >= DensityHeightMin && height <= DensityHeightMax;
        }

        public static bool IsOzoneAbsorptionInRange(Color absorption)
        {
            return absorption.r > 0.0f && absorption.g > 0.0f && absorption.b > 0.0f;
        }

        public static bool IsSunAngleInRange(float sunAngleRadians)
        {
            return sunAngleRadians >= SunAngleMin && sunAngleRadians <= SunAngleMax;
        }

        private static bool ChannelInEarthScale(float value, float earth)
        {
            return value >= earth * ScatterScaleMin && value <= earth * ScatterScaleMax;
        }

        private static void ThrowIfOutOfRange(bool valid, string fieldName, string rangeText)
        {
            if (!valid)
            {
                throw new InvalidOperationException($"InfinityRP: {fieldName} is outside {rangeText}. {InvalidRangeHint}");
            }
        }

        public bool Equals(AtmosphereParameter other)
        {
            return planetRadius == other.planetRadius
                && atmosphereHeight == other.atmosphereHeight
                && ColorEquals(rayleighScattering, other.rayleighScattering)
                && rayleighHeight == other.rayleighHeight
                && mieScattering == other.mieScattering
                && mieAbsorption == other.mieAbsorption
                && mieHeight == other.mieHeight
                && mieAnisotropy == other.mieAnisotropy
                && ColorEquals(ozoneAbsorption, other.ozoneAbsorption)
                && ozoneLayerCenter == other.ozoneLayerCenter
                && ozoneLayerWidth == other.ozoneLayerWidth
                && ColorEquals(groundAlbedo, other.groundAlbedo)
                && brightness == other.brightness
                && multiScatterStrength == other.multiScatterStrength
                && sunAngle == other.sunAngle
                && drawGround == other.drawGround
                && transmittanceLUTWidth == other.transmittanceLUTWidth
                && transmittanceLUTHeight == other.transmittanceLUTHeight
                && multiScatteringLUTSize == other.multiScatteringLUTSize
                && skyViewLUTWidth == other.skyViewLUTWidth
                && skyViewLUTHeight == other.skyViewLUTHeight
                && aerialPerspectiveSize == other.aerialPerspectiveSize
                && aerialPerspectiveDistance == other.aerialPerspectiveDistance
                && cubemapSize == other.cubemapSize;
        }

        public override bool Equals(object obj)
        {
            return obj is AtmosphereParameter other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 23 + planetRadius.GetHashCode();
                hash = hash * 23 + atmosphereHeight.GetHashCode();
                hash = hash * 23 + ColorHash(rayleighScattering);
                hash = hash * 23 + rayleighHeight.GetHashCode();
                hash = hash * 23 + mieScattering.GetHashCode();
                hash = hash * 23 + mieAbsorption.GetHashCode();
                hash = hash * 23 + mieHeight.GetHashCode();
                hash = hash * 23 + mieAnisotropy.GetHashCode();
                hash = hash * 23 + ColorHash(ozoneAbsorption);
                hash = hash * 23 + ozoneLayerCenter.GetHashCode();
                hash = hash * 23 + ozoneLayerWidth.GetHashCode();
                hash = hash * 23 + ColorHash(groundAlbedo);
                hash = hash * 23 + brightness.GetHashCode();
                hash = hash * 23 + multiScatterStrength.GetHashCode();
                hash = hash * 23 + sunAngle.GetHashCode();
                hash = hash * 23 + (drawGround ? 1 : 0);
                hash = hash * 23 + transmittanceLUTWidth;
                hash = hash * 23 + transmittanceLUTHeight;
                hash = hash * 23 + multiScatteringLUTSize;
                hash = hash * 23 + skyViewLUTWidth;
                hash = hash * 23 + skyViewLUTHeight;
                hash = hash * 23 + aerialPerspectiveSize;
                hash = hash * 23 + aerialPerspectiveDistance.GetHashCode();
                hash = hash * 23 + cubemapSize;
                return hash;
            }
        }

        private static bool ColorEquals(Color a, Color b)
        {
            return a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;
        }

        private static int ColorHash(Color color)
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 23 + color.r.GetHashCode();
                hash = hash * 23 + color.g.GetHashCode();
                hash = hash * 23 + color.b.GetHashCode();
                hash = hash * 23 + color.a.GetHashCode();
                return hash;
            }
        }
    }

    // What the per-camera atmosphere LUTs depend on, the sun's illuminance included: the sky-view and aerial-perspective
    // tables and the sun buffer scale with it. The camera position is quantized to 1 m, an accepted approximation; the aerial perspective volume is aligned to the view frustum, so the view direction and
    // projection (FlipYProj times the rotation of WorldToView, the unjittered transform the kernel inverts) are exact.
    internal struct AtmosphereViewKey : IEquatable<AtmosphereViewKey>
    {
        public AtmosphereParameter parameter;
        public Vector3 sunDirection;
        public Vector3 sunIlluminance;
        public int cameraX;
        public int cameraY;
        public int cameraZ;
        public Matrix4x4 directionProjection;

        public static AtmosphereViewKey Create(in AtmosphereParameter parameter, Vector3 sunDirection, Vector3 sunIlluminance,
            Vector3 cameraPosition, Matrix4x4 worldToView, Matrix4x4 flipYProjection)
        {
            worldToView.SetColumn(3, new Vector4(0, 0, 0, 1));
            return new AtmosphereViewKey
            {
                parameter = parameter,
                sunDirection = sunDirection,
                sunIlluminance = sunIlluminance,
                cameraX = Mathf.FloorToInt(cameraPosition.x),
                cameraY = Mathf.FloorToInt(cameraPosition.y),
                cameraZ = Mathf.FloorToInt(cameraPosition.z),
                directionProjection = flipYProjection * worldToView
            };
        }

        public bool Equals(AtmosphereViewKey other)
        {
            return parameter.Equals(other.parameter)
                && sunDirection.x == other.sunDirection.x
                && sunDirection.y == other.sunDirection.y
                && sunDirection.z == other.sunDirection.z
                && sunIlluminance.Equals(other.sunIlluminance)
                && cameraX == other.cameraX
                && cameraY == other.cameraY
                && cameraZ == other.cameraZ
                && directionProjection.Equals(other.directionProjection);
        }

        public override bool Equals(object obj)
        {
            return obj is AtmosphereViewKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 23 + parameter.GetHashCode();
                hash = hash * 23 + sunDirection.x.GetHashCode();
                hash = hash * 23 + sunDirection.y.GetHashCode();
                hash = hash * 23 + sunDirection.z.GetHashCode();
                hash = hash * 23 + sunIlluminance.GetHashCode();
                hash = hash * 23 + cameraX;
                hash = hash * 23 + cameraY;
                hash = hash * 23 + cameraZ;
                hash = hash * 23 + directionProjection.GetHashCode();
                return hash;
            }
        }
    }

    // The sky cubemap, its GGX prefilter and SH scale with the sun's illuminance as well as its direction.
    internal struct AtmosphereIBLKey : IEquatable<AtmosphereIBLKey>
    {
        public AtmosphereParameter parameter;
        public Vector3 sunDirection;
        public Vector3 sunIlluminance;

        public static AtmosphereIBLKey Create(in AtmosphereParameter parameter, Vector3 sunDirection, Vector3 sunIlluminance)
        {
            return new AtmosphereIBLKey
            {
                parameter = parameter,
                sunDirection = sunDirection,
                sunIlluminance = sunIlluminance
            };
        }

        public bool Equals(AtmosphereIBLKey other)
        {
            return parameter.Equals(other.parameter)
                && sunDirection.x == other.sunDirection.x
                && sunDirection.y == other.sunDirection.y
                && sunDirection.z == other.sunDirection.z
                && sunIlluminance.Equals(other.sunIlluminance);
        }

        public override bool Equals(object obj)
        {
            return obj is AtmosphereIBLKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 23 + parameter.GetHashCode();
                hash = hash * 23 + sunDirection.x.GetHashCode();
                hash = hash * 23 + sunDirection.y.GetHashCode();
                hash = hash * 23 + sunDirection.z.GetHashCode();
                hash = hash * 23 + sunIlluminance.GetHashCode();
                return hash;
            }
        }
    }

    internal struct PreviewIBLKey : IEquatable<PreviewIBLKey>
    {
        public int cubemapSize;
        public PreviewEnvironmentSource source;

        public static PreviewIBLKey Create(int cubemapSize, in PreviewEnvironmentSource source)
        {
            return new PreviewIBLKey
            {
                cubemapSize = cubemapSize,
                source = source
            };
        }

        public bool Equals(PreviewIBLKey other)
            => cubemapSize == other.cubemapSize && source.Equals(other.source);

        public override bool Equals(object obj)
            => obj is PreviewIBLKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 23 + cubemapSize;
                hash = hash * 23 + source.GetHashCode();
                return hash;
            }
        }
    }

    // Per-camera resolved sky light snapshot derived once in PrepareCamera from the winning SkyLight component.
    internal readonly struct SkyLightState : IEquatable<SkyLightState>
    {
        public readonly bool hasSkyLight;
        public readonly ESkyLightSource sourceMode;
        public readonly Texture cubemap;
        public readonly ulong cubemapId;
        public readonly uint cubemapUpdateCount;
        public readonly float rotationRadians;
        public readonly Color linearTint;
        public readonly float diffuseIntensity;
        public readonly float specularIntensity;
        public readonly bool overrideSkyBackground;
        public readonly float backgroundIntensity;
        public readonly bool enableAerialPerspective;

        public static SkyLightState Default => new SkyLightState(
            false, ESkyLightSource.Atmosphere, null, 0ul, 0u, 0.0f, Color.white, 1.0f, 1.0f, false, 1.0f, true);

        public bool hasValidCubemap => cubemap != null && cubemap.dimension == TextureDimension.Cube && cubemap.width >= 8;

        public bool usesCubemapSource => sourceMode == ESkyLightSource.Cubemap;

        public bool usesCubemapBackground => usesCubemapSource && overrideSkyBackground;

        private SkyLightState(
            bool hasSkyLight,
            ESkyLightSource sourceMode,
            Texture cubemap,
            ulong cubemapId,
            uint cubemapUpdateCount,
            float rotationRadians,
            Color linearTint,
            float diffuseIntensity,
            float specularIntensity,
            bool overrideSkyBackground,
            float backgroundIntensity,
            bool enableAerialPerspective)
        {
            this.hasSkyLight = hasSkyLight;
            this.sourceMode = sourceMode;
            this.cubemap = cubemap;
            this.cubemapId = cubemapId;
            this.cubemapUpdateCount = cubemapUpdateCount;
            this.rotationRadians = rotationRadians;
            this.linearTint = linearTint;
            this.diffuseIntensity = diffuseIntensity;
            this.specularIntensity = specularIntensity;
            this.overrideSkyBackground = overrideSkyBackground;
            this.backgroundIntensity = backgroundIntensity;
            this.enableAerialPerspective = enableAerialPerspective;
        }

        public static SkyLightState FromComponent(SkyLight skyLight)
        {
            if (skyLight == null)
            {
                return Default;
            }

            Texture validCube = skyLight.HasValidCubemap() ? skyLight.cubemap : null;
            bool isCubemapMode = skyLight.sourceMode == ESkyLightSource.Cubemap;
            return new SkyLightState(
                true,
                skyLight.sourceMode,
                validCube,
                validCube != null ? UnityEntityId.ToUInt64(validCube) : 0ul,
                validCube != null ? validCube.updateCount : 0u,
                isCubemapMode ? skyLight.rotation * Mathf.Deg2Rad : 0.0f,
                skyLight.tint.linear,
                Mathf.Max(0.0f, skyLight.diffuseIntensity),
                Mathf.Max(0.0f, skyLight.specularIntensity),
                isCubemapMode && skyLight.overrideSkyBackground,
                Mathf.Max(0.0f, skyLight.backgroundIntensity),
                !isCubemapMode || skyLight.enableAerialPerspective);
        }

        public Color ResolveDiffuseScale()
        {
            if (usesCubemapSource && !hasValidCubemap)
            {
                return Color.black;
            }
            return linearTint * diffuseIntensity;
        }

        public Color ResolveSpecularScale()
        {
            if (usesCubemapSource && !hasValidCubemap)
            {
                return Color.black;
            }
            return linearTint * specularIntensity;
        }

        public Color ResolveBackgroundScale()
        {
            if (!usesCubemapBackground || !hasValidCubemap)
            {
                return Color.black;
            }
            return linearTint * backgroundIntensity;
        }

        public bool Equals(SkyLightState other)
        {
            return hasSkyLight == other.hasSkyLight
                && sourceMode == other.sourceMode
                && cubemapId == other.cubemapId
                && cubemapUpdateCount == other.cubemapUpdateCount
                && rotationRadians == other.rotationRadians
                && linearTint.Equals(other.linearTint)
                && diffuseIntensity == other.diffuseIntensity
                && specularIntensity == other.specularIntensity
                && overrideSkyBackground == other.overrideSkyBackground
                && backgroundIntensity == other.backgroundIntensity
                && enableAerialPerspective == other.enableAerialPerspective;
        }

        public override bool Equals(object obj) => obj is SkyLightState other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 23 + (hasSkyLight ? 1 : 0);
                hash = hash * 23 + (int)sourceMode;
                hash = hash * 23 + cubemapId.GetHashCode();
                hash = hash * 23 + cubemapUpdateCount.GetHashCode();
                hash = hash * 23 + rotationRadians.GetHashCode();
                hash = hash * 23 + linearTint.GetHashCode();
                hash = hash * 23 + diffuseIntensity.GetHashCode();
                hash = hash * 23 + specularIntensity.GetHashCode();
                hash = hash * 23 + (overrideSkyBackground ? 1 : 0);
                hash = hash * 23 + backgroundIntensity.GetHashCode();
                hash = hash * 23 + (enableAerialPerspective ? 1 : 0);
                return hash;
            }
        }
    }

    // Key for prefiltered custom SkyLight cubemap IBL. Intentionally excludes tint, intensity, and rotation so
    // editing those properties updates ViewUniform without re-running cubemap filtering or SH projection.
    internal struct CustomSkyIBLKey : IEquatable<CustomSkyIBLKey>
    {
        public int cubemapSize;
        public ulong cubemapId;
        public uint updateCount;

        public static CustomSkyIBLKey Create(int cubemapSize, in SkyLightState skyLight)
        {
            return new CustomSkyIBLKey
            {
                cubemapSize = cubemapSize,
                cubemapId = skyLight.cubemapId,
                updateCount = skyLight.cubemapUpdateCount
            };
        }

        public bool Equals(CustomSkyIBLKey other)
            => cubemapSize == other.cubemapSize && cubemapId == other.cubemapId && updateCount == other.updateCount;

        public override bool Equals(object obj)
            => obj is CustomSkyIBLKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 23 + cubemapSize;
                hash = hash * 23 + cubemapId.GetHashCode();
                hash = hash * 23 + updateCount.GetHashCode();
                return hash;
            }
        }
    }
}
