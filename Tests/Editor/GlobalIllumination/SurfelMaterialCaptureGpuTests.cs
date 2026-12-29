using System.Collections.Generic;
using InfinityTech.Component;
using InfinityTech.Rendering.GlobalIllumination.Editor;
using InfinityTech.Rendering.MaterialPipeline;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using NVector3 = System.Numerics.Vector3;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class SurfelMaterialCaptureGpuTests
    {
        [TestCase(1200)]
        [TestCase(4200)]
        public void Capture_MapsEachMaterialToItsSurfel(int surfelCount)
        {
            Shader shader = Shader.Find("InfinityPipeline/Surface");
            Assert.IsNotNull(shader);
            var darkMaterial = new Material(shader);
            var emissiveMaterial = new Material(shader);
            var darkObject = new GameObject("Surfel capture dark owner");
            var emissiveObject = new GameObject("Surfel capture emissive owner");
            try
            {
                darkMaterial.SetColor("_BaseColor", Color.gray);
                darkMaterial.SetColor("_EmissionColor", Color.black);
                darkMaterial.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                MaterialRouteUtility.ApplyPassState(darkMaterial);
                emissiveMaterial.SetColor("_BaseColor", Color.black);
                emissiveMaterial.SetColor("_EmissionColor", new Color(4, 4, 4));
                emissiveMaterial.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                MaterialRouteUtility.ApplyPassState(emissiveMaterial);
                MeshRenderer darkRenderer = darkObject.AddComponent<MeshRenderer>();
                MeshRenderer emissiveRenderer = emissiveObject.AddComponent<MeshRenderer>();
                darkRenderer.sharedMaterial = darkMaterial;
                emissiveRenderer.sharedMaterial = emissiveMaterial;
                var owners = new[]
                {
                    new GlobalIlluminationComponent.CookedOwner { renderer = darkRenderer },
                    new GlobalIlluminationComponent.CookedOwner { renderer = emissiveRenderer },
                };
                var page = new BakePage();
                for (int index = 0; index < surfelCount; ++index)
                {
                    page.surfels.Add(new BakeSurfel
                    {
                        position = NVector3.One,
                        normal = NVector3.UnitY,
                        radius = 0.2f,
                        owner = index % 25 == 0 ? 2u : 1u,
                        vertexColor = 0xFFFFFFFFu,
                        probe0 = -1,
                        probe1 = -1,
                        probe2 = -1,
                        probe3 = -1,
                    });
                }

                new GlobalIlluminationMaterialEvaluator(owners).Evaluate(new List<BakePage> { page });
                for (int index = 0; index < surfelCount; ++index)
                {
                    BakeSurfel surfel = page.surfels[index];
                    if (index % 25 == 0)
                    {
                        Assert.That(surfel.emission.X, Is.EqualTo(4.0f).Within(0.01f), $"emission at surfel {index}");
                    }
                    else
                    {
                        Assert.That(surfel.emission.X, Is.EqualTo(0.0f).Within(0.01f), $"unexpected emission at surfel {index}");
                        Assert.That(surfel.albedo.X, Is.GreaterThan(0.1f), $"albedo at surfel {index}");
                    }
                }
            }
            finally
            {
                Object.DestroyImmediate(darkObject);
                Object.DestroyImmediate(emissiveObject);
                Object.DestroyImmediate(darkMaterial);
                Object.DestroyImmediate(emissiveMaterial);
            }
        }
    }
}
