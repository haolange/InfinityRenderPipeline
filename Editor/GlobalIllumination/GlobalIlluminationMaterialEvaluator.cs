using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Rendering.MaterialPipeline;
using NVector3 = System.Numerics.Vector3;

namespace InfinityTech.Rendering.GlobalIllumination.Editor
{
    /// <summary>
    /// The bake's materials at its surfels, by the runtime's own capture pass: every surfel whose owner's material has a
    /// RasterSurfelCapturePass is drawn as one point into an albedo and an emission target, as GlobalIlluminationPass does at
    /// run time, and read back. The cooked albedo is then exactly what the runtime capture writes for an unchanged material.
    /// Main thread only (it renders); the targets and buffers live for one call.
    /// </summary>
    internal sealed class GlobalIlluminationMaterialEvaluator : IMaterialEvaluator
    {
        private static readonly int s_CapturePointsID = Shader.PropertyToID("SRV_GlobalIlluminationCapturePoints");
        private static readonly int s_SurfelsID = Shader.PropertyToID("SRV_GlobalIlluminationSurfels");
        private static readonly int s_CaptureFirstID = Shader.PropertyToID("GlobalIlluminationCaptureFirst");
        private static readonly int s_CaptureTargetID = Shader.PropertyToID("GlobalIlluminationCaptureTarget");

        private readonly GlobalIlluminationComponent.CookedOwner[] m_Owners;

        public GlobalIlluminationMaterialEvaluator(GlobalIlluminationComponent.CookedOwner[] owners)
        {
            m_Owners = owners;
        }

        public void Evaluate(List<BakePage> pages)
        {
            // Every surfel gets an index in one surfel buffer; the points of each material are contiguous.
            var records = new List<SurfelRecord>();
            var byMaterial = new Dictionary<Material, List<int>>();
            var locations = new List<(BakePage page, int surfel)>();
            foreach (BakePage page in pages)
            {
                for (int s = 0; s < page.surfels.Count; ++s)
                {
                    BakeSurfel surfel = page.surfels[s];
                    int index = records.Count;
                    records.Add(PayloadWriter.PackSurfel(surfel, page.coord));
                    locations.Add((page, s));
                    Material material = ResolveMaterial(surfel.owner);
                    if (material == null || MaterialRouteUtility.ReadSurfelCapturePass(material) < 0)
                    {
                        continue;
                    }
                    if (!byMaterial.TryGetValue(material, out List<int> indices))
                    {
                        indices = new List<int>();
                        byMaterial.Add(material, indices);
                    }
                    indices.Add(index);
                }
            }
            if (byMaterial.Count == 0)
            {
                return;
            }

            int width = GlobalIlluminationProfile.SurfelStateWidth;
            int height = (records.Count + width - 1) / width;
            var points = new List<uint4>(records.Count * 2);
            var draws = new List<(Material material, int first, int count)>(byMaterial.Count);
            foreach (KeyValuePair<Material, List<int>> pair in byMaterial)
            {
                draws.Add((pair.Key, points.Count / 2, pair.Value.Count));
                foreach (int index in pair.Value)
                {
                    (BakePage page, int s) = locations[index];
                    BakeSurfel surfel = page.surfels[s];
                    points.Add(new uint4((uint)index, PageAddress.Pack(page.coord), math.asuint(surfel.uv.X), math.asuint(surfel.uv.Y)));
                    points.Add(new uint4(math.asuint(surfel.uvDensity * surfel.radius), surfel.vertexColor, 0u, 0u));
                }
            }

            var albedoTarget = new RenderTexture(width, height, GraphicsFormat.R8G8B8A8_UNorm, GraphicsFormat.None) { name = "GlobalIlluminationBakeAlbedo" };
            var emissionTarget = new RenderTexture(width, height, GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.None) { name = "GlobalIlluminationBakeEmission" };
            var surfelBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, records.Count, 40);
            var pointBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, points.Count, 16);
            var properties = new MaterialPropertyBlock();
            var commands = new CommandBuffer { name = "Global Illumination Material Capture" };
            try
            {
                albedoTarget.Create();
                emissionTarget.Create();
                surfelBuffer.SetData(records);
                pointBuffer.SetData(points);
                commands.SetRenderTarget(new RenderTargetIdentifier[] { albedoTarget, emissionTarget }, albedoTarget.depthBuffer);
                commands.ClearRenderTarget(false, true, Color.clear);
                commands.SetViewport(new Rect(0, 0, width, height));
                commands.SetGlobalVector(s_CaptureTargetID, new Vector4(width, height, 0.0f, 0.0f));
                commands.SetGlobalBuffer(s_CapturePointsID, pointBuffer);
                commands.SetGlobalBuffer(s_SurfelsID, surfelBuffer);
                foreach ((Material material, int first, int count) in draws)
                {
                    // The command buffer copies the block's values when the draw is recorded.
                    properties.SetInt(s_CaptureFirstID, first);
                    commands.DrawProcedural(Matrix4x4.identity, material, MaterialRouteUtility.ReadSurfelCapturePass(material), MeshTopology.Points, count, 1, properties);
                }
                Graphics.ExecuteCommandBuffer(commands);

                AsyncGPUReadbackRequest albedoRequest = AsyncGPUReadback.Request(albedoTarget);
                AsyncGPUReadbackRequest emissionRequest = AsyncGPUReadback.Request(emissionTarget);
                albedoRequest.WaitForCompletion();
                emissionRequest.WaitForCompletion();
                if (albedoRequest.hasError || emissionRequest.hasError)
                {
                    throw new InvalidOperationException("InfinityRP: the global illumination material capture could not be read back; the bake keeps the material constants.");
                }
                NativeArray<Color32> albedo = albedoRequest.GetData<Color32>();
                NativeArray<half4> emission = emissionRequest.GetData<half4>();
                foreach (KeyValuePair<Material, List<int>> pair in byMaterial)
                {
                    foreach (int index in pair.Value)
                    {
                        (BakePage page, int s) = locations[index];
                        BakeSurfel surfel = page.surfels[s];
                        Color32 reflectance = albedo[index];
                        surfel.albedo = new NVector3(SRGBToLinear(reflectance.r), SRGBToLinear(reflectance.g), SRGBToLinear(reflectance.b));
                        half4 emitted = emission[index];
                        surfel.emission = new NVector3(emitted.x, emitted.y, emitted.z);
                        page.surfels[s] = surfel;
                    }
                }
            }
            finally
            {
                commands.Release();
                pointBuffer.Release();
                surfelBuffer.Release();
                UnityEngine.Object.DestroyImmediate(emissionTarget);
                UnityEngine.Object.DestroyImmediate(albedoTarget);
            }
        }

        private Material ResolveMaterial(uint owner) => owner > 0 && owner <= m_Owners.Length ? m_Owners[owner - 1].ResolveMaterial() : null;

        private static float SRGBToLinear(byte value)
        {
            float c = value / 255.0f;
            return c <= 0.04045f ? c / 12.92f : Mathf.Pow((c + 0.055f) / 1.055f, 2.4f);
        }
    }
}
