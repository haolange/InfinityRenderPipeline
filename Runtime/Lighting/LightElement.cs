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
        // rgb = color x temperature x intensity (InfinityAdditionalLightData.ResolveRadiance) x the camera's distance fade,
        // applied once on the CPU; a = the native Light's indirect multiplier.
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
        private const int ShapeFlags = LightRecordFlags.Directional | LightRecordFlags.SpotCone | LightRecordFlags.SpotPyramid | LightRecordFlags.SpotBox | LightRecordFlags.Planar;

        /// <summary>
        /// The visibility content version of a world light (LightVisibilityHash): the shape and pose of its world record (a
        /// directional light's position does not change what it reaches), whether it casts shadows and its caster filters.
        /// Radiance, the inner cone and the per-view fields are not part of it. Positions and lengths enter quantized to
        /// 1 / 1024 m and directions and angle terms to 1 / 8192. The baker hashes cooked lights with this same function.
        /// </summary>
        public static ulong ResolveVisibilityHash(in LightRecord record, bool castShadows, ERenderingLayer shadowLayer, int cullingMask)
        {
            var hash = GlobalIllumination.LightVisibilityHash.Start();
            hash.Add((uint)(record.flags & ShapeFlags));
            if ((record.flags & LightRecordFlags.Directional) == 0)
            {
                Add(ref hash, record.positionRange, GlobalIllumination.LightVisibilityHash.LengthStep);
            }
            // A round source without a cone or a length reaches the same surfels however it is turned.
            if ((record.flags & ShapeFlags) != 0 || record.shape.z > 0.0f)
            {
                Add(ref hash, record.forward, GlobalIllumination.LightVisibilityHash.DirectionStep);
                // right.w is the inner cone's falloff scale: it shapes the radiance, not the reach.
                Add(ref hash, new Vector4(record.right.x, record.right.y, record.right.z, 0.0f), GlobalIllumination.LightVisibilityHash.DirectionStep);
            }
            Add(ref hash, record.shape, GlobalIllumination.LightVisibilityHash.DirectionStep);
            Add(ref hash, record.area, GlobalIllumination.LightVisibilityHash.DirectionStep);
            hash.Add(castShadows);
            hash.Add((uint)shadowLayer);
            hash.Add(unchecked((uint)cullingMask));
            return hash.value;
        }

        private static void Add(ref GlobalIllumination.LightVisibilityHash hash, Vector4 value, float step)
        {
            hash.AddQuantized(value.x, step);
            hash.AddQuantized(value.y, step);
            hash.AddQuantized(value.z, step);
            hash.AddQuantized(value.w, step);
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

        // Packs the world record of a light: everything but the per-view fields (distance fade, visible index, shadow
        // allocation, contact bit, cookie and baked-visibility slot). Returns false for an invalid shape, which renders nowhere.
        // The light comes from its InfinityAdditionalLightData; the transform from the frame's pose, the baking output and the
        // indirect multiplier from the native Light, which owns them. radiance.a is the indirect multiplier (no raster
        // shader reads it; global illumination scales a light's bounce by it).
        public static bool PackWorld(InfinityAdditionalLightData data, in Matrix4x4 localToWorld, out LightRecord record)
        {
            record = default;
            LightSourceShape shape = data.shape;
            if (!LightShapeUtility.IsValid(shape))
            {
                return false;
            }

            EResolvedLightShape resolved = LightShapeUtility.Resolve(shape);
            bool directional = resolved == EResolvedLightShape.Directional;
            Light light = data.attachedLight;
            Color radiance = data.ResolveRadiance();
            record.radiance = new Vector4(radiance.r, radiance.g, radiance.b, light.bounceIntensity);
            record.visibleLightIndex = -1;
            record.shadowMatrixIndex = -1;
            record.shadowSliceCount = 0;
            record.cookieIndex = -1;
            record.positionRange.w = directional ? 0 : data.range;
            ApplyPose(ref record, localToWorld);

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
                    float outerCos = Mathf.Cos(data.spotAngle * 0.5f * Mathf.Deg2Rad);
                    float innerCos = Mathf.Cos(Mathf.Min(data.innerSpotAngle, data.spotAngle) * 0.5f * Mathf.Deg2Rad);
                    record.forward.w = outerCos;
                    record.right.w = 1.0f / Mathf.Max(innerCos - outerCos, 1e-4f);
                    break;
                }
                case EResolvedLightShape.SpotPyramid:
                {
                    flags |= LightRecordFlags.SpotPyramid;
                    Vector2 tangents = LightShapeUtility.PyramidTangents(data.spotAngle, shape.pyramidAspect);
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
                    float spotAngle = Mathf.Clamp(data.spotAngle, 1f, 179f);
                    float outerCos = Mathf.Cos(spotAngle * 0.5f * Mathf.Deg2Rad);
                    float innerCos = Mathf.Cos(Mathf.Min(data.innerSpotAngle, spotAngle) * 0.5f * Mathf.Deg2Rad);
                    flags |= LightRecordFlags.Planar | LightRecordFlags.SpotCone;
                    record.forward.w = outerCos;
                    record.right.w = 1.0f / Mathf.Max(innerCos - outerCos, 1e-4f);
                    record.shape.y = LightShapeUtility.DiskConeApexOffset(shape.sourceRadius, spotAngle);
                    break;
                }
            }

            record.misc = new Vector4(Mathf.Clamp01(data.shadowStrength), 1, 0, 0);

            LightBakingOutput baking = light.bakingOutput;
            // LightContext assigns the baked-visibility slot and the MixedShadowmask flag of a mixed directional light.
            record.bakedVisibilitySlot = -1;
            if (baking.isBaked && baking.lightmapBakeType == LightmapBakeType.Baked)
            {
                flags |= LightRecordFlags.Baked;
            }
            record.flags = flags;
            ApplyPublicFields(ref record, data);
            return true;
        }

        // The component's public fields (layer, weights, contact shadow, volumetric, shadow filter) have no setter that
        // could report an edit, so the world record takes them every frame, as the per-camera pack once did.
        public static void ApplyPublicFields(ref LightRecord record, InfinityAdditionalLightData data)
        {
            int flags = record.flags & ~(LightRecordFlags.EnableContactShadow | LightRecordFlags.EnableVolumetric);
            if (data.enableContactShadow)
            {
                flags |= LightRecordFlags.EnableContactShadow;
            }
            if (data.enableVolumetric)
            {
                flags |= LightRecordFlags.EnableVolumetric;
            }
            record.flags = flags;
            record.weights = new Vector4(data.diffuse, data.specular, data.volumetricIntensity, data.volumetricOcclusion);
            record.lightLayer = (int)RenderingLayerUtility.Validate((uint)data.lightLayer);
            record.shadowFilter = (int)data.shadowFilter;
        }

        // Writes the pose of a world record: position (xyz of positionRange), emission axis and right axis; keeps the cone
        // terms in their w.
        public static void ApplyPose(ref LightRecord record, in Matrix4x4 localToWorld)
        {
            Vector3 position = localToWorld.GetColumn(3);
            Vector3 forward = ((Vector3)localToWorld.GetColumn(2)).normalized;
            Vector3 right = ((Vector3)localToWorld.GetColumn(0)).normalized;
            record.positionRange = new Vector4(position.x, position.y, position.z, record.positionRange.w);
            record.forward = new Vector4(forward.x, forward.y, forward.z, record.forward.w);
            record.right = new Vector4(right.x, right.y, right.z, record.right.w);
        }

        // Turns a copy of a world record into a camera's record: the light's radiance as it is now with the Maximum Distance
        // fade of a local light, and the visible light index. The world record holds the radiance of the frame's start, and a
        // beginCameraRendering callback may have switched the light on or recolored it for this camera since; a light that
        // culling returned is on. Returns false when the light is faded out for this camera.
        public static bool ApplyView(ref LightRecord record, InfinityAdditionalLightData data, int visibleIndex, Vector3 cameraPosition)
        {
            float fade = 1.0f;
            if (!record.IsDirectional)
            {
                Vector3 position = new Vector3(record.positionRange.x, record.positionRange.y, record.positionRange.z);
                fade = DistanceFade(Vector3.Distance(cameraPosition, position), data.maxDrawDistance, data.maxDrawDistanceFade);
                if (fade <= 0)
                {
                    return false;
                }
            }
            Color radiance = data.ResolveRadiance();
            record.radiance = new Vector4(radiance.r * fade, radiance.g * fade, radiance.b * fade, record.radiance.w);
            record.visibleLightIndex = visibleIndex;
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
