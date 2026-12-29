using System;
using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class VisibilityDirtyTests
    {
        private static readonly Vector3 s_PageMin = new Vector3(0, 0, 0);
        private static readonly Vector3 s_PageMax = new Vector3(32, 32, 32);

        private static (Vector3 min, Vector3 max) BoxAround(Vector3 center, float halfExtent)
            => (center - new Vector3(halfExtent), center + new Vector3(halfExtent));

        private static bool Local(Vector3 light, float radius, (Vector3 min, Vector3 max) box)
            => VisibilityDirty.AffectsLocal(light, radius, s_PageMin, s_PageMax, box.min, box.max);

        private static bool Directional(Vector3 towardLight, float angularRadius, (Vector3 min, Vector3 max) box)
            => VisibilityDirty.AffectsDirectional(towardLight, angularRadius, s_PageMin, s_PageMax, box.min, box.max);

        [Test]
        public void Local_OccluderBetweenPageAndLight_Affects()
        {
            Assert.IsTrue(Local(new Vector3(16, 40, 16), 0.0f, BoxAround(new Vector3(16, 35, 16), 1.0f)));
        }

        [Test]
        public void Local_OccluderBehindPage_DoesNotAffect()
        {
            Assert.IsFalse(Local(new Vector3(16, 40, 16), 0.0f, BoxAround(new Vector3(16, -20, 16), 1.0f)));
        }

        [Test]
        public void Local_OccluderBesideLightOutsideHull_DoesNotAffect()
        {
            Assert.IsFalse(Local(new Vector3(16, 40, 16), 0.0f, BoxAround(new Vector3(60, 40, 16), 1.0f)));
        }

        [Test]
        public void Local_OccluderOverlappingPage_Affects()
        {
            Assert.IsTrue(Local(new Vector3(16, 40, 16), 0.0f, BoxAround(new Vector3(10, 10, 10), 2.0f)));
        }

        [Test]
        public void Local_SourceRadiusWidensTheHull()
        {
            // Light above the page's +x edge: the hull reaches x = 30 .. 32 only with the source radius.
            Vector3 edgeLight = new Vector3(40, 40, 16);
            var edgeBox = (new Vector3(33, 43, 10), new Vector3(35, 45, 20));
            Assert.IsFalse(Local(edgeLight, 0.0f, edgeBox), "The hull's top is y = 40; the box starts at y = 43.");
            Assert.IsTrue(Local(edgeLight, 4.0f, edgeBox), "The source radius lifts the hull to y = 44.");
        }

        [Test]
        public void Directional_FromAbove_OccluderHeightAndFootprint()
        {
            Vector3 up = new Vector3(0, 1, 0);
            Assert.IsTrue(Directional(up, 0.0f, BoxAround(new Vector3(16, 500, 16), 1.0f)), "Above the footprint at any height.");
            Assert.IsFalse(Directional(up, 0.0f, BoxAround(new Vector3(32 + 40, 500, 16), 1.0f)), "Above but 40 m beside the footprint.");
            Assert.IsFalse(Directional(up, 0.0f, BoxAround(new Vector3(16, -10, 16), 2.0f)), "Entirely below the page.");
        }

        [Test]
        public void Directional_AngularRadiusWidensByDistance()
        {
            Vector3 up = new Vector3(0, 1, 0);
            // Gap of 40 m from the page's +x edge to the box's near face, box at about 500 m.
            var lateral = (new Vector3(72, 499, 10), new Vector3(74, 501, 20));
            Assert.IsFalse(Directional(up, 0.0f, lateral));
            Assert.IsFalse(Directional(up, 0.05f, lateral), "tan(0.05) * 501 = 25 m < 40 m.");
            Assert.IsTrue(Directional(up, 0.1f, lateral), "tan(0.1) * 501 = 50 m > 40 m.");
        }

        [Test]
        public void Directional_Oblique_OnlyTheSunSideOccluderAffects()
        {
            Vector3 toward = Vector3.Normalize(new Vector3(1, 1, 0));
            Assert.IsTrue(Directional(toward, 0.0f, BoxAround(new Vector3(40, 40, 16), 2.0f)), "Up and toward +x: casts onto the page.");
            Assert.IsFalse(Directional(toward, 0.0f, BoxAround(new Vector3(-40, 40, 16), 2.0f)), "Up and toward -x: shadow falls away from the page.");
        }

        [Test]
        public void Conservative_NeverMissesAnOccluderOnAPageToLightSegment()
        {
            var random = new Random(12345);
            float Next(float min, float max) => min + (float)random.NextDouble() * (max - min);
            Vector3 NextVector(float min, float max) => new Vector3(Next(min, max), Next(min, max), Next(min, max));

            int localHits = 0;
            int directionalHits = 0;
            for (int i = 0; i < 500; ++i)
            {
                Vector3 pageMin = NextVector(-50, 50);
                Vector3 pageMax = pageMin + NextVector(8, 40);
                Vector3 occluderMin = NextVector(-60, 60);
                Vector3 occluderMax = occluderMin + NextVector(5, 40);

                Vector3 light = NextVector(-100, 100);
                if (SegmentsHit(pageMin, pageMax, occluderMin, occluderMax, corner => (corner, light)))
                {
                    ++localHits;
                    Assert.IsTrue(VisibilityDirty.AffectsLocal(light, 0.0f, pageMin, pageMax, occluderMin, occluderMax), $"Local case {i} missed an occluder on a page-to-light segment.");
                }

                Vector3 toward = Vector3.Normalize(NextVector(-1, 1));
                if (SegmentsHit(pageMin, pageMax, occluderMin, occluderMax, corner => (corner, corner + toward * 2000.0f)))
                {
                    ++directionalHits;
                    Assert.IsTrue(VisibilityDirty.AffectsDirectional(toward, 0.0f, pageMin, pageMax, occluderMin, occluderMax), $"Directional case {i} (toward {toward}) missed an occluder on a ray toward the light.");
                }
            }
            Assert.Greater(localHits, 30, "The sampling must exercise hits.");
            Assert.Greater(directionalHits, 30, "The sampling must exercise hits.");
        }

        // Whether any segment from the page's 8 corners and center, as chosen by the segment builder, meets the occluder box.
        private static bool SegmentsHit(Vector3 pageMin, Vector3 pageMax, Vector3 occluderMin, Vector3 occluderMax, Func<Vector3, (Vector3 from, Vector3 to)> segment)
        {
            for (int sample = 0; sample < 9; ++sample)
            {
                Vector3 point = sample == 8
                    ? (pageMin + pageMax) * 0.5f
                    : new Vector3((sample & 1) != 0 ? pageMax.X : pageMin.X, (sample & 2) != 0 ? pageMax.Y : pageMin.Y, (sample & 4) != 0 ? pageMax.Z : pageMin.Z);
                (Vector3 from, Vector3 to) = segment(point);
                if (SegmentIntersectsBox(from, to, occluderMin, occluderMax))
                {
                    return true;
                }
            }
            return false;
        }

        // Slab test of the segment from + t * (to - from), t in [0, 1], against the box.
        private static bool SegmentIntersectsBox(Vector3 from, Vector3 to, Vector3 boxMin, Vector3 boxMax)
        {
            Vector3 delta = to - from;
            float tMin = 0.0f;
            float tMax = 1.0f;
            for (int axis = 0; axis < 3; ++axis)
            {
                float origin = Component(from, axis);
                float direction = Component(delta, axis);
                float low = Component(boxMin, axis);
                float high = Component(boxMax, axis);
                if (MathF.Abs(direction) < 1e-9f)
                {
                    if (origin < low || origin > high)
                    {
                        return false;
                    }
                    continue;
                }
                float t0 = (low - origin) / direction;
                float t1 = (high - origin) / direction;
                tMin = MathF.Max(tMin, MathF.Min(t0, t1));
                tMax = MathF.Min(tMax, MathF.Max(t0, t1));
                if (tMin > tMax)
                {
                    return false;
                }
            }
            return true;
        }

        private static float Component(Vector3 vector, int axis) => axis == 0 ? vector.X : axis == 1 ? vector.Y : vector.Z;

        [Test]
        public void RunTable_Restale_StalesProducedRunAndTaintsSweeps()
        {
            const ulong hash = 77;
            const uint revision = 3;
            var table = new VisibilityRunTable(64);

            int whole = table.Add(0, 1, 10, true);
            table.StageProduced(whole, hash, revision, true);
            table.Commit();
            Assert.AreEqual(EVisibilityRunState.Valid, table.Evaluate(whole, hash, revision));
            table.Restale(whole);
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(whole, hash, revision));

            int swept = table.Add(0, 2, 10, true);
            Assert.IsFalse(table.StageSegment(swept, hash, revision, 5));
            table.Commit();
            table.Restale(swept);
            Assert.IsTrue(table.StageSegment(swept, hash, revision, 5));
            table.Commit();
            Assert.IsTrue(table.Run(swept).produced);
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(swept, hash, revision), "A sweep begun before the mark cannot complete clean.");

            Assert.IsFalse(table.StageSegment(swept, hash, revision, 5));
            table.Commit();
            Assert.IsTrue(table.StageSegment(swept, hash, revision, 5));
            table.Commit();
            Assert.AreEqual(EVisibilityRunState.Valid, table.Evaluate(swept, hash, revision), "A fresh full sweep after the mark is clean.");
        }
    }
}
