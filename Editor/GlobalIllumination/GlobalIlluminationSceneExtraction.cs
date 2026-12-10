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
    /// The bake scene of one volume, read once on the main thread: the static casters within the volume grown by twice its
    /// transport distance (static MeshComponents that affect indirect light, and static shadow-casting MeshRenderers; the
    /// same set the ray tracing environment masks as casters), their materials' base and emission colors, and every
    /// enabled Infinity light with its visibility hash (LightRecordPack.ResolveVisibilityHash, the runtime's function). The
    /// cooked light index is the position in the returned light list.
    /// </summary>
    internal static class GlobalIlluminationSceneExtraction
    {
        static readonly int s_BaseColorID = Shader.PropertyToID("_BaseColor");
        static readonly int s_ColorID = Shader.PropertyToID("_Color");
        static readonly int s_EmissionColorID = Shader.PropertyToID("_EmissionColor");
        static readonly int s_CullID = Shader.PropertyToID("_Cull");

        internal static BakeScene Extract(GlobalIlluminationComponent volume, out InfinityAdditionalLightData[] cookedLights)
        {
            Bounds bounds = volume.ResolveBounds();
            Bounds reach = bounds;
            reach.Expand(2.0f * volume.transportDistance);
            var scene = new BakeScene { volumeMin = ToNumerics(bounds.min), volumeMax = ToNumerics(bounds.max) };
            uint owner = 1;

            foreach (MeshComponent component in FindSorted<MeshComponent>())
            {
                MeshAsset asset = component.MeshAsset;
                if (component.Mobility != EMeshMobility.Static || !component.AffectIndirectLighting || asset == null || asset.lodCount == 0)
                {
                    continue;
                }
                Mesh mesh = asset.Meshes[0];
                ReadOnlySpan<Material> materials = asset.Materials;
                var slots = new Material[mesh.subMeshCount];
                for (int submesh = 0; submesh < slots.Length; ++submesh)
                {
                    int slot = asset.GetMaterialSlot(0, submesh);
                    slots[submesh] = slot >= 0 && slot < materials.Length ? materials[slot] : null;
                }
                AddMesh(scene, mesh, component.transform.localToWorldMatrix, slots, owner++, reach);
            }

            foreach (MeshRenderer renderer in FindSorted<MeshRenderer>())
            {
                if (!renderer.enabled || !renderer.staticShadowCaster || renderer.shadowCastingMode == ShadowCastingMode.Off
                    || renderer.GetComponent<MeshComponent>() != null)
                {
                    continue;
                }
                MeshFilter filter = renderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null)
                {
                    continue;
                }
                AddMesh(scene, filter.sharedMesh, renderer.localToWorldMatrix, renderer.sharedMaterials, owner++, reach);
            }

            var lights = new List<InfinityAdditionalLightData>();
            foreach (InfinityAdditionalLightData data in FindSorted<InfinityAdditionalLightData>())
            {
                if (!data.isActiveAndEnabled || !LightRecordPack.PackWorld(data, data.transform.localToWorldMatrix, out LightRecord record))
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
                    visibilityHash = LightRecordPack.ResolveVisibilityHash(record, data.castShadows, data.shadowLayer, data.attachedLight.cullingMask),
                });
                lights.Add(data);
            }
            cookedLights = lights.ToArray();
            return scene;
        }

        // The active objects of a type by entity id: the bake scene, and so the cooked light order, is reproducible.
        internal static T[] FindSorted<T>() where T : Object
        {
            T[] found = Object.FindObjectsByType<T>();
            Array.Sort(found, (left, right) => UnityEntityId.ToUInt64(left).CompareTo(UnityEntityId.ToUInt64(right)));
            return found;
        }

        static void AddMesh(BakeScene scene, Mesh mesh, Matrix4x4 localToWorld, Material[] materials, uint owner, Bounds reach)
        {
            using (Mesh.MeshDataArray meshData = Mesh.AcquireReadOnlyMeshData(mesh))
            {
                Mesh.MeshData data = meshData[0];
                using (var vertices = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp))
                {
                    data.GetVertices(vertices);
                    for (int submesh = 0; submesh < data.subMeshCount; ++submesh)
                    {
                        if (data.GetSubMesh(submesh).topology != MeshTopology.Triangles)
                        {
                            continue;
                        }
                        Material material = materials != null && materials.Length > 0 ? materials[Mathf.Min(submesh, materials.Length - 1)] : null;
                        BakeSurface surface = ResolveSurface(material, owner);
                        using (var indices = new NativeArray<int>(data.GetSubMesh(submesh).indexCount, Allocator.Temp))
                        {
                            data.GetIndices(indices, submesh);
                            for (int i = 0; i + 2 < indices.Length; i += 3)
                            {
                                Vector3 a = localToWorld.MultiplyPoint3x4(vertices[indices[i]]);
                                Vector3 b = localToWorld.MultiplyPoint3x4(vertices[indices[i + 1]]);
                                Vector3 c = localToWorld.MultiplyPoint3x4(vertices[indices[i + 2]]);
                                var triangleBounds = new Bounds(a, Vector3.zero);
                                triangleBounds.Encapsulate(b);
                                triangleBounds.Encapsulate(c);
                                if (reach.Intersects(triangleBounds))
                                {
                                    scene.AddTriangle(ToNumerics(a), ToNumerics(b), ToNumerics(c), surface);
                                }
                            }
                        }
                    }
                }
            }
        }

        // Base color (linear) as albedo, the HDR emission color as emission; a material without them bakes mid gray.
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
                if (material.HasProperty(s_EmissionColorID))
                {
                    emission = material.GetColor(s_EmissionColorID).linear;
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
    }
}
