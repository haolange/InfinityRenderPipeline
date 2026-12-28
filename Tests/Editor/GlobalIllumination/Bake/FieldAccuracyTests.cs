using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using NUnit.Framework;
using InfinityTech.Rendering.GlobalIllumination.Editor;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    // The field as receivers read it against a dense integral of the same scene, at the Standard profile's 1 m probes.
    public class FieldAccuracyTests
    {
        private static readonly GlobalIlluminationProfile s_Standard = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Standard);

        private static BakeResult Bake(BakeScene scene, IRayCaster caster)
        {
            BakeSettings settings = BakeSettings.Default(EGlobalIlluminationProfile.Standard);
            settings.maxReflectionCaptures = 0;
            return GlobalIlluminationBaker.BakeTransport(scene, caster, settings);
        }

        // The panel is small and bright, faces away from the ceiling around it, and the room's walls lie on the probe lattice:
        // each once left the field with blotches, black areas or walls lit by probes a meter away. The second case moves the
        // room off the lattice, the third has walls whose far side a probe's rays barely reach.
        [TestCase(0.0f, 0.2f)]
        [TestCase(0.37f, 0.2f)]
        [TestCase(0.0f, 1.8f)]
        public void Furnace_MatchesTheDenseIntegral(float shift, float wall)
        {
            Vector3 origin = new Vector3(shift, 0.7f * shift, 0.9f * shift);
            BakeScene scene = BakeTestScenes.Furnace(origin, wall);
            var caster = new BvhRayCaster(scene);
            BakeResult result = Bake(scene, caster);
            var solver = new ReferenceSolver(scene, result.pages, s_Standard, true);
            solver.Iterate(8);
            var receiver = new FieldReceiver(result, solver, s_Standard);
            var reference = new DenseReference(scene, caster, result, s_Standard);

            Vector3 eye = origin + new Vector3(0.0f, 2.0f, 0.0f);
            Error floor = Compare(receiver, reference, eye, Grid(origin, -4.75f, -4.75f, 20, 20, (a, b) => new Vector3(a, 0, b)), Vector3.UnitY);
            var ceiling = new Error();
            var besidePanel = new Error();
            var underPanel = new Error();
            foreach (Vector3 point in Grid(origin, -4.75f, -4.75f, 20, 20, (a, b) => new Vector3(a, 4, b)))
            {
                Vector3 inRoom = point - origin;
                float outside = MathF.Max(MathF.Abs(inRoom.X), MathF.Abs(inRoom.Z)) - 1.5f;
                if (outside < 0.0f)
                {
                    // The panel hides the ceiling above it; its own underside sees only the floor's bounce.
                    Vector3 surface = origin + new Vector3(inRoom.X, 3.925f, inRoom.Z);
                    underPanel.Add(receiver.Sample(surface, -Vector3.UnitY, Vector3.Normalize(eye - surface)), reference.Irradiance(surface, -Vector3.UnitY));
                    continue;
                }
                float actual = receiver.Sample(point, -Vector3.UnitY, Vector3.Normalize(eye - point)), exact = reference.Irradiance(point, -Vector3.UnitY);
                // The panel's 5 cm edge lights the half meter of ceiling around it, finer than 1 m probes hold: only not black.
                (outside < 0.5f ? besidePanel : ceiling).Add(actual, exact);
            }
            var walls = new Error();
            walls.Add(Compare(receiver, reference, eye, Grid(origin, 0.25f, -4.75f, 8, 20, (a, b) => new Vector3(-5, a, b)), Vector3.UnitX));
            walls.Add(Compare(receiver, reference, eye, Grid(origin, 0.25f, -4.75f, 8, 20, (a, b) => new Vector3(5, a, b)), -Vector3.UnitX));
            walls.Add(Compare(receiver, reference, eye, Grid(origin, 0.25f, -4.75f, 8, 20, (a, b) => new Vector3(b, a, 5)), -Vector3.UnitZ));
            walls.Add(Compare(receiver, reference, eye, Grid(origin, 0.25f, -4.75f, 8, 20, (a, b) => new Vector3(b, a, -5)), Vector3.UnitZ));
            TestContext.Out.WriteLine($"shift {shift} wall {wall}: floor {floor}; ceiling {ceiling}; walls {walls}; beside the panel {besidePanel}; under it {underPanel}");

            Assert.AreEqual(0, floor.black + ceiling.black + walls.black + besidePanel.black + underPanel.black, "A surface that receives light must not read black.");
            Assert.Less(floor.rootMeanSquare, 0.20, "floor");
            Assert.Less(ceiling.rootMeanSquare, 0.30, "ceiling");
            Assert.Less(walls.rootMeanSquare, 0.35, "walls");
        }

        // A window far smaller than a gather direction lights the room by its own solid angle: each probe's sky light against
        // the dense integral at the probe.
        [Test]
        public void SmallWindow_LightsEveryProbeByItsSolidAngle()
        {
            BakeScene scene = BakeTestScenes.WindowRoom(0.8f);
            var caster = new BvhRayCaster(scene);
            BakeResult result = Bake(scene, caster);
            var solver = new ReferenceSolver(scene, result.pages, s_Standard, false);
            solver.Iterate(1);
            Vector3 min = new Vector3(8.4f), max = min + new Vector3(6.0f, 4.0f, 6.0f);
            double errorSquared = 0.0, exactSquared = 0.0;
            int probes = 0, missed = 0;
            for (int page = 0; page < result.pages.Count; ++page)
            {
                for (int b = 0; b < result.pages[page].bricks.Count; ++b)
                {
                    BakeBrick brick = result.pages[page].bricks[b];
                    for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                    {
                        Vector3 position = brick.probePositions[p];
                        if (brick.level != 0 || position.X < min.X + 1.0f || position.Y < min.Y || position.Z < min.Z || position.X > max.X || position.Y > max.Y || position.Z > max.Z)
                        {
                            continue;
                        }
                        const int Rays = 32768;
                        int open = 0;
                        for (int i = 0; i < Rays; ++i)
                        {
                            open += caster.TraceAny(position + brick.virtualOffsets[p], ProbeDirections.Fibonacci(i, Rays), TransportBake.FarDistance) ? 0 : 1;
                        }
                        double exact = open / (double)Rays, actual = solver.Probe(page, b * BrickLayout.ProbesPerBrick + p).zeroOrder.X / scene.skyRadiance.X;
                        errorSquared += (actual - exact) * (actual - exact);
                        exactSquared += exact * exact;
                        probes++;
                        missed += exact > 0.002 && actual == 0.0 ? 1 : 0;
                    }
                }
            }
            double error = Math.Sqrt(errorSquared / exactSquared);
            TestContext.Out.WriteLine($"{probes} probes, relative error {error:F3}, {missed} miss the window");
            Assert.Greater(probes, 100);
            Assert.AreEqual(0, missed);
            Assert.Less(error, 0.25);
        }

        // A closed room of two-sided planes on the probe lattice, black inside, under a bright sky: no probe on a wall may see
        // out of it.
        [Test]
        public void WallsWithoutThickness_KeepTheSkyOut()
        {
            var scene = new BakeScene { volumeMin = new Vector3(7.5f), volumeMax = new Vector3(14.5f, 12.5f, 14.5f), skyRadiance = new Vector3(10.0f) };
            Vector3 min = new Vector3(8.0f), max = new Vector3(14.0f, 12.0f, 14.0f);
            BakeTestScenes.AddRoom(scene, min, max, new Vector3(0.5f), Vector3.Zero, 1, true);
            BakeResult result = Bake(scene, new BvhRayCaster(scene));
            var solver = new ReferenceSolver(scene, result.pages, s_Standard, false);
            solver.Iterate(4);
            var receiver = new FieldReceiver(result, solver, s_Standard);
            foreach (Vector3 point in Grid(min, 0.25f, 0.25f, 12, 12, (a, b) => new Vector3(a, 0, b)))
            {
                Assert.AreEqual(0.0f, receiver.Sample(point, Vector3.UnitY, Vector3.UnitY), 1e-4f, $"floor at {point}");
                Assert.AreEqual(0.0f, receiver.Sample(point + new Vector3(0, max.Y - min.Y, 0), -Vector3.UnitY, -Vector3.UnitY), 1e-4f, $"ceiling at {point}");
            }
        }

        // Bricks are traced in parallel: the payload must not depend on their order.
        [Test]
        public void Bake_IsReproducible()
        {
            byte[] Payload()
            {
                BakeScene scene = BakeTestScenes.TwoRooms(0.8f, 0.1f);
                // Around the corner of eight pages, so sources read several.
                scene.volumeMin = new Vector3(-1.0f);
                scene.volumeMax = new Vector3(8.0f);
                BakeSettings settings = BakeSettings.Default(EGlobalIlluminationProfile.Mobile);
                settings.maxReflectionCaptures = 2;
                return GlobalIlluminationBaker.Bake(scene, new BvhRayCaster(scene), settings).payload;
            }
            CollectionAssert.AreEqual(Payload(), Payload());
        }

        private static List<Vector3> Grid(Vector3 origin, float first, float second, int firstCount, int secondCount, Func<float, float, Vector3> point)
        {
            var points = new List<Vector3>(firstCount * secondCount);
            for (int i = 0; i < firstCount; ++i)
            {
                for (int j = 0; j < secondCount; ++j)
                {
                    points.Add(origin + point(first + 0.5f * i, second + 0.5f * j));
                }
            }
            return points;
        }

        private static Error Compare(FieldReceiver receiver, DenseReference reference, Vector3 eye, List<Vector3> points, Vector3 normal)
        {
            var error = new Error();
            var exact = new float[points.Count];
            Parallel.For(0, exact.Length, i => exact[i] = reference.Irradiance(points[i], normal));
            for (int i = 0; i < exact.Length; ++i)
            {
                error.Add(receiver.Sample(points[i], normal, Vector3.Normalize(eye - points[i])), exact[i]);
            }
            return error;
        }

        // Relative errors of a surface's points.
        private sealed class Error
        {
            private double m_SumSquares, m_Sum;
            private int m_Count;
            public int black;

            public double rootMeanSquare => Math.Sqrt(m_SumSquares / m_Count);

            public void Add(float actual, float exact)
            {
                double relative = (actual - exact) / exact;
                m_SumSquares += relative * relative;
                m_Sum += relative;
                m_Count++;
                black += actual <= 0.0f && exact > 1e-4f ? 1 : 0;
            }

            public void Add(Error other)
            {
                m_SumSquares += other.m_SumSquares;
                m_Sum += other.m_Sum;
                m_Count += other.m_Count;
                black += other.black;
            }

            public override string ToString() => $"rms {rootMeanSquare:P0} bias {m_Sum / m_Count:P0} black {black}/{m_Count}";
        }

        // E / pi by many cosine-weighted rays over surfels whose bounce was solved the same way.
        private sealed class DenseReference
        {
            // At the furnace's albedo the third bounce is one percent.
            private const int Rays = 512, BounceRays = 192, Bounces = 2;
            private readonly BakeScene m_Scene;
            private readonly IRayCaster m_Caster;
            private readonly SurfelLookup m_Surfels;
            private readonly Dictionary<PageCoord, float[]> m_Outgoing = new Dictionary<PageCoord, float[]>();

            public DenseReference(BakeScene scene, IRayCaster caster, BakeResult result, in GlobalIlluminationProfile profile)
            {
                m_Scene = scene;
                m_Caster = caster;
                m_Surfels = new SurfelLookup(result.pages, profile);
                foreach (BakePage page in result.pages)
                {
                    m_Outgoing.Add(page.coord, new float[page.surfels.Count]);
                }
                for (int bounce = 0; bounce < Bounces; ++bounce)
                {
                    foreach (BakePage page in result.pages)
                    {
                        var next = new float[page.surfels.Count];
                        Parallel.For(0, next.Length, s => next[s] = page.surfels[s].albedo.X * Irradiance(page.surfels[s].position, page.surfels[s].normal, BounceRays));
                        m_Outgoing[page.coord] = next;
                    }
                }
            }

            public float Irradiance(Vector3 position, Vector3 normal, int rays = Rays)
            {
                float sum = 0.0f;
                for (int i = 0; i < rays; ++i)
                {
                    Vector3 direction = BakeSampling.CosineHemisphere(i, rays, normal);
                    if (!m_Caster.TraceClosest(position + normal * 1e-3f, direction, TransportBake.FarDistance, out RayHit hit) || !hit.frontFace)
                    {
                        continue;
                    }
                    PageCoord page = SurfelLookup.PageOf(hit);
                    int surfel = m_Surfels.TryGetPage(page, out _) ? m_Surfels.Select(page, hit, direction) : SurfelGrid.NoSurfel;
                    sum += m_Scene.surfaces[hit.triangle].emission.X + (surfel != SurfelGrid.NoSurfel ? m_Outgoing[page][surfel] : 0.0f);
                }
                return sum / rays;
            }
        }
    }
}
