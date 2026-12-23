using System;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // Synthetic depth, closest and furthest pyramids. Hi-Z and the 2D march must agree, and the trace flags must
    // change the result. Rays end at the near/far planes and the screen edge.
    public class ScreenSpaceTraceContractGpuTests
    {
        private const int Size = 64;
        private const string ShaderPath = "Packages/com.infinity.render-pipeline/Tests/Editor/Shaders/ScreenSpaceTraceContract.compute";

        [Test]
        public void Plane_HiZAndLinearAgreeWithinOneTexel()
        {
            float surface = ProjectedDepth(new Vector3(0, 0, -5));
            float[] depth = Fill(surface);
            Vector4[] hit = Trace(depth, new Vector3(0, 0, -2), new Vector3(0, 0, -1), 3);
            AssertHit(hit[0], surface);
            AssertHit(hit[1], surface);
            Assert.That(hit[1].x, Is.EqualTo(hit[0].x).Within(1f / Size));
            Assert.That(hit[1].y, Is.EqualTo(hit[0].y).Within(1f / Size));
        }

        [Test]
        public void Occluder_TraceBehindPassesItAndOtherwiseMisses()
        {
            float near = ProjectedDepth(new Vector3(0, 0, -2));
            float farWall = ProjectedDepth(new Vector3(0, 0, -6));
            float[] blocked = new float[Size * Size];
            for (int i = 0; i < blocked.Length; ++i) blocked[i] = i % Size < Size / 2 ? near : farWall;

            Vector3 origin = new Vector3(-0.35f, 0, -4);
            Vector3 direction = new Vector3(0.45f, 0, -1);
            Vector4[] closed = Trace(blocked, origin, direction, 0);
            Assert.AreEqual(0, closed[0].w, "Hi-Z stops behind the occluder when trace-behind is off.");
            Assert.AreEqual(0, closed[1].w, "Linear stops behind the occluder when trace-behind is off.");
            Vector4[] passed = Trace(blocked, origin, direction, 3);
            AssertHit(passed[0], farWall);
            AssertHit(passed[1], farWall);
            Assert.Greater(passed[0].x, 0.5f, "The hit is on the far wall, past the occluder.");
        }

        [Test]
        public void Silhouette_TraceBehindHitsTheFarWallNotTheEdge()
        {
            float sky = SystemInfo.usesReversedZBuffer ? 0 : 1;
            float bar = ProjectedDepth(new Vector3(0, 0, -2));
            float wall = ProjectedDepth(new Vector3(0, 0, -6));
            float[] depth = Fill(sky);
            for (int y = 0; y < Size; ++y)
            {
                for (int x = 30; x <= 33; ++x) depth[y * Size + x] = bar;
                for (int x = 36; x < Size; ++x) depth[y * Size + x] = wall;
            }
            Vector3 origin = new Vector3(-0.35f, 0, -4);
            Vector3 direction = new Vector3(0.45f, 0, -1).normalized;
            AssertSilhouette(depth, origin, direction, false);
            AssertSilhouette(depth, origin, direction, true);
        }

        private static void AssertSilhouette(float[] depth, Vector3 origin, Vector3 direction, bool relative)
        {
            float wall = ProjectedDepth(new Vector3(0, 0, -6));
            Vector4[] hit = Trace(depth, origin, direction, 3, relative);
            string mode = relative ? "relative " : "planar ";
            Assert.AreEqual(1, hit[0].w, mode + "Hi-Z " + hit[0] + " linear " + hit[1]);
            AssertHit(hit[0], wall);
            Assert.Greater(hit[0].x, 36f / Size, mode + "Hi-Z passes the foreground edge.");
            AssertHit(hit[1], wall);
            Assert.Greater(hit[1].x, 36f / Size, mode + "Linear does not accept the silhouette as a hit.");
        }

        [Test]
        public void GrazingPlane_BothModesHitTheRecedingSurface()
        {
            float nearRaw = ProjectedDepth(new Vector3(0, 0, -2.5f));
            float farRaw = ProjectedDepth(new Vector3(0, 0, -8f));
            float[] depth = new float[Size * Size];
            for (int x = 0; x < Size; ++x)
            {
                float raw = Mathf.Lerp(nearRaw, farRaw, x / (float)(Size - 1));
                for (int y = 0; y < Size; ++y) depth[y * Size + x] = raw;
            }
            Vector3 origin = ViewAtRaw(6, RawCloser(Mathf.Lerp(nearRaw, farRaw, 6f / (Size - 1)), 0.97f));
            Vector3 target = ViewAtRaw(58, Mathf.Lerp(nearRaw, farRaw, 58f / (Size - 1)));
            Vector3 direction = (target - origin).normalized;
            foreach (bool relative in new[] { false, true })
            {
                Vector4[] hit = Trace(depth, origin, direction, 3, relative);
                string mode = relative ? "relative" : "planar";
                AssertHit(hit[0], depth[RampIndex(hit[0])]);
                AssertHit(hit[1], depth[RampIndex(hit[1])]);
                Assert.Greater(hit[0].x * Size, 8f, mode + " Hi-Z " + hit[0]);
                Assert.Greater(hit[1].x * Size, 8f, mode + " linear " + hit[1]);
            }
        }

        [Test]
        public void ThinRod_PlanarModeDoesNotCatchTheEdge()
        {
            float sky = SystemInfo.usesReversedZBuffer ? 0 : 1;
            float bar = ProjectedDepth(new Vector3(0, 0, -2));
            float[] depth = Fill(sky);
            for (int y = 0; y < Size; ++y) depth[y * Size + 32] = bar;
            Vector3 origin = new Vector3(-0.35f, 0, -4);
            Vector3 direction = new Vector3(0.45f, 0, -1).normalized;
            Vector4[] planar = Trace(depth, origin, direction, 3, false);
            AssertNotOnRod(planar[0], bar, "Planar Hi-Z");
            AssertNotOnRod(planar[1], bar, "Planar linear");
            Vector4[] relative = Trace(depth, origin, direction, 3, true);
            Assert.IsFalse(float.IsNaN(relative[0].w) || float.IsNaN(relative[1].w));
        }

        private static void AssertNotOnRod(Vector4 hit, float bar, string label)
        {
            if (hit.w <= 0) return;
            Assert.That(Mathf.Abs(hit.z - bar), Is.GreaterThan(1e-3f), label + " thickened the rod " + hit);
            Assert.AreNotEqual(32, Mathf.RoundToInt(hit.x * Size - 0.5f), label + " landed on the rod texel " + hit);
        }

        [Test]
        public void TowardRay_RequiresItsFlag()
        {
            float surface = ProjectedDepth(new Vector3(0, 0, -2.5f));
            Vector3 origin = new Vector3(0, 0, -4);
            Vector3 direction = new Vector3(0.2f, 0, 1);
            Vector4[] closed = Trace(Fill(surface), origin, direction, 1);
            Assert.AreEqual(0, closed[0].w);
            Assert.AreEqual(0, closed[1].w);
            Vector4[] open = Trace(Fill(surface), origin, direction, 3);
            AssertHit(open[0], surface);
            AssertHit(open[1], surface);
        }

        [Test]
        public void Ray_ReachesTheScreenEdge()
        {
            float far = SystemInfo.usesReversedZBuffer ? 0 : 1;
            float[] depth = Fill(far);
            Vector3 origin = new Vector3(-0.4f, 0, -3);
            Vector3 direction = new Vector3(1, 0, -0.05f).normalized;
            Matrix4x4 projection = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60, 1, 0.1f, 100), false);
            float edgeDepth = 0;
            bool placed = false;
            for (int step = 1; step < 800 && !placed; ++step)
            {
                Vector3 point = origin + direction * (step * 0.02f);
                Vector4 clip = projection * new Vector4(point.x, point.y, point.z, 1);
                if (clip.w <= 0.01f) break;
                float u = clip.x / clip.w * 0.5f + 0.5f;
                float v = clip.y / clip.w * 0.5f + 0.5f;
                if (u < (Size - 4f) / Size || u >= 1 || v < 0 || v >= 1) continue;
                edgeDepth = clip.z / clip.w;
                int y = Mathf.Clamp((int)(v * Size), 0, Size - 1);
                for (int x = Size - 4; x < Size; ++x)
                    depth[y * Size + x] = edgeDepth;
                placed = true;
            }
            Assert.IsTrue(placed, "The ray must cross the screen edge inside the frustum.");
            Vector4[] hit = Trace(depth, origin, direction, 3);
            AssertHit(hit[0], edgeDepth);
            Assert.Greater(hit[0].x, 0.9f, "Hi-Z reaches the screen edge.");
            AssertHit(hit[1], edgeDepth);
            Assert.Greater(hit[1].x, 0.9f, "Linear reaches the screen edge.");
        }

        [Test]
        public void TowardRay_AcrossEmptyRoomHitsSideWall()
        {
            float backWall = ProjectedDepth(new Vector3(0, 0, -20));
            float sideWall = ProjectedDepth(new Vector3(0, 0, -7));
            float[] depth = new float[Size * Size];
            for (int y = 0; y < Size; ++y)
                for (int x = 0; x < Size; ++x)
                    depth[y * Size + x] = x <= 24 ? sideWall : backWall;

            Vector3 origin = new Vector3(2.5f, 0, -10);
            Vector3 direction = (new Vector3(-2.0f, 0, -7) - origin).normalized;
            Vector4[] hit = Trace(depth, origin, direction, 3, true, budget: 12);
            AssertHit(hit[0], sideWall);
            Assert.LessOrEqual(hit[0].x, 24.5f / Size, "Toward ray skips empty air via Hi-Z and hits the side wall within 12 steps.");
            AssertHit(hit[1], sideWall);
        }

        [Test]
        public void SteppedWall_HitsWithinRelativeThickness()
        {
            float sky = SystemInfo.usesReversedZBuffer ? 0 : 1;
            float depthA = ProjectedDepth(new Vector3(0, 0, -5.0f));
            float depthB = ProjectedDepth(new Vector3(0, 0, -5.12f));
            float[] depth = Fill(sky);
            for (int y = 0; y < Size; ++y)
                for (int x = 32; x < Size; ++x)
                    depth[y * Size + x] = (x & 1) == 0 ? depthA : depthB;

            Vector3 origin = new Vector3(-1.5f, 0, -4.5f);
            Vector3 direction = (new Vector3(1.5f, 0, -5.2f) - origin).normalized;
            Vector4[] hit = Trace(depth, origin, direction, 3, relativeThickness: 0.06f);
            Assert.AreEqual(1, hit[0].w, "Hi-Z catches non-colinear stepped surface within relative thickness.");
            Assert.AreEqual(1, hit[1].w, "Linear catches non-colinear stepped surface within relative thickness.");
        }

        [Test]
        public void LowStepBudget_LongOpenHiZAndCoarseLinearTiltedWallStillHit()
        {
            float farWall = ProjectedDepth(new Vector3(0, 0, -18f));
            float sideWall = ProjectedDepth(new Vector3(0, 0, -6f));
            float[] openDepth = new float[Size * Size];
            for (int y = 0; y < Size; ++y)
            {
                for (int x = 0; x < Size; ++x)
                {
                    openDepth[y * Size + x] = x >= 56 ? sideWall : farWall;
                }
            }
            Vector3 openOrigin = new Vector3(-2.5f, 0, -6.0f);
            Vector3 openTarget = ViewAtRaw(59, sideWall);
            Vector4[] openHit = Trace(openDepth, openOrigin, (openTarget - openOrigin).normalized, 3, relative: true, budget: 8, steps: 8, relativeThickness: 0.025f);
            AssertHit(openHit[0], sideWall);
            Assert.Greater(openHit[0].x, 55f / Size, "Hi-Z must cross the open room within budget=8.");

            // Tilted wall facing the camera: a large linear stride crosses from cls==0 to cls==2 without landing on cls==1.
            float nearWall = ProjectedDepth(new Vector3(0, 0, -3.5f));
            float backWall = ProjectedDepth(new Vector3(0, 0, -7.5f));
            float[] tiltedDepth = new float[Size * Size];
            for (int x = 0; x < Size; ++x)
            {
                float d = Mathf.Lerp(backWall, nearWall, x / (float)(Size - 1));
                for (int y = 0; y < Size; ++y)
                {
                    tiltedDepth[y * Size + x] = d;
                }
            }
            Vector3 wallOrigin = ViewAtRaw(8, ProjectedDepth(new Vector3(0, 0, -4.0f)));
            Vector3 wallTarget = ViewAtRaw(50, ProjectedDepth(new Vector3(0, 0, -5.2f)));
            Vector4[] linearHit = Trace(tiltedDepth, wallOrigin, (wallTarget - wallOrigin).normalized, 0, relative: true, budget: 8, steps: 8, relativeThickness: 0.025f);
            Assert.AreEqual(1, linearHit[1].w, "Low-step Linear march must refine crossing onto camera-facing tilted wall.");
            AssertHit(linearHit[1], tiltedDepth[RampIndex(linearHit[1])]);
        }

        [Test]
        public void LongGrazingWithForegroundOccluders_LowAndHighBudgetHitSameFarWall()
        {
            const int width = 1024;
            const int height = 64;
            float aspect = (float)width / height;
            float nearFloor = ProjectedDepth(new Vector3(0, 0, -2.5f), aspect);
            float farFloor = ProjectedDepth(new Vector3(0, 0, -16.0f), aspect);
            float pillar = ProjectedDepth(new Vector3(0, 0, -2.0f), aspect);
            float farWall = ProjectedDepth(new Vector3(0, 0, -14.0f), aspect);
            float[] depth = new float[width * height];
            for (int x = 0; x < width; ++x)
            {
                float d;
                if (x >= 875)
                    d = farWall;
                else if ((x >= 150 && x < 190) || (x >= 375 && x < 420) || (x >= 600 && x < 645))
                    d = pillar;
                else
                    d = Mathf.Lerp(nearFloor, farFloor, x / 875f);
                for (int y = 0; y < height; ++y)
                    depth[y * width + x] = d;
            }

            Vector3 origin = ViewAtRaw(20, RawCloser(Mathf.Lerp(nearFloor, farFloor, 20f / 875f), 0.96f), width, height);
            Vector3 target = ViewAtRaw(1023, ProjectedDepth(new Vector3(0, 0, -16.5f), aspect), width, height);
            Vector3 direction = (target - origin).normalized;

            foreach (float thickness in new[] { 0.06f, 0.025f })
            foreach (float jitter in new[] { 0.0f, 0.37f, 0.73f })
            {
                Vector4[] hit8 = TraceSized(depth, width, height, origin, direction, 3, jitter, budget: 8, relativeThickness: thickness);
                Vector4[] hit12 = TraceSized(depth, width, height, origin, direction, 3, jitter, budget: 12, relativeThickness: thickness);
                Vector4[] hit41 = TraceSized(depth, width, height, origin, direction, 3, jitter, budget: 41, relativeThickness: thickness);

                AssertHitSized(hit8[0], farWall, width, height);
                AssertHitSized(hit12[0], farWall, width, height);
                AssertHitSized(hit41[0], farWall, width, height);
                Assert.AreEqual(0f, hit8[2].x, 0.1f, $"budget=8 thickness={thickness} jitter={jitter} must exit with HIT.");
                Assert.AreEqual(0f, hit12[2].x, 0.1f, $"budget=12 thickness={thickness} jitter={jitter} must exit with HIT.");
                Assert.AreEqual(0f, hit41[2].x, 0.1f, $"budget=41 thickness={thickness} jitter={jitter} must exit with HIT.");
                Assert.GreaterOrEqual(hit12[0].x, 875f / width);
                Assert.That(hit12[0].x, Is.EqualTo(hit41[0].x).Within(2f / width),
                    $"Macro far-wall hit must align between budget=12 and budget=41 (thickness={thickness} jitter={jitter}).");
            }
        }

        [Test]
        public void LongGrazingFloorToSky_LowBudgetReachesScreenEdgeWithoutFalseSelfHit()
        {
            const int width = 1024;
            const int height = 64;
            float aspect = (float)width / height;

            // Away grazing floor across 1000+ pixels with no wall.
            float nearFloor = ProjectedDepth(new Vector3(0, 0, -2.5f), aspect);
            float farFloor = ProjectedDepth(new Vector3(0, 0, -16.0f), aspect);
            float[] awayDepth = new float[width * height];
            for (int x = 0; x < width; ++x)
            {
                float d = Mathf.Lerp(nearFloor, farFloor, x / (float)(width - 1));
                for (int y = 0; y < height; ++y) awayDepth[y * width + x] = d;
            }
            Vector3 awayOrigin = ViewAtRaw(20, RawCloser(awayDepth[20], 0.96f), width, height);
            Vector3 awayTarget = ViewAtRaw(1023, RawCloser(awayDepth[1023], 0.96f), width, height);
            Vector3 awayDir = (awayTarget - awayOrigin).normalized;

            foreach (int budget in new[] { 12, 41 })
            {
                Vector4[] res = TraceSized(awayDepth, width, height, awayOrigin, awayDir, 3, 0.37f, budget: budget, relativeThickness: 0.06f);
                Assert.AreEqual(0f, res[0].w, $"Away grazing floor must not self-hit at budget={budget}.");
                Assert.AreEqual(1f, res[2].x, 0.1f, $"Away grazing floor must reach screen edge (CLIP=1, not BUDGET=3) at budget={budget}.");
            }

            // Toward uphill floor across 1000+ pixels with no wall.
            float uphillFar = ProjectedDepth(new Vector3(0, 0, -10.0f), aspect);
            float uphillNear = ProjectedDepth(new Vector3(0, 0, -3.0f), aspect);
            float[] towardDepth = new float[width * height];
            for (int x = 0; x < width; ++x)
            {
                float d = Mathf.Lerp(uphillFar, uphillNear, x / (float)(width - 1));
                for (int y = 0; y < height; ++y) towardDepth[y * width + x] = d;
            }
            Vector3 towardOrigin = ViewAtRaw(20, RawCloser(towardDepth[20], 0.95f), width, height);
            Vector3 towardTarget = ViewAtRaw(1023, RawCloser(towardDepth[1023], 0.95f), width, height);
            Vector3 towardDir = (towardTarget - towardOrigin).normalized;

            foreach (int budget in new[] { 12, 41 })
            {
                Vector4[] res = TraceSized(towardDepth, width, height, towardOrigin, towardDir, 3, 0.37f, budget: budget, relativeThickness: 0.06f);
                Assert.AreEqual(0f, res[0].w, $"Toward uphill grazing floor must not self-hit at budget={budget}.");
                Assert.AreEqual(1f, res[2].x, 0.1f, $"Toward uphill grazing floor must reach screen edge (CLIP=1) at budget={budget}.");
            }
        }

        [Test]
        public void LongForegroundOccluder_TraceBehindOffStillStopsAtLowBudget()
        {
            const int width = 1024;
            const int height = 64;
            float aspect = (float)width / height;
            float sky = SystemInfo.usesReversedZBuffer ? 0f : 1f;
            float occluder = ProjectedDepth(new Vector3(0, 0, -2.0f), aspect);
            float farWall = ProjectedDepth(new Vector3(0, 0, -14.0f), aspect);
            float[] depth = new float[width * height];
            for (int x = 0; x < width; ++x)
            {
                float d = x >= 875 ? farWall : (x >= 400 && x < 464 ? occluder : sky);
                for (int y = 0; y < height; ++y) depth[y * width + x] = d;
            }

            Vector3 origin = ViewAtRaw(20, ProjectedDepth(new Vector3(0, 0, -4.0f), aspect), width, height);
            Vector3 target = ViewAtRaw(960, farWall, width, height);
            Vector3 dir = (target - origin).normalized;

            foreach (int budget in new[] { 12, 41 })
            {
                Vector4[] closed = TraceSized(depth, width, height, origin, dir, 0, 0.0f, budget: budget, relativeThickness: 0.06f);
                Assert.AreEqual(0f, closed[0].w, $"TraceBehind off must stop behind foreground occluder at budget={budget}.");

                Vector4[] open = TraceSized(depth, width, height, origin, dir, 3, 0.0f, budget: budget, relativeThickness: 0.06f);
                AssertHitSized(open[0], farWall, width, height);
                Assert.GreaterOrEqual(open[0].x, 875f / width, $"TraceBehind on must pass foreground occluder and hit far wall at budget={budget}.");
            }
        }

        [Test]
        public void LongTowardRay_HitsFrontFacingSideWallPastForegroundPillarAtLowBudget()
        {
            const int width = 1024;
            const int height = 64;
            float aspect = (float)width / height;
            float wallNear = ProjectedDepth(new Vector3(0, 0, -3.0f), aspect);
            float wallFar = ProjectedDepth(new Vector3(0, 0, -12.0f), aspect);
            float pillar = ProjectedDepth(new Vector3(0, 0, -2.0f), aspect);
            float backWall = ProjectedDepth(new Vector3(0, 0, -18.0f), aspect);
            float[] depth = new float[width * height];
            for (int x = 0; x < width; ++x)
            {
                float d;
                if (x <= 350)
                    d = Mathf.Lerp(wallNear, wallFar, x / 350f);
                else if (x >= 600 && x < 635)
                    d = pillar;
                else
                    d = backWall;
                for (int y = 0; y < height; ++y)
                    depth[y * width + x] = d;
            }

            Vector3 origin = ViewAtRaw(950, ProjectedDepth(new Vector3(0, 0, -10.0f), aspect), width, height);
            Vector3 target = ViewAtRaw(50, ProjectedDepth(new Vector3(0, 0, -4.5f), aspect), width, height);
            Vector3 dir = (target - origin).normalized;

            foreach (float thickness in new[] { 0.06f, 0.025f })
            foreach (float jitter in new[] { 0.0f, 0.37f, 0.73f })
            {
                Vector4[] hit8 = TraceSized(depth, width, height, origin, dir, 3, jitter, budget: 8, relativeThickness: thickness);
                Vector4[] hit12 = TraceSized(depth, width, height, origin, dir, 3, jitter, budget: 12, relativeThickness: thickness);
                Vector4[] hit41 = TraceSized(depth, width, height, origin, dir, 3, jitter, budget: 41, relativeThickness: thickness);

                Assert.AreEqual(1f, hit8[0].w, $"budget=8 thickness={thickness} jitter={jitter} must hit front-facing left wall.");
                Assert.AreEqual(1f, hit12[0].w, $"budget=12 thickness={thickness} jitter={jitter} must hit front-facing left wall.");
                Assert.AreEqual(1f, hit41[0].w, $"budget=41 thickness={thickness} jitter={jitter} must hit front-facing left wall.");
                Assert.AreEqual(0f, hit12[2].x, 0.1f);
                Assert.AreEqual(0f, hit41[2].x, 0.1f);
                Assert.LessOrEqual(hit12[0].x, 350f / width);
                Assert.That(hit12[0].x, Is.EqualTo(hit41[0].x).Within(2f / width),
                    $"Front-facing toward wall hit must align between budget=12 and budget=41 (thickness={thickness} jitter={jitter}).");
            }
        }

        private static float ProjectedDepth(Vector3 view, float aspect = 1f)
        {
            Matrix4x4 projection = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60, aspect, 0.1f, 100), false);
            Vector4 clip = projection * new Vector4(view.x, view.y, view.z, 1);
            return clip.z / clip.w;
        }

        private static float[] Fill(float value)
        {
            var depth = new float[Size * Size];
            Array.Fill(depth, value);
            return depth;
        }

        private static void AssertHit(Vector4 hit, float depth) => AssertHitSized(hit, depth, Size, Size);

        private static void AssertHitSized(Vector4 hit, float depth, int width, int height)
        {
            Assert.AreEqual(1, hit.w);
            Assert.That(hit.z, Is.EqualTo(depth).Within(1e-4f));
            Assert.That(hit.x * width - 0.5f, Is.EqualTo(Mathf.Round(hit.x * width - 0.5f)).Within(1e-4f));
            Assert.That(hit.y * height - 0.5f, Is.EqualTo(Mathf.Round(hit.y * height - 0.5f)).Within(1e-4f));
        }

        private static float EyeDepth(float raw)
        {
            const float near = 0.1f, far = 100f;
            float denominator = SystemInfo.usesReversedZBuffer ? near + raw * (far - near) : far - raw * (far - near);
            return near * far / Mathf.Max(denominator, 1e-8f);
        }

        private static float RawCloser(float raw, float eyeScale)
        {
            const float near = 0.1f, far = 100f;
            float eye = EyeDepth(raw) * eyeScale;
            float denominator = near * far / eye;
            return SystemInfo.usesReversedZBuffer ? (denominator - near) / (far - near) : (far - denominator) / (far - near);
        }

        private static Vector3 ViewAtRaw(int x, float raw, int width = Size, int height = Size)
        {
            float u = ((x + 0.5f) / width) * 2f - 1f;
            Matrix4x4 projection = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60, (float)width / height, 0.1f, 100), false);
            Vector4 view = projection.inverse * new Vector4(u, 0f, raw, 1f);
            view /= view.w;
            return new Vector3(view.x, view.y, view.z);
        }

        private static int RampIndex(Vector4 hit)
        {
            int x = Mathf.Clamp(Mathf.RoundToInt(hit.x * Size - 0.5f), 0, Size - 1);
            int y = Mathf.Clamp(Mathf.RoundToInt(hit.y * Size - 0.5f), 0, Size - 1);
            return y * Size + x;
        }

        private static Vector4[] Trace(float[] depth, Vector3 origin, Vector3 direction, int flags, bool relative = false, int budget = 32, float? relativeThickness = null, int steps = 48)
            => TraceSized(depth, Size, Size, origin, direction, flags, 0f, budget, relativeThickness ?? (relative ? 0.02f : 0f), steps);

        private static Vector4[] TraceSized(float[] depth, int width, int height, Vector3 origin, Vector3 direction, int flags, float jitter, int budget, float relativeThickness, int steps = 48)
        {
            if (!SystemInfo.supportsComputeShaders || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("A compute device is required.");
            bool reversed = SystemInfo.usesReversedZBuffer;
            var surface = new Texture2D(width, height, TextureFormat.RFloat, false, true);
            var closest = new Texture2D((width + 1) / 2, (height + 1) / 2, TextureFormat.RFloat, true, true);
            var furthest = new Texture2D((width + 1) / 2, (height + 1) / 2, TextureFormat.RFloat, true, true);
            var shader = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath));
            try
            {
                surface.SetPixelData(depth, 0);
                surface.Apply(false, false);
                BuildPyramid(depth, width, height, reversed, true, closest);
                BuildPyramid(depth, width, height, reversed, false, furthest);
                int kernel = shader.FindKernel("TracePair");
                shader.SetMatrix("Projection", GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60, (float)width / height, 0.1f, 100), false));
                using var view = new UniformBinding<ViewUniform>(new ViewUniform { view_DepthParameters = new Vector4(0.1f, 100, 0, reversed ? 1 : 0) });
                shader.SetVector("Origin", origin);
                shader.SetVector("Direction", direction.normalized);
                shader.SetInt("Budget", budget);
                shader.SetInt("Steps", steps);
                shader.SetInt("BinarySteps", 6);
                shader.SetInt("Flags", flags);
                shader.SetFloat("RelativeThickness", relativeThickness);
                shader.SetFloat("Jitter", jitter);
                shader.SetTexture(kernel, "SurfaceDepth", surface);
                shader.SetTexture(kernel, "ClosestPyramid", closest);
                shader.SetTexture(kernel, "FurthestPyramid", furthest);
                using (var output = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 16))
                {
                    shader.SetBuffer(kernel, "Results", output);
                    shader.Dispatch(kernel, 1, 1, 1);
                    var request = AsyncGPUReadback.Request(output);
                    request.WaitForCompletion();
                    Assert.IsFalse(request.hasError);
                    return request.GetData<Vector4>().ToArray();
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(shader);
                UnityEngine.Object.DestroyImmediate(surface);
                UnityEngine.Object.DestroyImmediate(closest);
                UnityEngine.Object.DestroyImmediate(furthest);
            }
        }

        private static void BuildPyramid(float[] full, int width, int height, bool reversed, bool closestPyramid, Texture2D texture)
        {
            float[] source = full;
            int sourceWidth = width;
            int sourceHeight = height;
            int mip = 0;
            while (sourceWidth > 1 || sourceHeight > 1)
            {
                int destWidth = Math.Max(1, sourceWidth / 2);
                int destHeight = Math.Max(1, sourceHeight / 2);
                var dest = new float[destWidth * destHeight];
                for (int y = 0; y < destHeight; ++y)
                for (int x = 0; x < destWidth; ++x)
                {
                    float value = closestPyramid ? (reversed ? 0 : 1) : (reversed ? 1 : 0);
                    for (int oy = 0; oy < 2; ++oy)
                    for (int ox = 0; ox < 2; ++ox)
                    {
                        int sx = Math.Min(sourceWidth - 1, x * 2 + ox);
                        int sy = Math.Min(sourceHeight - 1, y * 2 + oy);
                        float sample = source[sy * sourceWidth + sx];
                        if (closestPyramid) value = reversed ? Math.Max(value, sample) : Math.Min(value, sample);
                        else value = reversed ? Math.Min(value, sample) : Math.Max(value, sample);
                    }
                    dest[y * destWidth + x] = value;
                }
                texture.SetPixelData(dest, mip);
                source = dest;
                sourceWidth = destWidth;
                sourceHeight = destHeight;
                mip++;
                if (mip >= texture.mipmapCount) break;
            }
            texture.Apply(false, false);
        }
    }
}
