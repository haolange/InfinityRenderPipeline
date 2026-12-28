using System;
using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class GatherSamplesTests
    {
        [TestCase(32)]
        [TestCase(64)]
        public void RayTable_GivesEveryRayToItsNearestDirection(int directions)
        {
            uint[] table = GatherSamples.CreateRayTable(directions);
            Assert.AreEqual(GatherSamples.RayCount(directions), table.Length);
            var seen = new bool[table.Length];
            var counts = new int[directions];
            float previous = 0.0f;
            for (int entry = 0; entry < table.Length; ++entry)
            {
                int ray = GatherSamples.Ray(table[entry]), direction = GatherSamples.Direction(table[entry]);
                Assert.IsFalse(seen[ray], "Each ray appears once.");
                seen[ray] = true;
                Vector3 w = ProbeDirections.Fibonacci(ray, table.Length);
                float alignment = Vector3.Dot(w, ProbeDirections.Fibonacci(direction, directions));
                for (int i = 0; i < directions; ++i)
                {
                    Assert.LessOrEqual(Vector3.Dot(w, ProbeDirections.Fibonacci(i, directions)), alignment);
                }
                bool grouped = entry > 0 && GatherSamples.Direction(table[entry - 1]) == direction;
                Assert.IsTrue(grouped || counts[direction] == 0, "A direction's rays are contiguous.");
                Assert.IsTrue(!grouped || alignment <= previous, "Nearest first.");
                previous = alignment;
                counts[direction]++;
            }
            foreach (int count in counts)
            {
                Assert.That(count, Is.InRange(GatherSamples.RaysPerDirection / 2, 2 * GatherSamples.RaysPerDirection));
            }
        }

        [Test]
        public void Select_KeepsThePartsOfADirection()
        {
            uint surfel = ProbeSourceReference.Surfel(5, 2), lamp = ProbeSourceReference.Surfel(9, 1);
            Assert.AreEqual(surfel, GatherSamples.Select(17, 0, 0, ProbeSourceReference.Absorb, surfel));
            Assert.AreEqual(ProbeSourceReference.Sky, GatherSamples.Select(17, 17, 0, ProbeSourceReference.Absorb, ProbeSourceReference.Absorb));
            Assert.AreEqual(ProbeSourceReference.WithSky(surfel, 8), GatherSamples.Select(16, 8, 0, ProbeSourceReference.Absorb, surfel));
            Assert.AreEqual(ProbeSourceReference.WithSky(ProbeSourceReference.Absorb, 4), GatherSamples.Select(16, 4, 0, ProbeSourceReference.Absorb, ProbeSourceReference.Absorb));
            Assert.AreEqual(15, ProbeSourceReference.SkyParts(GatherSamples.Select(20, 19, 0, ProbeSourceReference.Absorb, surfel)), "A surfel among the rays keeps a part.");
            // Emission goes before the sky and before other surfaces, with the part it covers.
            Assert.AreEqual(ProbeSourceReference.WithEmissive(lamp, 1), GatherSamples.Select(20, 10, 1, lamp, surfel));
            Assert.AreEqual(ProbeSourceReference.WithEmissive(lamp, 16), GatherSamples.Select(14, 0, 14, lamp, ProbeSourceReference.Absorb));
            Assert.AreEqual(surfel, GatherSamples.Select(16, 0, 3, ProbeSourceReference.Absorb, surfel), "A lamp without a surfel names nothing.");
        }

        // Radiance 1 from everywhere stays 1 whichever parts of it are surfels, sky and lamps.
        [Test]
        public void Gather_ConservesAUniformEnvironment()
        {
            const int Count = 64;
            var gather = new ProbeGather();
            for (int i = 0; i < Count; ++i)
            {
                uint surfel = ProbeSourceReference.Surfel(i, 0);
                uint source = i % 4 == 0 ? ProbeSourceReference.WithEmissive(surfel, 1 + i % 16) : i % 4 == 1 ? ProbeSourceReference.WithSky(surfel, i % 16)
                    : i % 4 == 2 ? ProbeSourceReference.Sky : surfel;
                gather.Add(source, ProbeSourceReference.IsSurfel(source) ? Vector3.One : Vector3.Zero, Vector3.One, ProbeDirections.Fibonacci(i, Count));
            }
            Assert.AreEqual(1.0f, gather.Resolve().zeroOrder.X, 1e-5f);
        }

        // A lamp of 4 degrees half angle fills a twelfth of a direction: by its solid angle at most a few rays off, in every
        // rotation and wherever it stands, where one ray per direction sees all of a direction or nothing.
        [Test]
        public void Gather_CountsASmallLampByItsSolidAngle()
        {
            const int Count = 64;
            float cosine = MathF.Cos(4.0f * MathF.PI / 180.0f), exact = 0.5f * (1.0f - cosine);
            uint[] rays = GatherSamples.CreateRayTable(Count);
            uint lamp = ProbeSourceReference.Surfel(1, 0), wall = ProbeSourceReference.Surfel(0, 0);
            for (int placement = 0; placement < 50; ++placement)
            {
                Vector3 toLamp = ProbeDirections.Fibonacci(placement, 50);
                for (int rotation = 0; rotation < ProbeDirections.RotationCount; ++rotation)
                {
                    var gather = new ProbeGather();
                    int entry = 0;
                    for (int i = 0; i < Count; ++i)
                    {
                        int first = entry, emissive = 0;
                        for (; entry < rays.Length && GatherSamples.Direction(rays[entry]) == i; ++entry)
                        {
                            emissive += Vector3.Dot(ProbeDirections.Direction(GatherSamples.Ray(rays[entry]), rays.Length, rotation), toLamp) >= cosine ? 1 : 0;
                        }
                        uint source = GatherSamples.Select(entry - first, 0, emissive, lamp, wall);
                        gather.Add(source, ProbeSourceReference.IsEmissive(source) ? Vector3.One : Vector3.Zero, Vector3.Zero, ProbeDirections.Direction(i, Count, rotation));
                    }
                    Assert.AreEqual(exact, gather.Resolve().zeroOrder.X, 2.1f / rays.Length, $"placement {placement}, rotation {rotation}");
                }
            }
        }
    }
}
