using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Rendering;

namespace InfinityTech.Rendering.LightPipeline
{
    // Mirrors the LIGHT_FLAG_* defines in Shaders/Library/Lighting/LightRecord.hlsl.
    public static class LightRecordFlags
    {
        public const int EnableShadow = 1 << 0;
        public const int EnableContactShadow = 1 << 1;
        public const int EnableVolumetric = 1 << 2;
        public const int MixedShadowmask = 1 << 3;
        // Direct light is in the lightmaps; the realtime loop skips it.
        public const int Baked = 1 << 4;
        public const int Directional = 1 << 5;
        public const int SpotCone = 1 << 6;
        public const int SpotPyramid = 1 << 7;
        public const int SpotBox = 1 << 8;
        // One-sided surface emitter facing forward: rect when area.xy > 0, otherwise a disk of shape.x.
        public const int Planar = 1 << 9;
    }

    /// <summary>
    /// Packed visible-light record. The first <c>directionalCount</c> entries are directional, the remaining
    /// <c>localCount</c> entries are local lights in visibleLights order; light-list indices are absolute record
    /// indices. There is no shape enum: the shape is the combination of flags and shape parameters (see
    /// <see cref="LightSourceShape"/>).
    /// </summary>
    // GPU-RECORD: LightRecord Shaders/Library/Lighting/LightRecord.hlsl
    [StructLayout(LayoutKind.Sequential)]
    public struct LightRecord
    {
        // rgb = color x temperature x intensity x distance fade, applied once on the CPU; a = 1.
        public Vector4 radiance;
        // xyz = world position; w = range (0 for directional lights).
        public Vector4 positionRange;
        // xyz = emission axis (transform.forward); w = cos(outer spot half angle) for cones.
        public Vector4 forward;
        // xyz = transform.right; w = 1 / (cos inner - cos outer) for cones.
        public Vector4 right;
        // x = sourceRadius, y = shifted-apex offset along -forward (DiskCone only), z = sourceLength (along right), w = tan(sourceAngle / 2).
        public Vector4 shape;
        // Rect: x = width, y = height, z = cos(barn door angle), w = barn door length.
        // Pyramid: x, y = half-angle tangents. Box: x, y = size.
        public Vector4 area;
        // x = diffuse weight, y = specular weight, z = volumetric intensity, w = volumetric shadow weight.
        public Vector4 weights;
        // x = shadow strength, y = shadow distance fade of a local shadow (ShadowAllocator.ShadowDistanceFade; 1 otherwise),
        // z = contact shadow bit, w = a packed local shadow's shadow distance (InfinityAdditionalLightData.ResolveShadowDistance;
        // 0 otherwise, where the shader reads the asset's distance).
        public Vector4 misc;
        public Vector4 shadowAtlasRect;
        public int lightLayer;
        public int flags;
        public int shadowMatrixIndex;
        public int shadowSliceCount;
        public int shadowFilter;
        public int visibleLightIndex;
        // Mixed directional lights: 0 or 1, the sideband slot (G or B) holding the light's baked visibility; -1 otherwise.
        public int bakedVisibilitySlot;
        // Index into the camera's light cookie records; -1 when the light has no cookie or IES block in the atlas.
        public int cookieIndex;

        public bool IsDirectional => (flags & LightRecordFlags.Directional) != 0;
    }

    public static class LightRecordPack
    {
        public static Vector4 Radiance(Color color, float intensity)
        {
            return new Vector4(color.r * intensity, color.g * intensity, color.b * intensity, 1.0f);
        }

        // Fraction of a local light left after Maximum Distance fading (1 = full, 0 = culled).
        public static float DistanceFade(float distanceToCamera, float maxDrawDistance, float fadeLength)
        {
            if (maxDrawDistance <= 0)
            {
                return 1;
            }
            return Mathf.Clamp01((maxDrawDistance - distanceToCamera) / Mathf.Max(fadeLength, 1e-3f));
        }

