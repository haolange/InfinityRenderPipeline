using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class GtaoTemporalGpuTests
    {
        private static Texture2D BindRoughness(ComputeShader shader, List<Object> owned, int width, int height, params int[] kernels)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
            owned.Add(texture);
            var pixels = new Color32[width * height];
            Array.Fill(pixels, new Color32(0, 0, 0, 128));
            texture.SetPixels32(pixels);
            texture.Apply();
            shader.SetVector("UpsampleSize", new Vector4(width, height, 1f / width, 1f / height));
            foreach (int kernel in kernels)
            {
                shader.SetTexture(kernel, "SRV_GBufferA", texture);
            }
            return texture;
        }

        [Test]
        public void SpecularSlices_MatchNumericalGGXIntegrationAndRespectHorizonSide()
        {
            var slices = new[]
            {
                new Vector4(0.6f, 0, 0.8f, 0.1f),
                new Vector4(-0.6f, 0, 0.8f, 0.1f),
                new Vector4(0.6f, 0.4f, 0.5f, 0.45f),
                new Vector4(0, 0, 1, 0.7f),
                new Vector4(1, 0, 0.01f, 0.0f),
                new Vector4(0.1f, -0.4f, 0.1f, 1.0f)
            };
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Tests/Editor/Shaders/Compute_ReflectionInfluenceContract.compute");
            int kernel = shader.FindKernel("IntegrateReflection");
            using var inputs = new ComputeBuffer(slices.Length, 4 * sizeof(float));
            using var output = new ComputeBuffer(slices.Length, 4 * sizeof(float));
            inputs.SetData(slices);
            shader.SetBuffer(kernel, "SRV_Slices", inputs);
            shader.SetBuffer(kernel, "UAV_Weights", output);
            shader.Dispatch(kernel, slices.Length, 1, 1);
            var results = new Vector4[slices.Length];
            output.GetData(results);
            for (int index = 0; index < slices.Length; index++)
            {
                Vector4 slice = slices[index];
                Vector3 normal = ((Vector3)slice).normalized;
                double alpha = Math.Max(0.0025, slice.w * slice.w);
                double total = 0, positive = 0, negative = 0;
                const int steps = 16384;
                for (int step = 0; step < steps; step++)
                {
                    double angle = ((step + 0.5) * 2 / steps - 1) * Math.PI;
                    if (normal.z * Math.Cos(angle) + normal.x * Math.Sin(angle) <= 0)
                        continue;
                    double normalHalf = normal.z * Math.Cos(angle / 2) + normal.x * Math.Sin(angle / 2);
                    double denominator = 1 - (1 - alpha * alpha) * normalHalf * normalHalf;
                    double weight = Math.Abs(Math.Sin(angle)) / (denominator * denominator);
                    total += weight;
                    if (angle <= Math.PI / 3)
                        positive += weight;
                    if (angle >= -Math.PI / 3)
                        negative += weight;
                }
                Assert.That(results[index].x, Is.EqualTo(positive / total).Within(0.002), slice.ToString());
                Assert.That(results[index].y, Is.EqualTo(negative / total).Within(0.002), slice.ToString());
                Assert.That(results[index].z, Is.EqualTo(1).Within(1e-5));
            }
            Assert.Less(results[0].x, 0.01f);
            Assert.Greater(results[1].x, 0.99f);
            Assert.Greater(results[0].w, 1f);
            Assert.AreEqual(1f, results[5].w);
        }

        [Test]
        public void Trace_UnobstructedGrazingSurface_DoesNotLoseSpecularVisibilityToSliceRotation()
        {
            const int size = 16;
            var owned = new List<Object>();
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
            owned.Add(shader);
            int kernel = shader.FindKernel("OcclusionTrace");

            void Bind(string name, int extent, Color value)
            {
                var texture = new Texture2D(extent, extent, TextureFormat.RGBAFloat, false, true);
                owned.Add(texture);
                var pixels = new Color[extent * extent];
                Array.Fill(pixels, value);
                texture.SetPixels(pixels);
                texture.Apply();
                shader.SetTexture(kernel, name, texture);
                shader.SetVector(name + "_InfinityView", new Vector4(extent, extent, extent, extent));
            }

            try
            {
                shader.DisableKeyword("AO_FULL_RES");
                Bind("SRV_DepthTexture", size, new Color(0.4f, 0, 0, 0));
                Bind("SRV_NormalTexture", size, new Color(0.5f + 0.5f * Mathf.Sqrt(0.99f), 0.5f, 0.55f, 0));
                Bind("SRV_GBufferA", size * 2, new Color(0, 0, 0, 0.1f));
                shader.SetVector("Resolution", new Vector4(size, size, 1f / size, 1f / size));
                shader.SetVector("UpsampleSize", new Vector4(size * 2, size * 2, 0.5f / size, 0.5f / size));
                shader.SetInt("NumRay", 2);
                shader.SetInt("NumStep", 2);
                // Every tap is outside the radius, so the visible arc is the full hemisphere.
                shader.SetFloat("Radius", 0.001f);
                shader.SetFloat("HalfProjScale", 1f);
                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    matrix_WorldToView = Matrix4x4.identity,
                    matrix_InvFlipYJitterProj = Matrix4x4.identity,
                    view_DepthParameters = new Vector4(0.1f, 100, 1, 0)
                });
                var output = new RenderTexture(size, size, 0, GraphicsFormat.R8G8_UNorm) { enableRandomWrite = true };
                owned.Add(output);
                Assert.IsTrue(output.Create());
                shader.SetTexture(kernel, "UAV_OcclusionTexture", output);
                shader.Dispatch(kernel, 1, 1, 1);
                var result = AsyncGPUReadback.Request(output);
                result.WaitForCompletion();
                Assert.IsFalse(result.hasError);
                var data = result.GetData<byte>();
                for (int index = 1; index < data.Length; index += 2)
                {
                    Assert.GreaterOrEqual(data[index], 253);
                }
            }
            finally
            {
                foreach (Object item in owned)
                {
                    Object.DestroyImmediate(item);
                }
            }
        }

        // Modes: 0 history clamped to the current neighborhood, 1 history flag off, 3 non-finite motion,
        // 4 reprojection off screen, 5 surface without a normal, 6 far depth, 8 previous projection behind the camera.
        [TestCase(0, false)]
        [TestCase(0, true)]
        [TestCase(1, true)]
        [TestCase(3, true)]
        [TestCase(4, true)]
        [TestCase(5, true)]
        [TestCase(6, true)]
        [TestCase(8, true)]
        public void VisibilityHistory_ClampsReprojectedVisibilityToTheCurrentNeighborhood(int mode, bool padded)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute/readback required.");
            }
            const int width = 9;
            const int height = 7;
            int physicalWidth = padded ? 16 : width;
            int physicalHeight = padded ? 16 : height;
            var owned = new List<Object>();
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
            owned.Add(shader);
            int kernel = shader.FindKernel("OcclusionTemporal");
            BindRoughness(shader, owned, width * 2, height * 2, kernel);

            // Inputs: the active region holds the value, the padding outside the texture view holds NaN.
            Texture2D Input(string name, int w, int h, Color value)
            {
                int pw = padded ? w + 7 : w;
                int ph = padded ? h + 5 : h;
                var texture = new Texture2D(pw, ph, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                owned.Add(texture);
                var pixels = new Color[pw * ph];
                for (int y = 0; y < ph; ++y)
                {
                    for (int x = 0; x < pw; ++x)
                    {
                        pixels[y * pw + x] = x < w && y < h ? value : new Color(float.NaN, float.NaN, float.NaN, float.NaN);
                    }
                }
                texture.SetPixels(pixels);
                texture.Apply();
                shader.SetTexture(kernel, name, texture);
                shader.SetVector(name + "_InfinityView", new Vector4(w, h, pw, ph));
                return texture;
            }

            // Outputs: every texel outside the dispatch keeps the -77 clear.
            RenderTexture Output(string name, GraphicsFormat format)
            {
                var texture = new RenderTexture(physicalWidth, physicalHeight, 0, format) { enableRandomWrite = true };
                owned.Add(texture);
                Assert.IsTrue(texture.Create());
                using (var clear = new CommandBuffer())
                {
                    clear.SetRenderTarget(texture);
                    clear.ClearRenderTarget(false, true, new Color(-77, -77, -77, -77));
                    Graphics.ExecuteCommandBuffer(clear);
                }
                shader.SetTexture(kernel, name, texture);
                return texture;
            }

            Color[] Read(RenderTexture texture)
            {
                AsyncGPUReadbackRequest result = AsyncGPUReadback.Request(texture, 0, TextureFormat.RGBAFloat);
                result.WaitForCompletion();
                Assert.IsFalse(result.hasError);
                return result.GetData<Color>().ToArray();
            }

            try
            {
                float raw = mode == 6 ? (SystemInfo.usesReversedZBuffer ? 0 : 1) : .4f;
                Input("SRV_DepthTexture", width, height, new Color(raw, 0, 0, 0));
                Input("SRV_NormalTexture", width, height, mode == 5 ? new Color(.5f, .5f, .5f, 0) : new Color(.5f, .5f, 1, 0));
                Input("SRV_OcclusionTexture", width, height, new Color(.2f, 0, 0, 0));
                Color previous = mode == 1
                    ? new Color(float.NaN, float.NaN, float.NaN, float.NaN)
                    : new Color(.8f, 0, 0, 0);
                Input("SRV_HistoryTexture", width, height, previous);
                Input("SRV_HistoryDepthTexture", width * 2, height * 2, new Color(.4f, 0, 0, 0));
                Input("SRV_HistoryGBufferTextureB", width * 2, height * 2, new Color(.5f, .5f, 0, 0));
                Color motion = mode == 3 ? new Color(float.NaN, float.NaN, 0, 0) : new Color(mode == 4 ? 2 : 0, 0, 0, 0);
                Input("SRV_MotionTexture", width * 2, height * 2, motion);
                RenderTexture history = Output("UAV_OcclusionHistoryTexture", GraphicsFormat.R32G32_SFloat);
                shader.SetVector("Resolution", new Vector4(width, height, 1f / width, 1f / height));
                Matrix4x4 projection = Matrix4x4.identity;
                if (mode == 8)
                {
                    projection.m33 = -1;
                }
                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    matrix_InvViewFlipYJitterProj = Matrix4x4.identity,
                    matrix_ViewFlipYProj = Matrix4x4.identity,
                    matrix_LastViewFlipYProj = Matrix4x4.identity,
                    matrix_LastViewFlipYJitterProj = projection,
                    view_DepthParameters = new Vector4(.1f, 100, 1, 0)
                });
                shader.SetInt("GTAOHistoryValid", mode == 1 ? 0 : 1);
                shader.SetInt("FrameIndex", 1);
                shader.SetInt("NumRay", 2);
                shader.SetInt("NumStep", 2);
                shader.SetFloat("TemporalScale", 1.25f);
                shader.SetFloat("TemporalWeight", .93f);
                shader.SetFloat("Power", 2.5f);
                shader.SetFloat("Intensity", .6f);
                shader.Dispatch(kernel, (width + 15) / 16, (height + 15) / 16, 1);
                Color[] packed = Read(history);

                float expected = mode == 5 || mode == 6 ? 1f : .2f;
                float tolerance = mode == 0 ? (0.51f / 255f + 2e-4f) : 2e-4f;
                for (int y = 0; y < physicalHeight; ++y)
                {
                    for (int x = 0; x < physicalWidth; ++x)
                    {
                        int index = y * physicalWidth + x;
                        bool active = x < width && y < height;
                        Assert.That(packed[index].r, Is.EqualTo(active ? expected : -77).Within(active ? tolerance : 2e-4f), $"visibility {mode} {x},{y}");
                    }
                }
            }
            finally
            {
                foreach (Object item in owned)
                {
                    if (item is RenderTexture texture)
                    {
                        texture.Release();
                    }
                    Object.DestroyImmediate(item);
                }
            }
        }

        [TestCase(1,1,.5f)]
        [TestCase(2,1,.25f)]
        [TestCase(2,.6f,.55f)]
        [TestCase(2.5f,1,.176776695f)]
        [TestCase(5,0,1)]
        public void ArtisticPowerAndIntensity_AreAppliedOnceAfterVisibilityReconstruction(float power,float intensity,float expected)
        {
            if(!SystemInfo.supportsComputeShaders||!SystemInfo.supportsAsyncGPUReadback)Assert.Ignore("Compute/readback required.");
            var owned=new List<Object>();
            var shader=Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
            owned.Add(shader);
            int kernel=shader.FindKernel("OcclusionUpsample");
            BindRoughness(shader, owned, 17, 19, kernel);
            void Input(string name,int width,int height,Color color)
            {
                var texture=new Texture2D(width,height,TextureFormat.RGBAFloat,false,true);owned.Add(texture);
                var pixels=new Color[width*height];Array.Fill(pixels,color);texture.SetPixels(pixels);texture.Apply();shader.SetTexture(kernel,name,texture);
            }
            var output=new RenderTexture(17,19,0,GraphicsFormat.R32G32_SFloat){enableRandomWrite=true};owned.Add(output);
            try
            {
                Assert.IsTrue(output.Create());
                Input("SRV_DepthTexture",17,19,new Color(.4f,0,0,0));
                Input("SRV_NormalTexture",17,19,new Color(.5f,.5f,1,0));
                Input("SRV_HalfResDepthTexture",8,9,new Color(.4f,0,0,0));
                Input("SRV_HalfResNormalTexture",8,9,new Color(.5f,.5f,1,0));
                Input("SRV_OcclusionTexture",8,9,new Color(.5f,.75f,0,0));
                shader.SetVector("Resolution",new Vector4(8,9,1f/8,1f/9));
                using var view=new UniformBinding<ViewUniform>(new ViewUniform{view_DepthParameters=new Vector4(.1f,100,1,0)});
                shader.SetFloat("Power",power);shader.SetFloat("Intensity",intensity);
                shader.SetTexture(kernel,"UAV_UpsampleTexture",output);shader.Dispatch(kernel,2,2,1);
                var readback=AsyncGPUReadback.Request(output);readback.WaitForCompletion();Assert.IsFalse(readback.hasError);
                foreach (Vector2 visibility in readback.GetData<Vector2>())
                {
                    Assert.That(visibility.x, Is.EqualTo(expected).Within(2e-6));
                    Assert.That(visibility.y, Is.EqualTo(1f - intensity * 0.25f).Within(2e-6));
                }
            }
            finally{foreach(var item in owned){if(item is RenderTexture texture)texture.Release();Object.DestroyImmediate(item);}}
        }

        [Test]
        public void R8UNormHistory_ConvergesPastSingleLSBStallWithIGNDither()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute/readback required.");
            }
            const int width = 16;
            const int height = 16;
            var owned = new List<Object>();
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
            owned.Add(shader);
            int kernel = shader.FindKernel("OcclusionTemporal");
            BindRoughness(shader, owned, width * 2, height * 2, kernel);

            Texture2D Input(int w, int h, Func<int, int, Color> fill)
            {
                var texture = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                owned.Add(texture);
                var pixels = new Color[w * h];
                for (int y = 0; y < h; ++y)
                    for (int x = 0; x < w; ++x)
                        pixels[y * w + x] = fill(x, y);
                texture.SetPixels(pixels);
                texture.Apply();
                return texture;
            }

            RenderTexture HistoryTarget()
            {
                var rt = new RenderTexture(width, height, 0, GraphicsFormat.R8G8_UNorm)
                {
                    enableRandomWrite = true,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                owned.Add(rt);
                Assert.IsTrue(rt.Create());
                return rt;
            }

            try
            {
                Texture2D depth = Input(width, height, (_, _) => new Color(0.4f, 0, 0, 0));
                Texture2D normal = Input(width, height, (_, _) => new Color(0.5f, 0.5f, 1, 0));
                Texture2D occ = Input(width, height, (x, y) => new Color((x + y) % 2 == 0 ? 0.0f : 0.6f, 0, 0, 0));
                Texture2D historyDepth = Input(width * 2, height * 2, (_, _) => new Color(0.4f, 0, 0, 0));
                Texture2D historyGBufferB = Input(width * 2, height * 2, (_, _) => new Color(0.5f, 0.5f, 0, 0.5f));
                Texture2D motion = Input(width * 2, height * 2, (_, _) => Color.clear);

                RenderTexture historyA = HistoryTarget();
                RenderTexture historyB = HistoryTarget();
                using (var clear = new CommandBuffer())
                {
                    clear.SetRenderTarget(historyA);
                    clear.ClearRenderTarget(false, true, new Color(0.5f, 0, 0, 0));
                    Graphics.ExecuteCommandBuffer(clear);
                }

                shader.SetVector("Resolution", new Vector4(width, height, 1f / width, 1f / height));
                shader.SetVector("SRV_DepthTexture_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_NormalTexture_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_OcclusionTexture_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_HistoryTexture_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_HistoryDepthTexture_InfinityView", new Vector4(width * 2, height * 2, width * 2, height * 2));
                shader.SetVector("SRV_HistoryGBufferTextureB_InfinityView", new Vector4(width * 2, height * 2, width * 2, height * 2));
                shader.SetVector("SRV_MotionTexture_InfinityView", new Vector4(width * 2, height * 2, width * 2, height * 2));
                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    matrix_InvViewFlipYJitterProj = Matrix4x4.identity,
                    matrix_ViewFlipYProj = Matrix4x4.identity,
                    matrix_LastViewFlipYProj = Matrix4x4.identity,
                    matrix_LastViewFlipYJitterProj = Matrix4x4.identity,
                    view_DepthParameters = new Vector4(0.1f, 100f, 1f, 0f)
                });
                shader.SetInt("GTAOHistoryValid", 1);
                shader.SetFloat("TemporalScale", 1.25f);
                // Without IGN dithering, 0.03 * v < 0.5/255 stalls R8_UNorm EMA above ~0.065 permanently.
                shader.SetFloat("TemporalWeight", 0.97f);

                RenderTexture readRT = historyA;
                RenderTexture writeRT = historyB;
                for (int frame = 0; frame < 140; ++frame)
                {
                    shader.SetInt("FrameIndex", frame);
                    shader.SetTexture(kernel, "SRV_DepthTexture", depth);
                    shader.SetTexture(kernel, "SRV_NormalTexture", normal);
                    shader.SetTexture(kernel, "SRV_OcclusionTexture", occ);
                    shader.SetTexture(kernel, "SRV_HistoryTexture", readRT);
                    shader.SetTexture(kernel, "SRV_HistoryDepthTexture", historyDepth);
                    shader.SetTexture(kernel, "SRV_HistoryGBufferTextureB", historyGBufferB);
                    shader.SetTexture(kernel, "SRV_MotionTexture", motion);
                    shader.SetTexture(kernel, "UAV_OcclusionHistoryTexture", writeRT);
                    shader.Dispatch(kernel, 1, 1, 1);
                    (readRT, writeRT) = (writeRT, readRT);
                }

                AsyncGPUReadbackRequest readback = AsyncGPUReadback.Request(readRT);
                readback.WaitForCompletion();
                Assert.IsFalse(readback.hasError);
                NativeArray<byte> bytes = readback.GetData<byte>();
                double zeroMean = 0;
                int zeroCount = 0;
                for (int y = 2; y < height - 2; ++y)
                {
                    for (int x = 2; x < width - 2; ++x)
                    {
                        if ((x + y) % 2 == 0)
                        {
                            zeroMean += bytes[(y * width + x) * 2] / 255.0;
                            zeroCount++;
                        }
                    }
                }
                zeroMean /= zeroCount;
                Assert.Less(zeroMean, 0.025, "IGN dithering must let R8_UNorm history converge past the single-LSB EMA stall.");
            }
            finally
            {
                foreach (Object item in owned)
                {
                    if (item is RenderTexture texture) texture.Release();
                    Object.DestroyImmediate(item);
                }
            }
        }

        [Test]
        public void TemporalThenSpatial_SmoothsSpeckledInputWithoutBlotches()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute/readback required.");
            }
            const int width = 16;
            const int height = 16;
            var owned = new List<Object>();
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
            owned.Add(shader);
            int temporalKernel = shader.FindKernel("OcclusionTemporal");
            int spatialXKernel = shader.FindKernel("OcclusionSpatialX");
            int spatialYKernel = shader.FindKernel("OcclusionSpatialY");
            BindRoughness(shader, owned, width * 2, height * 2, temporalKernel, spatialXKernel, spatialYKernel);

            Texture2D MakeTex(int w, int h, Func<int, int, Color> fill)
            {
                var tex = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                owned.Add(tex);
                var pixels = new Color[w * h];
                for (int y = 0; y < h; ++y)
                    for (int x = 0; x < w; ++x)
                        pixels[y * w + x] = fill(x, y);
                tex.SetPixels(pixels);
                tex.Apply();
                return tex;
            }

            RenderTexture MakeRT()
            {
                var rt = new RenderTexture(width, height, 0, GraphicsFormat.R8G8_UNorm)
                {
                    enableRandomWrite = true,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                owned.Add(rt);
                Assert.IsTrue(rt.Create());
                return rt;
            }

            try
            {
                Texture2D depth = MakeTex(width, height, (_, _) => new Color(0.4f, 0, 0, 0));
                Texture2D normal = MakeTex(width, height, (_, _) => new Color(0.5f, 0.5f, 1, 0));
                Texture2D rawOcc = MakeTex(width, height, (x, y) => new Color((x + y) % 2 == 0 ? 0.2f : 0.8f, 0, 0, 0));
                Texture2D histDepth = MakeTex(width * 2, height * 2, (_, _) => new Color(0.4f, 0, 0, 0));
                Texture2D histNormal = MakeTex(width * 2, height * 2, (_, _) => new Color(0.5f, 0.5f, 0, 0.5f));
                Texture2D motion = MakeTex(width * 2, height * 2, (_, _) => Color.clear);
                RenderTexture temporalRT = MakeRT();
                RenderTexture spatialXRT = MakeRT();
                RenderTexture spatialYRT = MakeRT();

                shader.SetVector("Resolution", new Vector4(width, height, 1f / width, 1f / height));
                shader.SetVector("SRV_DepthTexture_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_NormalTexture_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_OcclusionTexture_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_HistoryTexture_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_HistoryDepthTexture_InfinityView", new Vector4(width * 2, height * 2, width * 2, height * 2));
                shader.SetVector("SRV_HistoryGBufferTextureB_InfinityView", new Vector4(width * 2, height * 2, width * 2, height * 2));
                shader.SetVector("SRV_MotionTexture_InfinityView", new Vector4(width * 2, height * 2, width * 2, height * 2));
                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    matrix_InvViewFlipYJitterProj = Matrix4x4.identity,
                    matrix_ViewFlipYProj = Matrix4x4.identity,
                    matrix_LastViewFlipYProj = Matrix4x4.identity,
                    matrix_LastViewFlipYJitterProj = Matrix4x4.identity,
                    view_DepthParameters = new Vector4(0.1f, 100f, 1f, 0f)
                });
                shader.SetInt("GTAOHistoryValid", 0);
                shader.SetInt("FrameIndex", 0);
                shader.SetFloat("TemporalScale", 1.25f);
                shader.SetFloat("TemporalWeight", 0.93f);

                // Temporal first, then separable SpatialX -> SpatialY (matching AmbientOcclusionDenoise order).
                shader.SetTexture(temporalKernel, "SRV_DepthTexture", depth);
                shader.SetTexture(temporalKernel, "SRV_NormalTexture", normal);
                shader.SetTexture(temporalKernel, "SRV_OcclusionTexture", rawOcc);
                shader.SetTexture(temporalKernel, "SRV_HistoryTexture", rawOcc);
                shader.SetTexture(temporalKernel, "SRV_HistoryDepthTexture", histDepth);
                shader.SetTexture(temporalKernel, "SRV_HistoryGBufferTextureB", histNormal);
                shader.SetTexture(temporalKernel, "SRV_MotionTexture", motion);
                shader.SetTexture(temporalKernel, "UAV_OcclusionHistoryTexture", temporalRT);
                shader.Dispatch(temporalKernel, 1, 1, 1);

                shader.SetTexture(spatialXKernel, "SRV_DepthTexture", depth);
                shader.SetTexture(spatialXKernel, "SRV_NormalTexture", normal);
                shader.SetTexture(spatialXKernel, "SRV_OcclusionTexture", temporalRT);
                shader.SetTexture(spatialXKernel, "UAV_SpatialTexture", spatialXRT);
                shader.Dispatch(spatialXKernel, 1, 1, 1);

                shader.SetTexture(spatialYKernel, "SRV_DepthTexture", depth);
                shader.SetTexture(spatialYKernel, "SRV_NormalTexture", normal);
                shader.SetTexture(spatialYKernel, "SRV_OcclusionTexture", spatialXRT);
                shader.SetTexture(spatialYKernel, "UAV_SpatialTexture", spatialYRT);
                shader.Dispatch(spatialYKernel, 1, 1, 1);

                AsyncGPUReadbackRequest readback = AsyncGPUReadback.Request(spatialYRT);
                readback.WaitForCompletion();
                Assert.IsFalse(readback.hasError);
                NativeArray<byte> bytes = readback.GetData<byte>();
                double sum = 0, sumSq = 0;
                int count = 0;
                for (int y = 4; y < height - 4; ++y)
                {
                    for (int x = 4; x < width - 4; ++x)
                    {
                        double v = bytes[(y * width + x) * 2] / 255.0;
                        sum += v;
                        sumSq += v * v;
                        count++;
                    }
                }
                double mean = sum / count;
                double stdDev = Math.Sqrt(Math.Max(0.0, sumSq / count - mean * mean));
                Assert.That(mean, Is.EqualTo(0.5).Within(0.05), "Temporal->Spatial preserves mean occlusion.");
                Assert.Less(stdDev, 0.08, "Temporal->Spatial strongly attenuates trace checkerboard noise.");
            }
            finally
            {
                foreach (Object item in owned)
                {
                    if (item is RenderTexture texture) texture.Release();
                    Object.DestroyImmediate(item);
                }
            }
        }

        [Test]
        public void Upsample3x3_UsesNearestDepthFallback_WhenBilateralWeightsAreZero()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute/readback required.");
            }
            var owned = new List<Object>();
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
            owned.Add(shader);
            int kernel = shader.FindKernel("OcclusionUpsample");
            BindRoughness(shader, owned, 8, 8, kernel);
            void Input(string name, int w, int h, Color[] pixels)
            {
                var texture = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                owned.Add(texture);
                texture.SetPixels(pixels);
                texture.Apply();
                shader.SetTexture(kernel, name, texture);
            }
            var output = new RenderTexture(8, 8, 0, GraphicsFormat.R32G32_SFloat) { enableRandomWrite = true };
            owned.Add(output);
            try
            {
                Assert.IsTrue(output.Create());
                var fullDepth = new Color[64];
                var fullNormal = new Color[64];
                Array.Fill(fullDepth, new Color(0.4f, 0f, 0f, 0f));
                // Full-res normal is (-1, 0, 0) -> octahedral (0, 0.5), orthogonal to half-res (0, 0, 1) -> zero normal weight!
                Array.Fill(fullNormal, new Color(0f, 0.5f, 0f, 0f));
                var halfDepth = new Color[16];
                var halfNormal = new Color[16];
                var halfOcclusion = new Color[16];
                Array.Fill(halfDepth, new Color(0.1f, 0f, 0f, 0f));
                Array.Fill(halfNormal, new Color(0.5f, 0.5f, 1f, 0f));
                Array.Fill(halfOcclusion, new Color(0.9f, 0f, 0f, 0f));
                // Tap (1, 1) matches full-res depth 0.4f closely and has dark occlusion 0.25f.
                halfDepth[1 * 4 + 1] = new Color(0.4f, 0f, 0f, 0f);
                halfOcclusion[1 * 4 + 1] = new Color(0.25f, 0f, 0f, 0f);

                Input("SRV_DepthTexture", 8, 8, fullDepth);
                Input("SRV_NormalTexture", 8, 8, fullNormal);
                Input("SRV_HalfResDepthTexture", 4, 4, halfDepth);
                Input("SRV_HalfResNormalTexture", 4, 4, halfNormal);
                Input("SRV_OcclusionTexture", 4, 4, halfOcclusion);
                shader.SetVector("Resolution", new Vector4(4, 4, 0.25f, 0.25f));
                using var view = new UniformBinding<ViewUniform>(new ViewUniform { view_DepthParameters = new Vector4(0.1f, 100f, 1f, 0f) });
                shader.SetFloat("Power", 1f);
                shader.SetFloat("Intensity", 1f);
                shader.SetTexture(kernel, "UAV_UpsampleTexture", output);
                shader.Dispatch(kernel, 1, 1, 1);

                AsyncGPUReadbackRequest readback = AsyncGPUReadback.Request(output);
                readback.WaitForCompletion();
                Assert.IsFalse(readback.hasError);
                NativeArray<float> result = readback.GetData<float>();
                // Full-res pixel (2, 2) sits inside the 3x3 window of half-res tap (1, 1): must fall back to 0.25, NOT 1.0!
                Assert.That(result[(2 * 8 + 2) * 2], Is.EqualTo(0.25f).Within(1e-4f));
            }
            finally
            {
                foreach (Object item in owned)
                {
                    if (item is RenderTexture texture) texture.Release();
                    Object.DestroyImmediate(item);
                }
            }
        }

        [TestCase(true, false)]
        [TestCase(false, true)]
        public void TemporalHistory_RejectsDepthOrNormalDisocclusion(bool depthMismatch, bool normalMismatch)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute/readback required.");
            }
            const int width = 8;
            const int height = 8;
            var owned = new List<Object>();
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
            owned.Add(shader);
            int kernel = shader.FindKernel("OcclusionTemporal");
            BindRoughness(shader, owned, width * 2, height * 2, kernel);

            Texture2D Input(string name, int w, int h, Color value)
            {
                var texture = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                owned.Add(texture);
                var pixels = new Color[w * h];
                Array.Fill(pixels, value);
                texture.SetPixels(pixels);
                texture.Apply();
                shader.SetTexture(kernel, name, texture);
                shader.SetVector(name + "_InfinityView", new Vector4(w, h, w, h));
                return texture;
            }

            var history = new RenderTexture(width, height, 0, GraphicsFormat.R32G32_SFloat) { enableRandomWrite = true };
            owned.Add(history);
            try
            {
                Assert.IsTrue(history.Create());
                Input("SRV_DepthTexture", width, height, new Color(0.4f, 0f, 0f, 0f));
                Input("SRV_NormalTexture", width, height, new Color(0.5f, 0.5f, 1f, 0f));
                // Two distinct values in neighborhood or matching range so clamping wouldn't force 0.2 if accepted; use 0.2 vs 0.8 via valid neighbor variance:
                var occ = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point };
                owned.Add(occ);
                var occPixels = new Color[width * height];
                for (int i = 0; i < occPixels.Length; ++i) occPixels[i] = new Color((i & 1) == 0 ? 0.2f : 0.8f, 0f, 0f, 0f);
                occ.SetPixels(occPixels);
                occ.Apply();
                shader.SetTexture(kernel, "SRV_OcclusionTexture", occ);
                Input("SRV_HistoryTexture", width, height, new Color(0.9f, 0f, 0f, 0f));
                Input("SRV_HistoryDepthTexture", width * 2, height * 2, new Color(depthMismatch ? 0.9f : 0.4f, 0f, 0f, 0f));
                // (0, 0, -1) octahedral is (0, 0) vs (0, 0, 1) octahedral (0.5, 0.5).
                Input("SRV_HistoryGBufferTextureB", width * 2, height * 2, new Color(normalMismatch ? 0f : 0.5f, normalMismatch ? 0f : 0.5f, 0f, 0f));
                Input("SRV_MotionTexture", width * 2, height * 2, Color.clear);
                shader.SetTexture(kernel, "UAV_OcclusionHistoryTexture", history);
                shader.SetVector("Resolution", new Vector4(width, height, 1f / width, 1f / height));
                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    matrix_InvViewFlipYJitterProj = Matrix4x4.identity,
                    matrix_ViewFlipYProj = Matrix4x4.identity,
                    matrix_LastViewFlipYProj = Matrix4x4.identity,
                    matrix_LastViewFlipYJitterProj = Matrix4x4.identity,
                    view_DepthParameters = new Vector4(0.1f, 100f, 1f, 0f)
                });
                shader.SetInt("GTAOHistoryValid", 1);
                shader.SetInt("FrameIndex", 1);
                shader.SetFloat("TemporalScale", 1.25f);
                shader.SetFloat("TemporalWeight", 0.93f);
                shader.Dispatch(kernel, 1, 1, 1);

                AsyncGPUReadbackRequest readback = AsyncGPUReadback.Request(history);
                readback.WaitForCompletion();
                Assert.IsFalse(readback.hasError);
                NativeArray<float> result = readback.GetData<float>();
                Assert.That(result[0], Is.EqualTo(0.2f).Within(1e-4f));
            }
            finally
            {
                foreach (Object item in owned)
                {
                    if (item is RenderTexture texture) texture.Release();
                    Object.DestroyImmediate(item);
                }
            }
        }

        [Test]
        public void TemporalNeighborhood_AcceptsNormalMappedBumpsAbove075_AndRejectsSteepCorners()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute/readback required.");
            }

            float RunCase(Vector3 neighborDir)
            {
                const int width = 8, height = 8;
                var owned = new List<Object>();
                var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                    "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
                owned.Add(shader);
                int kernel = shader.FindKernel("OcclusionTemporal");
                BindRoughness(shader, owned, width * 2, height * 2, kernel);

                Texture2D MakeTex(Func<int, int, Color> fill)
                {
                    var t = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true)
                        { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                    owned.Add(t);
                    var pixels = new Color[width * height];
                    for (int y = 0; y < height; ++y)
                        for (int x = 0; x < width; ++x)
                            pixels[y * width + x] = fill(x, y);
                    t.SetPixels(pixels);
                    t.Apply();
                    return t;
                }

                var output = new RenderTexture(width, height, 0, GraphicsFormat.R32G32_SFloat) { enableRandomWrite = true };
                owned.Add(output);
                try
                {
                    Assert.IsTrue(output.Create());
                    Vector3 n = neighborDir.normalized;
                    Color centerNormEnc = new Color(0.5f, 0.5f, 1f, 0f);
                    Color neighborNormEnc = new Color(n.x * 0.5f + 0.5f, n.y * 0.5f + 0.5f, n.z * 0.5f + 0.5f, 0f);

                    Texture2D depth = MakeTex((_, _) => new Color(0.4f, 0f, 0f, 0f));
                    Texture2D normal = MakeTex((x, y) => (x == 4 && y == 4) ? centerNormEnc : neighborNormEnc);
                    Texture2D occ = MakeTex((x, y) => new Color((x == 4 && y == 4) ? 0.2f : 0.8f, 0f, 0f, 0f));
                    Texture2D histOcc = MakeTex((_, _) => new Color(0.6f, 0f, 0f, 0f));
                    Texture2D histDepth = MakeTex((_, _) => new Color(0.4f, 0f, 0f, 0f));
                    Texture2D histNormal = MakeTex((_, _) => new Color(0.5f, 0.5f, 0f, 0f));
                    Texture2D motion = MakeTex((_, _) => Color.clear);

                    shader.DisableKeyword("AO_FULL_RES");
                    shader.SetTexture(kernel, "SRV_DepthTexture", depth);
                    shader.SetTexture(kernel, "SRV_NormalTexture", normal);
                    shader.SetTexture(kernel, "SRV_OcclusionTexture", occ);
                    shader.SetTexture(kernel, "SRV_HistoryTexture", histOcc);
                    shader.SetTexture(kernel, "SRV_HistoryDepthTexture", histDepth);
                    shader.SetTexture(kernel, "SRV_HistoryGBufferTextureB", histNormal);
                    shader.SetTexture(kernel, "SRV_MotionTexture", motion);
                    shader.SetTexture(kernel, "UAV_OcclusionHistoryTexture", output);
                    shader.SetVector("Resolution", new Vector4(width, height, 1f / width, 1f / height));
                    foreach (string s in new[] { "SRV_DepthTexture", "SRV_NormalTexture", "SRV_OcclusionTexture", "SRV_HistoryTexture" })
                        shader.SetVector(s + "_InfinityView", new Vector4(width, height, width, height));
                    foreach (string s in new[] { "SRV_HistoryDepthTexture", "SRV_HistoryGBufferTextureB", "SRV_MotionTexture" })
                        shader.SetVector(s + "_InfinityView", new Vector4(width * 2, height * 2, width * 2, height * 2));

                    using var view = new UniformBinding<ViewUniform>(new ViewUniform
                    {
                        matrix_InvViewFlipYJitterProj = Matrix4x4.identity,
                        matrix_ViewFlipYProj = Matrix4x4.identity,
                        matrix_LastViewFlipYProj = Matrix4x4.identity,
                        matrix_LastViewFlipYJitterProj = Matrix4x4.identity,
                        view_DepthParameters = new Vector4(0.1f, 100f, 1f, 0f)
                    });
                    shader.SetInt("GTAOHistoryValid", 1);
                    shader.SetInt("FrameIndex", 1);
                    shader.SetFloat("TemporalScale", 1.25f);
                    shader.SetFloat("TemporalWeight", 0.93f);
                    shader.Dispatch(kernel, 1, 1, 1);

                    var readback = AsyncGPUReadback.Request(output);
                    readback.WaitForCompletion();
                    Assert.IsFalse(readback.hasError);
                    return readback.GetData<Vector2>()[4 * width + 4].x;
                }
                finally
                {
                    foreach (Object item in owned) { if (item is RenderTexture rt) rt.Release(); Object.DestroyImmediate(item); }
                }
            }

            // dot(0.82) > 0.75 accepts normal-mapped neighbors so history 0.6 stays above 0.45.
            float bumpVal = RunCase(new Vector3(0.57f, 0f, 0.82f));
            // dot(0.50) < 0.75 rejects steep corner neighbors so history clamps to center 0.2.
            float cornerVal = RunCase(new Vector3(0.866f, 0f, 0.5f));
            Assert.Greater(bumpVal, 0.45f, "Normal-mapped bumps with dot > 0.75 must expand temporal neighborhood.");
            Assert.That(cornerVal, Is.EqualTo(0.2f).Within(0.01f), "Steep corners with dot < 0.75 must remain rejected.");
        }

        [Test]
        public void SpatialFilter_SlopedPlaneStaysSmoothAtMaxSharpness_AndStopsAtSilhouette()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute/readback required.");
            }

            (float slopeStdDev, float edgeLeak) RunSpatial(float sharpness)
            {
                const int width = 32, height = 8;
                var owned = new List<Object>();
                var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                    "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
                owned.Add(shader);
                int kernel = shader.FindKernel("OcclusionSpatialX");
                Texture2D roughness = BindRoughness(shader, owned, width * 2, height * 2, kernel);
                // A material boundary at x=8 lies inside the continuous slope.
                var smooth = new Color[16 * height * 2];
                roughness.SetPixels(0, 0, 16, height * 2, smooth);
                roughness.Apply();
                shader.DisableKeyword("AO_FULL_RES");
                shader.DisableKeyword("AO_HIT_DISTANCE");

                float near = 0.1f, far = 100f;
                float RawFromEye(float eye) => (far - near * far / eye) / (far - near);

                Texture2D MakeTex(Func<int, int, Color> fill)
                {
                    var t = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true)
                        { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                    owned.Add(t);
                    var pixels = new Color[width * height];
                    for (int y = 0; y < height; ++y)
                        for (int x = 0; x < width; ++x)
                            pixels[y * width + x] = fill(x, y);
                    t.SetPixels(pixels);
                    t.Apply();
                    return t;
                }
                var output = new RenderTexture(width, height, 0, GraphicsFormat.R32G32_SFloat) { enableRandomWrite = true };
                owned.Add(output);
                try
                {
                    Assert.IsTrue(output.Create());
                    // Continuous slope on x < 16 (3.0 + 0.15*x), then silhouette step to 8.0 on x >= 16.
                    Texture2D depth = MakeTex((x, _) => new Color(RawFromEye(x < 16 ? 3.0f + 0.15f * x : 8.0f), 0f, 0f, 0f));
                    Texture2D normal = MakeTex((_, _) => new Color(0.5f, 0.5f, 1f, 0f));
                    Texture2D occ = MakeTex((x, _) => new Color(x < 16 ? ((x & 1) == 0 ? 0.2f : 0.8f) : 1.0f, x < 8 ? 0f : 1f, 0f, 0f));

                    shader.SetTexture(kernel, "SRV_DepthTexture", depth);
                    shader.SetTexture(kernel, "SRV_NormalTexture", normal);
                    shader.SetTexture(kernel, "SRV_OcclusionTexture", occ);
                    shader.SetTexture(kernel, "UAV_SpatialTexture", output);
                    shader.SetVector("Resolution", new Vector4(width, height, 1f / width, 1f / height));
                    foreach (string s in new[] { "SRV_DepthTexture", "SRV_NormalTexture", "SRV_OcclusionTexture" })
                        shader.SetVector(s + "_InfinityView", new Vector4(width, height, width, height));
                    using var view = new UniformBinding<ViewUniform>(new ViewUniform
                    {
                        view_DepthParameters = new Vector4(near, far, 0f, 0f)
                    });
                    shader.SetFloat("Sharpness", sharpness);
                    shader.SetFloat("Radius", 5f);
                    shader.Dispatch(kernel, 2, 1, 1);

                    var readback = AsyncGPUReadback.Request(output);
                    readback.WaitForCompletion();
                    Assert.IsFalse(readback.hasError);
                    NativeArray<float> data = readback.GetData<float>();
                    double sum = 0, sumSq = 0;
                    int count = 0;
                    for (int x = 4; x <= 11; ++x)
                    {
                        float v = data[(4 * width + x) * 2];
                        sum += v;
                        sumSq += v * v;
                        count++;
                    }
                    double mean = sum / count;
                    float stdDev = (float)Math.Sqrt(Math.Max(0.0, sumSq / count - mean * mean));
                    Assert.AreEqual(0f, data[(4 * width + 7) * 2 + 1], 1e-5f);
                    Assert.AreEqual(1f, data[(4 * width + 8) * 2 + 1], 1e-5f);
                    float leak = 1.0f - data[(4 * width + 17) * 2];
                    return (stdDev, leak);
                }
                finally
                {
                    foreach (Object item in owned) { if (item is RenderTexture rt) rt.Release(); Object.DestroyImmediate(item); }
                }
            }

            var (unsharpStd, unsharpLeak) = RunSpatial(0.0f);
            var (crispStd, crispLeak) = RunSpatial(1.0f);
            Assert.Less(crispStd, 0.12f, "Continuous sloped plane must smooth well even at Sharpness = 1.0.");
            Assert.Less(crispLeak, 0.02f, "Sharpness = 1.0 must stop bleeding across true depth silhouette.");
            Assert.Greater(unsharpLeak, crispLeak + 0.05f, "Sharpness [0, 1] must adjust depth edge stopping monotonically.");
        }

        [Test]
        public void Atrous_HitDistance_NarrowsNearContactAndWidensOpenWall()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute/readback required.");
            }

            (float edgeContrast, float openStdDev) RunWithHitDist(float hitDist)
            {
                const int width = 64, height = 32;
                var owned = new List<Object>();
                var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                    "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
                owned.Add(shader);
                int kernel = shader.FindKernel("OcclusionSpatialAtrous");
                BindRoughness(shader, owned, width * 2, height * 2, kernel);
                shader.DisableKeyword("AO_FULL_RES");
                shader.EnableKeyword("AO_HIT_DISTANCE");

                Texture2D MakeTex(Func<int, int, Color> fill)
                {
                    var t = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true)
                        { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                    owned.Add(t);
                    var pixels = new Color[width * height];
                    for (int y = 0; y < height; ++y)
                        for (int x = 0; x < width; ++x)
                            pixels[y * width + x] = fill(x, y);
                    t.SetPixels(pixels);
                    t.Apply();
                    return t;
                }
                RenderTexture MakeRT()
                {
                    var rt = new RenderTexture(width, height, 0, GraphicsFormat.R32G32_SFloat) { enableRandomWrite = true };
                    owned.Add(rt);
                    Assert.IsTrue(rt.Create());
                    return rt;
                }
                RenderTexture rtA = MakeRT();
                RenderTexture rtB = MakeRT();
                try
                {
                    Texture2D depth = MakeTex((_, _) => new Color(0.4f, 0f, 0f, 0f));
                    Texture2D normal = MakeTex((_, _) => new Color(0.5f, 0.5f, 1f, 0f));
                    // Dark contact region (x < 12) next to noisy open wall (x >= 12, 12-texel spatial wave).
                    Texture2D occ = MakeTex((x, _) => new Color(x < 12 ? 0.0f : (0.85f + 0.15f * Mathf.Sin((x - 12) * (2f * Mathf.PI / 12f))), 0f, 0f, 0f));
                    Texture2D hitDistTex = MakeTex((_, _) => new Color(hitDist, 0f, 0f, 0f));

                    shader.SetVector("Resolution", new Vector4(width, height, 1f / width, 1f / height));
                    foreach (string s in new[] { "SRV_DepthTexture", "SRV_NormalTexture", "SRV_OcclusionTexture", "SRV_HitDistance" })
                        shader.SetVector(s + "_InfinityView", new Vector4(width, height, width, height));
                    using var view = new UniformBinding<ViewUniform>(new ViewUniform
                    {
                        view_DepthParameters = new Vector4(0.1f, 100f, 1f, 0f)
                    });
                    shader.SetFloat("Sharpness", 0.5f);
                    shader.SetFloat("Radius", 5.0f);

                    Texture input = occ;
                    RenderTexture output = rtA;
                    int[] steps = { 1, 2, 4, 8 };
                    for (int pass = 0; pass < steps.Length; ++pass)
                    {
                        output = (pass & 1) == 0 ? rtA : rtB;
                        shader.SetInt("AO_SpatialStep", steps[pass]);
                        shader.SetTexture(kernel, "SRV_DepthTexture", depth);
                        shader.SetTexture(kernel, "SRV_NormalTexture", normal);
                        shader.SetTexture(kernel, "SRV_OcclusionTexture", input);
                        shader.SetTexture(kernel, "SRV_HitDistance", hitDistTex);
                        shader.SetTexture(kernel, "UAV_SpatialTexture", output);
                        shader.Dispatch(kernel, 4, 2, 1);
                        input = output;
                    }

                    var readback = AsyncGPUReadback.Request(output);
                    readback.WaitForCompletion();
                    Assert.IsFalse(readback.hasError);
                    NativeArray<float> data = readback.GetData<float>();
                    float contactEdge = data[(16 * width + 11) * 2]; // darker = sharper contact edge preserved
                    double sum = 0, sumSq = 0;
                    int count = 0;
                    for (int x = 34; x <= 54; ++x)
                    {
                        float v = data[(16 * width + x) * 2];
                        sum += v;
                        sumSq += v * v;
                        count++;
                    }
                    double mean = sum / count;
                    float openStd = (float)Math.Sqrt(Math.Max(0.0, sumSq / count - mean * mean));
                    return (contactEdge, openStd);
                }
                finally
                {
                    foreach (Object item in owned) { if (item is RenderTexture rt) rt.Release(); Object.DestroyImmediate(item); }
                }
            }

            var (nearEdge, nearStd) = RunWithHitDist(0.01f);
            var (farEdge, farStd) = RunWithHitDist(1.0f);
            Assert.Less(nearEdge, farEdge - 0.10f, "Near normalized HitDistance must keep contact darkening crisp across Atrous passes.");
            Assert.Less(farStd, nearStd * 0.5f, "Far normalized HitDistance must widen Atrous passes to smooth open-wall noise.");
        }

        [TestCase(1)]
        [TestCase(2)]
        public void Temporal_SeparateDistanceAndVisibility_StabilizesBothVisibilityAndHitDistance(int rayCount)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute/readback required.");
            }

            const int width = 16;
            const int height = 16;
            var owned = new List<Object>();
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
            owned.Add(shader);
            int kernel = shader.FindKernel("OcclusionTemporal");
            Texture2D roughness = BindRoughness(shader, owned, width * 2, height * 2, kernel);
            roughness.SetPixel(8, 8, Color.clear);
            roughness.Apply();
            shader.DisableKeyword("AO_FULL_RES");
            shader.EnableKeyword("AO_HIT_DISTANCE");

            Texture2D MakeTex(Func<int, int, Color> fill)
            {
                var tex = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                owned.Add(tex);
                var pixels = new Color[width * height];
                for (int y = 0; y < height; ++y)
                    for (int x = 0; x < width; ++x)
                        pixels[y * width + x] = fill(x, y);
                tex.SetPixels(pixels);
                tex.Apply();
                return tex;
            }
            Texture2D MakeFullTex(Color c)
            {
                var tex = new Texture2D(width * 2, height * 2, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                owned.Add(tex);
                var pixels = new Color[width * 2 * height * 2];
                Array.Fill(pixels, c);
                tex.SetPixels(pixels);
                tex.Apply();
                return tex;
            }
            RenderTexture MakeHistory(GraphicsFormat format)
            {
                var rt = new RenderTexture(width, height, 0, format)
                {
                    enableRandomWrite = true,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                owned.Add(rt);
                Assert.IsTrue(rt.Create());
                return rt;
            }

            try
            {
                Texture2D depth = MakeTex((_, _) => new Color(0.4f, 0, 0, 0));
                Texture2D normal = MakeTex((_, _) => new Color(0.5f, 0.5f, 1f, 0));
                shader.SetInt("NumRay", rayCount);
                // One ray carries encoded weights 4 and 1/4. Multiple rays carry resolved visibility.
                Color dark = new Color(0.4f, rayCount == 1 ? 0.8f : 0.3f, 0, 0);
                Color bright = new Color(0.8f, rayCount == 1 ? 0.2f : 0.3f, 0, 0);
                Texture2D occEven = MakeTex((x, y) => ((x + y) & 1) == 0 ? dark : bright);
                Texture2D occOdd = MakeTex((x, y) => ((x + y) & 1) == 0 ? bright : dark);
                Texture2D hitEven = MakeTex((x, y) => new Color(((x + y) & 1) == 0 ? 0.15f : 0.45f, 0, 0, 0));
                Texture2D hitOdd = MakeTex((x, y) => new Color(((x + y) & 1) == 0 ? 0.45f : 0.15f, 0, 0, 0));
                Texture2D historyDepth = MakeFullTex(new Color(0.4f, 0, 0, 0));
                Texture2D historyGBufferB = MakeFullTex(new Color(0.5f, 0.5f, 0, 0.5f));
                Texture2D motion = MakeFullTex(Color.clear);
                RenderTexture historyA = MakeHistory(GraphicsFormat.R8G8_UNorm);
                RenderTexture historyB = MakeHistory(GraphicsFormat.R8G8_UNorm);
                RenderTexture readDistance = MakeHistory(GraphicsFormat.R8_UNorm);
                RenderTexture writeDistance = MakeHistory(GraphicsFormat.R8_UNorm);
                shader.SetVector("SRV_HistoryHitDistance_InfinityView", new Vector4(width, height, width, height));

                shader.SetVector("Resolution", new Vector4(width, height, 1f / width, 1f / height));
                shader.SetVector("SRV_DepthTexture_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_NormalTexture_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_OcclusionTexture_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_HitDistance_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_HistoryTexture_InfinityView", new Vector4(width, height, width, height));
                shader.SetVector("SRV_HistoryDepthTexture_InfinityView", new Vector4(width * 2, height * 2, width * 2, height * 2));
                shader.SetVector("SRV_HistoryGBufferTextureB_InfinityView", new Vector4(width * 2, height * 2, width * 2, height * 2));
                shader.SetVector("SRV_MotionTexture_InfinityView", new Vector4(width * 2, height * 2, width * 2, height * 2));
                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    matrix_InvViewFlipYJitterProj = Matrix4x4.identity,
                    matrix_ViewFlipYProj = Matrix4x4.identity,
                    matrix_LastViewFlipYProj = Matrix4x4.identity,
                    matrix_LastViewFlipYJitterProj = Matrix4x4.identity,
                    view_DepthParameters = new Vector4(0.1f, 100f, 1f, 0f)
                });
                shader.SetInt("GTAOHistoryValid", 0);
                shader.SetFloat("TemporalScale", 1.25f);
                shader.SetFloat("TemporalWeight", 0.93f);

                RenderTexture readRT = historyA;
                RenderTexture writeRT = historyB;
                for (int frame = 0; frame < 60; ++frame)
                {
                    shader.SetInt("GTAOHistoryValid", frame > 0 ? 1 : 0);
                    shader.SetInt("FrameIndex", frame);
                    shader.SetTexture(kernel, "SRV_DepthTexture", depth);
                    shader.SetTexture(kernel, "SRV_NormalTexture", normal);
                    shader.SetTexture(kernel, "SRV_OcclusionTexture", (frame & 1) == 0 ? occEven : occOdd);
                    shader.SetTexture(kernel, "SRV_HitDistance", (frame & 1) == 0 ? hitEven : hitOdd);
                    shader.SetTexture(kernel, "SRV_HistoryTexture", readRT);
                    shader.SetTexture(kernel, "SRV_HistoryDepthTexture", historyDepth);
                    shader.SetTexture(kernel, "SRV_HistoryGBufferTextureB", historyGBufferB);
                    shader.SetTexture(kernel, "SRV_MotionTexture", motion);
                    shader.SetTexture(kernel, "UAV_OcclusionHistoryTexture", writeRT);
                    shader.SetTexture(kernel, "SRV_HistoryHitDistance", readDistance);
                    shader.SetTexture(kernel, "UAV_HitDistance", writeDistance);
                    (readDistance, writeDistance) = (writeDistance, readDistance);
                    shader.Dispatch(kernel, 1, 1, 1);
                    (readRT, writeRT) = (writeRT, readRT);
                    if (frame == 0)
                    {
                        var initial = AsyncGPUReadback.Request(readRT);
                        initial.WaitForCompletion();
                        Assert.IsFalse(initial.hasError);
                        float firstSpecular = initial.GetData<byte>()[(8 * width + 8) * 2 + 1] / 255f;
                        float boundary = initial.GetData<byte>()[(4 * width + 4) * 2 + 1] / 255f;
                        Assert.That(boundary, Is.EqualTo(rayCount == 1 ? dark.r : dark.g).Within(1f / 255),
                            "Disocclusion must not mix neighboring rough materials into a smooth surface.");
                        float expected = rayCount == 1 ? (20 * dark.r + bright.r) / 21 : dark.g;
                        Assert.That(firstSpecular, Is.EqualTo(expected).Within(1f / 255),
                            "Disocclusion must resolve directional weights once, before history storage.");
                    }
                }

                var distances = AsyncGPUReadback.Request(readDistance);
                distances.WaitForCompletion();
                Assert.IsFalse(distances.hasError);
                var distanceBytes = distances.GetData<byte>();
                AsyncGPUReadbackRequest readback = AsyncGPUReadback.Request(readRT, 0, TextureFormat.RG16);
                readback.WaitForCompletion();
                Assert.IsFalse(readback.hasError);
                NativeArray<byte> bytes = readback.GetData<byte>();
                Assert.AreEqual(width * height * 2, bytes.Length);
                double visSum = 0, visSq = 0, hitSum = 0, hitSq = 0;
                int count = 0;
                for (int y = 4; y < height - 4; ++y)
                {
                    for (int x = 4; x < width - 4; ++x)
                    {
                        int idx = (y * width + x) * 2;
                        double v = bytes[idx] / 255.0;
                        double h = distanceBytes[idx / 2] / 255.0;
                        visSum += v;
                        visSq += v * v;
                        hitSum += h;
                        hitSq += h * h;
                        count++;
                    }
                }
                double visMean = visSum / count;
                double hitMean = hitSum / count;
                double visStd = Math.Sqrt(Math.Max(0.0, visSq / count - visMean * visMean));
                double hitStd = Math.Sqrt(Math.Max(0.0, hitSq / count - hitMean * hitMean));
                Assert.That((float)visMean, Is.InRange(0.56f, 0.64f), "Temporal R8G8_UNorm visibility must track the true mean.");
                Assert.That((float)hitMean, Is.InRange(0.26f, 0.34f), "Temporal R8_UNorm hitDist must track the true mean.");
                Assert.Less(visStd, 0.04, "Temporal R8G8_UNorm visibility must suppress frame-to-frame flicker.");
                Assert.Less(hitStd, 0.04, "Temporal R8_UNorm hitDist must suppress frame-to-frame jitter.");
            }
            finally
            {
                foreach (Object item in owned)
                {
                    if (item is RenderTexture texture) texture.Release();
                    Object.DestroyImmediate(item);
                }
            }
        }

        [Test]
        public void Atrous_4PassWithPass0History_SmoothsMasonryBumpsWithoutSilhouetteOrCornerLeak()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute/readback required.");
            }

            const int width = 48;
            const int height = 24;
            var owned = new List<Object>();
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
            owned.Add(shader);
            int historyKernel = shader.FindKernel("OcclusionSpatialAtrousHistory");
            int passKernel = shader.FindKernel("OcclusionSpatialAtrous");
            BindRoughness(shader, owned, width * 2, height * 2, historyKernel, passKernel);
            shader.DisableKeyword("AO_FULL_RES");
            shader.EnableKeyword("AO_HIT_DISTANCE");

            float near = 0.1f, far = 100f;
            float RawFromEye(float eye) => (far - near * far / eye) / (far - near);

            Texture2D MakeTex(Func<int, int, Color> fill)
            {
                var t = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true)
                    { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                owned.Add(t);
                var pixels = new Color[width * height];
                for (int y = 0; y < height; ++y)
                    for (int x = 0; x < width; ++x)
                        pixels[y * width + x] = fill(x, y);
                t.SetPixels(pixels);
                t.Apply();
                return t;
            }
            RenderTexture MakeRT(GraphicsFormat format)
            {
                var rt = new RenderTexture(width, height, 0, format)
                {
                    enableRandomWrite = true,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp
                };
                owned.Add(rt);
                Assert.IsTrue(rt.Create());
                return rt;
            }

            try
            {
                // x < 24: continuous sloped wall (z = 3 + 0.08*x) with brick-like normal bumps and checkerboard AO, hitDist = 0.85.
                // x in [24, 35]: depth silhouette step to flat background z = 9.0, normal (0,0,1), AO = 1.0, hitDist = 0.90.
                // x >= 36: 90-degree corner at continuous depth z = 9.0 with normal (1,0,0) and dark AO = 0.10.
                Texture2D depth = MakeTex((x, _) => new Color(RawFromEye(x < 24 ? 3.0f + 0.08f * x : 9.0f), 0f, 0f, 0f));
                Texture2D normal = MakeTex((x, _) =>
                {
                    Vector3 n;
                    if (x < 24)
                    {
                        n = new Vector3((x & 1) == 0 ? -0.35f : 0.35f, 0f, 1f).normalized;
                    }
                    else if (x < 36)
                    {
                        n = new Vector3(0f, 0f, 1f);
                    }
                    else
                    {
                        n = new Vector3(1f, 0f, 0f);
                    }
                    return new Color(n.x * 0.5f + 0.5f, n.y * 0.5f + 0.5f, n.z * 0.5f + 0.5f, 0f);
                });
                Texture2D visibilityInput = MakeTex((x, y) =>
                {
                    float vis = x < 24 ? (((x + y) & 1) == 0 ? 0.25f : 0.85f) : (x < 36 ? 1.0f : 0.10f);
                    return new Color(vis, 1f, 0f, 0f);
                });

                Texture2D hitInput = MakeTex((x, y) => new Color(x < 24 ? 0.85f : 0.90f, 0, 0, 0));
                RenderTexture distanceRT = MakeRT(GraphicsFormat.R8_UNorm);
                RenderTexture visibilityHistoryRT = MakeRT(GraphicsFormat.R8G8_UNorm);
                RenderTexture pingRT = MakeRT(GraphicsFormat.R8G8_UNorm);
                RenderTexture pongRT = MakeRT(GraphicsFormat.R8G8_UNorm);

                shader.SetVector("Resolution", new Vector4(width, height, 1f / width, 1f / height));
                foreach (string s in new[] { "SRV_DepthTexture", "SRV_NormalTexture", "SRV_OcclusionTexture", "SRV_HitDistance" })
                    shader.SetVector(s + "_InfinityView", new Vector4(width, height, width, height));
                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    view_DepthParameters = new Vector4(near, far, 0f, 0f)
                });
                shader.SetFloat("Sharpness", 0.5f);
                shader.SetFloat("Radius", 7.1f);
                shader.SetInt("FrameIndex", 0);

                // Pass 0 (step = 1) writes stabilized R8G8_UNorm history.
                shader.SetTexture(historyKernel, "SRV_DepthTexture", depth);
                shader.SetTexture(historyKernel, "SRV_NormalTexture", normal);
                shader.SetTexture(historyKernel, "SRV_OcclusionTexture", visibilityInput);
                shader.SetTexture(historyKernel, "SRV_HitDistance", hitInput);
                shader.SetTexture(historyKernel, "UAV_HitDistance", distanceRT);
                shader.SetTexture(historyKernel, "UAV_OcclusionHistoryTexture", visibilityHistoryRT);
                shader.Dispatch(historyKernel, 3, 2, 1);

                // Passes 1..3 (step = 2, 4, 8) read center hitDist from the R8 distance history.
                (int step, Texture src, RenderTexture dst)[] passes =
                {
                    (2, visibilityHistoryRT, pingRT),
                    (4, pingRT, pongRT),
                    (8, pongRT, pingRT)
                };
                foreach (var p in passes)
                {
                    shader.SetInt("AO_SpatialStep", p.step);
                    shader.SetTexture(passKernel, "SRV_DepthTexture", depth);
                    shader.SetTexture(passKernel, "SRV_NormalTexture", normal);
                    shader.SetTexture(passKernel, "SRV_OcclusionTexture", p.src);
                    shader.SetTexture(passKernel, "SRV_HitDistance", distanceRT);
                    shader.SetTexture(passKernel, "UAV_SpatialTexture", p.dst);
                    shader.Dispatch(passKernel, 3, 2, 1);
                }

                AsyncGPUReadbackRequest histReadback = AsyncGPUReadback.Request(distanceRT);
                histReadback.WaitForCompletion();
                Assert.IsFalse(histReadback.hasError);
                NativeArray<byte> histBytes = histReadback.GetData<byte>();
                float pass0Hit = histBytes[12 * width + 12] / 255.0f;
                Assert.GreaterOrEqual(pass0Hit, 0.80f, "Pass-0 history HitDistance must not suffer downward min-erosion.");

                AsyncGPUReadbackRequest finalReadback = AsyncGPUReadback.Request(pingRT, 0, TextureFormat.R8);
                finalReadback.WaitForCompletion();
                Assert.IsFalse(finalReadback.hasError);
                NativeArray<byte> finalBytes = finalReadback.GetData<byte>();

                double sum = 0, sumSq = 0;
                int count = 0;
                for (int x = 6; x <= 18; ++x)
                {
                    float v = finalBytes[12 * width + x] / 255.0f;
                    sum += v;
                    sumSq += v * v;
                    count++;
                }
                double mean = sum / count;
                float masonryStd = (float)Math.Sqrt(Math.Max(0.0, sumSq / count - mean * mean));
                float silhouetteLeak = 1.0f - (finalBytes[12 * width + 25] / 255.0f);
                float cornerLeak = 1.0f - (finalBytes[12 * width + 34] / 255.0f);

                Assert.Less(masonryStd, 0.08f, "4-pass Atrous with HitDistance must smooth masonry normal bumps along continuous slopes.");
                Assert.Less(silhouetteLeak, 0.02f, "4-pass Atrous must stop bleeding across depth silhouettes.");
                Assert.Less(cornerLeak, 0.02f, "4-pass Atrous must keep 90-degree geometric corners crisp even at large HitDistance.");
            }
            finally
            {
                foreach (Object item in owned)
                {
                    if (item is RenderTexture rt) rt.Release();
                    Object.DestroyImmediate(item);
                }
            }
        }
    }
}
