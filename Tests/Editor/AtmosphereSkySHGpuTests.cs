using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // Runs AtmosphereSHProject and AtmosphereSHReduce (Compute_AtmosphericLUT) on a cube array and evaluates the stored
    // coefficients like SkyIrradiance does (InitSH2Table . coefficients). White furnace: a sky of constant radiance L gives
    // E / pi = L for every normal. A sky bright only above the horizon gives E / pi = L (1 + n.y) / 2 for a clamped-cosine
    // lobe at band 1 (exact for the L0 + L1 part; the L2 part adds at most the projection error of a step).
    public class AtmosphereSkySHGpuTests
    {
        private const string ShaderPath = "Packages/com.infinity.render-pipeline/Shaders/Pass/Volumetric/Compute_AtmosphericLUT.compute";
        private const int Size = 32;

        private static void RequireGpu()
        {
            if (!SystemInfo.supportsComputeShaders || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Compute shaders are required.");
        }

        // The cube array the projection reads, filled per face texel by direction.
        private static RenderTexture MakeSky(System.Func<Vector3, Color> radiance)
        {
            var sky = new RenderTexture(new RenderTextureDescriptor(Size, Size, GraphicsFormat.R32G32B32A32_SFloat, 0)
            {
                dimension = TextureDimension.Tex2DArray, volumeDepth = 6, enableRandomWrite = true, mipCount = 1
            });
            sky.Create();
            var face = new Texture2D(Size, Size, TextureFormat.RGBAFloat, false, true);
            try
            {
                var pixels = new Color[Size * Size];
                for (int f = 0; f < 6; ++f)
                {
                    for (int y = 0; y < Size; ++y)
                        for (int x = 0; x < Size; ++x)
                            pixels[y * Size + x] = radiance(FaceDirection(f, new Vector2((x + 0.5f) / Size, (y + 0.5f) / Size)));
                    face.SetPixels(pixels);
                    face.Apply(false);
                    Graphics.CopyTexture(face, 0, 0, sky, f, 0);
                }
            }
            finally
            {
                Object.DestroyImmediate(face);
            }
            return sky;
        }

        // CubemapFaceDirection in Common.hlsl: Unity face order +X, -X, +Y, -Y, +Z, -Z.
        private static Vector3 FaceDirection(int face, Vector2 uv)
        {
            float s = uv.x * 2 - 1, t = uv.y * 2 - 1;
            Vector3 d = face switch
            {
                0 => new Vector3(1, -t, -s),
                1 => new Vector3(-1, -t, s),
                2 => new Vector3(s, 1, t),
                3 => new Vector3(s, -1, -t),
                4 => new Vector3(s, -t, 1),
                _ => new Vector3(-s, -t, -1),
            };
            return d.normalized;
        }

        private static Vector4[] Project(RenderTexture sky)
        {
            var sourceShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath);
            Assert.IsNotNull(sourceShader, ShaderPath);
            var shader = Object.Instantiate(sourceShader);
            int groups = (Size + 7) / 8;
            int partialCount = groups * groups * 6;
            var constants = new AtmosphereConstants { cubemapSize = Size, shPartialCount = partialCount };
            var constantBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Constant, 1, Marshal.SizeOf<AtmosphereConstants>());
            var partials = new GraphicsBuffer(GraphicsBuffer.Target.Structured, partialCount * 9, 16);
            var coefficients = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 9, 16);
            try
            {
                constantBuffer.SetData(new[] { constants });
                int project = shader.FindKernel("AtmosphereSHProject");
                int reduce = shader.FindKernel("AtmosphereSHReduce");
                shader.SetConstantBuffer("CBV_AtmosphereParameters", constantBuffer, 0, Marshal.SizeOf<AtmosphereConstants>());
                shader.SetTexture(project, "SRV_AtmosphereCubemap", sky);
                shader.SetBuffer(project, "UAV_SHPartial", partials);
                shader.Dispatch(project, groups, groups, 6);
                shader.SetBuffer(reduce, "UAV_SHPartial", partials);
                shader.SetBuffer(reduce, "UAV_SHCoefficients", coefficients);
                shader.Dispatch(reduce, 1, 1, 1);
                var result = new Vector4[9];
                coefficients.GetData(result);
                return result;
            }
            finally
            {
                constantBuffer.Release();
                partials.Release();
                coefficients.Release();
                Object.DestroyImmediate(shader);
            }
        }

        // InitSH2Table in SphericalHarmonic.hlsl: the real SH basis to band 2.
        private static float Evaluate(Vector4[] coefficients, Vector3 n, int channel)
        {
            float[] y =
            {
                0.282095f,
                0.488603f * n.y, 0.488603f * n.z, 0.488603f * n.x,
                1.092548f * n.x * n.y, 1.092548f * n.y * n.z, 0.315392f * (3 * n.z * n.z - 1), 1.092548f * n.x * n.z, 0.546274f * (n.x * n.x - n.y * n.y),
            };
            float sum = 0;
            for (int i = 0; i < 9; ++i) sum += y[i] * coefficients[i][channel];
            return Mathf.Max(sum, 0);
        }

        private static Vector3[] Normals()
        {
            var normals = new System.Collections.Generic.List<Vector3>();
            for (int x = -1; x <= 1; ++x)
                for (int y = -1; y <= 1; ++y)
                    for (int z = -1; z <= 1; ++z)
                        if (x != 0 || y != 0 || z != 0)
                            normals.Add(new Vector3(x, y, z).normalized);
            return normals.ToArray();
        }

        [Test]
        public void ConstantSky_IrradianceOverPiEqualsRadiance()
        {
            RequireGpu();
            var radiance = new Color(0.5f, 2.0f, 8.0f, 1);
            RenderTexture sky = MakeSky(_ => radiance);
            try
            {
                Vector4[] coefficients = Project(sky);
                foreach (Vector3 n in Normals())
                {
                    for (int c = 0; c < 3; ++c)
                        Assert.AreEqual(radiance[c], Evaluate(coefficients, n, c), radiance[c] * 0.005f, $"normal {n} channel {c}");
                }
            }
            finally
            {
                sky.Release();
                Object.DestroyImmediate(sky);
            }
        }

        [Test]
        public void UpperHemisphereSky_FollowsTheClampedCosineLobe()
        {
            RequireGpu();
            RenderTexture sky = MakeSky(d => d.y > 0 ? Color.white : Color.black);
            try
            {
                Vector4[] coefficients = Project(sky);
                // Straight up sees the whole bright hemisphere (E / pi = 1), straight down none of it (0), the horizon half.
                Assert.AreEqual(1.0f, Evaluate(coefficients, Vector3.up, 0), 0.05f);
                Assert.AreEqual(0.0f, Evaluate(coefficients, Vector3.down, 0), 0.05f);
                Assert.AreEqual(0.5f, Evaluate(coefficients, Vector3.right, 0), 0.02f);
            }
            finally
            {
                sky.Release();
                Object.DestroyImmediate(sky);
            }
        }
    }
}
