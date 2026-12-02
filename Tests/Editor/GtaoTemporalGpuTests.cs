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
                RenderTexture history = Output("UAV_OcclusionHistoryTexture", GraphicsFormat.R32_SFloat);
                shader.SetVector("Resolution", new Vector4(width, height, 1f / width, 1f / height));
                shader.SetVector("UpsampleSize", new Vector4(width * 2, height * 2, 1f / (width * 2), 1f / (height * 2)));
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
            void Input(string name,int width,int height,Color color)
            {
                var texture=new Texture2D(width,height,TextureFormat.RGBAFloat,false,true);owned.Add(texture);
                var pixels=new Color[width*height];Array.Fill(pixels,color);texture.SetPixels(pixels);texture.Apply();shader.SetTexture(kernel,name,texture);
            }
            var output=new RenderTexture(17,19,0,GraphicsFormat.R32_SFloat){enableRandomWrite=true};owned.Add(output);
            try
            {
                Assert.IsTrue(output.Create());
                Input("SRV_DepthTexture",17,19,new Color(.4f,0,0,0));
                Input("SRV_NormalTexture",17,19,new Color(.5f,.5f,1,0));
                Input("SRV_HalfResDepthTexture",8,9,new Color(.4f,0,0,0));
                Input("SRV_HalfResNormalTexture",8,9,new Color(.5f,.5f,1,0));
                Input("SRV_OcclusionTexture",8,9,new Color(.5f,0,0,0));
                shader.SetVector("Resolution",new Vector4(8,9,1f/8,1f/9));
                shader.SetVector("UpsampleSize",new Vector4(17,19,1f/17,1f/19));
                using var view=new UniformBinding<ViewUniform>(new ViewUniform{view_DepthParameters=new Vector4(.1f,100,1,0)});
                shader.SetFloat("Power",power);shader.SetFloat("Intensity",intensity);
                shader.SetTexture(kernel,"UAV_UpsampleTexture",output);shader.Dispatch(kernel,2,2,1);
                var readback=AsyncGPUReadback.Request(output);readback.WaitForCompletion();Assert.IsFalse(readback.hasError);
                foreach(float value in readback.GetData<float>())Assert.That(value,Is.EqualTo(expected).Within(2e-6));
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
                var rt = new RenderTexture(width, height, 0, GraphicsFormat.R8_UNorm)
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
                shader.SetVector("UpsampleSize", new Vector4(width * 2, height * 2, 1f / (width * 2), 1f / (height * 2)));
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
                            zeroMean += bytes[y * width + x] / 255.0;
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
                var rt = new RenderTexture(width, height, 0, GraphicsFormat.R8_UNorm)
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
                shader.SetVector("UpsampleSize", new Vector4(width * 2, height * 2, 1f / (width * 2), 1f / (height * 2)));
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
                        double v = bytes[y * width + x] / 255.0;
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
            void Input(string name, int w, int h, Color[] pixels)
            {
                var texture = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                owned.Add(texture);
                texture.SetPixels(pixels);
                texture.Apply();
                shader.SetTexture(kernel, name, texture);
            }
            var output = new RenderTexture(8, 8, 0, GraphicsFormat.R32_SFloat) { enableRandomWrite = true };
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
                shader.SetVector("UpsampleSize", new Vector4(8, 8, 0.125f, 0.125f));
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
                Assert.That(result[2 * 8 + 2], Is.EqualTo(0.25f).Within(1e-4f));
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

            var history = new RenderTexture(width, height, 0, GraphicsFormat.R32_SFloat) { enableRandomWrite = true };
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
                shader.SetVector("UpsampleSize", new Vector4(width * 2, height * 2, 1f / (width * 2), 1f / (height * 2)));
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
    }
}
