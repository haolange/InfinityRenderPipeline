using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // White-furnace contracts of the Surface shading model (Tests/Editor/Shaders/SurfaceEnergyContract.compute): the
    // hemisphere integral of EvaluateDirectLight for a unit directional light, at sixteen view angles, with the production
    // shading look-up table bound. A white metal reflects all light once energy compensation restores multiple
    // scattering; layers above the base never add energy; the sheen lobe reflects its table albedo.
    public class SurfaceEnergyGpuTests
    {
        private const string ContractPath = "Packages/com.infinity.render-pipeline/Tests/Editor/Shaders/SurfaceEnergyContract.compute";
        private const string LookupPath = "Packages/com.infinity.render-pipeline/Shaders/Pass/Lighting/Compute_ShadingLookup.compute";
        private const int ViewCount = 16;
        // Grazing views are left out of the tight bounds: the midpoint grid under-resolves the lobe's horizon there.
        private const int FirstTightView = 3;

        private static void RequireGpu()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("Compute shaders and async readback are required.");
            }
        }

        private struct Furnace
        {
            public bool coating;
            public bool sheen;
            public bool multiLobe;
            public Vector4 surface;
            public Vector4 layers;
        }

        private static Vector4[] Run(Furnace furnace)
        {
            var contract = AssetDatabase.LoadAssetAtPath<ComputeShader>(ContractPath);
            var lookupShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(LookupPath);
            Assert.IsNotNull(contract, ContractPath);
            Assert.IsNotNull(lookupShader, LookupPath);
            var lookup = new RenderTexture(new RenderTextureDescriptor(ShadingLookupTables.LookupSize, ShadingLookupTables.LookupSize,
                ShadingLookupTables.LookupFormat, 0) { enableRandomWrite = true });
            Assert.IsTrue(lookup.Create());
            var results = new GraphicsBuffer(GraphicsBuffer.Target.Structured, ViewCount, 16);
            try
            {
                int lookupKernel = lookupShader.FindKernel("ShadingLookupDFG");
                lookupShader.SetTexture(lookupKernel, "UAV_ShadingLookup", lookup);
                lookupShader.Dispatch(lookupKernel, (ShadingLookupTables.LookupSize + 7) / 8, (ShadingLookupTables.LookupSize + 7) / 8, 1);

                contract.SetKeyword(new LocalKeyword(contract, "_COATING"), furnace.coating);
                contract.SetKeyword(new LocalKeyword(contract, "_SHEEN"), furnace.sheen);
                contract.SetKeyword(new LocalKeyword(contract, "_MULTILOBE"), furnace.multiLobe);
                int kernel = contract.FindKernel("SurfaceFurnace");
                contract.SetVector("Furnace_Surface", furnace.surface);
                contract.SetVector("Furnace_Layers", furnace.layers);
                contract.SetTexture(kernel, "SRV_ShadingLookup", lookup);
                contract.SetBuffer(kernel, "Results", results);
                contract.Dispatch(kernel, 1, 1, 1);
                var request = AsyncGPUReadback.Request(results);
                request.WaitForCompletion();
                Assert.IsFalse(request.hasError, "Readback failed.");
                return request.GetData<Vector4>().ToArray();
            }
            finally
            {
                contract.SetKeyword(new LocalKeyword(contract, "_COATING"), false);
                contract.SetKeyword(new LocalKeyword(contract, "_SHEEN"), false);
                contract.SetKeyword(new LocalKeyword(contract, "_MULTILOBE"), false);
                results.Dispose();
                lookup.Release();
                Object.DestroyImmediate(lookup);
            }
        }

        [Test]
        public void WhiteLambertBase_ReflectsAllLight()
        {
            RequireGpu();
            Vector4[] views = Run(new Furnace { surface = new Vector4(1, 0, 0, 0.5f) });
            foreach (Vector4 view in views)
            {
                Assert.AreEqual(1.0f, view.x, 0.01f, "Lambert albedo");
                Assert.AreEqual(0.0f, view.y, 1e-6f, "A zero specular level reflects nothing specularly.");
            }
        }

        [TestCase(0.4f)]
        [TestCase(0.7f)]
        [TestCase(1.0f)]
        public void WhiteMetal_ReflectsAllLightAfterEnergyCompensation(float roughness)
        {
            RequireGpu();
            Vector4[] views = Run(new Furnace { surface = new Vector4(1, 1, 0.5f, roughness) });
            for (int index = 0; index < ViewCount; ++index)
            {
                Vector4 view = views[index];
                Assert.AreEqual(0.0f, view.x, 1e-6f, "A metal has no diffuse.");
                Assert.LessOrEqual(view.y, 1.05f, $"view {index}");
                Assert.AreEqual(1.0f, view.z, 0.02f, $"table albedo, view {index}");
                if (index >= FirstTightView)
                {
                    Assert.AreEqual(view.z, view.y, 0.05f, $"Direct light reflects the table's compensated albedo, view {index}.");
                }
            }
        }

        [Test]
        public void Coat_NeverAddsEnergyAboveAWhiteMetal()
        {
            RequireGpu();
            Vector4[] coated = Run(new Furnace { coating = true, surface = new Vector4(1, 1, 0.5f, 0.6f), layers = new Vector4(1, 0.5f, 0, 0.5f) });
            Vector4[] bare = Run(new Furnace { surface = new Vector4(1, 1, 0.5f, 0.6f) });
            for (int index = FirstTightView; index < ViewCount; ++index)
            {
                Assert.LessOrEqual(coated[index].y, 1.02f, $"view {index}");
                Assert.LessOrEqual(coated[index].y, bare[index].y + 0.02f, $"A coat redistributes the base's energy, view {index}.");
                Assert.Greater(coated[index].y, 0.85f, $"The coat transmits what it does not reflect, view {index}.");
            }
        }

        [Test]
        public void Sheen_ReflectsItsTableAlbedo()
        {
            RequireGpu();
            Vector4[] views = Run(new Furnace { sheen = true, surface = new Vector4(0, 0, 0, 0.5f), layers = new Vector4(0, 0.5f, 1, 0.5f) });
            for (int index = FirstTightView; index < ViewCount; ++index)
            {
                Vector4 view = views[index];
                Assert.AreEqual(0.0f, view.x, 1e-6f, "A black base has no diffuse.");
                Assert.LessOrEqual(view.y, 1.0f, $"view {index}");
                Assert.AreEqual(view.w, view.y, 0.05f, $"Direct sheen matches its directional albedo, view {index}.");
            }
        }

        [Test]
        public void SecondLobe_KeepsAWhiteMetalAtUnitAlbedo()
        {
            RequireGpu();
            Vector4[] views = Run(new Furnace { multiLobe = true, surface = new Vector4(1, 1, 0.5f, 0.8f) });
            for (int index = FirstTightView; index < ViewCount; ++index)
            {
                Assert.AreEqual(1.0f, views[index].y, 0.06f, $"view {index}");
            }
        }
    }
}
