using System;
using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class GatherSamplesTests
    {
        [TestCase(32)]
        [TestCase(64)]
        public void Rays_AreEachTracedOnce(int sources)
        {
            int rayCount = GatherSamples.RayCount(sources);
            var seen = new bool[rayCount];
            for (int i = 0; i < rayCount; ++i)
            {
                int ray = GatherSamples.Ray(i, rayCount);
                Assert.IsFalse(seen[ray]);
                seen[ray] = true;
            }
        }

        [Test]
        public void ClusterLevel_DoublesItsDistanceAndEndsAtTheLargest()
        {
            float distance = GatherSamples.ClusterDistance(1.0f, 64);
            Assert.AreEqual(2.514f, distance, 1e-3f);
            Assert.AreEqual(0, GatherSamples.ClusterLevel(0.99f * distance, distance));
            Assert.AreEqual(1, GatherSamples.ClusterLevel(1.01f * distance, distance));
            Assert.AreEqual(2, GatherSamples.ClusterLevel(2.01f * distance, distance));
            Assert.AreEqual(3, GatherSamples.ClusterLevel(4.01f * distance, distance));
            Assert.AreEqual(3, GatherSamples.ClusterLevel(100.0f * distance, distance));
        }

        [Test]
        public void SourceRecord_RoundTripsCountAndDirection()
        {
            for (int i = 0; i < 100; ++i)
            {
                Vector3 direction = ProbeDirections.Fibonacci(i, 100);
                int count = 1 + 10 * i;
                float length = 0.2f + 0.008f * i;
                ProbeSourceRecord record = ProbeSourceRecord.Create(7u, count, direction * length * count);
                Assert.AreEqual(count, record.RayCount());
                Assert.Greater(Vector3.Dot(direction, record.Direction()), 0.9998f);
                Assert.AreEqual(length, record.MeanDirection().Length(), 0.009f);
            }
            Assert.AreEqual(1024, ProbeSourceRecord.Create(0u, 1024, Vector3.UnitX * 1024.0f).RayCount());
            Assert.AreEqual(0.0f, ProbeSourceRecord.Create(0u, 2, Vector3.Zero).MeanDirection().Length(), "Opposite rays have no mean direction.");
        }

        private static ProbeCoefficients Gather(ProbeSourceRecord[] sources, int rayCount, Func<uint, Vector3> radiance)
        {
            var gather = new ProbeGather();
            foreach (ProbeSourceRecord source in sources)
            {
                gather.Add(source, source.reference == ProbeSourceReference.Absorb ? Vector3.Zero : radiance(source.reference));
            }
            return gather.Resolve(rayCount);
        }

        // Every ray meets another surfel, three times what the list holds: no ray is lost, and uniform light stays uniform.
        [TestCase(32)]
        [TestCase(64)]
        public void Merge_KeepsEveryRay_WhenTheListIsFull(int sources)
        {
            int rayCount = GatherSamples.RayCount(sources);
            var merge = new ProbeSourceMerge();
            merge.Begin(_ => ProbeSourceReference.Absorb);
            for (int i = 0; i < rayCount; ++i)
            {
                Vector3 direction = ProbeDirections.Fibonacci(GatherSamples.Ray(i, rayCount), rayCount);
                if (i % 4 == 0)
                {
                    merge.AddSky(direction);
                }
                else
                {
                    merge.AddSurface(ProbeSourceReference.Surfel(i % (3 * sources), 0), false, direction);
                }
            }
            var list = new ProbeSourceRecord[sources];
            merge.Resolve(list);
            int rays = 0;
            foreach (ProbeSourceRecord source in list)
            {
                rays += source.reference == ProbeSourceReference.Absorb ? 0 : source.RayCount();
            }
            Assert.AreEqual(rayCount, rays);
            ProbeCoefficients uniform = Gather(list, rayCount, _ => Vector3.One);
            Assert.AreEqual(1.0f, uniform.zeroOrder.X, 1e-5f);
            Assert.Less(uniform.firstOrderRed.Length(), 0.01f);
        }

        // A lamp that one ray meets stays a source of its own, with that ray's weight, among more surfels than the list holds.
        [Test]
        public void Merge_NeverDropsALamp_NorGivesItOtherRays()
        {
            const int Sources = 32;
            int rayCount = GatherSamples.RayCount(Sources);
            uint lamp = ProbeSourceReference.Surfel(100000, 3);
            var merge = new ProbeSourceMerge();
            merge.Begin(_ => ProbeSourceReference.Absorb);
            for (int i = 0; i < rayCount; ++i)
            {
                Vector3 direction = ProbeDirections.Fibonacci(GatherSamples.Ray(i, rayCount), rayCount);
                merge.AddSurface(i == 90 ? lamp : ProbeSourceReference.Surfel(i % 100, 0), i == 90, direction);
            }
            var list = new ProbeSourceRecord[Sources];
            merge.Resolve(list);
            Assert.AreEqual(1, Array.FindAll(list, source => source.reference == lamp).Length);
            Assert.AreEqual(1, Array.Find(list, source => source.reference == lamp).RayCount());
            ProbeCoefficients lit = Gather(list, rayCount, reference => reference == lamp ? new Vector3(rayCount) : Vector3.Zero);
            Assert.AreEqual(1.0f, lit.zeroOrder.X, 1e-5f);
        }

        // Many more surfaces than the table holds, each four in one cluster and each four of those in the next: every ray ends in
        // its own surface or in a cluster around it, never in another one that lies in its direction.
        [Test]
        public void Merge_FullTable_KeepsRaysWithinTheirClusters()
        {
            const int Sources = 32, Surfels = 512;
            uint ParentOf(uint reference)
            {
                int index = ProbeSourceReference.Index(reference);
                return !ProbeSourceReference.IsCluster(reference) ? ProbeSourceReference.Cluster(index / 4, 0)
                    : index < 128 ? ProbeSourceReference.Cluster(128 + index / 4, 0) : ProbeSourceReference.Absorb;
            }
            int rayCount = GatherSamples.RayCount(64);
            var merge = new ProbeSourceMerge();
            merge.Begin(ParentOf);
            var expected = new int[Surfels / 16];
            for (int i = 0; i < rayCount; ++i)
            {
                int surfel = (i * 37) % Surfels;
                expected[surfel / 16]++;
                merge.AddSurface(ProbeSourceReference.Surfel(surfel, 0), false, ProbeDirections.Fibonacci(GatherSamples.Ray(i, rayCount), rayCount));
            }
            var list = new ProbeSourceRecord[Sources];
            merge.Resolve(list);
            var actual = new int[Surfels / 16];
            foreach (ProbeSourceRecord source in list)
            {
                if (source.reference == ProbeSourceReference.Absorb)
                {
                    continue;
                }
                uint root = source.reference;
                for (uint parent = root; parent != ProbeSourceReference.Absorb; parent = ParentOf(parent))
                {
                    root = parent;
                }
                actual[ProbeSourceReference.Index(root) - 128] += source.RayCount();
            }
            CollectionAssert.AreEqual(expected, actual);
        }

        [Test]
        public void Merge_FillsTheRestWithAbsorbed()
        {
            var merge = new ProbeSourceMerge();
            merge.Begin(_ => ProbeSourceReference.Absorb);
            merge.AddSurface(ProbeSourceReference.Cluster(4, 1), false, Vector3.UnitY);
            var list = new ProbeSourceRecord[32];
            merge.Resolve(list);
            Assert.AreEqual(ProbeSourceReference.Cluster(4, 1), list[0].reference);
            Assert.IsTrue(Array.TrueForAll(list[1..], source => source.reference == ProbeSourceReference.Absorb));
        }

        [Test]
        public void CellWalls_NameThePartOfAPosition()
        {
            Vector3 normal = Vector3.Normalize(new Vector3(1.0f, -2.0f, 0.5f));
            var walls = new CellWallRecord();
            Assert.AreEqual(0xFFu, walls.Readable(Vector3.One), "A cell without walls hides no corner.");
            walls.SetPlane(0, normal, -1.3f);
            walls.SetPlane(2, Vector3.UnitZ, 1.5f);
            walls.SetReadable(0x8877665544332211ul);
            Vector3 onBoth = Vector3.Cross(normal, Vector3.UnitZ);
            Vector3 along = Vector3.Normalize(Vector3.Cross(onBoth, Vector3.UnitZ));
            Vector3 position = new Vector3(0, 0, 1.5f) + along * ((-1.3f - 1.5f * normal.Z) / Vector3.Dot(normal, along));
            Assert.AreEqual(0x11u, walls.Readable(position - 0.02f * Vector3.UnitZ - 0.05f * normal));
            Assert.AreEqual(0x22u, walls.Readable(position - 0.05f * Vector3.UnitZ + 0.05f * normal));
            Assert.AreEqual(0x55u, walls.Readable(position + 0.05f * Vector3.UnitZ - 0.05f * normal));
            Assert.AreEqual(0x66u, walls.Readable(position + 0.05f * Vector3.UnitZ + 0.05f * normal));
        }
    }
}
