using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using Object = UnityEngine.Object;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.MeshPipeline;
using NVector3 = System.Numerics.Vector3;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The bake scene of one volume, read once on the main thread: the static casters within the cooked pages (every page
    /// the volume touches) grown by twice its transport distance (static MeshComponents that affect indirect light, and
    /// static shadow-casting MeshRenderers that are not a lower level of a LODGroup; the set the ray tracing environment
    /// masks as static transport geometry, with whether each casts shadows, its layer and rendering layers), their texture
    /// coordinates and vertex colors, their materials' diffuse reflectance (base color times
    /// one minus metallic) and emission colors as constants, and every enabled Infinity light with its visibility hash
    /// (LightRecordPack.ResolveVisibilityHash, the runtime's function). The cooked light index is the position in the
    /// returned light list. Each renderer's submesh is one owner, numbered from 1 in the returned owner list's order.
    /// </summary>
    internal static class GlobalIlluminationSceneExtraction
    {
        static readonly int s_BaseColorID = Shader.PropertyToID("_BaseColor");
        static readonly int s_ColorID = Shader.PropertyToID("_Color");
        static readonly int s_EmissionColorID = Shader.PropertyToID("_EmissionColor");
        static readonly int s_MetallicID = Shader.PropertyToID("_Metallic");
        static readonly int s_CullID = Shader.PropertyToID("_Cull");

        internal static BakeScene Extract(GlobalIlluminationComponent volume, out InfinityAdditionalLightData[] cookedLights,
            out GlobalIlluminationComponent.CookedOwner[] cookedOwners)
        {
            var owners = new List<GlobalIlluminationComponent.CookedOwner>();
            Bounds bounds = volume.ResolveBounds();
            // The baker cooks whole pages, which overhang the volume: the casters reach out from those pages.
            Vector3 pageMin = new Vector3(Mathf.Floor(bounds.min.x / PageAddress.PageSize), Mathf.Floor(bounds.min.y / PageAddress.PageSize), Mathf.Floor(bounds.min.z / PageAddress.PageSize)) * PageAddress.PageSize;
            Vector3 pageMax = new Vector3(Mathf.Ceil(bounds.max.x / PageAddress.PageSize), Mathf.Ceil(bounds.max.y / PageAddress.PageSize), Mathf.Ceil(bounds.max.z / PageAddress.PageSize)) * PageAddress.PageSize;
            var reach = new Bounds((pageMin + pageMax) * 0.5f, pageMax - pageMin);
            reach.Expand(2.0f * volume.transportDistance);
            var scene = new BakeScene { volumeMin = ToNumerics(bounds.min), volumeMax = ToNumerics(bounds.max) };

            foreach (MeshComponent component in FindSorted<MeshComponent>())
            {
                MeshAsset asset = component.MeshAsset;
                if (component.Mobility != EMeshMobility.Static || !component.AffectIndirectLighting || asset == null || asset.lodCount == 0)
                {
                    continue;
                }
                Mesh mesh = asset.Meshes[0];
                if (mesh == null)
                {
                    continue;
                }
                ReadOnlySpan<Material> materials = asset.Materials;
                var slots = new Material[mesh.subMeshCount];
                for (int submesh = 0; submesh < slots.Length; ++submesh)
                {
                    int slot = asset.GetMaterialSlot(0, submesh);
                    slots[submesh] = slot >= 0 && slot < materials.Length ? materials[slot] : null;
                }
                AddMesh(scene, mesh, component.transform.localToWorldMatrix, slots, component, component.CastShadow != ECastShadowMethod.Off,
                    (uint)component.RenderingLayer, owners, reach);
            }

            // Only the finest level of a LODGroup is a caster: its lower levels would bake on top of it.
            var lowerLevels = new HashSet<Renderer>();
            foreach (LODGroup group in FindSorted<LODGroup>())
            {
                LOD[] lods = group.GetLODs();
                Renderer[] finest = lods.Length > 0 && lods[0].renderers != null ? lods[0].renderers : Array.Empty<Renderer>();
                for (int level = 1; level < lods.Length; ++level)
                {
                    foreach (Renderer lowerRenderer in lods[level].renderers ?? Array.Empty<Renderer>())
                    {
                        if (lowerRenderer != null && Array.IndexOf(finest, lowerRenderer) < 0)
                        {
                            lowerLevels.Add(lowerRenderer);
                        }
                    }
                }
            }

            foreach (MeshRenderer renderer in FindSorted<MeshRenderer>())
            {
                if (!renderer.enabled || !renderer.staticShadowCaster || renderer.shadowCastingMode == ShadowCastingMode.Off
                    || lowerLevels.Contains(renderer) || renderer.GetComponent<MeshComponent>() != null)
                {
                    continue;
                }
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null)
                {
                    continue;
                }
                AddMesh(scene, filter.sharedMesh, renderer.localToWorldMatrix, renderer.sharedMaterials, renderer, true, renderer.renderingLayerMask, owners, reach);
            }

            var lights = new List<InfinityAdditionalLightData>();
            foreach (InfinityAdditionalLightData data in FindSorted<InfinityAdditionalLightData>())
            {
                // The runtime's pose is position and rotation without the hierarchy's scale (LightPoseJob), and a switched-off
                // native Light contributes nothing.
                if (!data.isActiveAndEnabled || !data.attachedLight.enabled || !LightRecordPack.PackWorld(data, Matrix4x4.TRS(data.transform.position, data.transform.rotation, Vector3.one), out LightRecord record))
                {
                    continue;
                }
                bool directional = record.IsDirectional;
                scene.lights.Add(new BakeLight
                {
                    kind = directional ? EBakeLightKind.Directional : EBakeLightKind.Point,
                    position = new NVector3(record.positionRange.x, record.positionRange.y, record.positionRange.z),
                    direction = new NVector3(record.forward.x, record.forward.y, record.forward.z),
                    intensity = new NVector3(record.radiance.x, record.radiance.y, record.radiance.z) / Mathf.PI,
                    range = record.positionRange.w,
                    size = directional ? record.shape.w : record.shape.x,
                    castShadows = data.castShadows,
                    cullingMask = data.attachedLight.cullingMask,
                    casterLayers = (uint)data.shadowLayer,
                    visibilityHash = LightRecordPack.ResolveVisibilityHash(record, data.castShadows, data.shadowLayer, data.attachedLight.cullingMask),
                });
                lights.Add(data);
            }
            cookedLights = lights.ToArray();
            cookedOwners = owners.ToArray();
            return scene;
        }

        // The active objects of a type by entity id: the bake scene, and so the cooked light order, is reproducible.
        internal static T[] FindSorted<T>() where T : Object
        {
            T[] found = Object.FindObjectsByType<T>();
            Array.Sort(found, (left, right) => UnityEntityId.ToUInt64(left).CompareTo(UnityEntityId.ToUInt64(right)));
            return found;
        }

        static void AddMesh(BakeScene scene, Mesh mesh, Matrix4x4 localToWorld, Material[] materials, UnityEngine.Component renderer, bool castsShadow,
            uint renderingLayers, List<GlobalIlluminationComponent.CookedOwner> owners, Bounds reach)
        {
            bool mirrored = localToWorld.determinant < 0.0f;
            using (Mesh.MeshDataArray meshData = Mesh.AcquireReadOnlyMeshData(mesh))
            {
                Mesh.MeshData data = meshData[0];
                using (var vertices = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp))
                using (var uvs = new NativeArray<Vector2>(data.vertexCount, Allocator.Temp))
                using (var colors = new NativeArray<Color32>(data.vertexCount, Allocator.Temp))
                {
                    data.GetVertices(vertices);
                    if (data.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord0))
                    {
                        data.GetUVs(0, uvs);
                    }
                    bool hasColors = data.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color);
                    if (hasColors)
                    {
                        data.GetColors(colors);
                    }
                    for (int submesh = 0; submesh < data.subMeshCount; ++submesh)
                    {
                        if (data.GetSubMesh(submesh).topology != MeshTopology.Triangles)
                        {
                            continue;
                        }
                        Material material = materials != null && materials.Length > 0 ? materials[Mathf.Min(submesh, materials.Length - 1)] : null;
                        owners.Add(new GlobalIlluminationComponent.CookedOwner { renderer = renderer, submesh = submesh });
                        BakeSurface surface = ResolveSurface(material, (uint)owners.Count);
                        surface.castsShadow = castsShadow;
                        surface.layer = renderer.gameObject.layer;
                        surface.renderingLayers = renderingLayers;
                        using (var indices = new NativeArray<int>(data.GetSubMesh(submesh).indexCount, Allocator.Temp))
                        {
                            data.GetIndices(indices, submesh);
                            for (int i = 0; i + 2 < indices.Length; i += 3)
                            {
                                // A mirrored transform reverses the winding; the front face stays the authored one.
                                int ia = indices[i], ib = indices[mirrored ? i + 2 : i + 1], ic = indices[mirrored ? i + 1 : i + 2];
                                Vector3 a = localToWorld.MultiplyPoint3x4(vertices[ia]);
                                Vector3 b = localToWorld.MultiplyPoint3x4(vertices[ib]);
                                Vector3 c = localToWorld.MultiplyPoint3x4(vertices[ic]);
                                var triangleBounds = new Bounds(a, Vector3.zero);
                                triangleBounds.Encapsulate(b);
                                triangleBounds.Encapsulate(c);
                                if (reach.Intersects(triangleBounds))
                                {
                                    scene.AddTriangle(ToNumerics(a), ToNumerics(b), ToNumerics(c), ToNumerics(uvs[ia]), ToNumerics(uvs[ib]), ToNumerics(uvs[ic]),
                                        hasColors ? Pack(colors[ia]) : BakeScene.White, hasColors ? Pack(colors[ib]) : BakeScene.White, hasColors ? Pack(colors[ic]) : BakeScene.White, surface);
                                }
                            }
                        }
                    }
                }
            }
        }

        // Diffuse reflectance (linear base color times one minus metallic) as albedo, the HDR emission color as emission; a
        // material without them bakes mid gray. These are constants: the material capture adds the maps.
        static BakeSurface ResolveSurface(Material material, uint owner)
        {
            Color albedo = new Color(0.5f, 0.5f, 0.5f);
            Color emission = Color.black;
            bool doubleSided = false;
            if (material != null)
            {
                if (material.HasProperty(s_BaseColorID))
                {
                    albedo = material.GetColor(s_BaseColorID).linear;
                }
                else if (material.HasProperty(s_ColorID))
                {
                    albedo = material.GetColor(s_ColorID).linear;
                }
                if (material.HasProperty(s_MetallicID))
                {
                    albedo *= 1.0f - Mathf.Clamp01(material.GetFloat(s_MetallicID));
                }
                if (material.HasProperty(s_EmissionColorID))
                {
                    // An HDR color is stored linear; only the base color is authored in sRGB.
                    emission = material.GetColor(s_EmissionColorID);
                }
                doubleSided = material.HasProperty(s_CullID) && material.GetFloat(s_CullID) == (float)CullMode.Off;
            }
            return new BakeSurface
            {
                albedo = new NVector3(albedo.r, albedo.g, albedo.b),
                emission = new NVector3(emission.r, emission.g, emission.b),
                owner = owner & 0xFFFFFFu,
                doubleSided = doubleSided,
            };
        }

        static NVector3 ToNumerics(Vector3 value) => new NVector3(value.x, value.y, value.z);

        static System.Numerics.Vector2 ToNumerics(Vector2 value) => new System.Numerics.Vector2(value.x, value.y);

        static uint Pack(Color32 color) => color.r | (uint)color.g << 8 | (uint)color.b << 16 | (uint)color.a << 24;
    }
}
