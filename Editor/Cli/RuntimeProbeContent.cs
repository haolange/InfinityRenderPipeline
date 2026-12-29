using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Component;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.Pipeline;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.Editor
{
    // The only runtime-probe code that uses the MeshComponent authoring API and the mesh world. It changes with that API;
    // RuntimeProbeCommands.cs (the measurement) does not.
    internal static class RuntimeProbeContent
    {
        private const string k_Shader = "InfinityPipeline/Surface";
        private static readonly int ID_SurfaceRoute = Shader.PropertyToID("_SurfaceRoute");
        private static readonly int ID_TranslucentStage = Shader.PropertyToID("_TranslucentStage");

        internal static void Spawn(RuntimeProbeRequest request, Camera camera, List<Object> owned, List<Transform> moving, List<Vector3> basePositions, out int translucent)
        {
            translucent = 0;
            if (request.count == 0) return;
            Shader shader = Shader.Find(k_Shader);
            if (shader == null) throw new System.InvalidOperationException(k_Shader + " is not loaded.");
            Material opaque = CreateMaterial(shader, 0, owned);
            Material translucentMaterial = CreateMaterial(shader, 1, owned);

            int lodCount = Mathf.Clamp(request.lodCount <= 0 ? 1 : request.lodCount, 1, MeshLODChain.MaxLevels);
            int subMeshCount = Mathf.Max(1, request.subMeshCount);
            int uniqueAssets = Mathf.Max(1, request.uniqueAssetCount);
            float fadeWidth = Mathf.Clamp(request.lodFadeWidth <= 0f ? MeshAsset.DefaultFadeWidth : request.lodFadeWidth, 0.01f, 0.99f);

            bool flatCube = lodCount == 1 && subMeshCount == 1 && uniqueAssets == 1;
            MeshAsset[] assets = BuildAssets(flatCube, lodCount, subMeshCount, uniqueAssets, fadeWidth, request.lodScreenSizes, opaque, owned);
            Material[][] opaquePalette = BuildMaterialPalette(opaque, subMeshCount);
            Material[][] translucentPalette = BuildMaterialPalette(translucentMaterial, subMeshCount);

            int movingCount = Mathf.RoundToInt(request.count * request.movingRatio);
            int translucentCount = Mathf.RoundToInt(request.count * request.translucentRatio);
            Transform view = camera.transform;
            Vector3 forward = Vector3.ProjectOnPlane(view.forward, Vector3.up);
            if (forward.sqrMagnitude < 1e-4f) forward = view.forward;
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;

            int side = Mathf.CeilToInt(Mathf.Sqrt(request.count));
            Vector3 origin = view.position + forward * 4.0f - Vector3.up * 1.5f - right * (side * request.spacing * 0.5f);
            Vector3 center = origin + right * (side * request.spacing * 0.5f) + forward * (side * request.spacing * 0.5f);
            float gridSpan = side * request.spacing;

            SpawnLights(request, center, gridSpan, owned);

            for (int i = 0; i < request.count; ++i)
            {
                int row = i / side;
                int col = i % side;
                float depthBias = flatCube ? 0f : (i % 7) * 0.5f;
                Vector3 position = origin + right * (col * request.spacing) + forward * (row * request.spacing + depthBias);
                // Every object is a root so the transform job is not serialized behind one hierarchy.
                var go = new GameObject("InfinityRuntimeProbe") { hideFlags = HideFlags.DontSave };
                go.transform.SetPositionAndRotation(position, Quaternion.identity);
                go.transform.localScale = Vector3.one * (flatCube ? 0.5f : 0.8f);
                bool isMoving = i < movingCount;
                bool isTranslucent = i >= request.count - translucentCount;
                MeshComponent component = go.AddComponent<MeshComponent>();
                component.Mobility = isMoving ? EMeshMobility.Dynamic : EMeshMobility.Static;
                component.MeshAsset = assets[i % uniqueAssets];
                component.SetMaterials(isTranslucent ? translucentPalette[0] : opaquePalette[0]);
                component.CastShadow = request.castShadow && !isTranslucent ? ECastShadowMethod.Dynamic : ECastShadowMethod.Off;
                owned.Add(go);
                if (isMoving) { moving.Add(go.transform); basePositions.Add(position); }
                if (isTranslucent) ++translucent;
            }
        }

        private static MeshAsset[] BuildAssets(bool flatCube, int lodCount, int subMeshCount, int uniqueAssets, float fadeWidth,
            float[] customSizes, Material defaultMat, List<Object> owned)
        {
            var assets = new MeshAsset[uniqueAssets];
            Material[] defaults = new Material[subMeshCount];
            for (int s = 0; s < subMeshCount; ++s) defaults[s] = defaultMat;

            if (flatCube)
            {
                GameObject primitive = GameObject.CreatePrimitive(PrimitiveType.Cube);
                Mesh mesh = primitive.GetComponent<MeshFilter>().sharedMesh;
                Object.DestroyImmediate(primitive);
                var asset = ScriptableObject.CreateInstance<MeshAsset>();
                asset.name = "InfinityRuntimeProbeCube";
                asset.hideFlags = HideFlags.DontSave;
                asset.InitializeSingleLevel(mesh, defaults);
                owned.Add(asset);
                assets[0] = asset;
                return assets;
            }

            Mesh template = BuildMultiSubmeshTemplate(subMeshCount);
            owned.Add(template);

            float[] screenSizes = ResolveScreenSizes(lodCount, customSizes);
            int[] slotMap = new int[subMeshCount];
            for (int s = 0; s < subMeshCount; ++s) slotMap[s] = s;

            for (int a = 0; a < uniqueAssets; ++a)
            {
                var lodMeshes = new Mesh[lodCount];
                var lodInfos = new MeshLODInfo[lodCount];
                for (int l = 0; l < lodCount; ++l)
                {
                    Mesh clone = Object.Instantiate(template);
                    clone.name = $"ProbeMesh_{a}_L{l}";
                    clone.hideFlags = HideFlags.DontSave;
                    owned.Add(clone);
                    lodMeshes[l] = clone;
                    lodInfos[l] = new MeshLODInfo { screenSize = screenSizes[l], materialSlot = slotMap };
                }
                var asset = ScriptableObject.CreateInstance<MeshAsset>();
                asset.name = $"InfinityRuntimeProbeAsset_{a}";
                asset.hideFlags = HideFlags.DontSave;
                asset.Initialize(lodMeshes, defaults, lodInfos, fadeWidth);
                owned.Add(asset);
                assets[a] = asset;
            }
            return assets;
        }

        private static float[] ResolveScreenSizes(int lodCount, float[] customSizes)
        {
            if (customSizes != null && customSizes.Length == lodCount) return customSizes;
            if (lodCount == 1) return new[] { 0f };
            if (lodCount == 4) return new[] { 0.45f, 0.20f, 0.06f, 0.0f };
            var sizes = new float[lodCount];
            for (int i = 0; i < lodCount - 1; ++i)
                sizes[i] = Mathf.Pow(0.45f, i + 1);
            sizes[lodCount - 1] = 0f;
            return sizes;
        }

        private static Mesh BuildMultiSubmeshTemplate(int subMeshCount)
        {
            var mesh = new Mesh { name = "ProbeMultiSubmeshTemplate", hideFlags = HideFlags.DontSave };
            int vertCount = subMeshCount * 4;
            var vertices = new Vector3[vertCount];
            var normals = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            for (int s = 0; s < subMeshCount; ++s)
            {
                float yOff = (s / (float)subMeshCount - 0.5f) * 0.4f;
                int b = s * 4;
                vertices[b + 0] = new Vector3(-0.5f, yOff - 0.1f, -0.5f);
                vertices[b + 1] = new Vector3(0.5f, yOff - 0.1f, -0.5f);
                vertices[b + 2] = new Vector3(0.5f, yOff + 0.1f, 0.5f);
                vertices[b + 3] = new Vector3(-0.5f, yOff + 0.1f, 0.5f);
                for (int k = 0; k < 4; ++k)
                {
                    normals[b + k] = Vector3.up;
                    uvs[b + k] = new Vector2((k == 1 || k == 2) ? 1f : 0f, k >= 2 ? 1f : 0f);
                }
            }
            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.subMeshCount = subMeshCount;
            for (int s = 0; s < subMeshCount; ++s)
            {
                int b = s * 4;
                mesh.SetTriangles(new[] { b + 0, b + 2, b + 1, b + 0, b + 3, b + 2 }, s, false);
            }
            mesh.RecalculateBounds();
            mesh.UploadMeshData(false);
            return mesh;
        }

        private static Material[][] BuildMaterialPalette(Material material, int subMeshCount)
        {
            var arr = new Material[subMeshCount];
            for (int s = 0; s < subMeshCount; ++s) arr[s] = material;
            return new[] { arr };
        }

        /// <summary>Deletes and recreates <see cref="RuntimeProbeRequest.churnPerFrame"/> probe objects, reusing their assets and materials.</summary>
        internal static void Churn(RuntimeProbeRequest request, List<Object> owned, List<Transform> moving, List<Vector3> basePositions)
        {
            int count = request.churnPerFrame;
            if (count <= 0)
            {
                return;
            }
            var probes = new List<GameObject>();
            for (int i = 0; i < owned.Count; ++i)
            {
                if (owned[i] is GameObject go && go.GetComponent<MeshComponent>() != null)
                {
                    probes.Add(go);
                }
            }
            if (probes.Count == 0)
            {
                return;
            }
            count = Mathf.Min(count, probes.Count);
            for (int i = 0; i < count; ++i)
            {
                GameObject source = probes[i];
                MeshComponent component = source.GetComponent<MeshComponent>();
                MeshAsset asset = component.MeshAsset;
                EMeshMobility mobility = component.Mobility;
                ECastShadowMethod shadow = component.CastShadow;
                Vector3 position = source.transform.position;
                Vector3 scale = source.transform.localScale;
                int materialCount = component.Materials.Length;
                var materials = new Material[materialCount];
                for (int m = 0; m < materialCount; ++m)
                {
                    materials[m] = component.Materials[m];
                }
                int movingIndex = moving.IndexOf(source.transform);
                owned.Remove(source);
                Object.DestroyImmediate(source);
                if (movingIndex >= 0)
                {
                    moving.RemoveAt(movingIndex);
                    basePositions.RemoveAt(movingIndex);
                }
                var replacement = new GameObject("InfinityRuntimeProbe") { hideFlags = HideFlags.DontSave };
                replacement.transform.SetPositionAndRotation(position, Quaternion.identity);
                replacement.transform.localScale = scale;
                MeshComponent next = replacement.AddComponent<MeshComponent>();
                next.Mobility = mobility;
                next.MeshAsset = asset;
                next.SetMaterials(materials);
                next.CastShadow = shadow;
                owned.Add(replacement);
                if (mobility == EMeshMobility.Dynamic)
                {
                    moving.Add(replacement.transform);
                    basePositions.Add(position);
                }
            }
        }

        private static void SpawnLights(RuntimeProbeRequest request, Vector3 gridCenter, float gridSpan, List<Object> owned)
        {
            if (request.directionalLightCount > 0)
            {
                int existingShadowDir = 0;
                foreach (Light l in Object.FindObjectsByType<Light>())
                {
                    if (l.isActiveAndEnabled && l.type == LightType.Directional && l.shadows != LightShadows.None)
                        existingShadowDir++;
                }
                for (int i = existingShadowDir; i < request.directionalLightCount; ++i)
                {
                    var go = new GameObject("ProbeDirectionalLight") { hideFlags = HideFlags.DontSave };
                    go.transform.rotation = Quaternion.Euler(50f, -30f + i * 35f, 0f);
                    go.AddComponent<Light>();
                    InfinityAdditionalLightData lightData = go.AddComponent<InfinityAdditionalLightData>();
                    lightData.SetShape(LightSourceShape.DefaultDirectional());
                    lightData.castShadows = true;
                    lightData.intensity = 3.0f;
                    owned.Add(go);
                }
            }

            if (request.localShadowLightCount > 0)
            {
                float radius = Mathf.Max(20f, gridSpan * 0.4f);
                float range = Mathf.Max(60f, gridSpan * 0.6f);
                for (int i = 0; i < request.localShadowLightCount; ++i)
                {
                    float angle = (i / (float)request.localShadowLightCount) * Mathf.PI * 2f;
                    Vector3 offset = new Vector3(Mathf.Cos(angle) * radius * 0.35f, 22f, Mathf.Sin(angle) * radius * 0.35f);
                    var go = new GameObject($"ProbeLocalShadowLight_{i}") { hideFlags = HideFlags.DontSave };
                    go.transform.position = gridCenter + offset;
                    go.transform.LookAt(gridCenter + new Vector3(Mathf.Cos(angle) * 5f, 0f, Mathf.Sin(angle) * 5f));
                    go.AddComponent<Light>();
                    InfinityAdditionalLightData lightData = go.AddComponent<InfinityAdditionalLightData>();
                    lightData.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Cone));
                    lightData.castShadows = true;
                    lightData.spotAngle = 110f;
                    lightData.range = range;
                    lightData.intensity = 500f;
                    owned.Add(go);
                }
            }
        }

        // Opaque uses the Deferred route; translucent stages use the Forward route, as the visual fixtures do.
        private static Material CreateMaterial(Shader shader, int translucentStage, List<Object> owned)
        {
            var material = new Material(shader) { hideFlags = HideFlags.DontSave, enableInstancing = true, name = translucentStage == 0 ? "InfinityRuntimeProbeOpaque" : "InfinityRuntimeProbeTranslucent" };
            material.SetFloat(ID_SurfaceRoute, translucentStage == 0 ? 0.0f : 1.0f);
            material.SetFloat(ID_TranslucentStage, translucentStage);
            MaterialRouteUtility.ApplyPassState(material);
            owned.Add(material);
            return material;
        }

        internal static void ReadMeshState(InfinityRenderPipelineBase pipeline, out int entities, out int elements)
        {
            MeshWorld world = pipeline.renderContext.sceneWorld.meshes;
            entities = world.entityCount;
            elements = world.setElementCount;
        }
    }
}
