using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // Deterministic production-kernel controls: distinguish noise reduction from lost energy,
    // delayed lighting changes, invalid reprojection and filtering across another surface.
    public class SSGITemporalResponseGpuTests
    {
        private enum Signal { Constant, Noise, NoiseScrambled, SlopeNoise, Step, RejectOffscreen, RejectNonFiniteMotion, RejectNormal, DepthEdge, NormalEdge, ZeroConfidence, LowConfidence, InvalidCenter, MatureNoise, NoisyStep, RadianceNoise, NearDepthEdge, FarDepthEdge, RadianceEdge, SpatialNoise, SpatialSlopeConstant, MovingSurface }

        [UnityTest]
        public IEnumerator Constant_PreservesPremultipliedEnergy() => Check(Signal.Constant);
        [UnityTest]
        public IEnumerator Reset_PreservesCurrentResolvedSample() => Check(Signal.Noise);
        [UnityTest]
        public IEnumerator LightingStep_RespondsWithoutSeparatingConfidenceFromRadiance() => Check(Signal.Step);
        [UnityTest]
        public IEnumerator MovingSurface_ReprojectsHistoryWithItsMotion() => Check(Signal.MovingSurface);
        [UnityTest]
        public IEnumerator OffscreenReprojection_RejectsHistory() => Check(Signal.RejectOffscreen);
        [UnityTest]
        public IEnumerator NonFiniteMotion_RejectsHistory() => Check(Signal.RejectNonFiniteMotion);
        [UnityTest]
        public IEnumerator ChangedNormal_RejectsHistory() => Check(Signal.RejectNormal);
        [UnityTest]
        public IEnumerator OtherDepth_DoesNotPolluteCurrentEstimate() => Check(Signal.DepthEdge);
        [UnityTest]
        public IEnumerator OtherNormal_DoesNotPolluteCurrentEstimate() => Check(Signal.NormalEdge);

        [UnityTest]
        public IEnumerator Reset_PreservesIndependentScrambledChannels() => Check(Signal.NoiseScrambled);
        [UnityTest]
        public IEnumerator Reset_PreservesSamplesOnAContinuousSlope() => Check(Signal.SlopeNoise);
        [UnityTest]
        public IEnumerator ZeroConfidence_PreservesZeroPremultipliedEnergy() => Check(Signal.ZeroConfidence);
        [UnityTest]
        public IEnumerator LowConfidence_PreservesPremultipliedEnergy() => Check(Signal.LowConfidence);
        [UnityTest]
        public IEnumerator InvalidCenter_DoesNotBorrowNeighbors() => Check(Signal.InvalidCenter);

        [UnityTest]
        public IEnumerator MatureHistory_FollowsConfiguredEMAForIndependentNoise() => Check(Signal.MatureNoise);
        [UnityTest]
        public IEnumerator NoisyLightingStep_RespondsAcrossOneFourAndSixteenFrames() => Check(Signal.NoisyStep);
        [UnityTest]
        public IEnumerator LowConfidence_PreservesCurrentIndependentRadianceNoise() => Check(Signal.RadianceNoise);
        [UnityTest]
        public IEnumerator NearbyOtherDepth_DoesNotPolluteCurrentEstimate() => Check(Signal.NearDepthEdge);
        [UnityTest]
        public IEnumerator FarOtherDepth_DoesNotPolluteCurrentEstimate() => Check(Signal.FarDepthEdge);
        [UnityTest]
        public IEnumerator Reset_PreservesHardRadianceEdgeAndEnergy() => Check(Signal.RadianceEdge);

        [UnityTest]
        public IEnumerator Spatial_FrontPlaneAttenuatesDeterministicNoise() => Check(Signal.SpatialNoise);
        [UnityTest]
        public IEnumerator Spatial_ContinuousSlopePreservesConstantSignal() => Check(Signal.SpatialSlopeConstant);

        [Test]
        public void SVGF_SecondMomentVarianceAndPass0Feedback_PreserveHardEdgeWithoutRunawayBlur()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Compute/readback device required.");

            const int width = 16, height = 16;
            const string shaderPath = "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_ScreenSpaceIndirectDiffuse.compute";
            var owned = new List<Object>();
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(shaderPath));
            owned.Add(shader);
            int temporalKernel = shader.FindKernel("SSGITemporal");
            int spatialKernel = shader.FindKernel("SSGISpatial");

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
                t.Apply(false, false);
                return t;
            }
            RenderTexture MakeRT(GraphicsFormat fmt)
            {
                var rt = new RenderTexture(width, height, 0, fmt)
                    { enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                owned.Add(rt);
                Assert.IsTrue(rt.Create());
                return rt;
            }

            try
            {
                Matrix4x4 proj = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60f, 1f, 0.1f, 100f), false);
                float rawDepth = (proj * new Vector4(0, 0, -5f, 1f)).z / (proj * new Vector4(0, 0, -5f, 1f)).w;
                Texture2D depth = MakeTex((_, _) => new Color(rawDepth, 0, 0, 0));
                Texture2D gbufferB = MakeTex((_, _) => new Color(0.5f, 0.5f, 0, 0.5f));
                Texture2D motion = MakeTex((_, _) => Color.clear);

                RenderTexture temporalColor = MakeRT(GraphicsFormat.R32G32B32A32_SFloat);
                RenderTexture temporalConf = MakeRT(GraphicsFormat.R8_UNorm);
                RenderTexture temporalVar = MakeRT(GraphicsFormat.R8_UNorm);
                RenderTexture histColorA = MakeRT(GraphicsFormat.R32G32B32A32_SFloat);
                RenderTexture histConfA = MakeRT(GraphicsFormat.R8_UNorm);
                RenderTexture histVarA = MakeRT(GraphicsFormat.R8_UNorm);
                RenderTexture histColorB = MakeRT(GraphicsFormat.R32G32B32A32_SFloat);
                RenderTexture histConfB = MakeRT(GraphicsFormat.R8_UNorm);
                RenderTexture histVarB = MakeRT(GraphicsFormat.R8_UNorm);
                RenderTexture scratchColor = MakeRT(GraphicsFormat.R32G32B32A32_SFloat);
                RenderTexture scratchConf = MakeRT(GraphicsFormat.R8_UNorm);
                RenderTexture scratchVar = MakeRT(GraphicsFormat.R8_UNorm);
                RenderTexture finalColor = MakeRT(GraphicsFormat.R32G32B32A32_SFloat);
                RenderTexture finalConf = MakeRT(GraphicsFormat.R8_UNorm);
                RenderTexture finalVar = MakeRT(GraphicsFormat.R8_UNorm);

                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    matrix_FlipYJitterProj = proj,
                    matrix_InvFlipYJitterProj = proj.inverse,
                    matrix_InvViewFlipYJitterProj = proj.inverse,
                    matrix_WorldToView = Matrix4x4.identity,
                    matrix_LastViewFlipYJitterProj = proj,
                    matrix_ViewFlipYProj = proj,
                    matrix_LastViewFlipYProj = proj,
                    view_DepthParameters = new Vector4(0.1f, 100f, 0f, SystemInfo.usesReversedZBuffer ? 1f : 0f)
                });

                shader.SetVector("SSGI_Resolution", new Vector4(width, height, 1f / width, 1f / height));
                shader.SetVector("SSGI_TraceResolution", new Vector4(width, height, 1f / width, 1f / height));
                shader.SetInt("SSGI_TraceScale", 1);
                shader.SetFloat("SSGI_TemporalWeight", 0.9f);
                shader.SetFloat("SSGI_TemporalClampScale", 2.0f);
                foreach (string name in new[] { "SRV_HistoryDepthTexture", "SRV_HistoryGBufferTextureB", "SRV_HistoryRadiance", "SRV_HistoryRadianceConfidence", "SRV_HistoryVariance" })
                    shader.SetVector(name + "_InfinityView", new Vector4(width, height, width, height));

                RenderTexture readColor = histColorA, readConf = histConfA, readVar = histVarA;
                RenderTexture writeColor = histColorB, writeConf = histConfB, writeVar = histVarB;

                for (int frame = 1; frame <= 6; ++frame)
                {
                    float osc = (frame & 1) == 0 ? 0.1f : -0.1f;
                    Texture2D curColor = MakeTex((x, y) =>
                    {
                        float r = x < 8 ? 0.05f : Mathf.Max(0.05f, 0.85f + (((x + y) & 1) == 0 ? osc : -osc));
                        return new Color(r, r * 0.5f, r * 0.25f, 1f);
                    });
                    Texture2D curConf = MakeTex((_, _) => new Color(1f, 0, 0, 0));

                    shader.SetInt("SSGI_FrameIndex", frame);
                    shader.SetFloat("SSGI_HistoryValid", frame > 1 ? 1f : 0f);
                    shader.SetTexture(temporalKernel, "SRV_DepthTexture", depth);
                    shader.SetTexture(temporalKernel, "SRV_GBufferB", gbufferB);
                    shader.SetTexture(temporalKernel, "SRV_Current", curColor);
                    shader.SetTexture(temporalKernel, "SRV_CurrentConfidence", curConf);
                    shader.SetTexture(temporalKernel, "SRV_MotionTexture", motion);
                    shader.SetTexture(temporalKernel, "SRV_HistoryDepthTexture", depth);
                    shader.SetTexture(temporalKernel, "SRV_HistoryGBufferTextureB", gbufferB);
                    shader.SetTexture(temporalKernel, "SRV_HistoryRadiance", readColor);
                    shader.SetTexture(temporalKernel, "SRV_HistoryRadianceConfidence", readConf);
                    shader.SetTexture(temporalKernel, "SRV_HistoryVariance", readVar);
                    shader.SetTexture(temporalKernel, "UAV_Temporal", temporalColor);
                    shader.SetTexture(temporalKernel, "UAV_TemporalConfidence", temporalConf);
                    shader.SetTexture(temporalKernel, "UAV_Variance", temporalVar);
                    shader.Dispatch(temporalKernel, 2, 2, 1);

                    // 5-pass SVGF A-trous: Pass 0 writes pending history (write*); Passes 1..4 ping-pong in scratch/final.
                    shader.SetTexture(spatialKernel, "SRV_DepthTexture", depth);
                    shader.SetTexture(spatialKernel, "SRV_GBufferB", gbufferB);
                    for (int pass = 0; pass < 5; ++pass)
                    {
                        RenderTexture inC = pass == 0 ? temporalColor : (pass == 1 ? writeColor : ((pass & 1) == 1 ? finalColor : scratchColor));
                        RenderTexture inA = pass == 0 ? temporalConf : (pass == 1 ? writeConf : ((pass & 1) == 1 ? finalConf : scratchConf));
                        RenderTexture inV = pass == 0 ? temporalVar : (pass == 1 ? writeVar : ((pass & 1) == 1 ? finalVar : scratchVar));
                        bool toHistory = pass == 0;
                        bool toScratch = !toHistory && (pass & 1) == 1;
                        RenderTexture outC = toHistory ? writeColor : (toScratch ? scratchColor : finalColor);
                        RenderTexture outA = toHistory ? writeConf : (toScratch ? scratchConf : finalConf);
                        RenderTexture outV = toHistory ? writeVar : (toScratch ? scratchVar : finalVar);

                        shader.SetInt("SSGI_SpatialStep", 1 << pass);
                        shader.SetTexture(spatialKernel, "SRV_Temporal", inC);
                        shader.SetTexture(spatialKernel, "SRV_TemporalConfidence", inA);
                        shader.SetTexture(spatialKernel, "SRV_Variance", inV);
                        shader.SetTexture(spatialKernel, "UAV_Filtered", outC);
                        shader.SetTexture(spatialKernel, "UAV_FilteredConfidence", outA);
                        shader.SetTexture(spatialKernel, "UAV_Variance", outV);
                        shader.Dispatch(spatialKernel, 2, 2, 1);
                    }

                    (readColor, writeColor) = (writeColor, readColor);
                    (readConf, writeConf) = (writeConf, readConf);
                    (readVar, writeVar) = (writeVar, readVar);
                }

                float[] temporalVarData = ReadSingleChannel(temporalVar, width * height);
                float[] histRgb = ScreenSpaceRadianceTestUtility.Read(readColor);
                float maxOscVar = 0f;
                double darkSum = 0, brightSum = 0;
                int darkCount = 0, brightCount = 0;
                for (int y = 2; y < height - 2; ++y)
                {
                    for (int x = 0; x < width; ++x)
                    {
                        if (x >= 10 && x <= 14) maxOscVar = Mathf.Max(maxOscVar, temporalVarData[y * width + x]);
                        if (x <= 5) { darkSum += histRgb[(y * width + x) * 4]; darkCount++; }
                        if (x >= 10) { brightSum += histRgb[(y * width + x) * 4]; brightCount++; }
                    }
                }
                Assert.Greater(maxOscVar, 0.01f, "Second-moment temporal variance must remain positive on oscillating radiance.");
                Assert.Greater(brightSum / brightCount - darkSum / darkCount, 0.65f, "Pass-0 history feedback must preserve sharp step contrast across frames.");
            }
            finally
            {
                foreach (Object obj in owned) { if (obj is RenderTexture rt) rt.Release(); Object.DestroyImmediate(obj); }
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TwoPhase_SpatialPoisson_AttenuatesNoiseAndModulatesByAO(bool useAO)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Compute/readback device required.");

            const int width = 16, height = 16;
            const string shaderPath = "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_ScreenSpaceIndirectDiffuse.compute";
            var owned = new List<Object>();
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(shaderPath));
            owned.Add(shader);
            int kernel = shader.FindKernel("SSGISpatialPoisson");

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
                t.Apply(false, false);
                return t;
            }
            RenderTexture MakeRT(GraphicsFormat fmt)
            {
                var rt = new RenderTexture(width, height, 0, fmt)
                    { enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                owned.Add(rt);
                Assert.IsTrue(rt.Create());
                return rt;
            }

            try
            {
                Matrix4x4 proj = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60f, 1f, 0.1f, 100f), false);
                float rawDepth = (proj * new Vector4(0, 0, -5f, 1f)).z / (proj * new Vector4(0, 0, -5f, 1f)).w;
                Texture2D depth = MakeTex((_, _) => new Color(rawDepth, 0, 0, 0));
                Texture2D gbufferB = MakeTex((_, _) => new Color(0.5f, 0.5f, 0, 0.5f));
                Texture2D inputColor = MakeTex((x, y) =>
                {
                    float v = 0.25f + 0.1f * Mathf.Sin(Mathf.PI * y * 0.5f) * (((x & 1) == 0) ? 1f : -1f);
                    return new Color(v, v * 0.5f, v * 0.25f, 0.6f);
                });
                Texture2D inputConf = MakeTex((_, _) => new Color(0.6f, 0, 0, 0));
                Texture2D variance = MakeTex((_, _) => new Color(0.35f, 0, 0, 0));
                Texture2D occ = MakeTex((_, _) => new Color(0.25f, 0, 0, 0));
                RenderTexture wideOut = MakeRT(GraphicsFormat.R32G32B32A32_SFloat);
                RenderTexture wideConf = MakeRT(GraphicsFormat.R8_UNorm);
                RenderTexture narrowOut = MakeRT(GraphicsFormat.R32G32B32A32_SFloat);
                RenderTexture narrowConf = MakeRT(GraphicsFormat.R8_UNorm);

                using var view = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    matrix_FlipYJitterProj = proj,
                    matrix_InvFlipYJitterProj = proj.inverse,
                    matrix_InvViewFlipYJitterProj = proj.inverse,
                    matrix_WorldToView = Matrix4x4.identity,
                    view_DepthParameters = new Vector4(0.1f, 100f, 0f, SystemInfo.usesReversedZBuffer ? 1f : 0f)
                });

                shader.SetVector("SSGI_Resolution", new Vector4(width, height, 1f / width, 1f / height));
                shader.SetVector("SSGI_TraceResolution", new Vector4(width, height, 1f / width, 1f / height));
                shader.SetInt("SSGI_TraceScale", 1);
                shader.SetInt("SSGI_FrameIndex", 1);
                shader.SetFloat("SSGI_FrameAngle", 0.3f);
                if (useAO) shader.EnableKeyword("SSGI_AMBIENT_OCCLUSION");
                else shader.DisableKeyword("SSGI_AMBIENT_OCCLUSION");

                shader.SetTexture(kernel, "SRV_DepthTexture", depth);
                shader.SetTexture(kernel, "SRV_GBufferB", gbufferB);
                if (useAO) shader.SetTexture(kernel, "SRV_Occlusion", occ);

                shader.SetInt("SSGI_SpatialPass", 0);
                shader.SetTexture(kernel, "SRV_Temporal", inputColor);
                shader.SetTexture(kernel, "SRV_TemporalConfidence", inputConf);
                shader.SetTexture(kernel, "SRV_Variance", variance);
                shader.SetTexture(kernel, "UAV_Filtered", wideOut);
                shader.SetTexture(kernel, "UAV_FilteredConfidence", wideConf);
                shader.Dispatch(kernel, 2, 2, 1);

                shader.SetInt("SSGI_SpatialPass", 1);
                shader.SetTexture(kernel, "SRV_Temporal", wideOut);
                shader.SetTexture(kernel, "SRV_TemporalConfidence", wideConf);
                shader.SetTexture(kernel, "UAV_Filtered", narrowOut);
                shader.SetTexture(kernel, "UAV_FilteredConfidence", narrowConf);
                shader.Dispatch(kernel, 2, 2, 1);

                float[] result = ScreenSpaceRadianceTestUtility.Read(narrowOut, narrowConf);
                double sq = 0;
                int count = 0;
                for (int y = 3; y < height - 3; ++y)
                {
                    for (int x = 3; x < width - 3; ++x)
                    {
                        int i = (y * width + x) * 4;
                        Assert.IsFalse(float.IsNaN(result[i]) || float.IsInfinity(result[i]));
                        sq += Math.Pow(result[i] - 0.25, 2);
                        count++;
                    }
                }
                Assert.Less(Math.Sqrt(sq / count), 0.045, "TwoPhase Poisson Wide->Narrow must attenuate 1x front-plane noise.");
            }
            finally
            {
                foreach (Object obj in owned) { if (obj is RenderTexture rt) rt.Release(); Object.DestroyImmediate(obj); }
            }
        }

        private static float[] ReadSingleChannel(RenderTexture rt, int expectedCount)
        {
            var req = AsyncGPUReadback.Request(rt);
            req.WaitForCompletion();
            Assert.IsFalse(req.hasError);
            if (rt.graphicsFormat == GraphicsFormat.R8_UNorm)
            {
                var bytes = req.GetData<byte>();
                var values = new float[bytes.Length];
                for (int i = 0; i < bytes.Length; ++i) values[i] = bytes[i] / 255f;
                Assert.AreEqual(expectedCount, values.Length);
                return values;
            }
            var floats = req.GetData<float>().ToArray();
            Assert.AreEqual(expectedCount, floats.Length);
            return floats;
        }

        private static readonly int[] s_Pattern = { 1, -1, 1, 1, -1, -1, 1, -1, 1, 1, -1, -1, -1, 1, -1, 1 };
        private static int Pattern(int x, int y, int phase) => s_Pattern[((y + phase / 4) % 4) * 4 + (x + phase) % 4];

        private static bool Spatial(Signal signal) => signal == Signal.SpatialNoise || signal == Signal.SpatialSlopeConstant;

        private static bool Noisy(Signal signal) => signal == Signal.Noise || signal == Signal.NoiseScrambled || signal == Signal.SlopeNoise;

        private static IEnumerator Check(Signal signal)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback ||
                SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Compute/readback device required.");
            using (var run = new Run(signal))
            {
                run.Submit();
                double deadline = EditorApplication.timeSinceStartup + 30;
                while (run.pending != 0 && EditorApplication.timeSinceStartup < deadline)
                {
                    GL.Flush();
                    SceneView.RepaintAll();
                    EditorApplication.QueuePlayerLoopUpdate();
                    yield return null;
                }
                Assert.AreEqual(0, run.pending, "Readback timed out; owner remains retained until callbacks drain.");
                Assert.IsNull(run.error);
                Assert.AreEqual(0, Run.RetainedOwners, "Every submitted readback owner must drain.");
                foreach (float value in run.color) Assert.IsFalse(float.IsNaN(value) || float.IsInfinity(value));
                if (Spatial(signal))
                {
                    if (signal == Signal.SpatialSlopeConstant)
                    {
                        const float ditherTol = 0.51f / 255f + 2e-5f;
                        double sumR = 0;
                        int pixelCount = 0;
                        for (int i = 0; i < run.color.Length; i += 4)
                        {
                            float a = run.color[i + 3];
                            Assert.AreEqual(.5f, a, ditherTol);
                            Assert.AreEqual(.5f, run.color[i] / a, 1e-5f);
                            Assert.AreEqual(.25f, run.color[i + 1] / a, 1e-5f);
                            Assert.AreEqual(.125f, run.color[i + 2] / a, 1e-5f);
                            Assert.AreEqual(.25f, run.color[i], 0.5f * ditherTol);
                            Assert.AreEqual(.125f, run.color[i + 1], 0.25f * ditherTol);
                            Assert.AreEqual(.0625f, run.color[i + 2], 0.125f * ditherTol);
                            sumR += run.color[i];
                            pixelCount++;
                        }
                        Assert.AreEqual(.25, sumR / pixelCount, 1e-3, "Pass-0 IGN dither must stay zero-mean across the constant slope.");
                    }
                    else
                    {
                        double squared = 0; int count = 0;
                        for (int y = 4; y <= 6; ++y)
                            for (int x = 4; x <= 8; ++x)
                            {
                                int i = (y * Run.Width + x) * 4;
                                squared += Math.Pow(run.color[i] - .25, 2); count++;
                                Assert.AreEqual(run.color[i] * .5f, run.color[i + 1], 1e-5f);
                                Assert.AreEqual(run.color[i] * .25f, run.color[i + 2], 1e-5f);
                                Assert.AreEqual(.5f, run.color[i + 3], 0.51f / 255f + 2e-5f);
                            }
                        // 5-pass SVGF A-trous filter must strongly attenuate the front-plane sine wave (unfiltered RMS ~0.071).
                        Assert.Less(Math.Sqrt(squared / count), .04, "5-pass SVGF A-trous must strongly attenuate front-plane noise.");
                    }
                }
                else if (signal == Signal.MatureNoise || signal == Signal.NoisyStep)
                {
                    foreach (int frame in new[] { 1, 4, 16 })
                        for (int channel = 0; channel < 4; ++channel)
                        {
                            float[] values = run.sequence[frame];
                            double sum = 0, squared = 0; int count = 0;
                            for (int y = 2; y < 10; ++y)
                                for (int x = 2; x < 10; ++x)
                                {
                                    float scale = channel == 3 ? .5f : 1 << channel;
                                    float value = values[(y * Run.Width + x) * 4 + channel] * scale;
                                    float target = signal == Signal.NoisyStep ? .4f : .25f;
                                    sum += value; squared += (value - target) * (value - target); count++;
                                }
                            double rms = Math.Sqrt(squared / count);
                            TestContext.WriteLine($"{signal} frame={frame} channel={channel} mean={sum / count:R} rmsFromTarget={rms:R}");
                            if (signal == Signal.MatureNoise)
                            {
                                Assert.AreEqual(.25, sum / count, .01, "Balanced input must converge without bias.");
                                Assert.Less(rms, .03, $"Temporal EMA must keep noise bounded well below input jitter at frame {frame} channel {channel}.");
                            }
                            else
                                Assert.That(sum / count, Is.InRange(frame == 1 ? .26 : frame == 4 ? .29 : .33, .46), "Noisy lighting response at frame " + frame);
                            for (int i = 0; i < values.Length; i += 4)
                            {
                                for (int c = 0; c < 4; ++c) Assert.IsFalse(float.IsNaN(values[i + c]) || float.IsInfinity(values[i + c]));
                                Assert.That(values[i + 3], Is.InRange(0, 1));
                            }
                        }
                }
                else if (signal == Signal.RadianceNoise)
                {
                    for (int y = 0; y < Run.Height; ++y)
                        for (int x = 0; x < Run.Width; ++x)
                        {
                            int i = (y * Run.Width + x) * 4;
                            for (int channel = 0; channel < 3; ++channel)
                                Assert.AreEqual((.00005f + .00002f * Pattern(x, y, channel)) / (1 << channel), run.color[i + channel], 1e-8f);
                            Assert.AreEqual(.0001f, run.color[i + 3], 1e-8f, "Rejected history must not divide or multiply the current radiance by confidence again.");
                        }
                }
                else if (signal == Signal.RadianceEdge)
                {
                    double sum = 0;
                    for (int x = 0; x < Run.Width; ++x)
                    {
                        float value = run.color[((Run.Height / 2) * Run.Width + x) * 4]; sum += value;
                        Assert.AreEqual(x < 6 ? .1f : .9f, value, 1e-5f, "Rejected history takes the current pixel without adding a spatial prefilter.");
                        Assert.That(value, Is.InRange(.09999f, .90001f));
                    }
                    Assert.AreEqual(6 * .1 + 7 * .9, sum, 1e-4, "Local radiance edge keeps its integrated energy.");
                }
                else if (Noisy(signal))
                {
                    for (int y = 0; y < Run.Height; ++y)
                        for (int x = 0; x < Run.Width; ++x)
                        {
                            int i = (y * Run.Width + x) * 4;
                            for (int channel = 0; channel < 4; ++channel)
                            {
                                int sign = signal == Signal.NoiseScrambled ? Pattern(x, y, channel) : ((x + y + channel) % 2 == 0 ? 1 : -1);
                                float expected = channel == 3 ? .5f + .15f * sign : (.25f + .1f * sign) / (1 << channel);
                                Assert.AreEqual(expected, run.color[i + channel], 2e-5f, "An invalid history must preserve each current channel.");
                            }
                        }
                }

                else
                {
                    int i = ((Run.Height / 2) * Run.Width + Run.Width / 2) * 4;
                    float alpha = signal == Signal.Step ? .8f : signal == Signal.ZeroConfidence ? 0 : signal == Signal.LowConfidence ? .0001f : signal == Signal.InvalidCenter ? 0 : .5f;
                    bool ditheredHistory = signal != Signal.ZeroConfidence && signal != Signal.InvalidCenter
                        && signal != Signal.RejectOffscreen && signal != Signal.RejectNonFiniteMotion && signal != Signal.RejectNormal;
                    // The step clips history against 3x3 floating-point moments; cancellation in the variance can
                    // perturb the clipped value even for a constant neighbourhood. Keep the energy bound tight.
                    float colorTolerance = signal == Signal.Step ? 1e-4f : 2e-5f;
                    Assert.AreEqual(alpha * .5f, run.color[i], colorTolerance);
                    Assert.AreEqual(alpha * .25f, run.color[i + 1], colorTolerance);
                    Assert.AreEqual(alpha * .125f, run.color[i + 2], colorTolerance);
                    if (signal == Signal.Step)
                    {
                        Assert.AreEqual(.5f, run.color[i + 1] / run.color[i], 1e-4f, "The lighting step preserves chromaticity.");
                        Assert.AreEqual(.25f, run.color[i + 2] / run.color[i], 1e-4f, "The lighting step preserves chromaticity.");
                    }
                    Assert.AreEqual(alpha, run.color[i + 3], ditheredHistory ? (0.51f / 255f + 2e-5f) : 2e-5f);
                }
            }
        }

        private sealed class Run : IDisposable
        {
            public const int Width = 13, Height = 11;
            private const string ShaderPath = "Packages/com.infinity.render-pipeline/Shaders/Pass/ScreenSpace/Compute_ScreenSpaceIndirectDiffuse.compute";
            private static readonly HashSet<Run> s_InFlight = new HashSet<Run>();
            private readonly List<Object> m_Objects = new List<Object>();
            private readonly CommandBuffer m_Commands = new CommandBuffer();
            private readonly UniformBinding<ViewUniform> m_View;
            private readonly RenderTexture m_Color;
            private bool m_DisposeRequested, m_Released, m_SubmissionAttempted;
            private readonly int m_Frames;
            public readonly Dictionary<int, float[]> sequence = new Dictionary<int, float[]>();
            private readonly Dictionary<int, float[]> m_ColorSamples = new Dictionary<int, float[]>();
            private readonly Dictionary<int, float[]> m_ConfidenceSamples = new Dictionary<int, float[]>();
            public static int RetainedOwners => s_InFlight.Count;
            public int pending;
            public string error;
            public float[] color;

            public Run(Signal signal)
            {
                try
                {
                    m_Frames = signal == Signal.MatureNoise || signal == Signal.NoisyStep ? 16 : 1;
                    var asset = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath);
                    Assert.IsNotNull(asset);
                    var shader = Track(Object.Instantiate(asset));
                    int kernel = shader.FindKernel(Spatial(signal) ? "SSGISpatial" : "SSGITemporal");
                    Matrix4x4 projection = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60, (float)Width / Height, .1f, 100), false);
                    float distance = signal == Signal.FarDepthEdge ? 50 : 5;
                    Vector4 plane = projection * new Vector4(0, 0, -distance, 1);
                    Vector4 other = projection * new Vector4(0, 0, -2, 1);
                    float depth = plane.z / plane.w;
                    bool edgeDepth = signal == Signal.DepthEdge || signal == Signal.NearDepthEdge || signal == Signal.FarDepthEdge, edgeNormal = signal == Signal.NormalEdge;
                    if (signal == Signal.NearDepthEdge || signal == Signal.FarDepthEdge) other = projection * new Vector4(0, 0, -distance * 1.008f, 1);
                    bool slope = signal == Signal.SlopeNoise;
                    bool slopeY = signal == Signal.SpatialSlopeConstant;
                    float Depth(int x, int y)
                    {
                        if (!slope && !slopeY) return depth;
                        Vector4 ray = projection.inverse * new Vector4((x + .5f) / Width * 2 - 1, (y + .5f) / Height * 2 - 1, depth, 1);
                        Vector3 direction = new Vector3(ray.x, ray.y, ray.z) / ray.w;
                        Vector3 point = direction * (-5 / (direction.z + (slope ? .4f * direction.x : .98f * direction.y)));
                        Vector4 clip = projection * new Vector4(point.x, point.y, point.z, 1);
                        return clip.z / clip.w;
                    }
                    var normal = new Vector3(slope ? .4f : 0, slopeY ? .98f : 0, 1).normalized;
                    Texture2D Texture(Func<int, int, Color> value)
                    {
                        var texture = Track(new Texture2D(Width, Height, TextureFormat.RGBAFloat, false, true)
                            { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp });
                        var pixels = new Color[Width * Height];
                        for (int y = 0; y < Height; ++y)
                            for (int x = 0; x < Width; ++x) pixels[y * Width + x] = value(x, y);
                        texture.SetPixels(pixels); texture.Apply(false, false); return texture;
                    }
                    bool Center(int x, int y) => x == Width / 2 && y == Height / 2;
                    void Bind(string name, Texture texture) => m_Commands.SetComputeTextureParam(shader, kernel, name, texture);
                    Vector2 EncodeOct(Vector3 n)
                    {
                        float sum = Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z);
                        float ox = n.x / sum;
                        float oy = n.y / sum;
                        if (n.z <= 0f)
                        {
                            float tx = (1f - Mathf.Abs(oy)) * (ox >= 0f ? 1f : -1f);
                            float ty = (1f - Mathf.Abs(ox)) * (oy >= 0f ? 1f : -1f);
                            ox = tx;
                            oy = ty;
                        }
                        return new Vector2(ox * 0.5f + 0.5f, oy * 0.5f + 0.5f);
                    }
                    Vector2 centerOct = EncodeOct(normal);
                    Vector2 flippedOct = EncodeOct(Vector3.back);
                    Texture historyDepth = Texture((x, y) => new Color(edgeDepth && !Center(x, y) ? other.z / other.w : Depth(x, y), 0, 0, 0));
                    Texture historyGBufferB = Texture((x, y) =>
                    {
                        bool elsewhere = signal == Signal.MovingSurface && (x != Width / 2 - 2 || y != Height / 2);
                        Vector2 o = (signal == Signal.RejectNormal || elsewhere || (edgeNormal && !Center(x, y))) ? flippedOct : centerOct;
                        return new Color(o.x, o.y, 0f, .5f);
                    });
                    Bind("SRV_DepthTexture", Texture((x, y) => new Color(signal == Signal.InvalidCenter && Center(x, y) ? (SystemInfo.usesReversedZBuffer ? 0 : 1) : edgeDepth && !Center(x, y) ? other.z / other.w : Depth(x, y), 0, 0, 0)));
                    Bind("SRV_GBufferB", Texture((x, y) => { Vector2 o = edgeNormal && !Center(x, y) ? flippedOct : centerOct; return new Color(o.x, o.y, 0f, .5f); }));
                    Color Motion(int x, int y)
                    {
                        if (signal == Signal.MovingSurface)
                        {
                            // The surface moved two pixels right since the previous frame.
                            return new Color(2f / Width, 0, 0, 0);
                        }
                        if (signal == Signal.RejectOffscreen)
                        {
                            // The center reprojects half a pixel beyond the left edge.
                            return new Color((Width / 2 + 1f) / Width, 0, 0, 0);
                        }
                        if (signal == Signal.RejectNonFiniteMotion)
                        {
                            return new Color(float.NaN, float.NaN, 0, 0);
                        }
                        return Color.clear;
                    }
                    Bind("SRV_MotionTexture", Texture(Motion));
                    Texture ConfidenceSource(Func<int, int, float> value)
                    {
                        var texture = Track(ScreenSpaceRadianceTestUtility.ConfidenceSource(Width, Height));
                        var values = new float[Width * Height];
                        for (int y = 0; y < Height; ++y)
                            for (int x = 0; x < Width; ++x)
                                values[y * Width + x] = value(x, y);
                        ScreenSpaceRadianceTestUtility.WriteConfidence(texture, values, 0);
                        texture.Apply(false, false);
                        return texture;
                    }
                    Color SampleValue(int x, int y, int phase)
                    {
                        if ((edgeDepth || edgeNormal) && !Center(x, y)) return new Color(5, 3, 2, .5f);
                        if (Spatial(signal))
                        {
                            float value = .25f + (signal == Signal.SpatialSlopeConstant ? 0 : .1f * Mathf.Sin(Mathf.PI * y / 4));
                            return new Color(value, value * .5f, value * .25f, .5f);
                        }
                        if (signal == Signal.RadianceEdge) return new Color(x < 6 ? .1f : .9f, .2f, .1f, 1);
                        if (signal == Signal.RadianceNoise) return new Color(.00005f + .00002f * Pattern(x, y, 0), .000025f + .00001f * Pattern(x, y, 1), .0000125f + .000005f * Pattern(x, y, 2), .0001f);
                        if (signal == Signal.MatureNoise || signal == Signal.NoisyStep)
                        {
                            float level = signal == Signal.NoisyStep ? .8f : .5f;
                            float sampleAlpha = level + .15f * Pattern(x, y, phase + 3);
                            return new Color(
                                sampleAlpha * (.5f + .2f * Pattern(x, y, phase)),
                                sampleAlpha * (.25f + .1f * Pattern(x, y, phase + 1)),
                                sampleAlpha * (.125f + .05f * Pattern(x, y, phase + 2)),
                                sampleAlpha);
                        }
                        float alpha = signal == Signal.Step ? .8f : signal == Signal.ZeroConfidence ? 0 : signal == Signal.LowConfidence ? .0001f : .5f;
                        if (Noisy(signal))
                        {
                            int Sign(int channel) => signal == Signal.NoiseScrambled ? Pattern(x, y, channel) : ((x + y + channel) % 2 == 0 ? 1 : -1);
                            return new Color(.25f + .1f * Sign(0), .125f + .05f * Sign(1), .0625f + .025f * Sign(2), .5f + .15f * Sign(3));
                        }
                        return new Color(alpha * .5f, alpha * .25f, alpha * .125f, alpha);
                    }
                    Texture2D Current(int phase) => Track(ScreenSpaceRadianceTestUtility.Source(Width, Height, (x, y) => SampleValue(x, y, phase)));
                    Texture CurrentConfidence(int phase) => ConfidenceSource((x, y) => SampleValue(x, y, phase).a);
                    Color PreviousColorValue() => signal == Signal.Step || signal == Signal.NoisyStep ? new Color(.05f, .025f, .0125f, .1f) : new Color(.25f, .125f, .0625f, .5f);
                    Texture previousColor = Track(ScreenSpaceRadianceTestUtility.Source(Width, Height, (_, _) => PreviousColorValue()));
                    Texture previousConfidence = ConfidenceSource((_, _) => PreviousColorValue().a);
                    Texture previousVariance = Texture((_, _) => new Color(signal == Signal.SpatialNoise ? 0.2f : 0f, 0f, 0f, 0f));
                    var colors = new[] { Target(), Target() };
                    var confidences = new[] { Track(ScreenSpaceRadianceTestUtility.Confidence(Width, Height)), Track(ScreenSpaceRadianceTestUtility.Confidence(Width, Height)) };
                    var variances = new[] { TargetFormat(GraphicsFormat.R8_UNorm), TargetFormat(GraphicsFormat.R8_UNorm) };
                    m_Commands.SetComputeVectorParam(shader, "SSGI_Resolution", new Vector4(Width, Height, 1f / Width, 1f / Height));
                    m_Commands.SetComputeVectorParam(shader, "SSGI_TraceResolution", new Vector4(Width, Height, 1f / Width, 1f / Height));
                    m_Commands.SetComputeIntParam(shader, "SSGI_TraceScale", 1);

                    m_Commands.SetComputeFloatParam(shader, "SSGI_HistoryValid", Noisy(signal) || signal == Signal.RadianceNoise || signal == Signal.RadianceEdge ? 0 : 1);
                    m_Commands.SetComputeFloatParam(shader, "SSGI_TemporalWeight", .93f);
                    m_Commands.SetComputeFloatParam(shader, "SSGI_TemporalClampScale", 1.25f);
                    m_Commands.SetComputeVectorParam(shader, "SRV_HistoryDepthTexture_InfinityView", new Vector4(Width, Height, Width, Height));
                    m_Commands.SetComputeVectorParam(shader, "SRV_HistoryGBufferTextureB_InfinityView", new Vector4(Width, Height, Width, Height));
                    m_Commands.SetComputeVectorParam(shader, "SRV_HistoryRadiance_InfinityView", new Vector4(Width, Height, Width, Height));
                    m_Commands.SetComputeVectorParam(shader, "SRV_HistoryRadianceConfidence_InfinityView", new Vector4(Width, Height, Width, Height));
                    m_Commands.SetComputeVectorParam(shader, "SRV_HistoryVariance_InfinityView", new Vector4(Width, Height, Width, Height));
                    m_View = new UniformBinding<ViewUniform>(new ViewUniform
                    {
                        matrix_FlipYJitterProj = projection,
                        matrix_InvFlipYJitterProj = projection.inverse,
                        matrix_InvViewFlipYJitterProj = projection.inverse,
                        matrix_WorldToView = Matrix4x4.identity,
                        matrix_LastViewFlipYJitterProj = projection,
                        matrix_ViewFlipYProj = projection,
                        matrix_LastViewFlipYProj = projection,
                        view_DepthParameters = new Vector4(.1f, 100, 0, SystemInfo.usesReversedZBuffer ? 1 : 0)
                    }, m_Commands);
                    if (Spatial(signal))
                    {
                        Texture inputColor = Current(0);
                        Texture inputConfidence = CurrentConfidence(0);
                        Texture inputVariance = previousVariance;
                        int finalTarget = 0;
                        for (int pass = 0; pass < 5; ++pass)
                        {
                            int target = pass % 2;
                            m_Commands.SetComputeIntParam(shader, "SSGI_SpatialStep", 1 << pass);
                            Bind("SRV_Temporal", inputColor);
                            Bind("SRV_TemporalConfidence", inputConfidence);
                            Bind("SRV_Variance", inputVariance);
                            Bind("UAV_Filtered", colors[target]);
                            Bind("UAV_FilteredConfidence", confidences[target]);
                            Bind("UAV_Variance", variances[target]);
                            m_Commands.DispatchCompute(shader, kernel, (Width + 7) / 8, (Height + 7) / 8, 1);
                            inputColor = colors[target];
                            inputConfidence = confidences[target];
                            inputVariance = variances[target];
                            finalTarget = target;
                        }
                        m_Commands.RequestAsyncReadback(colors[finalTarget], 0, request => CompleteColor(request, 1)); pending++;
                        m_Commands.RequestAsyncReadback(confidences[finalTarget], 0, request => CompleteConfidence(request, 1)); pending++;
                        m_Color = colors[finalTarget];
                    }
                    else
                    {
                        for (int frame = 1; frame <= m_Frames; ++frame)
                        {
                            int target = (frame - 1) % 2;
                            m_Commands.SetComputeIntParam(shader, "SSGI_FrameIndex", frame);
                            Bind("SRV_Current", Current(frame - 1));
                            Bind("SRV_CurrentConfidence", CurrentConfidence(frame - 1));
                            Bind("SRV_HistoryDepthTexture", historyDepth);
                            Bind("SRV_HistoryGBufferTextureB", historyGBufferB);
                            Bind("SRV_HistoryRadiance", previousColor);
                            Bind("SRV_HistoryRadianceConfidence", previousConfidence);
                            Bind("SRV_HistoryVariance", previousVariance);
                            Bind("UAV_Temporal", colors[target]);
                            Bind("UAV_TemporalConfidence", confidences[target]);
                            Bind("UAV_Variance", variances[target]);
                            m_Commands.DispatchCompute(shader, kernel, (Width + 7) / 8, (Height + 7) / 8, 1);
                            previousColor = colors[target];
                            previousConfidence = confidences[target];
                            previousVariance = variances[target];
                            if (frame == 1 || frame == 4 || frame == m_Frames)
                            {
                                int snapshot = frame;
                                m_Commands.RequestAsyncReadback(colors[target], 0, request => CompleteColor(request, snapshot)); pending++;
                                m_Commands.RequestAsyncReadback(confidences[target], 0, request => CompleteConfidence(request, snapshot)); pending++;
                            }
                        }
                        m_Color = colors[(m_Frames - 1) % 2];
                    }
                }
                catch { pending = 0; Release(); throw; }
            }

            public void Submit()
            {
                s_InFlight.Add(this);
                m_SubmissionAttempted = true;
                // Recording failures are handled in the constructor before any submission.
                // Execute failure is uncertain; retain this owner until every real callback drains.
                try { Graphics.ExecuteCommandBuffer(m_Commands); GL.Flush(); }
                catch { m_DisposeRequested = true; if (pending == 0) Release(); throw; }
            }

            private void CompleteColor(AsyncGPUReadbackRequest request, int frame)
            {
                try
                {
                    if (request.hasError) throw new InvalidOperationException("Production temporal readback failed.");
                    float[] values = ScreenSpaceRadianceTestUtility.Unpack(request);
                    if (values.Length != Width * Height * 4) throw new InvalidOperationException("Unexpected readback dimensions.");
                    m_ColorSamples[frame] = values;
                    TryMergeFrame(frame);
                }
                catch (Exception exception) { error = exception.ToString(); }
                finally { FinishReadback(); }
            }

            private void CompleteConfidence(AsyncGPUReadbackRequest request, int frame)
            {
                try
                {
                    if (request.hasError) throw new InvalidOperationException("Production confidence readback failed.");
                    float[] values = request.GetData<float>().ToArray();
                    if (values.Length != Width * Height) throw new InvalidOperationException("Unexpected confidence readback dimensions.");
                    m_ConfidenceSamples[frame] = values;
                    TryMergeFrame(frame);
                }
                catch (Exception exception) { error = exception.ToString(); }
                finally { FinishReadback(); }
            }

            private void TryMergeFrame(int frame)
            {
                if (!m_ColorSamples.TryGetValue(frame, out float[] rgb) || !m_ConfidenceSamples.TryGetValue(frame, out float[] conf))
                    return;
                var merged = new float[Width * Height * 4];
                Array.Copy(rgb, merged, merged.Length);
                for (int i = 0; i < conf.Length; ++i)
                    merged[4 * i + 3] = conf[i];
                sequence[frame] = merged;
                if (frame == m_Frames) color = merged;
            }

            private void FinishReadback()
            {
                pending--;
                if (pending == 0) { s_InFlight.Remove(this); if (m_DisposeRequested) Release(); }
            }

            private T Track<T>(T value) where T : Object { value.hideFlags = HideFlags.HideAndDontSave; m_Objects.Add(value); return value; }
            private RenderTexture Target() => Track(ScreenSpaceRadianceTestUtility.Target(Width, Height));
            private RenderTexture TargetFormat(GraphicsFormat format)
            {
                var texture = Track(new RenderTexture(Width, Height, 0, format)
                    { enableRandomWrite = true, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp });
                Assert.IsTrue(texture.Create());
                return texture;
            }
            public void Dispose() { m_DisposeRequested = true; if (!m_SubmissionAttempted) pending = 0; if (pending == 0) Release(); }
            private void Release()
            {
                if (m_Released) return;
                m_Released = true; m_Commands.Dispose(); m_View?.Dispose();
                foreach (Object value in m_Objects) { if (value is RenderTexture texture) texture.Release(); Object.DestroyImmediate(value); }
            }
        }
    }
}
