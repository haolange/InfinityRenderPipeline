using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // Runs the production SSGI kernels on one unobstructed plane facing a perspective camera. Cosine rays leave toward
    // the camera and must miss; trace radiance then has zero confidence (the baked indirect diffuse stays), the temporal
    // filter starts a new history, and every output is finite. Classification covers every tile exactly once.
    public class StochasticSSGINumericTests
    {
        private const string k_Package = "Packages/com.infinity.render-pipeline/";
        private const string k_ShaderPath = k_Package + "Shaders/Pass/ScreenSpace/Compute_ScreenSpaceIndirectDiffuse.compute";

        private static void RequireGpu()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Compute shaders and async readback are required.");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("No graphics device.");
        }

        [TestCase(32, 32)]
        [TestCase(17, 19)]
        public void UnobstructedPlane_TracesMissesAndKeepsBakedDiffuse(int width, int height)
        {
            RequireGpu();
            using (var run = new Run(width, height, sky: false))
            {
                float[] rays = run.Trace();
                for (int i = 0; i < rays.Length; i += 4)
                    Assert.Less(rays[i + 3], 0.0f, "Every trace pixel records a miss: an unobstructed plane does not light itself.");

                foreach (float value in run.TraceRadiance())
                    Assert.AreEqual(0.0f, value, 1e-6f, "Misses carry no radiance and no confidence.");

                float[] temporal = run.Temporal();
                foreach (float value in temporal)
                    Assert.AreEqual(0.0f, value, 1e-6f, "Rejected history on an unobstructed plane keeps zero radiance and confidence.");

                foreach (float value in run.Spatial(Color.clear))
                    Assert.AreEqual(0.0f, value, 1e-6f);
            }
        }

        [Test]
        public void Sky_BinsZeroRays()
        {
            RequireGpu();
            using (var run = new Run(24, 16, sky: true))
            {
                foreach (float value in run.Trace())
                    Assert.AreEqual(0.0f, value, "Skipped tiles clear their ray records.");
            }
        }

        [TestCase(0)] [TestCase(1)] [TestCase(2)] [TestCase(3)]
        public void SparseOddTiles_ContainEachValidLogicalPixelExactlyOnce(int phase)
        {
            RequireGpu();
            using (var run = new Run(35, 39, false)) run.CheckSparseList(phase);
        }

        [Test]
        public void Bilateral_PreservesConstantSignal()
        {
            RequireGpu();
            using (var run = new Run(19, 17, sky: false))
            {
                float[] filtered = run.Spatial(new Color(0.25f, 0.25f, 0.25f, 0.6f));
                for (int i = 0; i < filtered.Length; i += 4)
                {
                    Assert.AreEqual(0.25f, filtered[i], 1e-3f, "Normalized irradiance");
                    Assert.AreEqual(0.6f, filtered[i + 3], 0.51f / 255f + 1e-3f, "Normalized confidence");
                }
            }
        }

        [TestCase(0)]
        [TestCase(1)]
        public void SpatialPoisson_PreservesConstantSignal(int spatialPass)
        {
            RequireGpu();
            using (var run = new Run(19, 17, sky: false))
            {
                float[] filtered = run.SpatialPoisson(new Color(0.25f, 0.25f, 0.25f, 0.6f), spatialPass);
                for (int i = 0; i < filtered.Length; i += 4)
                {
                    Assert.AreEqual(0.25f, filtered[i], 1e-3f, "Poisson normalized irradiance");
                    Assert.AreEqual(0.6f, filtered[i + 3], 0.51f / 255f + 1e-3f, "Poisson normalized confidence");
                }
            }
        }

        [Test]
        public void Samples_AverageMissesToZero()
        {
            RequireGpu();
            using (var run = new Run(16, 16, sky: false))
            {
                run.SetSamples(2);
                run.Trace();
                foreach (float value in run.TraceRadiance())
                    Assert.AreEqual(0.0f, value, 1e-6f, "Two misses average to zero radiance.");
            }
        }

        [Test]
        public void Temporal_ReadsBilateralBeforeHistory()
        {
            RequireGpu();
            using (var run = new Run(16, 16, sky: false))
            {
                float[] temporal = run.TemporalFrom(new Color(0.2f, 0.1f, 0.05f, 0.4f));
                for (int i = 0; i < temporal.Length; i += 4)
                {
                    Assert.AreEqual(0.2f, temporal[i], 1e-4f, "Temporal reads the bilateral buffer, not the trace buffer.");
                    Assert.AreEqual(0.4f, temporal[i + 3], 1e-4f);
                }
            }
        }

        [TestCase(17,19,false)]
        [TestCase(17,19,true)]
        [TestCase(1,1,false)]
        public void BilateralReconstruction_PreservesCoverageAndRejectsOtherSurfaces(int width,int height,bool reject)
        {
            RequireGpu();
            using (var run = new Run(width, height, sky: false))
            {
                float[] result = run.Upsample(reject);
                for (int i=0;i<result.Length;i+=4)
                {
                    Assert.That(result[i],Is.EqualTo(reject?0:.25f).Within(1e-4));
                    Assert.That(result[i+3],Is.EqualTo(reject?0:.6f).Within(1e-4));
                }
            }
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void BilateralReconstruction_TracksRotatingQuadAndOddEdge(int phase)
        {
            RequireGpu();
            using (var run = new Run(17, 19, sky: false))
            {
                float[] result = run.UpsampleRamp(phase);
                int offsetX = phase == 1 || phase == 2 ? 1 : 0;
                for(int y=0;y<19;++y)
                for(int x=0;x<17;++x)
                {
                    float expected = Mathf.Clamp(x,offsetX,16) / 32f;
                    Assert.That(result[(y*17+x)*4], Is.EqualTo(expected).Within(2e-5), $"phase={phase} pixel={x},{y}");
                }
            }
        }

        [Test]
        public void Trace_HighIntensityScaleStripsExcessPriorGain()
        {
            RequireGpu();
            // Two horizontal strips: bottom floor (y < 6) normal +Y at z=-5, top wall (y >= 6) at z=-2 facing (-Y/+Z).
            // Comparing IntensityScale=1 with TemporalColor=2.0 vs IntensityScale=10 with TemporalColor=2.9
            // (2.0 direct + 0.5 diffuseColor * (10 - 1) * 0.2 historyGI) must yield identical 1x internal trace radiance.
            float MeanFloorRadiance(float previousIntensity, float wallLighting)
            {
                using (var run = new Run(16, 16, sky: false))
                {
                    run.SetupWallCavity(wallLighting, wallAlbedo: 0.5f, historyGi: 0.2f);
                    run.SetSamples(4);
                    run.Trace(previousIntensity, historyValid: true);
                    float[] rad = run.TraceRadiance();
                    double sum = 0;
                    int count = 0;
                    for (int y = 0; y < 3; ++y)
                    {
                        for (int x = 2; x < 6; ++x)
                        {
                            sum += rad[(y * 8 + x) * 4];
                            count++;
                        }
                    }
                    return (float)(sum / count);
                }
            }

            float physical1x = MeanFloorRadiance(1.0f, 2.0f);
            float deGained10x = MeanFloorRadiance(10.0f, 2.9f);
            Assert.Greater(physical1x, 0.05f, "Floor pixels must receive multi-bounce hit radiance from the lit cavity wall.");
            Assert.That(deGained10x, Is.EqualTo(physical1x).Within(0.03f), "SSGITrace must strip (PreviousIntensity - 1) * diffuseColor * historyGI so internal trace stays 1x physical.");
        }

        private sealed class Run : IDisposable
        {
            private readonly List<UnityEngine.Object> m_Objects = new List<UnityEngine.Object>();
            private readonly List<GraphicsBuffer> m_Buffers = new List<GraphicsBuffer>();
            private readonly ComputeShader m_Shader;
            private readonly int m_Width, m_Height;
            private readonly Vector2Int m_Trace;
            private readonly GraphicsBuffer m_Args, m_TileList;
            private readonly RenderTexture m_RayHit, m_TraceRadiance, m_HitDistance;
            private readonly Texture2D m_Depth, m_HistoryDepth, m_HiZ, m_GBufferA, m_GBufferB, m_HistoryGBufferB, m_Lighting, m_Motion;
            private readonly Texture2D m_HistoryRadiance, m_TemporalColorMips, m_TemporalColorMipConfidence, m_HistoryVariance;
            private RenderTexture m_TraceConfidence;
            private int m_TemporalColorValid;
            private int m_TemporalColorHistoryDepthValid;
            private readonly UniformBinding<ViewUniform> m_View;

            public Vector2Int TileCount { get; }
            public int TracePixels => m_Trace.x * m_Trace.y;

            public Run(int width, int height, bool sky)
            {
                var asset = AssetDatabase.LoadAssetAtPath<ComputeShader>(k_ShaderPath);
                Assert.IsNotNull(asset, "Missing production compute shader " + k_ShaderPath);
                m_Shader = Track(UnityEngine.Object.Instantiate(asset));
                m_Width = width;
                m_Height = height;
                Unity.Mathematics.int2 trace = ScreenSpaceTraceUtility.TraceSize(new Unity.Mathematics.int2(width, height), true);
                Unity.Mathematics.int2 tiles = ScreenSpaceTraceUtility.TileCount(trace);
                m_Trace = new Vector2Int(trace.x, trace.y);
                TileCount = new Vector2Int(tiles.x, tiles.y);

                Matrix4x4 projection = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60, (float)width / height, 0.1f, 100), false);
                Vector4 planeClip = projection * new Vector4(0, 0, -5, 1);
                float farDepth = SystemInfo.usesReversedZBuffer ? 0.0f : 1.0f;
                float depth = sky ? farDepth : planeClip.z / planeClip.w;

                m_Depth = Solid(width, height, new Color(depth, 0, 0, 0), false);
                m_HistoryDepth = Solid(width, height, new Color(depth, 0, 0, 0), false);
                m_HiZ = Solid((width + 1) / 2, (height + 1) / 2, new Color(depth, 0, 0, 0), true);
                m_GBufferA = Solid(width, height, new Color(0.5f, 0.5f, 0.5f, 0.5f), false);
                m_GBufferB = Solid(width, height, new Color(0.5f, 0.5f, 0.0f, 0.5f), false);
                m_HistoryGBufferB = Solid(width, height, new Color(0.5f, 0.5f, 0.0f, 0.5f), false);
                m_Lighting = Solid(width, height, new Color(0.8f, 0.4f, 0.2f, 1), true);
                m_Motion = Solid(width, height, Color.clear, false);
                m_HistoryRadiance = Radiance(width, height, new Color(5, 5, 5, 1));
                m_TemporalColorMips = Radiance(1, 1, Color.clear);
                m_TemporalColorMipConfidence = Weights(1, 1, 0);
                m_HistoryVariance = Solid(m_Trace.x, m_Trace.y, Color.clear, false);

                m_Args = Buffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Structured, 4);
                m_TileList = Buffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, m_Trace.x * m_Trace.y));
                m_RayHit = Target(m_Trace.x, m_Trace.y, GraphicsFormat.R32G32B32A32_SFloat);
                m_TraceRadiance = Track(ScreenSpaceRadianceTestUtility.Target(m_Trace.x, m_Trace.y));
                m_HitDistance = Target(m_Trace.x, m_Trace.y, GraphicsFormat.R32_SFloat);

                ComputeShader s = m_Shader;
                s.SetVector("SSGI_Resolution", new Vector4(width, height, 1.0f / width, 1.0f / height));
                s.SetVector("SSGI_TraceResolution", new Vector4(m_Trace.x, m_Trace.y, 1.0f / m_Trace.x, 1.0f / m_Trace.y));
                s.SetInt("SSGI_TraceScale", 2);
                s.SetInt("SSGI_Samples", 1);
                s.SetInt("SSGI_FrameIndex", 3);
                s.SetInt("SSGI_PreviousFrameIndex", 2);
                s.SetInt("SSGI_MaxTiles", TileCount.x * TileCount.y);
                s.SetFloat("SSGI_Intensity", 1);
                s.SetFloat("SSGI_PreviousIntensity", 1);
                s.SetInt("SSGI_HiZSteps", 16);
                s.SetInt("SSGI_TraceFlags", 3);
                s.SetFloat("SSGI_TemporalWeight", 0.93f);
                s.SetFloat("SSGI_TemporalClampScale", 1.25f);
                s.SetFloat("SSGI_HistoryValid", 0);
                m_View = new UniformBinding<ViewUniform>(new ViewUniform
                {
                    matrix_FlipYJitterProj = projection,
                    matrix_InvFlipYJitterProj = projection.inverse,
                    matrix_InvViewFlipYJitterProj = projection.inverse,
                    matrix_WorldToView = Matrix4x4.identity,
                    matrix_ViewToWorld = Matrix4x4.identity,
                    matrix_LastViewFlipYJitterProj = projection,
                    matrix_ViewFlipYProj = projection,
                    matrix_LastViewFlipYProj = projection,
                    view_DepthParameters = new Vector4(0.1f, 100, 0, SystemInfo.usesReversedZBuffer ? 1 : 0)
                });
            }

            public void SetupWallCavity(float wallLighting, float wallAlbedo, float historyGi)
            {
                Matrix4x4 projection = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60, (float)m_Width / m_Height, 0.1f, 100), false);
                float floorDepth = (projection * new Vector4(0, 0, -3.5f, 1)).z / (projection * new Vector4(0, 0, -3.5f, 1)).w;
                float wallDepth = (projection * new Vector4(0, 0, -5.0f, 1)).z / (projection * new Vector4(0, 0, -5.0f, 1)).w;
                Vector2 floorOct = EncodeOct(new Vector3(0f, 1f, 0f));
                Vector2 wallOct = EncodeOct(new Vector3(0f, -0.2f, 0.98f).normalized);
                for (int y = 0; y < m_Height; ++y)
                {
                    bool wall = y >= m_Height / 2;
                    float d = wall ? wallDepth : floorDepth;
                    Vector2 oct = wall ? wallOct : floorOct;
                    for (int x = 0; x < m_Width; ++x)
                    {
                        m_Depth.SetPixel(x, y, new Color(d, 0, 0, 0));
                        m_HistoryDepth.SetPixel(x, y, new Color(d, 0, 0, 0));
                        m_GBufferA.SetPixel(x, y, new Color(wallAlbedo, wallAlbedo, wallAlbedo, 0.5f));
                        m_GBufferB.SetPixel(x, y, new Color(oct.x, oct.y, 0f, 0.5f));
                    }
                }
                m_Depth.Apply(false, false);
                m_HistoryDepth.Apply(false, false);
                m_GBufferA.Apply(false, false);
                m_GBufferB.Apply(false, false);
                for (int mip = 0; mip < m_HiZ.mipmapCount; ++mip)
                {
                    int mw = Mathf.Max(1, m_HiZ.width >> mip);
                    int mh = Mathf.Max(1, m_HiZ.height >> mip);
                    var hizPixels = new Color[mw * mh];
                    for (int y = 0; y < mh; ++y)
                        for (int x = 0; x < mw; ++x)
                            hizPixels[y * mw + x] = new Color(y >= mh / 2 ? wallDepth : floorDepth, 0, 0, 0);
                    m_HiZ.SetPixels(hizPixels, mip);
                }
                m_HiZ.Apply(false, false);

                for (int mip = 0; mip < m_Lighting.mipmapCount; ++mip)
                {
                    int lw = Mathf.Max(1, m_Lighting.width >> mip);
                    int lh = Mathf.Max(1, m_Lighting.height >> mip);
                    var lightPixels = new Color[lw * lh];
                    Array.Fill(lightPixels, new Color(wallLighting, wallLighting, wallLighting, 1f));
                    m_Lighting.SetPixels(lightPixels, mip);
                }
                m_Lighting.Apply(false, false);

                var mips = Track(ScreenSpaceRadianceTestUtility.Source(m_Width, m_Height, (_, _) => new Color(wallLighting, wallLighting, wallLighting, 1f)));
                for (int mip = 1; mip < mips.mipmapCount; ++mip)
                {
                    int mw = Mathf.Max(1, m_Width >> mip);
                    int mh = Mathf.Max(1, m_Height >> mip);
                    var values = new Color[mw * mh];
                    Array.Fill(values, new Color(wallLighting, wallLighting, wallLighting, 1f));
                    ScreenSpaceRadianceTestUtility.Write(mips, values, mip);
                }
                mips.Apply(false, false);
                var mipConf = Weights(m_Width, m_Height, 1f);
                for (int y = 0; y < m_Height; ++y)
                    for (int x = 0; x < m_Width; ++x)
                        m_HistoryRadiance.SetPixel(x, y, new Color(historyGi, historyGi, historyGi, 1f));
                m_HistoryRadiance.Apply(false, false);
                m_Shader.SetInt("TemporalColorValid", 1);
                m_Shader.SetInt("TemporalColorHistoryDepthValid", 1);
                m_TemporalColorValid = 1;
                m_TemporalColorHistoryDepthValid = 1;
                m_Shader.SetTexture(m_Shader.FindKernel("SSGITraceDebug"), "SRV_TemporalColorMips", mips);
                m_Shader.SetTexture(m_Shader.FindKernel("SSGITraceDebug"), "SRV_TemporalColorMipConfidence", mipConf);
                m_ActiveMipsOverride = mips;
                m_ActiveMipConfOverride = mipConf;
            }

            private Texture2D m_ActiveMipsOverride;
            private Texture2D m_ActiveMipConfOverride;

            private static Vector2 EncodeOct(Vector3 n)
            {
                n.Normalize();
                Vector2 oct = new Vector2(n.x, n.y) / (Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z));
                if (n.z <= 0f)
                    oct = new Vector2((1f - Mathf.Abs(oct.y)) * (oct.x >= 0f ? 1f : -1f), (1f - Mathf.Abs(oct.x)) * (oct.y >= 0f ? 1f : -1f));
                return oct * 0.5f + new Vector2(0.5f, 0.5f);
            }

            public void CheckSparseList(int phase)
            {
                m_Shader.SetInt("SSGI_FrameIndex", phase);
                // Every pixel with a surface is traced; far depth marks the pixels without one.
                float farDepth = SystemInfo.usesReversedZBuffer ? 0.0f : 1.0f;
                Color[] depths = m_Depth.GetPixels();
                for (int y = 0; y < m_Height; ++y)
                {
                    for (int x = 0; x < m_Width; ++x)
                    {
                        if ((x + y * 3) % 5 != 0)
                        {
                            depths[y * m_Width + x] = new Color(farDepth, 0, 0, 0);
                        }
                    }
                }
                m_Depth.SetPixels(depths);
                m_Depth.Apply(false, false);
                Trace();
                float[] rays = Read(m_RayHit, 4);
                int[] px = { 0, 1, 1, 0 }, py = { 0, 1, 0, 1 };
                for (int y = 0; y < m_Trace.y; ++y) for (int x = 0; x < m_Trace.x; ++x)
                {
                    int fullX = Math.Min(x * 2 + px[phase], m_Width - 1), fullY = Math.Min(y * 2 + py[phase], m_Height - 1);
                    bool valid = (fullX + fullY * 3) % 5 == 0;
                    float pdf = rays[(y * m_Trace.x + x) * 4 + 3];
                    if (valid) Assert.Less(pdf, 0.0f, "A valid logical pixel records its miss.");
                    else Assert.AreEqual(0.0f, pdf, "An invalid logical pixel stays clear.");
                }
            }

            public float[] Trace(float previousIntensity = 1.0f, bool historyValid = false)
            {
                m_Shader.SetFloat("SSGI_PreviousIntensity", previousIntensity);
                m_Shader.SetFloat("SSGI_HistoryValid", historyValid ? 1.0f : 0.0f);
                Texture2D mips = m_ActiveMipsOverride != null ? m_ActiveMipsOverride : m_TemporalColorMips;
                Texture2D mipConf = m_ActiveMipConfOverride != null ? m_ActiveMipConfOverride : m_TemporalColorMipConfidence;
                Texture2D histConf = Weights(m_Width, m_Height, 1f);
                using (var cmd = new CommandBuffer())
                {
                    int trace = m_Shader.FindKernel("SSGITraceDebug");
                    BindSurface(trace);
                    m_Shader.SetTexture(trace, "SRV_GBufferA", m_GBufferA);
                    m_Shader.SetTexture(trace, "SRV_TemporalColor", m_Lighting);
                    m_Shader.SetTexture(trace, "SRV_TemporalColorMips", mips);
                    m_Shader.SetTexture(trace, "SRV_TemporalColorMipConfidence", mipConf);
                    m_Shader.SetTexture(trace, "SRV_HistoryDepthTexture", m_HistoryDepth);
                    m_Shader.SetTexture(trace, "SRV_MotionTexture", m_Motion);
                    m_Shader.SetTexture(trace, "SRV_HistoryRadiance", m_HistoryRadiance);
                    m_Shader.SetTexture(trace, "SRV_HistoryRadianceConfidence", histConf);
                    m_Shader.SetInt("TemporalColorValid", m_TemporalColorValid);
                    m_Shader.SetInt("TemporalColorMipCount", mips.mipmapCount);
                    m_Shader.SetInt("TemporalColorHistoryDepthValid", m_TemporalColorHistoryDepthValid);
                    m_Shader.SetVector("SRV_DepthTexture_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                    m_Shader.SetVector("SRV_HiZClosestTexture_InfinityView", new Vector4(m_HiZ.width, m_HiZ.height, m_HiZ.width, m_HiZ.height));
                    m_Shader.SetVector("SRV_TemporalColor_InfinityView", new Vector4(m_Lighting.width, m_Lighting.height, m_Lighting.width, m_Lighting.height));
                    m_Shader.SetVector("SRV_TemporalColorMips_InfinityView", new Vector4(mips.width, mips.height, mips.width, mips.height));
                    m_Shader.SetVector("SRV_HistoryDepthTexture_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                    m_Shader.SetVector("SRV_HistoryRadiance_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                    m_Shader.SetVector("SRV_HistoryRadianceConfidence_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                    m_Shader.SetVector("TemporalColorResolution", new Vector4(mips.width, mips.height, 1f / mips.width, 1f / mips.height));
                    cmd.SetComputeTextureParam(m_Shader, trace, "SRV_HiZClosestTexture", m_HiZ);
                    cmd.SetComputeTextureParam(m_Shader, trace, "SRV_HiZFurthestTexture", m_HiZ);
                    cmd.SetComputeTextureParam(m_Shader, trace, "_Ranking_Tile", LoadTexture("RankingTile256SPP"));
                    cmd.SetComputeTextureParam(m_Shader, trace, "_Scrambled_Tile", LoadTexture("ScramblingTile256SPP"));
                    cmd.SetComputeTextureParam(m_Shader, trace, "_ScrambledOwen_Noise", LoadTexture("ScrambledNoise_Owen"));
                    cmd.SetComputeTextureParam(m_Shader, trace, "UAV_RayHit", m_RayHit);
                    cmd.SetComputeTextureParam(m_Shader, trace, "UAV_TraceRadiance", m_TraceRadiance);
                    m_TraceConfidence = Track(ScreenSpaceRadianceTestUtility.Confidence(m_Trace.x, m_Trace.y));
                    cmd.SetComputeTextureParam(m_Shader, trace, "UAV_TraceRadianceConfidence", m_TraceConfidence);
                    cmd.SetComputeTextureParam(m_Shader, trace, "UAV_HitDistance", m_HitDistance);
                    cmd.DispatchCompute(m_Shader, trace, TileCount.x, TileCount.y, 1);
                    Graphics.ExecuteCommandBuffer(cmd);
                }
                return Read(m_RayHit, 4);
            }

            public float[] TraceRadiance() => ScreenSpaceRadianceTestUtility.Read(m_TraceRadiance, m_TraceConfidence);

            public float[] Temporal()
            {
                return FilterTemporal(m_TraceRadiance, m_TraceConfidence);
            }

            private float[] FilterTemporal(Texture bilateral, Texture bilateralConfidence = null)
            {
                RenderTexture temporal = Track(ScreenSpaceRadianceTestUtility.Target(m_Trace.x, m_Trace.y));
                RenderTexture temporalConfidence = Track(ScreenSpaceRadianceTestUtility.Confidence(m_Trace.x, m_Trace.y));
                RenderTexture variance = Target(m_Trace.x, m_Trace.y, GraphicsFormat.R8_UNorm);
                int kernel = m_Shader.FindKernel("SSGITemporal");
                BindSurface(kernel);
                m_Shader.SetTexture(kernel, "SRV_Current", bilateral);
                m_Shader.SetTexture(kernel, "SRV_CurrentConfidence", bilateralConfidence != null ? bilateralConfidence : Weights(m_Trace.x, m_Trace.y, 1));
                m_Shader.SetTexture(kernel, "SRV_MotionTexture", m_Motion);
                m_Shader.SetTexture(kernel, "SRV_HistoryDepthTexture", m_HistoryDepth);
                m_Shader.SetTexture(kernel, "SRV_HistoryGBufferTextureB", m_HistoryGBufferB);
                m_Shader.SetTexture(kernel, "SRV_HistoryRadiance", m_HistoryRadiance);
                m_Shader.SetTexture(kernel, "SRV_HistoryRadianceConfidence", Weights(m_Trace.x, m_Trace.y, 1));
                m_Shader.SetTexture(kernel, "SRV_HistoryVariance", m_HistoryVariance);
                m_Shader.SetVector("SRV_HistoryDepthTexture_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                m_Shader.SetVector("SRV_HistoryGBufferTextureB_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                m_Shader.SetVector("SRV_HistoryRadiance_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                m_Shader.SetVector("SRV_HistoryRadianceConfidence_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                m_Shader.SetVector("SRV_HistoryVariance_InfinityView", new Vector4(m_Trace.x, m_Trace.y, m_Trace.x, m_Trace.y));
                m_Shader.SetTexture(kernel, "UAV_Temporal", temporal);
                m_Shader.SetTexture(kernel, "UAV_TemporalConfidence", temporalConfidence);
                m_Shader.SetTexture(kernel, "UAV_Variance", variance);
                DispatchTrace(kernel);
                return ScreenSpaceRadianceTestUtility.Read(temporal, temporalConfidence);
            }

            public void SetSamples(int samples) => m_Shader.SetInt("SSGI_Samples", samples);

            public float[] Spatial(Color input)
            {
                RenderTexture output = Track(ScreenSpaceRadianceTestUtility.Target(m_Trace.x, m_Trace.y));
                RenderTexture outVariance = Target(m_Trace.x, m_Trace.y, GraphicsFormat.R8_UNorm);
                int kernel = m_Shader.FindKernel("SSGISpatial");
                BindSurface(kernel);
                m_Shader.SetInt("SSGI_SpatialStep", 1);
                m_Shader.SetTexture(kernel, "SRV_Temporal", Radiance(m_Trace.x, m_Trace.y, input));
                m_Shader.SetTexture(kernel, "SRV_TemporalConfidence", Weights(m_Trace.x, m_Trace.y, input.a));
                m_Shader.SetTexture(kernel, "SRV_Variance", m_HistoryVariance);
                RenderTexture filteredConfidence = Track(ScreenSpaceRadianceTestUtility.Confidence(m_Trace.x, m_Trace.y));
                m_Shader.SetTexture(kernel, "UAV_Filtered", output);
                m_Shader.SetTexture(kernel, "UAV_FilteredConfidence", filteredConfidence);
                m_Shader.SetTexture(kernel, "UAV_Variance", outVariance);
                DispatchTrace(kernel);
                return ScreenSpaceRadianceTestUtility.Read(output, filteredConfidence);
            }

            public float[] SpatialPoisson(Color input, int spatialPass)
            {
                RenderTexture output = Track(ScreenSpaceRadianceTestUtility.Target(m_Trace.x, m_Trace.y));
                RenderTexture filteredConfidence = Track(ScreenSpaceRadianceTestUtility.Confidence(m_Trace.x, m_Trace.y));
                int kernel = m_Shader.FindKernel("SSGISpatialPoisson");
                m_Shader.DisableKeyword("SSGI_AMBIENT_OCCLUSION");
                BindSurface(kernel);
                m_Shader.SetInt("SSGI_SpatialPass", spatialPass);
                m_Shader.SetFloat("SSGI_FrameAngle", 0);
                m_Shader.SetTexture(kernel, "SRV_Temporal", Radiance(m_Trace.x, m_Trace.y, input));
                m_Shader.SetTexture(kernel, "SRV_TemporalConfidence", Weights(m_Trace.x, m_Trace.y, input.a));
                m_Shader.SetTexture(kernel, "SRV_Variance", m_HistoryVariance);
                m_Shader.SetTexture(kernel, "UAV_Filtered", output);
                m_Shader.SetTexture(kernel, "UAV_FilteredConfidence", filteredConfidence);
                DispatchTrace(kernel);
                return ScreenSpaceRadianceTestUtility.Read(output, filteredConfidence);
            }

            public float[] TemporalFrom(Color bilateral)
            {
                return FilterTemporal(Radiance(m_Trace.x, m_Trace.y, bilateral), Weights(m_Trace.x, m_Trace.y, bilateral.a));
            }

            public float[] Upsample(bool reject)
            {
                int kernel = m_Shader.FindKernel("SSGIUpsample");
                m_Shader.SetInt("SSGI_FrameIndex", 0);
                if (reject)
                {
                    float farDepth = SystemInfo.usesReversedZBuffer ? 0.0f : 1.0f;
                    var depths = new Color[m_Width * m_Height];
                    for (int y = 0; y < m_Height; ++y)
                        for (int x = 0; x < m_Width; ++x)
                            depths[y * m_Width + x] = (x % 2 == 0 && y % 2 == 0) ? new Color(farDepth, 0, 0, 0) : m_Depth.GetPixel(x, y);
                    m_Depth.SetPixels(depths);
                    m_Depth.Apply(false, false);
                }
                BindSurface(kernel);
                var output = Target(m_Width,m_Height,GraphicsFormat.R32G32B32A32_SFloat);
                m_Shader.SetTexture(kernel,"SRV_Filtered",Radiance(m_Trace.x,m_Trace.y,new Color(.25f,.125f,.0625f,.6f)));
                m_Shader.SetTexture(kernel,"SRV_FilteredConfidence",Weights(m_Trace.x,m_Trace.y,0.6f));
                return ReadUpsample(kernel, output);
            }

            public float[] UpsampleRamp(int phase)
            {
                int kernel=m_Shader.FindKernel("SSGIUpsample");
                m_Shader.SetInt("SSGI_FrameIndex",phase);
                BindSurface(kernel);
                var texture = Track(ScreenSpaceRadianceTestUtility.Source(m_Trace.x, m_Trace.y,
                    (x, _) => new Color(Mathf.Min(x * 2 + (phase == 1 || phase == 2 ? 1 : 0), m_Width - 1) / 32f, 0, 0, 1)));
                var output=Target(m_Width,m_Height,GraphicsFormat.R32G32B32A32_SFloat);
                m_Shader.SetTexture(kernel,"SRV_Filtered",texture);
                m_Shader.SetTexture(kernel,"SRV_FilteredConfidence",Weights(m_Trace.x,m_Trace.y,1));
                return ReadUpsample(kernel, output);
            }

            private float[] ReadUpsample(int kernel, RenderTexture output)
            {
                RenderTexture confidence = Target(m_Width, m_Height, GraphicsFormat.R32_SFloat);
                m_Shader.SetTexture(kernel, "UAV_Output", output);
                m_Shader.SetTexture(kernel, "UAV_SSGIConfidence", confidence);
                DispatchFull(kernel);
                float[] color = Read(output, 4);
                float[] coverage = Read(confidence, 1);
                for (int i = 0; i < coverage.Length; i++)
                    color[4 * i + 3] = coverage[i];
                return color;
            }

            private void BindSurface(int kernel)
            {
                m_Shader.SetTexture(kernel, "SRV_DepthTexture", m_Depth);
                m_Shader.SetTexture(kernel, "SRV_GBufferB", m_GBufferB);
            }

            private void DispatchTrace(int kernel)
            {
                m_Shader.Dispatch(kernel, (m_Trace.x + 7) / 8, (m_Trace.y + 7) / 8, 1);
            }

            private void DispatchFull(int kernel)
            {
                m_Shader.Dispatch(kernel, (m_Width + 7) / 8, (m_Height + 7) / 8, 1);
            }

            private static Texture2D LoadTexture(string name)
            {
                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(k_Package + "Runtime/Resources/Textures/MonteCarlo/" + name + ".png");
                Assert.IsNotNull(texture, "Missing blue-noise texture " + name);
                return texture;
            }

            private static float[] Read(RenderTexture target, int channels)
            {
                AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(target);
                request.WaitForCompletion();
                Assert.IsFalse(request.hasError, target.name + " readback error");
                float[] values = request.GetData<float>().ToArray();
                Assert.AreEqual(target.width * target.height * channels, values.Length, target.name + " readback size");
                foreach (float value in values)
                    Assert.IsFalse(float.IsNaN(value) || float.IsInfinity(value), target.name + " must be finite.");
                return values;
            }

            private T Track<T>(T obj) where T : UnityEngine.Object
            {
                obj.hideFlags = HideFlags.HideAndDontSave;
                m_Objects.Add(obj);
                return obj;
            }

            private GraphicsBuffer Buffer(GraphicsBuffer.Target target, int count)
            {
                var buffer = new GraphicsBuffer(target, count, sizeof(uint));
                m_Buffers.Add(buffer);
                return buffer;
            }

            private RenderTexture Target(int width, int height, GraphicsFormat format)
            {
                var target = new RenderTexture(width, height, 0, format) { enableRandomWrite = true, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "SSGITest-" + format };
                Assert.IsTrue(target.Create(), "Cannot create " + format);
                return Track(target);
            }

            private Texture2D Radiance(int width, int height, Color value)
                => Track(ScreenSpaceRadianceTestUtility.Source(width, height, (_, _) => value));

            private Texture2D Weights(int width, int height, float value)
            {
                Texture2D texture = Track(ScreenSpaceRadianceTestUtility.ConfidenceSource(width, height));
                for (int mip = 0; mip < texture.mipmapCount; ++mip)
                {
                    int mw = Mathf.Max(1, width >> mip);
                    int mh = Mathf.Max(1, height >> mip);
                    var values = new float[mw * mh];
                    for (int i = 0; i < values.Length; ++i) values[i] = value;
                    ScreenSpaceRadianceTestUtility.WriteConfidence(texture, values, mip);
                }
                texture.Apply(false, false);
                return texture;
            }

            private Texture2D Solid(int width, int height, Color value, bool mips)
            {
                var texture = Track(new Texture2D(width, height, TextureFormat.RGBAFloat, mips, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp });
                for (int mip = 0; mip < texture.mipmapCount; ++mip)
                {
                    int count = Mathf.Max(1, width >> mip) * Mathf.Max(1, height >> mip);
                    var colors = new Color[count];
                    for (int i = 0; i < count; ++i) colors[i] = value;
                    texture.SetPixels(colors, mip);
                }
                texture.Apply(false, false);
                return texture;
            }

            public void Dispose()
            {
                m_View.Dispose();
                foreach (GraphicsBuffer buffer in m_Buffers) buffer.Release();
                foreach (UnityEngine.Object obj in m_Objects)
                {
                    if (obj is RenderTexture target) target.Release();
                    UnityEngine.Object.DestroyImmediate(obj);
                }
            }
        }
    }
}
