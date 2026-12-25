using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // Runs Compute_ShadingLookup and checks both tables against CPU evaluations: the DFG kernel against the same estimator
    // and against an independent brute-force hemisphere integral of the GGX lobe, the pre-integrated skin kernel against its
    // ring integral and the physical limits of the table (flat surfaces keep the clamped cosine, scattering wraps light past
    // the terminator farther for longer shape distances, no texel exceeds one).
    public class ShadingLookupGpuTests
    {
        private const string ShaderPath = "Packages/com.infinity.render-pipeline/Shaders/Pass/Lighting/Compute_ShadingLookup.compute";
        private const int LookupSize = ShadingLookupTables.LookupSize;
        private const int SkinSize = ShadingLookupTables.PreIntegratedSkinSize;
        private const int LookupSampleCount = 1024;
        private const int SkinSampleCount = 512;
        private const float CurvatureRange = 2.0f;

        private static void RequireGpu()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("Compute shaders and async readback are required.");
            }
        }

        private static ComputeShader LoadShader()
        {
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath);
            Assert.IsNotNull(shader, ShaderPath);
            return shader;
        }

        // The table as stored: R16G16B16A16_UNorm, decoded to [0, 1].
        private static Vector4[] ReadUNorm16(RenderTexture target, int size, int slice)
        {
            var request = AsyncGPUReadback.Request(target, 0, 0, size, 0, size, slice, 1, ShadingLookupTables.LookupFormat);
            request.WaitForCompletion();
            Assert.IsFalse(request.hasError, "Readback failed.");
            NativeArray<ushort> data = request.GetData<ushort>();
            var texels = new Vector4[size * size];
            for (int index = 0; index < texels.Length; ++index)
            {
                texels[index] = new Vector4(data[index * 4], data[index * 4 + 1], data[index * 4 + 2], data[index * 4 + 3]) / 65535.0f;
            }
            return texels;
        }

        private static Vector4[] DispatchLookup()
        {
            ComputeShader shader = LoadShader();
            var target = new RenderTexture(new RenderTextureDescriptor(LookupSize, LookupSize, ShadingLookupTables.LookupFormat, 0) { enableRandomWrite = true });
            Assert.IsTrue(target.Create());
            try
            {
                int kernel = shader.FindKernel("ShadingLookupDFG");
                shader.SetTexture(kernel, "UAV_ShadingLookup", target);
                shader.Dispatch(kernel, (LookupSize + 7) / 8, (LookupSize + 7) / 8, 1);
                return ReadUNorm16(target, LookupSize, 0);
            }
            finally
            {
                target.Release();
                Object.DestroyImmediate(target);
            }
        }

        private static Vector4[][] DispatchSkin(DiffusionProfileRecord[] records)
        {
            ComputeShader shader = LoadShader();
            var target = new RenderTexture(new RenderTextureDescriptor(SkinSize, SkinSize, ShadingLookupTables.LookupFormat, 0)
            {
                dimension = TextureDimension.Tex2DArray, volumeDepth = records.Length, enableRandomWrite = true
            });
            Assert.IsTrue(target.Create());
            var profiles = new GraphicsBuffer(GraphicsBuffer.Target.Structured, records.Length, System.Runtime.InteropServices.Marshal.SizeOf<DiffusionProfileRecord>());
            try
            {
                profiles.SetData(records);
                int kernel = shader.FindKernel("PreIntegratedSkin");
                shader.SetBuffer(kernel, "SRV_DiffusionProfiles", profiles);
                shader.SetTexture(kernel, "UAV_PreIntegratedSkin", target);
                shader.Dispatch(kernel, (SkinSize + 7) / 8, (SkinSize + 7) / 8, records.Length);
                var slices = new Vector4[records.Length][];
                for (int slice = 0; slice < records.Length; ++slice)
                {
                    slices[slice] = ReadUNorm16(target, SkinSize, slice);
                }
                return slices;
            }
            finally
            {
                profiles.Dispose();
                target.Release();
                Object.DestroyImmediate(target);
            }
        }

        // MonteCarlo.hlsl RadicalInverse_VdC.
        private static float RadicalInverse(uint bits)
        {
            bits = (bits << 16) | (bits >> 16);
            bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
            bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
            bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
            bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
            return (float)(bits * 2.3283064365386963e-10);
        }

        // Microfacet.hlsl Vis_SmithJointApprox.
        private static double SmithJointApprox(double NoL, double NoV, double alpha)
        {
            double lambdaL = NoV * (NoL * (1 - alpha) + alpha);
            double lambdaV = NoL * (NoV * (1 - alpha) + alpha);
            return 0.5 / System.Math.Max(lambdaV + lambdaL, 1e-6);
        }

        private static double CharlieDistribution(double NoH, double alpha)
        {
            double invAlpha = 1.0 / System.Math.Max(alpha, 1e-4);
            double sin2h = System.Math.Max(1 - NoH * NoH, 0.0078125);
            return (2 + invAlpha) * System.Math.Pow(sin2h, invAlpha * 0.5) / (2 * System.Math.PI);
        }

        private static double Saturate(double value) => System.Math.Min(1.0, System.Math.Max(0.0, value));

        // The estimator ShadingLookupDFG evaluates at a texel, in double precision.
        private static Vector3 LookupEstimator(int x, int y)
        {
            double NoV = System.Math.Max(x / (double)(LookupSize - 1), 1e-3);
            double perceptualRoughness = y / (double)(LookupSize - 1);
            double alpha = perceptualRoughness * perceptualRoughness;
            var V = new Vector3((float)System.Math.Sqrt(1 - NoV * NoV), 0, (float)NoV);
            double scale = 0, bias = 0, sheen = 0;
            for (uint i = 0; i < LookupSampleCount; ++i)
            {
                double e0 = i / (double)LookupSampleCount;
                double e1 = RadicalInverse(i);
                double phi = 2 * System.Math.PI * e0;
                double alpha2 = alpha * alpha;
                double cosTheta = System.Math.Sqrt((1 - e1) / (1 + (alpha2 - 1) * e1));
                double sinTheta = System.Math.Sqrt(1 - cosTheta * cosTheta);
                var H = new Vector3((float)(sinTheta * System.Math.Cos(phi)), (float)(sinTheta * System.Math.Sin(phi)), (float)cosTheta);
                double VoH = Saturate(Vector3.Dot(V, H));
                Vector3 L = 2 * (float)VoH * H - V;
                double NoL = Saturate(L.z);
                if (NoL > 0)
                {
                    double weight = SmithJointApprox(NoL, NoV, alpha) * 4 * NoL * VoH / System.Math.Max(Saturate(H.z), 1e-4);
                    double fresnel = System.Math.Pow(1 - VoH, 5);
                    scale += (1 - fresnel) * weight;
                    bias += fresnel * weight;
                }
                double sheenCos = e1;
                double sheenSin = System.Math.Sqrt(1 - sheenCos * sheenCos);
                var sheenL = new Vector3((float)(sheenSin * System.Math.Cos(phi)), (float)(sheenSin * System.Math.Sin(phi)), (float)sheenCos);
                double sheenNoL = Saturate(sheenL.z);
                double sheenNoH = Saturate((V + sheenL).normalized.z);
                double neubelt = 1.0 / (4 * (sheenNoL + NoV - sheenNoL * NoV) + 1e-5);
                sheen += CharlieDistribution(sheenNoH, alpha) * neubelt * sheenNoL * 2 * System.Math.PI;
            }
            return new Vector3((float)Saturate(scale / LookupSampleCount), (float)Saturate(bias / LookupSampleCount), (float)Saturate(sheen / LookupSampleCount));
        }

        // An independent reference: the GGX lobe integrated over a midpoint grid of the hemisphere (cos theta, phi), with
        // the same visibility, split into the Schlick scale and bias terms.
        private static Vector2 BruteForceSplitSum(double NoV, double perceptualRoughness)
        {
            const int thetaSteps = 512;
            const int phiSteps = 512;
            double alpha = perceptualRoughness * perceptualRoughness;
            double alpha2 = alpha * alpha;
            var V = new Vector3((float)System.Math.Sqrt(1 - NoV * NoV), 0, (float)NoV);
            double scale = 0, bias = 0;
            double cellArea = (1.0 / thetaSteps) * (2 * System.Math.PI / phiSteps);
            for (int t = 0; t < thetaSteps; ++t)
            {
                double cosTheta = (t + 0.5) / thetaSteps;
                double sinTheta = System.Math.Sqrt(1 - cosTheta * cosTheta);
                for (int p = 0; p < phiSteps; ++p)
                {
                    double phi = (p + 0.5) / phiSteps * 2 * System.Math.PI;
                    var L = new Vector3((float)(sinTheta * System.Math.Cos(phi)), (float)(sinTheta * System.Math.Sin(phi)), (float)cosTheta);
                    Vector3 H = (V + L).normalized;
                    double NoH = Saturate(H.z);
                    double VoH = Saturate(Vector3.Dot(V, H));
                    double denominator = NoH * NoH * (alpha2 - 1) + 1;
                    double D = alpha2 / (System.Math.PI * denominator * denominator);
                    double f = D * SmithJointApprox(cosTheta, NoV, alpha) * cosTheta * cellArea;
                    double fresnel = System.Math.Pow(1 - VoH, 5);
                    scale += (1 - fresnel) * f;
                    bias += fresnel * f;
                }
            }
            return new Vector2((float)scale, (float)bias);
        }

        // Compute_ShadingLookup PreIntegratedRingResponse, in double precision.
        private static double RingResponse(double NoL, double relativeDistance)
        {
            if (relativeDistance < 1e-4)
            {
                return Saturate(NoL);
            }
            double theta = System.Math.Acos(System.Math.Max(-1, System.Math.Min(1, NoL)));
            double response = 0, weightSum = 0;
            for (int i = 0; i < SkinSampleCount; ++i)
            {
                double t = (i + 0.5) / SkinSampleCount * 2 - 1;
                double x = System.Math.PI * t * System.Math.Abs(t);
                double distance = 2 * System.Math.Abs(System.Math.Sin(x * 0.5)) / relativeDistance;
                double weight = (System.Math.Exp(-distance) + System.Math.Exp(-distance / 3)) * System.Math.Abs(t);
                response += Saturate(System.Math.Cos(theta + x)) * weight;
                weightSum += weight;
            }
            return response / System.Math.Max(weightSum, 1e-6);
        }

        [Test]
        public void DFG_MatchesItsEstimatorAndConservesEnergy()
        {
            RequireGpu();
            Vector4[] table = DispatchLookup();
            for (int index = 0; index < table.Length; ++index)
            {
                Vector4 texel = table[index];
                Assert.LessOrEqual(texel.x + texel.y, 1.0f + 2e-3f, $"Split-sum albedo exceeds one at texel {index}.");
                Assert.LessOrEqual(texel.z, 1.0f, $"Sheen albedo exceeds one at texel {index}.");
            }
            int[] coordinates = { 0, 16, 45, 64, 100, 127 };
            foreach (int x in coordinates)
            {
                foreach (int y in coordinates)
                {
                    Vector3 expected = LookupEstimator(x, y);
                    Vector4 actual = table[y * LookupSize + x];
                    Assert.AreEqual(expected.x, actual.x, 2e-3f, $"scale at ({x}, {y})");
                    Assert.AreEqual(expected.y, actual.y, 2e-3f, $"bias at ({x}, {y})");
                    Assert.AreEqual(expected.z, actual.z, 2e-3f, $"sheen at ({x}, {y})");
                }
            }
            // A mirror seen head-on reflects all light: F0 * scale + F90 * bias = 1 for F0 = F90 = 1.
            Vector4 mirror = table[0 * LookupSize + (LookupSize - 1)];
            Assert.AreEqual(1.0f, mirror.x + mirror.y, 5e-3f);
        }

        [TestCase(0.25f, 0.5f)]
        [TestCase(0.75f, 0.5f)]
        [TestCase(0.5f, 0.8f)]
        [TestCase(0.9f, 1.0f)]
        public void DFG_MatchesABruteForceHemisphereIntegral(float NoV, float perceptualRoughness)
        {
            RequireGpu();
            Vector4[] table = DispatchLookup();
            int x = Mathf.RoundToInt(NoV * (LookupSize - 1));
            int y = Mathf.RoundToInt(perceptualRoughness * (LookupSize - 1));
            Vector2 expected = BruteForceSplitSum(x / (double)(LookupSize - 1), y / (double)(LookupSize - 1));
            Vector4 actual = table[y * LookupSize + x];
            Assert.AreEqual(expected.x, actual.x, 0.02f, "scale");
            Assert.AreEqual(expected.y, actual.y, 0.02f, "bias");
        }

        [Test]
        public void PreIntegratedSkin_KeepsTheCosineWhenFlatAndWrapsByShapeDistance()
        {
            RequireGpu();
            var records = new[]
            {
                // An empty slot: zero scatter distance, the clamped cosine everywhere.
                default(DiffusionProfileRecord),
                // Red scatters four times farther than blue.
                new DiffusionProfileRecord { scatterAlbedoDistance = new Vector4(1.0f, 0.5f, 0.25f, 0.5f), parameters = new Vector4(3, 1, 0, 0) },
            };
            Vector4[][] slices = DispatchSkin(records);
            for (int slice = 0; slice < slices.Length; ++slice)
            {
                foreach (Vector4 texel in slices[slice])
                {
                    for (int channel = 0; channel < 3; ++channel)
                    {
                        Assert.That(texel[channel], Is.InRange(0.0f, 1.0f + 1e-4f));
                    }
                }
            }
            for (int x = 0; x < SkinSize; x += 9)
            {
                float NoL = x / (float)(SkinSize - 1) * 2 - 1;
                for (int y = 0; y < SkinSize; y += 21)
                {
                    Vector4 empty = slices[0][y * SkinSize + x];
                    Assert.AreEqual(Mathf.Clamp01(NoL), empty.x, 1e-3f, "An empty profile keeps the clamped cosine.");
                }
                Vector4 flat = slices[1][x];
                Assert.AreEqual(Mathf.Clamp01(NoL), flat.x, 1e-3f, "Zero curvature keeps the clamped cosine.");
            }

            // At the terminator of a strongly curved surface, the longer red shape distance carries more light around it.
            int terminator = SkinSize / 2;
            Vector4 curved = slices[1][(SkinSize - 1) * SkinSize + terminator];
            Assert.Greater(curved.x, curved.y);
            Assert.Greater(curved.y, curved.z);
            Assert.Greater(curved.z, Mathf.Clamp01(terminator / (float)(SkinSize - 1) * 2 - 1));

            foreach (int x in new[] { 10, 40, 64, 90, 127 })
            {
                foreach (int y in new[] { 20, 64, 127 })
                {
                    double NoL = x / (double)(SkinSize - 1) * 2 - 1;
                    double coordinate = y / (double)(SkinSize - 1);
                    double scaledCurvature = coordinate * coordinate * CurvatureRange;
                    Vector4 actual = slices[1][y * SkinSize + x];
                    Vector4 albedoDistance = records[1].scatterAlbedoDistance;
                    for (int channel = 0; channel < 3; ++channel)
                    {
                        double expected = RingResponse(NoL, scaledCurvature * albedoDistance[channel]);
                        Assert.AreEqual(expected, actual[channel], 2e-3, $"channel {channel} at ({x}, {y})");
                    }
                }
            }
        }
    }
}
