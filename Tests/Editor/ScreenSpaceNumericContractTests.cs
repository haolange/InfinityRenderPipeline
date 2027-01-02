using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public partial class GBufferContractTests
    {
        [TestCase(17, 19)]
        [TestCase(32, 32)]
        [TestCase(1, 1)]
        public void ScreenSpaceNumericContract_ProductionKernels(int width, int height)
        {
            RequireGpu();
            string output = InfinityTech.Rendering.Tests.ValidationTestRunner.CreateArtifactDirectory("screen-space-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ"));
            Directory.CreateDirectory(output);
            using (var fixture = new ScreenSpaceNumericGpuRun(width, height, output))
            {
                fixture.RunOcclusion();
            }
            File.WriteAllText(Path.Combine(output, "PASS.txt"), $"5 production GTAO kernels (SSR and SSGI are covered by StochasticSSRNumericTests and StochasticSSGINumericTests); full={width}x{height}; half={Mathf.Max(1, width >> 1)}x{Mathf.Max(1, height >> 1)}; raw finite, active writes, padded dispatch guards and bounded AO and SO chain.\n");
            TestContext.Progress.WriteLine(output);
        }

        [MenuItem("Window/Infinity/Developer Tools/Tests/Run Screen Space Numeric Contracts", false, 66)]
        public static void RunScreenSpaceNumericFromMenu()
        {
            string output = InfinityTech.Rendering.Tests.ValidationTestRunner.CreateArtifactDirectory("screen-space-menu-" + DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffffZ"));
            Directory.CreateDirectory(output);
            var log = new StringBuilder();
            int passed = 0, failed = 0;
            foreach (Vector2Int size in new[] { new Vector2Int(17, 19), new Vector2Int(32, 32), Vector2Int.one })
            {
                string caseOutput = Path.Combine(output, $"{size.x}x{size.y}");
                Directory.CreateDirectory(caseOutput);
                try
                {
                    RequireGpu();
                    using (var fixture = new ScreenSpaceNumericGpuRun(size.x, size.y, caseOutput))
                    {
                        fixture.RunOcclusion();
                    }
                    ++passed;
                    log.AppendLine($"PASS {size.x}x{size.y}");
                }
                catch (Exception e)
                {
                    ++failed;
                    log.AppendLine($"FAIL {size.x}x{size.y}: {e}");
                }
            }
            string summary = $"passed={passed} failed={failed}\n{log}";
            File.WriteAllText(Path.Combine(output, "results.txt"), summary);
            if (failed == 0) Debug.Log($"Screen space numeric contracts: {output}\n{summary}");
            else Debug.LogError($"Screen space numeric contracts: {output}\n{summary}");
        }

        // Direct CommandBuffer + raw AsyncGPUReadback follows the existing GBuffer contract entry.
        // Each dispatch writes a padded allocation: inactive threads must preserve the sentinel.
        // Active pixels are copied byte-for-value into exact-sized inputs for the next production kernel.
        private sealed class ScreenSpaceNumericGpuRun : IDisposable
        {
            private const string k_Package = "Packages/com.infinity.render-pipeline/";
            private const float k_Sentinel = -12345.25f;
            private readonly int m_Width, m_Height;
            private readonly Matrix4x4 m_Projection;
            private readonly float m_PlaneDepth;
            private readonly string m_Output;
            private readonly List<UnityEngine.Object> m_Resources = new List<UnityEngine.Object>();
            private readonly Texture2D m_Depth, m_Motion;
            private readonly Vector4 m_PreviousZ, m_PreviousProjection;
            private readonly StringBuilder m_Report = new StringBuilder();
            private readonly UniformBinding<ViewUniform> m_View;
            private int m_Sequence;

            public ScreenSpaceNumericGpuRun(int width, int height, string output)
            {
                m_Width = width;
                m_Height = height;
                m_Output = output;
                m_PreviousZ = Shader.GetGlobalVector("_ZBufferParams");
                m_PreviousProjection = Shader.GetGlobalVector("_ProjectionParams");
                // A real perspective camera viewing one plane.
                m_Projection = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60, (float)width / height, 0.1f, 100), false);
                Vector4 planeClip = m_Projection * new Vector4(0, 0, -5, 1);
                m_PlaneDepth = planeClip.z / planeClip.w;
                // The camera sits at the origin looking down -Z, so view and world space coincide.
                m_View = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    matrix_WorldToView = Matrix4x4.identity,
                    matrix_ViewToWorld = Matrix4x4.identity,
                    matrix_FlipYJitterProj = m_Projection,
                    matrix_InvFlipYJitterProj = m_Projection.inverse,
                    matrix_ViewFlipYProj = m_Projection,
                    matrix_ViewFlipYJitterProj = m_Projection,
                    matrix_InvViewFlipYJitterProj = m_Projection.inverse,
                    matrix_LastViewFlipYProj = m_Projection,
                    matrix_LastViewFlipYJitterProj = m_Projection,
                    view_DepthParameters = new Vector4(0.1f, 100, 0, SystemInfo.usesReversedZBuffer ? 1 : 0)
                });
                m_Depth = Solid(width, height, new Color(m_PlaneDepth, 0, 0, 0));
                m_Motion = Solid(width, height, Color.clear);
                File.WriteAllText(Path.Combine(output, "fixture.txt"), $"UTC={DateTime.UtcNow:O}\nGPU={SystemInfo.graphicsDeviceName}\nAPI={SystemInfo.graphicsDeviceType}\nUnity={Application.unityVersion}\nfull={width}x{height}\nhalf=max(1, full >> 1)\nDepth={m_PlaneDepth}; constant plane at view Z=-5; perspective near=0.1 far=100; no output sanitization.\nInactive padded allocation sentinel={k_Sentinel}\n");
            }

            private ComputeShader Load(string path)
            {
                var asset = AssetDatabase.LoadAssetAtPath<ComputeShader>(k_Package + path);
                Assert.IsNotNull(asset, "Missing production compute shader: " + path);
                var shader = UnityEngine.Object.Instantiate(asset);
                shader.hideFlags = HideFlags.HideAndDontSave;
                m_Resources.Add(shader);
                return shader;
            }

            public void RunOcclusion()
            {
                ComputeShader shader = Load("Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute");
                int width = Mathf.Max(1, m_Width >> 1), height = Mathf.Max(1, m_Height >> 1);
                shader.SetVector("Resolution", Resolution(width, height));
                shader.SetVector("UpsampleSize", Resolution(m_Width, m_Height));
                shader.SetInt("NumRay", 4);
                shader.SetInt("NumStep", 4);
                shader.SetFloat("Radius", 1);
                shader.SetFloat("Power", 1);
                shader.SetFloat("Intensity", 1);
                shader.SetFloat("HalfProjScale", height * 0.5f);
                shader.SetFloat("Sharpness", 1);
                shader.SetFloat("TemporalScale", 1);
                shader.SetFloat("TemporalWeight", 0.9f);
                shader.SetInt("GTAOHistoryValid", 0);
                Texture2D depth = Solid(width, height, new Color(m_PlaneDepth, 0, 0, 0));
                Texture2D normal = Solid(width, height, new Color(0.5f, 0.5f, 1, 0));
                Texture2D gbufferBFull = Solid(m_Width, m_Height, new Color(0.5f, 0.5f, 0, 0));
                Texture2D gBufferA = Solid(m_Width, m_Height, new Color(0, 0, 0, 0.4f));
                Texture2D ray = Dispatch(shader, "OcclusionTrace", width, height,
                    new[] { "UAV_OcclusionTexture" }, ("SRV_GBufferA", gBufferA), ("SRV_DepthTexture", depth), ("SRV_NormalTexture", normal))[0];
                RequireSignal(ray, "GTAO actual trace", 0.01f);
                Texture2D temporal = Dispatch(shader, "OcclusionTemporal", width, height,
                    new[] { "UAV_OcclusionHistoryTexture" }, ("SRV_GBufferA", gBufferA), ("SRV_DepthTexture", depth), ("SRV_NormalTexture", normal), ("SRV_OcclusionTexture", ray),
                    ("SRV_MotionTexture", m_Motion), ("SRV_HistoryTexture", ray), ("SRV_HistoryDepthTexture", m_Depth), ("SRV_HistoryGBufferTextureB", gbufferBFull))[0];
                Texture2D spatialX = Dispatch(shader, "OcclusionSpatialX", width, height,
                    new[] { "UAV_SpatialTexture" }, ("SRV_GBufferA", gBufferA), ("SRV_DepthTexture", depth), ("SRV_NormalTexture", normal), ("SRV_OcclusionTexture", temporal))[0];
                Texture2D spatialY = Dispatch(shader, "OcclusionSpatialY", width, height,
                    new[] { "UAV_SpatialTexture" }, ("SRV_GBufferA", gBufferA), ("SRV_DepthTexture", depth), ("SRV_NormalTexture", normal), ("SRV_OcclusionTexture", spatialX))[0];
                Texture2D result = Dispatch(shader, "OcclusionUpsample", m_Width, m_Height,
                    new[] { "UAV_UpsampleTexture" }, ("SRV_GBufferA", gBufferA), ("SRV_HalfResDepthTexture", depth), ("SRV_HalfResNormalTexture", normal), ("SRV_DepthTexture", m_Depth),
                    ("SRV_NormalTexture", Solid(m_Width, m_Height, new Color(0.5f, 0.5f, 1, 0))), ("SRV_OcclusionTexture", spatialY))[0];
                foreach (Color value in result.GetPixels())
                {
                    Assert.That(value.r, Is.InRange(0.0f, 1.0001f), "GTAO range");
                    Assert.That(value.g, Is.InRange(0.99f, 1.0001f), "Open plane specular visibility");
                }
                RequireSignal(result, "GTAO final occlusion", 0.01f);
            }

            private Texture2D[] Dispatch(ComputeShader shader, string kernelName, int width, int height,
                string[] outputs, params (string name, Texture texture)[] inputs)
            {
                int kernel = shader.FindKernel(kernelName);
                int paddedWidth = ((width + 15) / 16) * 16, paddedHeight = ((height + 15) / 16) * 16;
                string label = (++m_Sequence).ToString("D2") + "-" + shader.name.Replace("(Clone)", "") + "-" + kernelName;
                var targets = new RenderTexture[outputs.Length];
                var requests = new AsyncGPUReadbackRequest[outputs.Length];
                var result = new Texture2D[outputs.Length];
                using (var cmd = new CommandBuffer())
                {
                    cmd.SetGlobalVector("_ZBufferParams", SystemInfo.usesReversedZBuffer ? new Vector4(999, 1, 9.99f, 0.01f) : new Vector4(-999, 1000, -9.99f, 10));
                    cmd.SetGlobalVector("_ProjectionParams", new Vector4(1, 0.1f, 100, 0.01f));
                    foreach (var input in inputs)
                    {
                        cmd.SetComputeTextureParam(shader, kernel, input.name, input.texture);
                        cmd.SetComputeVectorParam(shader, Shader.PropertyToID(input.name + "_InfinityView"),
                            new Vector4(input.texture.width,input.texture.height,input.texture.width,input.texture.height));
                    }
                    for (int i = 0; i < outputs.Length; ++i)
                    {
                        var target = new RenderTexture(paddedWidth, paddedHeight, 0, GraphicsFormat.R32G32_SFloat)
                        {
                            enableRandomWrite = true,
                            hideFlags = HideFlags.HideAndDontSave,
                            filterMode = FilterMode.Point,
                            wrapMode = TextureWrapMode.Clamp,
                            name = label + "-" + outputs[i]
                        };
                        Assert.IsTrue(target.Create(), "Cannot create float GPU output");
                        m_Resources.Add(target);
                        targets[i] = target;
                        cmd.SetRenderTarget(target);
                        cmd.ClearRenderTarget(false, true, new Color(k_Sentinel, k_Sentinel, k_Sentinel, k_Sentinel));
                        cmd.SetComputeTextureParam(shader, kernel, outputs[i], target);
                    }
                    cmd.DispatchCompute(shader, kernel, paddedWidth / 16, paddedHeight / 16, 1);
                    cmd.SetGlobalVector("_ZBufferParams", m_PreviousZ);
                    cmd.SetGlobalVector("_ProjectionParams", m_PreviousProjection);
                    Graphics.ExecuteCommandBuffer(cmd);
                }
                for (int i = 0; i < targets.Length; ++i) requests[i] = AsyncGPUReadback.Request(targets[i]);
                foreach (var request in requests) request.WaitForCompletion();
                for (int i = 0; i < targets.Length; ++i)
                {
                    Assert.IsFalse(requests[i].hasError, label + " readback error");
                    float[] raw = requests[i].GetData<float>().ToArray();
                    string rawPath = Path.Combine(m_Output, label + "-" + outputs[i] + ".f32");
                    using (var writer = new BinaryWriter(File.Create(rawPath))) foreach (float value in raw) writer.Write(value);
                    const int channels = 2;
                    Assert.AreEqual(paddedWidth * paddedHeight * channels, raw.Length, label + " raw length");
                    var colors = new Color[width * height];
                    int active = 0, protectedValues = 0;
                    for (int y = 0; y < paddedHeight; ++y)
                    for (int x = 0; x < paddedWidth; ++x)
                    {
                        bool inside = x < width && y < height;
                        int index = (y * paddedWidth + x) * channels;
                        for (int c = 0; c < channels; ++c)
                        {
                            float value = raw[index + c];
                            Assert.IsFalse(float.IsNaN(value) || float.IsInfinity(value), $"{label}/{outputs[i]} raw nonfinite at ({x},{y}), channel {c}");
                            if (inside) Assert.AreNotEqual(k_Sentinel, value, $"{label} active pixel unwritten ({x},{y})");
                            else { Assert.AreEqual(k_Sentinel, value, $"{label} excess thread wrote ({x},{y})"); ++protectedValues; }
                        }
                        if (inside)
                        {
                            ++active;
                            colors[y * width + x] = new Color(raw[index], raw[index + 1], 0, 1);
                        }
                    }
                    result[i] = Pixels(width, height, colors);
                    m_Report.AppendLine($"PASS {label}/{outputs[i]} active={active}; protectedValues={protectedValues}; raw={Path.GetFileName(rawPath)}; allocation={paddedWidth}x{paddedHeight}; channels={channels}");
                    File.WriteAllText(Path.Combine(m_Output, "kernel-results.txt"), m_Report.ToString());
                }
                return result;
            }

            private static void RequireSignal(Texture2D texture, string label, float minimum)
            {
                float maximum = 0;
                foreach (Color value in texture.GetPixels()) maximum = Mathf.Max(maximum, value.r);
                Assert.Greater(maximum, minimum, label + ": output is missing or zero");
            }

            private static Vector4 Resolution(int width, int height) => new Vector4(width, height, 1.0f / width, 1.0f / height);

            private Texture2D Solid(int width, int height, Color value)
            {
                var colors = new Color[width * height];
                for (int i = 0; i < colors.Length; ++i) colors[i] = value;
                return Pixels(width, height, colors);
            }

            private Texture2D Pixels(int width, int height, Color[] colors)
            {
                var texture = new Texture2D(width, height, TextureFormat.RGBAFloat, true, true)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                m_Resources.Add(texture);
                texture.SetPixels(colors);
                texture.Apply(true, false);
                return texture;
            }

            public void Dispose()
            {
                m_View.Dispose();
                foreach (UnityEngine.Object resource in m_Resources)
                {
                    if (resource is RenderTexture target) target.Release();
                    UnityEngine.Object.DestroyImmediate(resource);
                }
            }
        }
    }
}