        public static LightSourceShape ResolveShape(Light light, InfinityAdditionalLightData ext)
        {
            return ext != null ? ext.shape : LightShapeUtility.FromUnityLight(light);
        }

        // Returns false when the light contributes nothing this camera (invalid shape or faded out by distance).
        // Transform, final color, range and spot angle come from the culling snapshot; only fields VisibleLight lacks
        // (inner angle, shadow strength, shadow enable, baking output) are read from the Light.
        public static bool TryPack(in VisibleLight visible, Light light, InfinityAdditionalLightData ext, in LightSourceShape shape, int visibleIndex, Vector3 cameraPosition, out LightRecord record)
        {
            record = default;
            if (!LightShapeUtility.IsValid(shape))
            {
                return false;
            }

            EResolvedLightShape resolved = LightShapeUtility.Resolve(shape);
            Matrix4x4 localToWorld = visible.localToWorldMatrix;
            Vector3 position = localToWorld.GetColumn(3);
            Vector3 forward = ((Vector3)localToWorld.GetColumn(2)).normalized;
            Vector3 right = ((Vector3)localToWorld.GetColumn(0)).normalized;
            bool directional = resolved == EResolvedLightShape.Directional;

            float fade = 1;
            if (!directional && ext != null)
            {
                fade = DistanceFade(Vector3.Distance(cameraPosition, position), ext.maxDrawDistance, ext.maxDrawDistanceFade);
                if (fade <= 0)
                {
                    return false;
                }
            }

            // finalColor is linear color times color-temperature tint times intensity (GraphicsSettings.lightsUseLinearIntensity and lightsUseColorTemperature are set by the pipeline).
            record.radiance = Radiance(visible.finalColor, fade);
            record.visibleLightIndex = visibleIndex;
            record.shadowMatrixIndex = -1;
            record.shadowSliceCount = 0;
            record.cookieIndex = -1;
            record.positionRange = new Vector4(position.x, position.y, position.z, directional ? 0 : visible.range);
            record.forward = new Vector4(forward.x, forward.y, forward.z, 0);
            record.right = new Vector4(right.x, right.y, right.z, 0);

            float packedRadius = resolved is EResolvedLightShape.Sphere or EResolvedLightShape.Tube
                or EResolvedLightShape.SpotCone or EResolvedLightShape.SpotPyramid
                or EResolvedLightShape.Disk or EResolvedLightShape.DiskCone
                ? Mathf.Max(0, shape.sourceRadius) : 0;
            float packedLength = resolved is EResolvedLightShape.Line or EResolvedLightShape.Tube
                ? Mathf.Max(0, shape.sourceLength) : 0;
            float tanSunHalf = directional ? Mathf.Tan(Mathf.Clamp(shape.sourceAngle, 0, 90) * 0.5f * Mathf.Deg2Rad) : 0;
            record.shape = new Vector4(packedRadius, 0, packedLength, tanSunHalf);

            int flags = 0;
            switch (resolved)
            {
                case EResolvedLightShape.Directional:
                    flags |= LightRecordFlags.Directional;
                    break;
                case EResolvedLightShape.SpotCone:
                {
                    flags |= LightRecordFlags.SpotCone;
                    float outerCos = Mathf.Cos(visible.spotAngle * 0.5f * Mathf.Deg2Rad);
                    float innerCos = Mathf.Cos(Mathf.Min(light.innerSpotAngle, visible.spotAngle) * 0.5f * Mathf.Deg2Rad);
                    record.forward.w = outerCos;
                    record.right.w = 1.0f / Mathf.Max(innerCos - outerCos, 1e-4f);
                    break;
                }
                case EResolvedLightShape.SpotPyramid:
                {
                    flags |= LightRecordFlags.SpotPyramid;
                    Vector2 tangents = LightShapeUtility.PyramidTangents(visible.spotAngle, shape.pyramidAspect);
                    record.area = new Vector4(tangents.x, tangents.y, 0, 0);
                    break;
                }
                case EResolvedLightShape.SpotBox:
                    flags |= LightRecordFlags.SpotBox;
                    record.area = new Vector4(shape.boxSize.x, shape.boxSize.y, 0, 0);
                    break;
                case EResolvedLightShape.Rect:
                    flags |= LightRecordFlags.Planar;
                    record.area = new Vector4(shape.sourceWidth, shape.sourceHeight,
                        Mathf.Cos(Mathf.Clamp(shape.barnDoorAngle, 0, 90) * Mathf.Deg2Rad), Mathf.Max(0, shape.barnDoorLength));
                    break;
                case EResolvedLightShape.Disk:
                    flags |= LightRecordFlags.Planar;
                    break;
                case EResolvedLightShape.DiskCone:
                {
                    // Carrier is LightType.Rectangle, so VisibleLight.spotAngle does not carry the cone angle.
                    float spotAngle = Mathf.Clamp(light.spotAngle, 1f, 179f);
                    float outerCos = Mathf.Cos(spotAngle * 0.5f * Mathf.Deg2Rad);
                    float innerCos = Mathf.Cos(Mathf.Min(light.innerSpotAngle, spotAngle) * 0.5f * Mathf.Deg2Rad);
                    flags |= LightRecordFlags.Planar | LightRecordFlags.SpotCone;
                    record.forward.w = outerCos;
                    record.right.w = 1.0f / Mathf.Max(innerCos - outerCos, 1e-4f);
                    record.shape.y = LightShapeUtility.DiskConeApexOffset(shape.sourceRadius, spotAngle);
                    break;
                }
            }

            float diffuse = 1.0f;
            float specular = 1.0f;
            float volIntensity = 1.0f;
            float volOcclusion = 1.0f;
            ERenderingLayer layer = ERenderingLayer.LightLayerDefault;
            if (ext != null)
            {
                diffuse = ext.diffuse;
                specular = ext.specular;
                volIntensity = ext.volumetricIntensity;
                volOcclusion = ext.volumetricOcclusion;
                layer = ext.lightLayer;
                if (ext.enableContactShadow)
                {
                    flags |= LightRecordFlags.EnableContactShadow;
                }
                if (ext.enableVolumetric)
                {
                    flags |= LightRecordFlags.EnableVolumetric;
                }
            }
            else
            {
                flags |= LightRecordFlags.EnableVolumetric;
            }

            record.weights = new Vector4(diffuse, specular, volIntensity, volOcclusion);
            record.misc = new Vector4(Mathf.Clamp01(light.shadowStrength), 1, 0, 0);
            record.lightLayer = (int)RenderingLayerUtility.Validate((uint)layer);

            var baking = light.bakingOutput;
            // LightContext assigns the baked-visibility slot and the MixedShadowmask flag of a mixed directional light.
            record.bakedVisibilitySlot = -1;
            if (baking.isBaked && baking.lightmapBakeType == LightmapBakeType.Baked)
            {
                flags |= LightRecordFlags.Baked;
            }
            record.flags = flags;

            EShadowFilter filter = ext != null ? ext.shadowFilter : EShadowFilter.PCF;
            record.shadowFilter = (int)filter;
            return true;
        }

        // Shadow-map slices a local light needs: 6 cube faces for point / sphere / line / tube lights, one tile for
        // cone, pyramid and box spots, rects and disks; directional lights use the cascades.
        public static int LocalShadowSliceCount(in LightRecord record)
        {
            int flags = record.flags;
            if ((flags & LightRecordFlags.Directional) != 0)
                return 0;
            return (flags & (LightRecordFlags.SpotCone | LightRecordFlags.SpotPyramid | LightRecordFlags.SpotBox | LightRecordFlags.Planar)) != 0 ? 1 : 6;
        }

        public static bool IsConeSpot(in LightRecord record) => (record.flags & LightRecordFlags.SpotCone) != 0;
    }
}
