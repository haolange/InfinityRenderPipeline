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
                shader.SetInt("NumRay", 2);
                shader.SetInt("NumStep", 2);
                shader.SetFloat("TemporalScale", 1.25f);
                shader.SetFloat("TemporalWeight", .93f);
                shader.SetFloat("Power", 2.5f);
                shader.SetFloat("Intensity", .6f);
                shader.Dispatch(kernel, (width + 15) / 16, (height + 15) / 16, 1);
                Color[] packed = Read(history);

                float expected = mode == 5 || mode == 6 ? 1f : .2f;
                for (int y = 0; y < physicalHeight; ++y)
                {
                    for (int x = 0; x < physicalWidth; ++x)
                    {
                        int index = y * physicalWidth + x;
                        bool active = x < width && y < height;
                        Assert.That(packed[index].r, Is.EqualTo(active ? expected : -77).Within(2e-4), $"visibility {mode} {x},{y}");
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

        [TestCase(true)]
        [TestCase(false)]
        public void BentNormalHistory_ReprojectsOctahedralDirectionIntoR8G8UNorm(bool historyValid)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute/readback required.");
            }
            if (!SystemInfo.IsFormatSupported(GraphicsFormat.R8G8_UNorm, GraphicsFormatUsage.LoadStore | GraphicsFormatUsage.Sample))
            {
                Assert.Ignore("R8G8_UNorm LoadStore/Sample required.");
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
            var bentHistory = new RenderTexture(width, height, 0, GraphicsFormat.R8G8_UNorm) { enableRandomWrite = true, filterMode = FilterMode.Point };
            owned.Add(history);
            owned.Add(bentHistory);
            try
            {
                Assert.IsTrue(history.Create());
                Assert.IsTrue(bentHistory.Create());
                shader.EnableKeyword("AO_BENT_NORMAL");
                Input("SRV_DepthTexture", width, height, new Color(.4f, 0, 0, 0));
                Input("SRV_NormalTexture", width, height, new Color(.5f, .5f, 1, 0));
                Input("SRV_OcclusionTexture", width, height, new Color(.5f, 0, 0, 0));
                Input("SRV_HistoryTexture", width, height, new Color(.5f, 0, 0, 0));
                // (0, 0, 1) -> (0.5, 0.5), (1, 0, 0) -> (1.0, 0.5)
                Input("SRV_BentNormalTexture", width, height, new Color(.5f, .5f, 0, 0));
                Input("SRV_HistoryBentNormalTexture", width, height, new Color(1f, .5f, 0, 0));
                Input("SRV_MotionTexture", width * 2, height * 2, Color.clear);
                shader.SetTexture(kernel, "UAV_OcclusionHistoryTexture", history);
                shader.SetTexture(kernel, "UAV_BentNormalHistoryTexture", bentHistory);
                shader.SetVector("Resolution", new Vector4(width, height, 1f / width, 1f / height));
                shader.SetVector("UpsampleSize", new Vector4(width * 2, height * 2, 1f / (width * 2), 1f / (height * 2)));
                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    matrix_InvViewFlipYJitterProj = Matrix4x4.identity,
                    matrix_ViewFlipYProj = Matrix4x4.identity,
                    matrix_LastViewFlipYProj = Matrix4x4.identity,
                    matrix_LastViewFlipYJitterProj = Matrix4x4.identity,
                    view_DepthParameters = new Vector4(.1f, 100, 1, 0)
                });
                shader.SetInt("GTAOHistoryValid", historyValid ? 1 : 0);
                shader.SetFloat("TemporalWeight", .9f);
                shader.Dispatch(kernel, 1, 1, 1);

                AsyncGPUReadbackRequest readback = AsyncGPUReadback.Request(bentHistory);
                readback.WaitForCompletion();
                Assert.IsFalse(readback.hasError);
                NativeArray<byte> bytes = readback.GetData<byte>();
                Assert.AreEqual(width * height * 2, bytes.Length);
                Vector3 expectedDir = historyValid ? new Vector3(0.9f, 0f, 0.1f).normalized : new Vector3(0f, 0f, 1f);
                for (int i = 0; i < width * height; ++i)
                {
                    Vector3 decoded = DecodeOctahedral(bytes[i * 2] / 255f, bytes[i * 2 + 1] / 255f);
                    Assert.Greater(Vector3.Dot(decoded, expectedDir), 0.99f, $"pixel {i}");
                }
            }
            finally
            {
                shader.DisableKeyword("AO_BENT_NORMAL");
                foreach (Object item in owned)
                {
                    if (item is RenderTexture texture) texture.Release();
                    Object.DestroyImmediate(item);
                }
            }
        }

        [Test]
        public void BentNormalUpsample_WritesFullResolutionOctahedralR8G8UNorm()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute/readback required.");
            }
            if (!SystemInfo.IsFormatSupported(GraphicsFormat.R8G8_UNorm, GraphicsFormatUsage.LoadStore | GraphicsFormatUsage.Sample))
            {
                Assert.Ignore("R8G8_UNorm LoadStore/Sample required.");
            }
            var owned = new List<Object>();
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_GroundTruthOcclusion.compute"));
            owned.Add(shader);
            int kernel = shader.FindKernel("OcclusionUpsample");
            void Input(string name, int w, int h, Color color)
            {
                var texture = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
                owned.Add(texture);
                var pixels = new Color[w * h];
                Array.Fill(pixels, color);
                texture.SetPixels(pixels);
                texture.Apply();
                shader.SetTexture(kernel, name, texture);
            }
            var output = new RenderTexture(17, 19, 0, GraphicsFormat.R32_SFloat) { enableRandomWrite = true };
            var bentOutput = new RenderTexture(17, 19, 0, GraphicsFormat.R8G8_UNorm) { enableRandomWrite = true, filterMode = FilterMode.Point };
            owned.Add(output);
            owned.Add(bentOutput);
            try
            {
                Assert.IsTrue(output.Create());
                Assert.IsTrue(bentOutput.Create());
                shader.EnableKeyword("AO_BENT_NORMAL");
                Input("SRV_DepthTexture", 17, 19, new Color(.4f, 0, 0, 0));
                Input("SRV_NormalTexture", 17, 19, new Color(.5f, .5f, 1, 0));
                Input("SRV_HalfResDepthTexture", 8, 9, new Color(.4f, 0, 0, 0));
                Input("SRV_HalfResNormalTexture", 8, 9, new Color(.5f, .5f, 1, 0));
                Input("SRV_OcclusionTexture", 8, 9, new Color(.5f, 0, 0, 0));
                // (1, 0, 0) -> (1.0, 0.5)
                Input("SRV_BentNormalTexture", 8, 9, new Color(1f, .5f, 0, 0));
                shader.SetVector("Resolution", new Vector4(8, 9, 1f / 8, 1f / 9));
                shader.SetVector("UpsampleSize", new Vector4(17, 19, 1f / 17, 1f / 19));
                using var view = new UniformBinding<ViewUniform>(new ViewUniform { view_DepthParameters = new Vector4(.1f, 100, 1, 0) });
                shader.SetFloat("Power", 1f);
                shader.SetFloat("Intensity", 1f);
                shader.SetTexture(kernel, "UAV_UpsampleTexture", output);
                shader.SetTexture(kernel, "UAV_UpsampleBentNormalTexture", bentOutput);
                shader.Dispatch(kernel, 2, 2, 1);

                AsyncGPUReadbackRequest readback = AsyncGPUReadback.Request(bentOutput);
                readback.WaitForCompletion();
                Assert.IsFalse(readback.hasError);
                NativeArray<byte> bytes = readback.GetData<byte>();
                Assert.AreEqual(17 * 19 * 2, bytes.Length);
                for (int i = 0; i < 17 * 19; ++i)
                {
                    Vector3 decoded = DecodeOctahedral(bytes[i * 2] / 255f, bytes[i * 2 + 1] / 255f);
                    Assert.Greater(Vector3.Dot(decoded, Vector3.right), 0.99f, $"pixel {i}");
                }
            }
            finally
            {
                shader.DisableKeyword("AO_BENT_NORMAL");
                foreach (Object item in owned)
                {
                    if (item is RenderTexture texture) texture.Release();
                    Object.DestroyImmediate(item);
                }
            }
        }

        static Vector3 DecodeOctahedral(float u, float v)
        {
            float x = u * 2f - 1f;
            float y = v * 2f - 1f;
            float z = 1f - Mathf.Abs(x) - Mathf.Abs(y);
            if (z < 0f)
            {
                float oldX = x;
                x = (1f - Mathf.Abs(y)) * (oldX >= 0f ? 1f : -1f);
                y = (1f - Mathf.Abs(oldX)) * (y >= 0f ? 1f : -1f);
            }
            return new Vector3(x, y, z).normalized;
        }
    }
}
