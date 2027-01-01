using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // Runs the production stochastic SSR kernels on one unobstructed plane facing a perspective camera. Reflected rays
    // leave toward the camera and must miss; the resolve then has zero confidence, the temporal filter starts a new
    // history, and every output is finite. Classification counts must cover every tile exactly once.
    public class StochasticSSRNumericTests
    {
        private const string k_Package = "Packages/com.infinity.render-pipeline/";
        private const string k_ShaderPath = k_Package + "Shaders/Pass/ScreenSpace/Compute_ScreenSpaceReflection.compute";

        private static void RequireGpu()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Compute shaders and async readback are required.");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("No graphics device.");
        }

        [TestCase(32, 32, false, 0.25f)]
        [TestCase(17, 19, true, 0.25f)]
        [TestCase(17, 19, false, 0.4f)]
        public void UnobstructedPlane_ClassifiesTracesMissesAndResolvesToZero(int width, int height, bool halfResolution, float roughness)
        {
            RequireGpu();
            using (var run = new Run(width, height, halfResolution, roughness))
            {
                uint[] args = run.Classify();
                int tiles = run.TileCount.x * run.TileCount.y;
                Assert.AreEqual(tiles, (int)args[0], "Every reflective tile is one indirect group.");
                Assert.AreEqual(1, (int)args[1]);
                Assert.AreEqual(1, (int)args[2]);
                // Linear roughness is 0.3: a 0.25 plane traces Hi-Z, a 0.4 plane traces linear. The class lives on the tile texture.
                uint expectedClass = roughness < 0.3f ? (uint)SSRPassUtilityData.ClassHiZ : (uint)SSRPassUtilityData.ClassLinear;
                foreach (uint tileClass in run.TileClasses())
                    Assert.AreEqual(expectedClass, tileClass);

                float[] rays = run.Trace();
                for (int i = 0; i < rays.Length; i += 4)
                {
                    Assert.IsFalse(float.IsNaN(rays[i + 3]) || float.IsInfinity(rays[i + 3]), "Ray record must be finite.");
                    Assert.AreEqual(0.0f, rays[i + 3], 1e-4f, "An unobstructed plane stores no hit distance.");
                }

                float[] resolved = run.Resolve();
                foreach (float value in resolved)
                    Assert.AreEqual(0.0f, value, 1e-6f, "Misses carry no radiance and no confidence.");

                float[] temporal = run.Temporal();
                foreach (float value in temporal)
                    Assert.AreEqual(0.0f, value, 1e-6f, "Rejected history on an unobstructed plane keeps zero radiance and confidence.");

                float[] spatial = run.Spatial(Color.clear);
                foreach (float value in spatial)
                    Assert.AreEqual(0.0f, value, 1e-6f);
            }
        }

        [Test]
        public void Resolve_HitEdgeFadeIsNotDilutedByAMiss()
        {
            RequireGpu();
            using (var run = new Run(8, 8, false, 0.25f))
            {
                var hit = ReflectionSample.PackRecord(new Vector4(1, 0, 0, 1), new Vector4(0, 0, 2, 1));
                var empty = ReflectionSample.PackRecord(new Vector4(0, 9, 0, 1), Vector4.zero);
                var otherHit = ReflectionSample.PackRecord(new Vector4(0, 1, 0, 1), new Vector4(1, 0, 1, 1));
                var miss = ReflectionSample.PackRecord(Vector4.zero, new Vector4(0, 0, 1, -1));

                Color kept = run.ResolveCenter(hit, empty);
                Assert.Greater(kept.r, 0.99f, "A facing-failed or invalid sample is empty and must not enter the estimator.");
                Assert.Less(kept.g, 0.01f);
                Assert.Greater(kept.a, 0.99f);

                Color withMiss = run.ResolveCenter(hit, miss);
                Assert.Greater(withMiss.r, 0.01f, "A miss stays in the denominator and does not erase the hit.");
                Assert.Less(withMiss.a, kept.a + 1e-4f, "A miss does not raise confidence.");

                Color split = run.ResolveCenter(hit, otherHit);
                Assert.Greater(split.r, 0.01f, "The red hit remains in the weighted estimate.");
                Assert.Greater(split.g, 0.001f, "The green hit remains in the weighted estimate.");
            }
        }

        [Test]
        public void Resolve_FarHitDistanceClampsInsideR16FloatRange()
        {
            RequireGpu();
            using (var run = new Run(8, 8, false, 0.25f))
            {
                var hugeHit = ReflectionSample.PackRecord(new Vector4(0.5f, 0.5f, 0.5f, 1), new Vector4(0, 0, 100000f, 1));
                run.ResolveCenter(hugeHit, default);
                float[] distances = run.ReadHitDistances();
                foreach (float d in distances)
                {
                    Assert.IsFalse(float.IsNaN(d) || float.IsInfinity(d), "R16_SFloat hit distance must stay finite.");
                    Assert.LessOrEqual(d, 60000.0f);
                }
            }
        }

        [Test]
        public void Resolve_FarRootKeepsItsDirection()
        {
            RequireGpu();
            using (var run = new Run(8, 8, false, 0.25f))
            {
                var empty = new ReflectionSample();
                Color farRoot = run.ResolveCenter(ReflectionSample.PackRecord(new Vector4(1, 0, 0, 1), new Vector4(0, 0, 3, 1)), empty);
                Assert.Greater(farRoot.r, 0.01f, "A hit along the normal stays in the estimate.");
                Assert.Greater(farRoot.a, 0.01f);
                Color nearRoot = run.ResolveCenter(ReflectionSample.PackRecord(new Vector4(1, 0, 0, 1), new Vector4(0, 0, -3, 1)), empty);
                Assert.Less(nearRoot.a, 0.01f, "The opposite root points into the surface and must not enter the estimator.");
            }
        }

        [Test]
        public void Resolve_NeighborHitUsesThatPixelsOrigin()
        {
            RequireGpu();
            using (var run = new Run(8, 8, false, 0.25f))
            {
                const int center = 4;
                Vector2Int neighbor = NeighborOffset(new Vector2(center + 0.5f, center + 0.5f), 3, 2, 2f);
                Assert.AreNotEqual(Vector2Int.zero, neighbor, "The reuse offset must leave the center pixel.");
                int nx = Mathf.Clamp(center + neighbor.x, 0, 7);
                int ny = Mathf.Clamp(center + neighbor.y, 0, 7);
                Matrix4x4 projection = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60, 1, 0.1f, 100), false);
                float planeDepth = PlaneDepth(projection, new Vector3(0, 0, -5));
                float nearDepth = PlaneDepth(projection, new Vector3(0, 0, -2));
                run.SetDepth(nx, ny, nearDepth);
                Vector3 receiver = WorldAt(center, center, 8, planeDepth, projection.inverse);
                Vector3 origin = WorldAt(nx, ny, 8, nearDepth, projection.inverse);
                Vector3 dirT = receiver + new Vector3(0, 0, 2) - origin;
                var records = new ReflectionSample[8 * 8 * 2];
                int centerIndex = (center * 8 + center) * 2;
                records[centerIndex] = ReflectionSample.PackRecord(new Vector4(0, 1, 0, 1), new Vector4(0, 0, 2, 1));
                records[(ny * 8 + nx) * 2] = ReflectionSample.PackRecord(new Vector4(1, 0, 0, 1), new Vector4(dirT.x, dirT.y, dirT.z, 1));
                Color mixed = run.ResolveRecords(records, 2, 2);
                Assert.Greater(mixed.r, 0.15f, "The neighbor hit must be rebuilt from that pixel's origin.");
                Assert.Greater(mixed.g, 0.15f, "The center hit must remain in the estimate.");
            }
        }

        [Test]
        public void Temporal_ClampsConfidenceAsWellAsColor()
        {
            RequireGpu();
            using (var run = new Run(8, 8, false, 0.25f))
            {
                Color mean = new Color(0.8f, 0.4f, 0.2f, 0.35f);
                Color dev = new Color(0.05f, 0.05f, 0.05f, 0.05f);
                Color history = new Color(0.8f, 0.4f, 0.2f, 1f);
                Color current = new Color(0f, 0f, 0f, 0.05f);
                Color output = run.TemporalClamp(history, current, mean, dev);
                Assert.AreEqual(current.a, output.a, 1e-3f, "Constant low-confidence neighborhood clamps history confidence to current.");
                Assert.AreEqual(0f, output.r, 1e-4f);
                Assert.AreEqual(0f, output.g, 1e-4f);
                Assert.AreEqual(0f, output.b, 1e-4f);
            }
        }

        [Test]
        public void Temporal_AttenuatesBrightCurrentSpike()
        {
            RequireGpu();
            using (var run = new Run(8, 8, false, 0.25f))
            {
                // Center pixel has a bright stochastic spike (2.0) while neighbors and history are steady at (0.2, 0.2, 0.2).
                Color history = new Color(0.2f, 0.2f, 0.2f, 1f);
                Color spike = new Color(2.0f, 2.0f, 2.0f, 1f);
                Color steady = new Color(0.2f, 0.2f, 0.2f, 1f);
                Color output = run.TemporalCenterSpike(history, spike, steady);
                Assert.Less(output.r, 0.6f, "Temporal accumulation must attenuate bright current spikes instead of peak-holding.");
                Assert.Greater(output.r, 0.19f, "Output remains bounded between history and spike.");
            }
        }

        [Test]
        public void Temporal_SingleFrameMissDecaysConfidenceGradually()
        {
            RequireGpu();
            using (var run = new Run(8, 8, false, 0.25f))
            {
                Color history = new Color(0.5f, 0.25f, 0.125f, 1f);
                Color miss = new Color(0f, 0f, 0f, 0f);
                Color output = run.TemporalClamp(history, miss, Color.clear, Color.clear);
                Assert.Greater(output.a, 0.8f, "A single-frame stochastic miss decays confidence gradually instead of zeroing history.");
                Assert.Greater(output.r, 0.35f, "Prior reflected radiance stays valid during a single-frame miss.");
            }
        }

        [Test]
        public void Temporal_ZeroVarianceHdrHitKeepsColorAndCoverage()
        {
            RequireGpu();
            using var run = new Run(8, 8, false, 0.25f);
            var current = new Color(2f, 2f, 2f, 0.5f);
            var prior = new Color(0.450f, 0.434f, 0.426f, 0.5f);
            Color output = run.ResolveThenAccumulate(current, prior);
            Assert.That(output.a, Is.EqualTo(current.a).Within(1f / 255f));
            for (int channel = 0; channel < 3; ++channel)
                Assert.That(output[channel], Is.EqualTo(current[channel] * output.a).Within(2f / 255f));
        }

        [Test]
        public void Temporal_DeadHistoryDoesNotBlackOutTheResolve()
        {
            RequireGpu();
            using (var run = new Run(8, 8, false, 0.25f))
            {
                Color mean = new Color(0.8f, 0.4f, 0.2f, 0.9f);
                Color dev = new Color(0.05f, 0.05f, 0.05f, 0.05f);
                Color history = new Color(0f, 0f, 0f, 0f);
                Color current = new Color(0.8f, 0.4f, 0.2f, 1f);
                Color output = run.TemporalClamp(history, current, mean, dev);
                Assert.AreEqual(current.r, output.r, 1e-3f, "A dead history must not cover this frame's hit.");
                Assert.AreEqual(current.g, output.g, 1e-3f);
                Assert.AreEqual(current.b, output.b, 1e-3f);
                Assert.AreEqual(current.a, output.a, 1e-3f);
            }
        }

        // History lives on: reprojected on screen with the receiver's normal and matching depth retains valid history.
        // Off-screen motion, a flipped normal (octahedron 1, 1 is -Z), or disoccluded depth rejects it back to zero.
        [TestCase(0f, 0f, 0f, false, true)]
        [TestCase(0f, 0f, 0.625f, false, false)]
        [TestCase(1f, 1f, 0f, false, false)]
        [TestCase(0f, 0f, 0f, true, false)]
        public void Temporal_KeepsHistoryOnlyOnScreenWithTheSameNormalAndDepth(float historyOctahedronX, float historyOctahedronY, float motionX, bool disoccludeDepth, bool expectRetained)
        {
            RequireGpu();
            using (var run = new Run(8, 8, false, 0.25f))
            {
                Color output = run.TemporalHistoryRetention(new Vector2(historyOctahedronX, historyOctahedronY), new Vector2(motionX, 0), disoccludeDepth);
                if (expectRetained)
                    Assert.Greater(output.r, 0.6f, "Valid history must survive single-frame miss when surface matches.");
                else
                    Assert.Less(output.r, 1e-4f, "Invalid reprojection/normal/depth must reject history.");
            }
        }

        [Test]
        public void Temporal_YCoCgClipNeverSpikesOnOppositeChromaRedGreen()
        {
            RequireGpu();
            using (var run = new Run(8, 8, false, 0.25f))
            {
                Color history = new Color(0f, 0f, 20f, 1f);
                Color output = run.TemporalCheckerboardRedGreen(history, 20f);
                Assert.IsFalse(float.IsNaN(output.r) || float.IsInfinity(output.r));
                Assert.IsFalse(float.IsNaN(output.g) || float.IsInfinity(output.g));
                Assert.IsFalse(float.IsNaN(output.b) || float.IsInfinity(output.b));
                float karisLuma = 0.25f * output.r + 0.5f * output.g + 0.25f * output.b;
                // Max neighbor Karis luma for (0, 20, 0) is 10; YCoCg + maxNeighborY cap must prevent > 4*maxNeighborY poles.
                Assert.LessOrEqual(karisLuma, 10.5f, "YCoCg clipping must prevent compressed-luma denominator pole explosion on saturated R+G.");
            }
        }

        [Test]
        public void Resolve_OccludedHitEmitsDirectionalOcclusionWithoutRadiance()
        {
            RequireGpu();
            using (var run = new Run(8, 8, false, 0.25f))
            {
                var occluded = ReflectionSample.PackRecord(Vector4.one, new Vector4(0, 0, 2, 1), 4u);
                Color resolved = run.ResolveCenter(occluded, default, out float resolvedOcc);
                Assert.Less(resolved.r, 1e-5f, "Occluded (backface/unshaded) hit emits zero shaded radiance.");
                Assert.Less(resolved.a, 1e-4f, "Occluded hit emits zero shaded confidence.");
                Assert.Greater(resolvedOcc, 0.99f, "Occluded hit emits full directional occlusion in G channel.");

                Color spatial = run.SpatialWithOcclusion(resolved, resolvedOcc, out float spatialOcc);
                Assert.Less(spatial.a, 1e-4f);
                Assert.Greater(spatialOcc, 0.95f, "Bilateral filter preserves directional occlusion.");
            }
        }

        [Test]
        public void Resolve_RoughnessFadeHandoffIsSmoothAtMaxRoughness()
        {
            RequireGpu();
            var hit = ReflectionSample.PackRecord(new Vector4(1, 1, 1, 1), new Vector4(0, 0, 2, 1));
            using (var runBelow = new Run(8, 8, false, 0.40f))
            using (var runMid = new Run(8, 8, false, 0.46f))
            using (var runAt = new Run(8, 8, false, 0.51f))
            {
                Color cBelow = runBelow.ResolveCenter(hit, default, out float oBelow);
                Color cMid = runMid.ResolveCenter(hit, default, out float oMid);
                Color cAt = runAt.ResolveCenter(hit, default, out float oAt);

                Assert.Greater(cBelow.a, 0.99f);
                Assert.Greater(oBelow, 0.99f);
                Assert.That(cMid.a, Is.InRange(0.15f, 0.85f), "Roughness fade smoothly attenuates confidence inside top 15% of MaxRoughness.");
                Assert.That(oMid, Is.EqualTo(cMid.a).Within(1f / 255f), "Roughness fade matches between confidence and directional occlusion.");
                Assert.Less(cAt.a, 1e-5f, "At/above MaxRoughness SSR hands off completely to the environment weighted by specular visibility.");
                Assert.Less(oAt, 1e-5f);
            }
        }

        [Test]
        public void RoughPlane_SkipsEveryTile()
        {
            RequireGpu();
            using (var run = new Run(24, 16, false, 0.9f))
            {
                uint[] args = run.Classify();
                Assert.AreEqual(0, (int)args[0], "A tile rougher than the cutoff is not traced.");
                foreach (uint tileClass in run.TileClasses())
                    Assert.AreEqual((uint)SSRPassUtilityData.ClassSkip, tileClass);
                foreach (float value in run.Rays())
                    Assert.AreEqual(0.0f, value, "Skipped tiles clear their ray records.");
            }
        }

        [Test]
        public void Spatial_PreservesConstantSignal()
        {
            RequireGpu();
            using (var run = new Run(19, 17, false, 0.4f))
            {
                float[] spatial = run.Spatial(new Color(0.18f, 0.18f, 0.18f, 0.7f));
                for (int i = 0; i < spatial.Length; i += 4)
                {
                    Assert.AreEqual(0.18f, spatial[i], 1e-3f, "Normalized radiance");
                    Assert.AreEqual(0.7f, spatial[i + 3], 0.6f / 255f, "Normalized confidence");
                }
            }
        }

        [Test]
        public void Spatial_HighVarianceSmoothsWithoutMissDarkening()
        {
            RequireGpu();
            using (var run = new Run(19, 17, false, 0.4f))
            {
                Color centerSpike = run.SpatialNoisyCenter(new Color(1.0f, 1.0f, 1.0f, 1.0f), new Color(0.2f, 0.2f, 0.2f, 1.0f), new Color(0f, 0f, 0f, 0f), 0.25f);
                Assert.Less(centerSpike.r, 0.55f, "High-variance A-Trous must attenuate stochastic spikes.");
                Assert.Greater(centerSpike.r, 0.18f, "Missed neighbors must not darken valid reflection radiance.");
            }
        }

        private static float Frac(float value) => value - Mathf.Floor(value);

        private static float PlaneDepth(Matrix4x4 projection, Vector3 view)
        {
            Vector4 clip = projection * new Vector4(view.x, view.y, view.z, 1);
            return clip.z / clip.w;
        }

        private static Vector3 WorldAt(int x, int y, int size, float rawDepth, Matrix4x4 inverseViewProj)
        {
            Vector3 ndc = new Vector3((x + 0.5f) / size * 2f - 1f, (y + 0.5f) / size * 2f - 1f, rawDepth);
            Vector4 world = inverseViewProj * new Vector4(ndc.x, ndc.y, ndc.z, 1);
            return new Vector3(world.x, world.y, world.z) / world.w;
        }

        private static Vector2Int NeighborOffset(Vector2 pixel, int frame, int sampleCount, float radius)
        {
            Vector2 uv = pixel + frame * new Vector2(47, 17) * 0.695f;
            Vector2 magic = new Vector2(0.06711056f, 0.00583715f);
            float noise = Frac(52.9829189f * Frac(Vector2.Dot(uv, magic)));
            float rotation = noise * Mathf.PI * 2f;
            float r = Mathf.Sqrt(1.5f / sampleCount) * radius;
            float theta = 2.39996323f + rotation;
            return new Vector2Int(Mathf.RoundToInt(Mathf.Cos(theta) * r), Mathf.RoundToInt(Mathf.Sin(theta) * r));
        }

        private struct ReflectionSample
        {
            public uint packedRgb;
            public uint packedDirection;
            public float hitDistance;
            public uint packedTail;

            public static ReflectionSample PackRecord(Vector4 radiance, Vector4 dirT, uint? explicitFlags = null)
            {
                uint flags = explicitFlags ?? (dirT.w > 0 ? 2u : dirT.w < 0 ? 1u : 0u);
                Vector3 offset = new Vector3(dirT.x, dirT.y, dirT.z);
                Vector3 direction = offset.sqrMagnitude > 1e-8f ? offset.normalized : Vector3.forward;
                float distance = (flags == 2 || flags == 4) ? offset.magnitude : 0;
                float pdf = Mathf.Abs(dirT.w) > 1e-8f ? 1f / Mathf.Abs(dirT.w) : 1f;
                Vector2 encoded = EncodeOct(direction);
                uint x = (uint)Mathf.Round(Mathf.Clamp01(encoded.x) * 65535f);
                uint y = (uint)Mathf.Round(Mathf.Clamp01(encoded.y) * 65535f);
                uint tail = Mathf.FloatToHalf(Mathf.Log(Mathf.Max(pdf, 1e-8f), 2f))
                    | ((uint)Mathf.Round(Mathf.Clamp01(radiance.w) * 255f) << 16)
                    | (flags << 24);
                return new ReflectionSample
                {
                    packedRgb = PackRgb(new Vector3(radiance.x, radiance.y, radiance.z)),
                    packedDirection = x | (y << 16),
                    hitDistance = distance,
                    packedTail = tail
                };
            }
        }

        private static Vector2 EncodeOct(Vector3 n)
        {
            n.Normalize();
            Vector2 oct = new Vector2(n.x, n.y) / (Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z));
            if (n.z <= 0)
                oct = new Vector2((1 - Mathf.Abs(oct.y)) * Mathf.Sign(oct.x), (1 - Mathf.Abs(oct.x)) * Mathf.Sign(oct.y));
            return oct * 0.5f + new Vector2(0.5f, 0.5f);
        }

        private static uint PackRgb(Vector3 rgb)
        {
            return Pack11(rgb.x) | (Pack11(rgb.y) << 11) | (Pack10(rgb.z) << 22);
        }

        private static uint Pack11(float value)
        {
            uint bits = BitConverter.ToUInt32(BitConverter.GetBytes(Mathf.Max(value, 0)), 0);
            uint exponent = (bits >> 23) & 0xFF;
            if (exponent <= 112) return 0;
            if (exponent >= 143) return 0x7C0;
            return ((exponent - 112) << 6) | ((bits & 0x7FFFFF) >> 17);
        }

        private static uint Pack10(float value)
        {
            uint bits = BitConverter.ToUInt32(BitConverter.GetBytes(Mathf.Max(value, 0)), 0);
            uint exponent = (bits >> 23) & 0xFF;
            if (exponent <= 112) return 0;
            if (exponent >= 143) return 0x3E0;
            return ((exponent - 112) << 5) | ((bits & 0x7FFFFF) >> 18);
        }

        private sealed class Run : IDisposable
        {
            private readonly List<UnityEngine.Object> m_Objects = new List<UnityEngine.Object>();
            private readonly List<GraphicsBuffer> m_Buffers = new List<GraphicsBuffer>();
            private readonly ComputeShader m_Shader;
            private readonly int m_Width, m_Height;
            private readonly Vector2Int m_Trace;
            private readonly GraphicsBuffer m_Args, m_TileList, m_Samples, m_RayCount, m_RayOffset;
            private readonly RenderTexture m_TileClass, m_RayHit, m_Resolved, m_ResolvedConfidence, m_HitDistance;
            private readonly Texture2D m_Depth, m_HistoryDepth, m_HiZ, m_GBufferA, m_GBufferB, m_HistoryGBufferB, m_Lighting, m_Motion;
            private readonly Texture2D m_HistoryRadiance, m_HistoryConfidence, m_TemporalColorMips, m_TemporalColorMipConfidence;
            private readonly float m_PlaneDepth;
            private readonly UniformBinding<ViewUniform> m_View;

            public Vector2Int TileCount { get; }

            public Run(int width, int height, bool halfResolution, float roughness)
            {
                var asset = AssetDatabase.LoadAssetAtPath<ComputeShader>(k_ShaderPath);
                Assert.IsNotNull(asset, "Missing production compute shader " + k_ShaderPath);
                m_Shader = Track(UnityEngine.Object.Instantiate(asset));
                m_Width = width;
                m_Height = height;
                Unity.Mathematics.int2 trace = ScreenSpaceTraceUtility.TraceSize(new Unity.Mathematics.int2(width, height), halfResolution);
                Unity.Mathematics.int2 tiles = ScreenSpaceTraceUtility.TileCount(trace);
                m_Trace = new Vector2Int(trace.x, trace.y);
                TileCount = new Vector2Int(tiles.x, tiles.y);

                Matrix4x4 projection = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60, (float)width / height, 0.1f, 100), false);
                Vector4 planeClip = projection * new Vector4(0, 0, -5, 1);
                float planeDepth = planeClip.z / planeClip.w;
                m_PlaneDepth = planeDepth;

                m_Depth = Solid(width, height, new Color(planeDepth, 0, 0, 0), false);
                m_HistoryDepth = Solid(width, height, new Color(planeDepth, 0, 0, 0), false);
                m_HiZ = Solid((width + 1) / 2, (height + 1) / 2, new Color(planeDepth, 0, 0, 0), true);
                m_GBufferA = Solid(width, height, new Color(0, 0, 0, roughness), false);
                m_GBufferB = Solid(width, height, new Color(0.5f, 0.5f, 0.0f, 0.5f), false);
                m_HistoryGBufferB = Solid(width, height, new Color(0.5f, 0.5f, 0.0f, 0.5f), false);
                m_Lighting = Solid(width, height, new Color(0.8f, 0.4f, 0.2f, 1), true);
                m_Motion = Solid(width, height, Color.clear, false);
                m_HistoryRadiance = Radiance(width, height, new Color(5, 5, 5, 1));
                m_HistoryConfidence = Confidence(width, height, 1);
                m_TemporalColorMips = Radiance(1, 1, Color.clear);
                m_TemporalColorMipConfidence = Track(ScreenSpaceRadianceTestUtility.ConfidenceSource(1, 1));
                ScreenSpaceRadianceTestUtility.WriteConfidence(m_TemporalColorMipConfidence, new[] { 0f }, 0);
                m_TemporalColorMipConfidence.Apply(false, false);

                m_Args = Buffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Structured, 3);
                m_TileList = Buffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, TileCount.x * TileCount.y));
                m_TileClass = Target(TileCount.x, TileCount.y, GraphicsFormat.R32_UInt);
                m_RayHit = Target(m_Trace.x, m_Trace.y, GraphicsFormat.R32G32B32A32_SFloat);
                m_Samples = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_Trace.x * m_Trace.y * 2, 16);
                m_RayCount = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_Trace.x * m_Trace.y, sizeof(uint));
                m_RayOffset = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_Trace.x * m_Trace.y, sizeof(uint));
                m_Buffers.Add(m_RayCount);
                m_Buffers.Add(m_RayOffset);
                m_Buffers.Add(m_Samples);
                m_Resolved = Track(ScreenSpaceRadianceTestUtility.Target(width, height));
                m_ResolvedConfidence = Track(ScreenSpaceRadianceTestUtility.ConfidenceOcclusion(width, height));
                m_HitDistance = Target(width, height, GraphicsFormat.R16_SFloat);

                ComputeShader s = m_Shader;
                s.SetVector("SSR_Resolution", new Vector4(width, height, 1.0f / width, 1.0f / height));
                s.SetVector("SSR_TraceResolution", new Vector4(m_Trace.x, m_Trace.y, 1.0f / m_Trace.x, 1.0f / m_Trace.y));
                s.SetInt("SSR_TraceScale", halfResolution ? 2 : 1);
                s.SetInt("SSR_FrameIndex", 3);
                s.SetFloat("SSR_MaxRoughness", 0.5f);
                s.SetFloat("SSR_EdgeFade", 0.05f);
                s.SetFloat("SSR_MirrorRoughness", 0.05f);
                s.SetFloat("SSR_LinearRoughness", 0.3f);
                s.SetFloat("SSR_BRDFBias", 0.7f);
                s.SetInt("SSR_HiZSteps", 16);
                s.SetInt("SSR_LinearSteps", 16);
                s.SetInt("SSR_BinarySteps", 4);
                s.SetInt("SSR_TraceFlags", 3);
                s.SetInt("SSR_ResolveSamples", 4);
                s.SetInt("SSR_Samples", 2);
                s.SetFloat("SSR_ResolveRadius", 2);
                s.SetFloat("SSR_TemporalWeight", 0.93f);
                s.SetFloat("SSR_TemporalClampScale", 1.25f);
                s.SetFloat("SSR_HistoryValid", 0);
                s.SetInt("SSR_DebugMode", 0);
                s.SetInt("SSR_SampleStride", 2);
                s.SetInt("SSR_Adaptive", 0);
                s.SetInt("SSR_RayBudget", (m_Trace.x * m_Trace.y * 3 + 1) / 2);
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

            public uint[] Classify()
            {
                m_Args.SetData(new uint[] { 0, 1, 1 });
                int kernel = m_Shader.FindKernel("SSRClassify");
                BindSurface(kernel);
                m_Shader.SetBuffer(kernel, "UAV_TileArgs", m_Args);
                m_Shader.SetBuffer(kernel, "UAV_TileList", m_TileList);
                m_Shader.SetTexture(kernel, "UAV_TileClass", m_TileClass);
                m_Shader.SetTexture(kernel, "UAV_RayHit", m_RayHit);
                m_Shader.SetBuffer(kernel, "UAV_Samples", m_Samples);
                m_Shader.SetBuffer(kernel, "UAV_RayCount", m_RayCount);
                m_Shader.SetBuffer(kernel, "UAV_RayOffset", m_RayOffset);
                m_Shader.SetTexture(kernel, "SRV_HistoryVariance", m_HitDistance);
                m_Shader.Dispatch(kernel, TileCount.x, TileCount.y, 1);
                var args = new uint[3];
                m_Args.GetData(args);
                return args;
            }

            public uint[] TileClasses()
            {
                AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(m_TileClass);
                request.WaitForCompletion();
                Assert.IsFalse(request.hasError, "Tile class readback error");
                uint[] values = request.GetData<uint>().ToArray();
                Assert.AreEqual(TileCount.x * TileCount.y, values.Length);
                return values;
            }

            public float[] Rays() => Read(m_RayHit, 4);

            public float[] Trace()
            {
                using (var cmd = new CommandBuffer())
                {
                    int kernel = m_Shader.FindKernel("SSRTrace");
                    BindSurface(kernel);
                    cmd.SetComputeBufferParam(m_Shader, kernel, "SRV_TileList", m_TileList);
                    cmd.SetComputeTextureParam(m_Shader, kernel, "SRV_TileClass", m_TileClass);
                    cmd.SetComputeTextureParam(m_Shader, kernel, "SRV_HiZClosestTexture", m_HiZ);
                    cmd.SetComputeTextureParam(m_Shader, kernel, "SRV_HiZFurthestTexture", m_HiZ);
                    cmd.SetComputeTextureParam(m_Shader, kernel, "_Ranking_Tile", LoadTexture("RankingTile256SPP"));
                    cmd.SetComputeTextureParam(m_Shader, kernel, "_Scrambled_Tile", LoadTexture("ScramblingTile256SPP"));
                    cmd.SetComputeTextureParam(m_Shader, kernel, "_ScrambledOwen_Noise", LoadTexture("ScrambledNoise_Owen"));
                    cmd.SetComputeTextureParam(m_Shader, kernel, "UAV_RayHit", m_RayHit);
                    cmd.SetComputeBufferParam(m_Shader, kernel, "UAV_Samples", m_Samples);
                    cmd.SetComputeBufferParam(m_Shader, kernel, "SRV_RayCount", m_RayCount);
                    cmd.SetComputeBufferParam(m_Shader, kernel, "SRV_RayOffset", m_RayOffset);
                    cmd.SetComputeTextureParam(m_Shader, kernel, "SRV_TemporalColor", m_Lighting);
                    cmd.SetComputeTextureParam(m_Shader, kernel, "SRV_TemporalColorMips", m_TemporalColorMips);
                    cmd.SetComputeTextureParam(m_Shader, kernel, "SRV_TemporalColorMipConfidence", m_TemporalColorMipConfidence);
                    cmd.SetComputeTextureParam(m_Shader, kernel, "SRV_HistoryDepthTexture", m_HistoryDepth);
                    cmd.SetComputeTextureParam(m_Shader, kernel, "SRV_MotionTexture", m_Motion);
                    m_Shader.SetInt("TemporalColorValid", 0);
                    m_Shader.SetInt("TemporalColorMipCount", m_Lighting.mipmapCount);
                    m_Shader.SetInt("TemporalColorHistoryDepthValid", 0);
                    m_Shader.SetVector("SRV_HistoryDepthTexture_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                    m_Shader.SetVector("TemporalColorResolution", new Vector4(m_Width, m_Height, 1f / m_Width, 1f / m_Height));
                    cmd.DispatchCompute(m_Shader, kernel, m_Args, 0);
                    Graphics.ExecuteCommandBuffer(cmd);
                }
                return Rays();
            }

            public float[] ReadHitDistances() => Read(m_HitDistance, 1);

            public float[] Resolve()
            {
                DispatchResolve();
                float[] hitDistance = Read(m_HitDistance, 1);
                foreach (float value in hitDistance) Assert.AreEqual(0.0f, value, "No hit, no hit distance.");
                return ScreenSpaceRadianceTestUtility.Read(m_Resolved, m_ResolvedConfidence);
            }

            public void SetDepth(int x, int y, float rawDepth)
            {
                m_Depth.SetPixel(x, y, new Color(rawDepth, 0, 0, 0));
                m_Depth.Apply(false, false);
            }

            public Color ResolveCenter(ReflectionSample first, ReflectionSample second) => ResolveCenter(first, second, out _);

            public Color ResolveCenter(ReflectionSample first, ReflectionSample second, out float centerOcclusion)
            {
                var records = new ReflectionSample[m_Trace.x * m_Trace.y * 2];
                int center = (m_Height / 2) * m_Trace.x + m_Width / 2;
                records[center * 2] = first;
                records[center * 2 + 1] = second;
                return ResolveRecords(records, 1, 2, out centerOcclusion);
            }

            public Color ResolveRecords(ReflectionSample[] records, int resolveSamples, int samples) => ResolveRecords(records, resolveSamples, samples, out _);

            public Color ResolveRecords(ReflectionSample[] records, int resolveSamples, int samples, out float centerOcclusion)
            {
                m_Shader.SetInt("SSR_ResolveSamples", resolveSamples);
                m_Shader.SetInt("SSR_Samples", samples);
                m_Shader.SetInt("SSR_SampleStride", samples);
                m_Samples.SetData(records);
                DispatchResolve();
                float[] resolved = ScreenSpaceRadianceTestUtility.ReadReflection(m_Resolved, m_ResolvedConfidence, out float[] occ);
                int pixel = (m_Height / 2) * m_Width + m_Width / 2;
                centerOcclusion = occ[pixel];
                int center = pixel * 4;
                return new Color(resolved[center], resolved[center + 1], resolved[center + 2], resolved[center + 3]);
            }

            private void DispatchResolve()
            {
                int kernel = m_Shader.FindKernel("SSRResolve");
                BindSurface(kernel);
                m_Shader.SetBuffer(kernel, "SRV_Samples", m_Samples);
                m_Shader.SetBuffer(kernel, "SRV_RayCount", m_RayCount);
                m_Shader.SetBuffer(kernel, "SRV_RayOffset", m_RayOffset);
                m_Shader.SetTexture(kernel, "UAV_Resolved", m_Resolved);
                m_Shader.SetTexture(kernel, "UAV_ResolvedConfidence", m_ResolvedConfidence);
                m_Shader.SetTexture(kernel, "UAV_HitDistance", m_HitDistance);
                DispatchFull(kernel);
            }

            public Color ResolveThenAccumulate(Color signal, Color history)
            {
                ResolveCenter(ReflectionSample.PackRecord(new Vector4(signal.r, signal.g, signal.b, signal.a), new Vector4(0, 0, 2, 1)), default);
                m_Shader.SetFloat("SSR_HistoryValid", 1);
                float[] values = DispatchTemporal(m_Resolved, m_ResolvedConfidence, Radiance(m_Width, m_Height, history), Confidence(m_Width, m_Height, history.a),
                    m_HistoryDepth, m_HistoryGBufferB, m_Motion);
                int index = CenterIndex();
                return new Color(values[index], values[index + 1], values[index + 2], values[index + 3]);
            }

            public Color TemporalClamp(Color history, Color current, Color mean, Color deviation)
            {
                m_Shader.SetFloat("SSR_HistoryValid", 1);
                float[] values = DispatchTemporal(Radiance(m_Width, m_Height, current), Confidence(m_Width, m_Height, current.a),
                    Radiance(m_Width, m_Height, history), Confidence(m_Width, m_Height, history.a), m_HistoryDepth, m_HistoryGBufferB, m_Motion);
                int center = CenterIndex();
                return new Color(values[center], values[center + 1], values[center + 2], values[center + 3]);
            }

            public Color TemporalCenterSpike(Color history, Color spike, Color neighbor)
            {
                m_Shader.SetFloat("SSR_HistoryValid", 1);
                int cx = m_Width / 2;
                int cy = m_Height / 2;
                Texture2D currentTex = Track(ScreenSpaceRadianceTestUtility.Source(m_Width, m_Height, (x, y) => (x == cx && y == cy) ? spike : neighbor));
                Texture2D currentConf = Track(ScreenSpaceRadianceTestUtility.ConfidenceOcclusionSource(m_Width, m_Height));
                var confVals = new Vector2[m_Width * m_Height];
                for (int y = 0; y < m_Height; ++y)
                    for (int x = 0; x < m_Width; ++x)
                    {
                        float c = (x == cx && y == cy) ? spike.a : neighbor.a;
                        confVals[y * m_Width + x] = new Vector2(c, c);
                    }
                ScreenSpaceRadianceTestUtility.WriteConfidenceOcclusion(currentConf, confVals, 0);
                currentConf.Apply(false, false);

                float[] values = DispatchTemporal(currentTex, currentConf,
                    Radiance(m_Width, m_Height, history), Confidence(m_Width, m_Height, history.a), m_HistoryDepth, m_HistoryGBufferB, m_Motion);
                int center = CenterIndex();
                return new Color(values[center], values[center + 1], values[center + 2], values[center + 3]);
            }

            public Color TemporalCheckerboardRedGreen(Color history, float intensity)
            {
                m_Shader.SetFloat("SSR_HistoryValid", 1);
                Color red = new Color(intensity, 0f, 0f, 1f);
                Color green = new Color(0f, intensity, 0f, 1f);
                Texture2D currentTex = Track(ScreenSpaceRadianceTestUtility.Source(m_Width, m_Height, (x, y) => ((x + y) & 1) == 0 ? red : green));
                float[] values = DispatchTemporal(currentTex, Confidence(m_Width, m_Height, 1f),
                    Radiance(m_Width, m_Height, history), Confidence(m_Width, m_Height, history.a), m_HistoryDepth, m_HistoryGBufferB, m_Motion);
                int center = CenterIndex();
                return new Color(values[center], values[center + 1], values[center + 2], values[center + 3]);
            }

            public Color TemporalHistoryRetention(Vector2 historyOctahedron, Vector2 motion, bool disoccludeDepth = false)
            {
                m_Shader.SetFloat("SSR_HistoryValid", 1);
                Texture2D historyGBufferB = Solid(m_Width, m_Height, new Color(historyOctahedron.x * 0.5f + 0.5f, historyOctahedron.y * 0.5f + 0.5f, 0f, 0.5f), false);
                Matrix4x4 projection = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60, (float)m_Width / m_Height, 0.1f, 100), false);
                Vector4 disoccludedClip = projection * new Vector4(0, 0, -2, 1);
                Texture2D historyDepth = disoccludeDepth ? Solid(m_Width, m_Height, new Color(disoccludedClip.z / disoccludedClip.w, 0, 0, 0), false) : m_HistoryDepth;
                Color sample = new Color(0.8f, 0.4f, 0.2f, 1);
                Texture surfaceMotion = Solid(m_Width, m_Height, new Color(motion.x, motion.y, 0, 0), false);
                float[] values = DispatchTemporal(Radiance(m_Width, m_Height, Color.clear), Confidence(m_Width, m_Height, 0f),
                    Radiance(m_Width, m_Height, sample), Confidence(m_Width, m_Height, sample.a), historyDepth, historyGBufferB, surfaceMotion);
                int center = CenterIndex();
                return new Color(values[center], values[center + 1], values[center + 2], values[center + 3]);
            }

            public float[] Temporal()
            {
                float[] values = DispatchTemporal(m_Resolved, m_ResolvedConfidence,
                    m_HistoryRadiance, m_HistoryConfidence, m_HistoryDepth, m_HistoryGBufferB, m_Motion);
                return values;
            }

            private float[] DispatchTemporal(Texture resolved, Texture resolvedConfidence, Texture history, Texture historyConfidence,
                Texture historyDepth, Texture historyGBufferB, Texture motion)
            {
                RenderTexture temporal = Track(ScreenSpaceRadianceTestUtility.Target(m_Width, m_Height));
                RenderTexture temporalConfidence = Track(ScreenSpaceRadianceTestUtility.ConfidenceOcclusion(m_Width, m_Height));
                int kernel = m_Shader.FindKernel("SSRTemporal");
                BindSurface(kernel);
                m_Shader.SetTexture(kernel, "SRV_Resolved", resolved);
                m_Shader.SetTexture(kernel, "SRV_ResolvedConfidence", resolvedConfidence);
                m_Shader.SetTexture(kernel, "SRV_HitDistance", m_HitDistance);
                m_Shader.SetTexture(kernel, "SRV_HistoryVariance", Solid(m_Width, m_Height, Color.clear, false));
                m_Shader.SetTexture(kernel, "UAV_Variance", Target(m_Width, m_Height, GraphicsFormat.R8_UNorm));
                m_Shader.SetTexture(kernel, "SRV_MotionTexture", motion);
                m_Shader.SetTexture(kernel, "SRV_HistoryDepthTexture", historyDepth);
                m_Shader.SetTexture(kernel, "SRV_HistoryGBufferTextureB", historyGBufferB);
                m_Shader.SetTexture(kernel, "SRV_HistoryRadiance", history);
                m_Shader.SetTexture(kernel, "SRV_HistoryRadianceConfidence", historyConfidence);
                m_Shader.SetVector("SRV_HistoryDepthTexture_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                m_Shader.SetVector("SRV_HistoryGBufferTextureB_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                m_Shader.SetVector("SRV_HistoryRadiance_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                m_Shader.SetVector("SRV_HistoryRadianceConfidence_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                m_Shader.SetVector("SRV_HistoryVariance_InfinityView", new Vector4(m_Width, m_Height, m_Width, m_Height));
                m_Shader.SetTexture(kernel, "UAV_Temporal", temporal);
                m_Shader.SetTexture(kernel, "UAV_TemporalConfidence", temporalConfidence);
                DispatchFull(kernel);
                return ScreenSpaceRadianceTestUtility.Read(temporal, temporalConfidence);
            }

            private int CenterIndex() => ((m_Height / 2) * m_Width + m_Width / 2) * 4;

            public float[] Spatial(Color input)
            {
                RenderTexture output = Track(ScreenSpaceRadianceTestUtility.Target(m_Width, m_Height));
                RenderTexture outputConfidence = Track(ScreenSpaceRadianceTestUtility.ConfidenceOcclusion(m_Width, m_Height));
                RenderTexture outVariance = Target(m_Width, m_Height, GraphicsFormat.R8_UNorm);
                int kernel = m_Shader.FindKernel("SSRBilateral");
                BindSurface(kernel);
                m_Shader.SetInt("SSR_SpatialStep", 1);
                m_Shader.SetTexture(kernel, "SRV_Temporal", Radiance(m_Width, m_Height, input));
                m_Shader.SetTexture(kernel, "SRV_TemporalConfidence", Confidence(m_Width, m_Height, input.a));
                m_Shader.SetTexture(kernel, "SRV_Variance", Solid(m_Width, m_Height, Color.clear, false));
                m_Shader.SetTexture(kernel, "UAV_Output", output);
                m_Shader.SetTexture(kernel, "UAV_OutputConfidence", outputConfidence);
                m_Shader.SetTexture(kernel, "UAV_Variance", outVariance);
                DispatchFull(kernel);
                return ScreenSpaceRadianceTestUtility.Read(output, outputConfidence);
            }

            public Color SpatialWithOcclusion(Color input, float occlusion, out float centerOcclusion)
            {
                RenderTexture output = Track(ScreenSpaceRadianceTestUtility.Target(m_Width, m_Height));
                RenderTexture outputConfidence = Track(ScreenSpaceRadianceTestUtility.ConfidenceOcclusion(m_Width, m_Height));
                RenderTexture outVariance = Target(m_Width, m_Height, GraphicsFormat.R8_UNorm);
                Texture2D confTex = Track(ScreenSpaceRadianceTestUtility.ConfidenceOcclusionSource(m_Width, m_Height));
                var confVals = new Vector2[m_Width * m_Height];
                Array.Fill(confVals, new Vector2(input.a, occlusion));
                ScreenSpaceRadianceTestUtility.WriteConfidenceOcclusion(confTex, confVals, 0);
                confTex.Apply(false, false);

                int kernel = m_Shader.FindKernel("SSRBilateral");
                BindSurface(kernel);
                m_Shader.SetInt("SSR_SpatialStep", 1);
                m_Shader.SetTexture(kernel, "SRV_Temporal", Radiance(m_Width, m_Height, input));
                m_Shader.SetTexture(kernel, "SRV_TemporalConfidence", confTex);
                m_Shader.SetTexture(kernel, "SRV_Variance", Solid(m_Width, m_Height, new Color(0.25f, 0, 0, 0), false));
                m_Shader.SetTexture(kernel, "UAV_Output", output);
                m_Shader.SetTexture(kernel, "UAV_OutputConfidence", outputConfidence);
                m_Shader.SetTexture(kernel, "UAV_Variance", outVariance);
                DispatchFull(kernel);
                float[] values = ScreenSpaceRadianceTestUtility.ReadReflection(output, outputConfidence, out float[] occ);
                int pixel = (m_Height / 2) * m_Width + m_Width / 2;
                centerOcclusion = occ[pixel];
                int centerIdx = pixel * 4;
                return new Color(values[centerIdx], values[centerIdx + 1], values[centerIdx + 2], values[centerIdx + 3]);
            }

            public Color SpatialNoisyCenter(Color center, Color hitNeighbor, Color missNeighbor, float variance)
            {
                RenderTexture output = Track(ScreenSpaceRadianceTestUtility.Target(m_Width, m_Height));
                RenderTexture outputConfidence = Track(ScreenSpaceRadianceTestUtility.ConfidenceOcclusion(m_Width, m_Height));
                RenderTexture outVariance = Target(m_Width, m_Height, GraphicsFormat.R8_UNorm);
                int cx = m_Width / 2;
                int cy = m_Height / 2;
                Texture2D radTex = Track(ScreenSpaceRadianceTestUtility.Source(m_Width, m_Height, (x, y) =>
                    (x == cx && y == cy) ? center : ((x + y) % 2 == 0 ? hitNeighbor : missNeighbor)));
                Texture2D confTex = Track(ScreenSpaceRadianceTestUtility.ConfidenceOcclusionSource(m_Width, m_Height));
                var confVals = new Vector2[m_Width * m_Height];
                for (int y = 0; y < m_Height; ++y)
                    for (int x = 0; x < m_Width; ++x)
                    {
                        float c = (x == cx && y == cy) ? center.a : ((x + y) % 2 == 0 ? hitNeighbor.a : missNeighbor.a);
                        confVals[y * m_Width + x] = new Vector2(c, c);
                    }
                ScreenSpaceRadianceTestUtility.WriteConfidenceOcclusion(confTex, confVals, 0);
                confTex.Apply(false, false);

                int kernel = m_Shader.FindKernel("SSRBilateral");
                BindSurface(kernel);
                m_Shader.SetInt("SSR_SpatialStep", 1);
                m_Shader.SetTexture(kernel, "SRV_Temporal", radTex);
                m_Shader.SetTexture(kernel, "SRV_TemporalConfidence", confTex);
                m_Shader.SetTexture(kernel, "SRV_Variance", Solid(m_Width, m_Height, new Color(variance, 0, 0, 0), false));
                m_Shader.SetTexture(kernel, "UAV_Output", output);
                m_Shader.SetTexture(kernel, "UAV_OutputConfidence", outputConfidence);
                m_Shader.SetTexture(kernel, "UAV_Variance", outVariance);
                DispatchFull(kernel);
                float[] values = ScreenSpaceRadianceTestUtility.Read(output, outputConfidence);
                int centerIdx = CenterIndex();
                return new Color(values[centerIdx], values[centerIdx + 1], values[centerIdx + 2], values[centerIdx + 3]);
            }

            private void BindSurface(int kernel)
            {
                m_Shader.SetTexture(kernel, "SRV_DepthTexture", m_Depth);
                m_Shader.SetTexture(kernel, "SRV_GBufferA", m_GBufferA);
                m_Shader.SetTexture(kernel, "SRV_GBufferB", m_GBufferB);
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
                float[] values;
                if (target.graphicsFormat == GraphicsFormat.R16_SFloat)
                {
                    var halfs = request.GetData<Unity.Mathematics.half>();
                    values = new float[halfs.Length];
                    for (int i = 0; i < halfs.Length; ++i) values[i] = (float)halfs[i];
                }
                else
                {
                    values = request.GetData<float>().ToArray();
                }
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
                var target = new RenderTexture(width, height, 0, format) { enableRandomWrite = true, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "SSRTest-" + format };
                Assert.IsTrue(target.Create(), "Cannot create " + format);
                return Track(target);
            }

            private Texture2D Radiance(int width, int height, Color value)
                => Track(ScreenSpaceRadianceTestUtility.Source(width, height, (_, _) => value));

            private Texture2D Confidence(int width, int height, float value)
            {
                Texture2D texture = Track(ScreenSpaceRadianceTestUtility.ConfidenceOcclusionSource(width, height));
                var values = new Vector2[width * height];
                Array.Fill(values, new Vector2(value, value));
                ScreenSpaceRadianceTestUtility.WriteConfidenceOcclusion(texture, values, 0);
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
