using System;
using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using InfinityTech.Rendering.GlobalIllumination.Editor;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    // Geometry on the probe lattice and geometry far larger than the volume: the cases an off-lattice room does not reach.
    public class BakeGeometryTests
    {
        // A floor of 1 m tiles on the integer grid at y = 2, over the whole first page.
        private static BakeScene TiledFloor()
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f) };
            var surface = new BakeSurface { albedo = new Vector3(0.5f), owner = 1, doubleSided = true };
            for (int z = 0; z < 8; ++z)
            {
                for (int x = 0; x < 8; ++x)
                {
                    scene.AddQuad(new Vector3(x, 2, z), new Vector3(x, 2, z + 1), new Vector3(x + 1, 2, z + 1), new Vector3(x + 1, 2, z), surface);
                }
            }
            return scene;
        }

        // Probe-to-probe segments run along the lattice and start on tile edges: the slab test must not lose them.
        [Test]
        public void Bvh_AxisParallelRaysFromLatticePoints_HitGridSnappedGeometry()
        {
            var caster = new BvhRayCaster(TiledFloor());
            for (int z = 1; z < 8; ++z)
            {
                for (int x = 1; x < 8; ++x)
                {
                    var origin = new Vector3(x, 1, z);
                    Assert.IsTrue(caster.TraceAny(origin, Vector3.UnitY, 2.0f), $"up from {origin}");
                    Assert.IsTrue(caster.TraceClosest(origin, Vector3.UnitY, 2.0f, out RayHit hit), $"closest up from {origin}");
                    Assert.AreEqual(1.0f, hit.distance, 1e-5f);
                    Assert.IsTrue(caster.TraceAny(new Vector3(x, 1, z), Vector3.Normalize(new Vector3(0, 1, 1)), 3.0f), $"face diagonal from {origin}");
                    Assert.IsFalse(caster.TraceAny(origin, -Vector3.UnitY, 2.0f), "Nothing lies below.");
                }
            }
        }

        [Test]
        public void Bvh_RayThroughRoomEdge_HitsTheSharedWalls()
        {
            var caster = new BvhRayCaster(BakeTestScenes.ClosedBox(0.8f, 0.1f));
            Vector3 origin = new Vector3(3.36f, 3.36f, 0.35f);
            Vector3 target = new Vector3(4.0f, 4.0f, 1.0f);
            Vector3 delta = target - origin;
            Vector3 direction = Vector3.Normalize(delta);

            Assert.IsTrue(caster.TraceClosest(origin, direction, delta.Length(), out RayHit hit));
            Assert.AreEqual(0.592f, hit.distance, 0.001f);
            Assert.IsFalse(caster.TraceAny(origin, direction, 0.4f), "A segment ending before the walls stays clear.");
        }

        [Test]
        public void ClipTriangle_KeepsTheAreaInsideTheBox_AndTheWinding()
        {
            Span<Vector3> polygon = stackalloc Vector3[BakeGeometry.MaxClippedVertices];
            Vector3 a = new Vector3(-1000, 1, -1000), b = new Vector3(-1000, 1, 3000), c = new Vector3(3000, 1, -1000);
            int count = BakeGeometry.ClipTriangle(a, b, c, Vector3.Zero, new Vector3(32.0f), polygon);
            float area = 0.0f;
            Vector3 normal = Vector3.Zero;
            for (int k = 1; k + 1 < count; ++k)
            {
                Vector3 cross = Vector3.Cross(polygon[k] - polygon[0], polygon[k + 1] - polygon[0]);
                area += cross.Length() * 0.5f;
                normal += cross;
            }
            Assert.AreEqual(32.0f * 32.0f, area, 0.01f, "The triangle covers the whole box cross-section.");
            Assert.Greater(Vector3.Dot(Vector3.Normalize(normal), Vector3.Normalize(Vector3.Cross(b - a, c - a))), 0.999f);
            Assert.AreEqual(0, BakeGeometry.ClipTriangle(a + new Vector3(0, 100, 0), b + new Vector3(0, 100, 0), c + new Vector3(0, 100, 0), Vector3.Zero, new Vector3(32.0f), polygon));
        }

        // A ground plane of a kilometre costs what its part inside the volume costs.
        [Test]
        public void Surfels_OfAHugeGroundPlane_CoverOnlyTheCookedPages()
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f) };
            scene.AddQuad(new Vector3(-500, 0.37f, -500), new Vector3(-500, 0.37f, 500), new Vector3(500, 0.37f, 500), new Vector3(500, 0.37f, -500),
                new BakeSurface { albedo = new Vector3(0.5f), owner = 1 });
            List<BakeSurfel> surfels = SurfelGeneration.Generate(scene, new BvhRayCaster(scene), 1.0f);
            Assert.AreEqual(32 * 32, surfels.Count);
            double area = 0.0;
            foreach (BakeSurfel surfel in surfels)
            {
                area += MathF.PI * surfel.radius * surfel.radius;
                Assert.IsTrue(surfel.position.X >= 0 && surfel.position.X <= 32 && surfel.position.Z >= 0 && surfel.position.Z <= 32);
            }
            Assert.AreEqual(32.0 * 32.0, area, 0.5);
        }

        // A floor and the walls standing on it share voxels but never a surfel: every normal stays on its axis.
        [Test]
        public void Surfels_OfPerpendicularFaces_StaySeparate()
        {
            BakeScene scene = BakeTestScenes.ClosedBox(0.8f, 0.0f);
            foreach (BakeSurfel surfel in SurfelGeneration.Generate(scene, new BvhRayCaster(scene), 1.0f))
            {
                float dominant = MathF.Max(MathF.Abs(surfel.normal.X), MathF.Max(MathF.Abs(surfel.normal.Y), MathF.Abs(surfel.normal.Z)));
                Assert.Greater(dominant, 0.999f, $"surfel at {surfel.position} has the merged normal {surfel.normal}");
            }
        }

        [Test]
        public void Surfels_OfAdjacentCaptureOwners_PreserveBothMaterialsAndAreas()
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f) };
            scene.AddQuad(new Vector3(0, 0.3f, 0), new Vector3(0, 0.3f, 1), new Vector3(0.75f, 0.3f, 1), new Vector3(0.75f, 0.3f, 0),
                new BakeSurface { albedo = new Vector3(0.5f), owner = 1 });
            scene.AddQuad(new Vector3(0.75f, 0.3f, 0), new Vector3(0.75f, 0.3f, 1), new Vector3(1, 0.3f, 1), new Vector3(1, 0.3f, 0),
                new BakeSurface { emission = new Vector3(4), owner = 2 });

            List<BakeSurfel> surfels = SurfelGeneration.Generate(scene, new BvhRayCaster(scene), 1.0f);
            double[] area = new double[3];
            foreach (BakeSurfel surfel in surfels)
            {
                Assert.That(surfel.owner, Is.InRange(1u, 2u));
                area[surfel.owner] += MathF.PI * surfel.radius * surfel.radius;
                Assert.AreEqual(surfel.owner == 1 ? 0.5f : 0.0f, surfel.albedo.X, 1e-5f);
                Assert.AreEqual(surfel.owner == 2 ? 4.0f : 0.0f, surfel.emission.X, 1e-5f);
            }
            Assert.AreEqual(0.75, area[1], 0.01);
            Assert.AreEqual(0.25, area[2], 0.01);

            var caster = new BvhRayCaster(scene);
            Vector3 direction = -Vector3.UnitY;
            Assert.IsTrue(caster.TraceClosest(new Vector3(0.749f, 1.0f, 0.5f), direction, 2.0f, out RayHit hit));
            Assert.AreEqual(1u, hit.owner);
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Standard);
            List<BakePage> pages = ProbePlacement.Place(scene, surfels, profile);
            PageCoord hitPage = SurfelLookup.PageOf(hit);
            int selected = new SurfelLookup(pages, profile).Select(hitPage, hit, direction);
            Assert.AreNotEqual(SurfelGrid.NoSurfel, selected);
            Assert.AreEqual(hit.owner, pages.Find(page => page.coord.Equals(hitPage)).surfels[selected].owner,
                "The baked ray must retain its material owner even when the neighbouring surfel is closer.");
        }

        // One small quad in a corner of a Standard-size page makes deep refinement next to coarse space: face neighbours stay
        // within one level, and every seam stores exactly its probe's position on the coarser brick.
        [Test]
        public void Placement_IsBalanced_AndSeamsStoreTheProbePosition()
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f) };
            scene.AddQuad(new Vector3(1.3f, 1.3f, 1.3f), new Vector3(1.3f, 1.3f, 2.2f), new Vector3(2.2f, 1.3f, 2.2f), new Vector3(2.2f, 1.3f, 1.3f),
                new BakeSurface { albedo = new Vector3(0.5f), owner = 1, doubleSided = true });
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.High);
            List<BakeSurfel> surfels = SurfelGeneration.Generate(scene, new BvhRayCaster(scene), profile.surfelSpacing);
            BakePage page = ProbePlacement.Place(scene, surfels, profile)[0];
            int resolution = profile.indexResolution;
            int Level(int x, int y, int z)
            {
                Assert.IsTrue(BrickLayout.TryDecodeIndexEntry(page.index[BrickLayout.IndexOf(x, y, z, resolution)], out _, out int level, out _));
                return level;
            }
            int finest = int.MaxValue, coarsest = 0;
            for (int z = 0; z < resolution; ++z)
                for (int y = 0; y < resolution; ++y)
                    for (int x = 0; x < resolution; ++x)
                    {
                        int level = Level(x, y, z);
                        finest = Math.Min(finest, level);
                        coarsest = Math.Max(coarsest, level);
                        if (x + 1 < resolution) Assert.LessOrEqual(Math.Abs(level - Level(x + 1, y, z)), 1, $"x face at {x},{y},{z}");
                        if (y + 1 < resolution) Assert.LessOrEqual(Math.Abs(level - Level(x, y + 1, z)), 1, $"y face at {x},{y},{z}");
                        if (z + 1 < resolution) Assert.LessOrEqual(Math.Abs(level - Level(x, y, z + 1)), 1, $"z face at {x},{y},{z}");
                    }
            Assert.AreEqual(0, finest);
            Assert.GreaterOrEqual(coarsest, 2, "The page still holds coarse bricks away from the quad.");

            SeamGeneration.Generate(new List<BakePage> { page }, profile);
            Assert.Greater(page.seams.Count, 0);
            Vector3 pageOrigin = PageAddress.OriginOf(page.coord);
            foreach (ProbeSeamRecord seam in page.seams)
            {
                BakeBrick fine = page.bricks[(int)seam.destinationTexel / BrickLayout.ProbesPerBrick];
                Vector3 probe = fine.probePositions[(int)seam.destinationTexel % BrickLayout.ProbesPerBrick];
                Assert.AreEqual(SeamSource.SamePage, SeamSource.Neighbour(seam.source), "A one-page bake seams within its page.");
                BakeBrick coarse = page.bricks[SeamSource.Brick(seam.source)];
                Assert.AreEqual(fine.level + 1, coarse.level, "A seam reads the brick one level coarser.");
                Vector3 coarseOrigin = pageOrigin + new Vector3(coarse.originX, coarse.originY, coarse.originZ) * profile.finestBrickSize;
                var halfCells = new Vector3((seam.source >> 20) & 15u, (seam.source >> 24) & 15u, (seam.source >> 28) & 15u);
                Vector3 stored = coarseOrigin + halfCells * (0.5f * BrickLayout.Spacing(profile.finestSpacing, coarse.level));
                Assert.Less(Vector3.Distance(stored, probe), 1e-3f, $"seam of probe {probe}");
            }
        }
    }
}
