using System;
using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using InfinityTech.Rendering.GlobalIllumination.Editor;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    // Topology across pages and capture records: the facts that a single-page, single-owner scene does not reach.
    public class BakeTopologyTests
    {
        private static readonly GlobalIlluminationProfile s_Profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile);

        // Two pages along X; the only geometry is a small vertical quad a few cells inside the first page from the shared face.
        private static List<BakePage> PlaceTwoPages()
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(64.0f, 32.0f, 32.0f) };
            scene.AddQuad(new Vector3(29.7f, 14.3f, 14.3f), new Vector3(29.7f, 15.2f, 14.3f), new Vector3(29.7f, 15.2f, 15.2f), new Vector3(29.7f, 14.3f, 15.2f),
                new BakeSurface { albedo = new Vector3(0.5f), owner = 1, doubleSided = true });
            List<BakeSurfel> surfels = SurfelGeneration.Generate(scene, new BvhRayCaster(scene), s_Profile.surfelSpacing);
            List<BakePage> pages = ProbePlacement.Place(scene, surfels, s_Profile);
            Assert.AreEqual(2, pages.Count);
            Assert.AreEqual(0, pages[0].coord.x);
            Assert.AreEqual(1, pages[1].coord.x);
            Assert.AreEqual(0, pages[1].surfels.Count, "The second page holds no geometry.");
            return pages;
        }

        private static int LevelAt(BakePage page, int x, int y, int z)
        {
            Assert.IsTrue(BrickLayout.TryDecodeIndexEntry(page.index[BrickLayout.IndexOf(x, y, z, s_Profile.indexResolution)], out _, out int level, out _));
            return level;
        }

        [Test]
        public void Placement_BalancesAcrossAPageFace()
        {
            List<BakePage> pages = PlaceTwoPages();
            int resolution = s_Profile.indexResolution;
            Assert.AreEqual(0, LevelAt(pages[0], resolution - 1, 3, 3), "The cell next to the quad is finest.");
            for (int z = 0; z < resolution; ++z)
            {
                for (int y = 0; y < resolution; ++y)
                {
                    int across = LevelAt(pages[1], 0, y, z), inside = LevelAt(pages[0], resolution - 1, y, z);
                    Assert.LessOrEqual(Math.Abs(across - inside), 1, $"levels across the face at y {y}, z {z}: {inside} vs {across}");
                }
            }
            Assert.Greater(pages[1].bricks.Count, 1, "Without geometry the second page is one brick unless its neighbour refined it.");
        }

        [Test]
        public void Seams_AcrossAPageFace_ReadTheCoarserNeighbourPageAtTheProbePosition()
        {
            List<BakePage> pages = PlaceTwoPages();
            SeamGeneration.Generate(pages, s_Profile);
            var pagesByCoord = new Dictionary<PageCoord, BakePage>();
            foreach (BakePage page in pages)
            {
                pagesByCoord.Add(page.coord, page);
            }
            int crossPage = 0;
            foreach (BakePage page in pages)
            {
                foreach (ProbeSeamRecord seam in page.seams)
                {
                    if (SeamSource.Neighbour(seam.source) == SeamSource.SamePage)
                    {
                        continue;
                    }
                    crossPage++;
                    (int dx, int dy, int dz) = SeamSource.Offset(seam.source);
                    Assert.AreNotEqual((0, 0, 0), (dx, dy, dz));
                    BakePage sourcePage = pagesByCoord[new PageCoord(page.coord.x + dx, page.coord.y + dy, page.coord.z + dz)];
                    BakeBrick fine = page.bricks[(int)seam.destinationTexel / BrickLayout.ProbesPerBrick];
                    Vector3 probe = fine.probePositions[(int)seam.destinationTexel % BrickLayout.ProbesPerBrick];
                    BakeBrick coarse = sourcePage.bricks[SeamSource.Brick(seam.source)];
                    Assert.AreEqual(fine.level + 1, coarse.level, "A seam reads the brick one level coarser.");
                    Vector3 coarseOrigin = PageAddress.OriginOf(sourcePage.coord) + new Vector3(coarse.originX, coarse.originY, coarse.originZ) * s_Profile.finestBrickSize;
                    var halfCells = new Vector3((seam.source >> 20) & 15u, (seam.source >> 24) & 15u, (seam.source >> 28) & 15u);
                    Vector3 stored = coarseOrigin + halfCells * (0.5f * BrickLayout.Spacing(s_Profile.finestSpacing, coarse.level));
                    Assert.Less(Vector3.Distance(stored, probe), 1e-3f, $"seam of probe {probe} in page {page.coord}");
                }
            }
            Assert.Greater(crossPage, 0, "The level change at the page face needs seams that cross it.");
        }

        // A capture inside a closed room: its box is the room (each face on the wall its axis ray meets), and every texel shows a
        // wall surfel, never the sky.
        [Test]
        public void ReflectionCapture_InAClosedRoom_BoxesTheRoomAndSeesOnlyWalls()
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f), skyRadiance = new Vector3(1.0f) };
            Vector3 roomMin = new Vector3(4.3f), roomMax = new Vector3(10.3f, 7.3f, 12.3f);
            BakeTestScenes.AddRoom(scene, roomMin, roomMax, new Vector3(0.5f), Vector3.Zero, 1);
            BakeSettings settings = BakeSettings.Default(EGlobalIlluminationProfile.Mobile);
            settings.maxReflectionCaptures = 2;
            BakeResult result = GlobalIlluminationBaker.Bake(scene, new BvhRayCaster(scene), settings);

            Assert.Greater(result.captures.Count, 0, "The room's walls are worth a capture.");
            foreach (BakeReflectionCapture capture in result.captures)
            {
                for (int axis = 0; axis < 3; ++axis)
                {
                    float Axis(Vector3 v) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
                    // Each face lies on the wall (within the room's extent, which is below the influence radius per axis).
                    Assert.AreEqual(Axis(roomMin), Axis(capture.boxMin), 1e-3f, $"capture {capture.center} box min on axis {axis}");
                    Assert.AreEqual(Axis(roomMax), Axis(capture.boxMax), 1e-3f, $"capture {capture.center} box max on axis {axis}");
                }
                foreach (ReflectionBinding binding in capture.bindings)
                {
                    Assert.IsTrue(ProbeSourceReference.IsSurface(binding.surfelReference), $"capture {capture.center} texel misses the walls");
                    Assert.AreEqual(0u, binding.detail >> 24, "a wall texel has no sky fraction");
                }
            }
        }

        // A closed hall of 24 x 12 x 24 m under a transport distance of 8 m: every ray that leaves the transport distance meets a wall.
        [Test]
        public void Transport_InAHallLargerThanTheTransportDistance_NeverSeesTheSky()
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f), skyRadiance = new Vector3(1.0f) };
            Vector3 hallMin = new Vector3(4.3f), hallMax = new Vector3(28.3f, 16.3f, 28.3f);
            BakeTestScenes.AddRoom(scene, hallMin, hallMax, new Vector3(0.5f), Vector3.Zero, 1);
            BakeSettings settings = BakeSettings.Default(EGlobalIlluminationProfile.Mobile);
            settings.transportDistance = 8.0f;
            settings.maxReflectionCaptures = 2;
            BakeResult result = GlobalIlluminationBaker.Bake(scene, new BvhRayCaster(scene), settings);

            Assert.Greater(result.report.farOcclusionAbsorptions, 0, "Rays out of the transport distance are absorbed by the far walls.");
            int insideProbes = 0, surfelSources = 0;
            foreach (BakePage page in result.pages)
            {
                int count = s_Profile.sourcesPerProbe;
                foreach (BakeBrick brick in page.bricks)
                {
                    for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                    {
                        Vector3 position = brick.probePositions[p];
                        bool inside = position.X > hallMin.X && position.Y > hallMin.Y && position.Z > hallMin.Z
                            && position.X < hallMax.X && position.Y < hallMax.Y && position.Z < hallMax.Z;
                        if (!inside)
                        {
                            continue;
                        }
                        insideProbes++;
                        for (int i = 0; i < count; ++i)
                        {
                            uint source = brick.sources[p * count + i].reference;
                            Assert.AreNotEqual(ProbeSourceReference.Sky, source, $"probe {position} sees the sky through a closed hall");
                            surfelSources += ProbeSourceReference.IsSurface(source) ? 1 : 0;
                        }
                    }
                }
                foreach (BakeSurfel surfel in page.surfels)
                {
                    Assert.AreEqual(0.0f, surfel.skyTransfer.X, 1e-6f, $"surfel at {surfel.position} sees the sky");
                }
            }
            Assert.Greater(insideProbes, 0);
            Assert.Greater(surfelSources, 0, "Rays inside the transport distance still find surfels.");
        }

        // The probe stages without light: surfels, placement, probe statics and transport under a short reach.
        private static BakeReport TraceTransport(BakeScene scene, out List<BakePage> pages)
        {
            var caster = new BvhRayCaster(scene);
            BakeSettings settings = BakeSettings.Default(EGlobalIlluminationProfile.Mobile);
            settings.transportDistance = 12.0f;
            settings.depthRaysPerTexel = 1;
            var report = new BakeReport();
            pages = ProbePlacement.Place(scene, SurfelGeneration.Generate(scene, caster, s_Profile.surfelSpacing), s_Profile);
            SurfelClusters.Build(pages, caster, s_Profile);
            ProbeStaticBake.Bake(pages, caster, s_Profile, settings);
            TransportBake.Bake(scene, pages, caster, s_Profile, settings, report);
            return report;
        }

        private static int SurfelSources(List<BakePage> pages, Func<Vector3, bool> probeFilter)
        {
            int found = 0, count = s_Profile.sourcesPerProbe;
            foreach (BakePage page in pages)
            {
                foreach (BakeBrick brick in page.bricks)
                {
                    for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                    {
                        for (int i = 0; i < count && probeFilter(brick.probePositions[p]); ++i)
                        {
                            found += ProbeSourceReference.IsSurface(brick.sources[p * count + i].reference) ? 1 : 0;
                        }
                    }
                }
            }
            return found;
        }

        // A surface on the face between two cooked pages, where hits round to either side, or a few millimeters off it: every
        // hit finds the surfels, which lie in the page on the surface's front side.
        [TestCase(true, 0.0f)]
        [TestCase(false, 0.0f)]
        [TestCase(true, -0.005f)]
        [TestCase(true, -0.01f)]
        [TestCase(true, 0.005f)]
        [TestCase(false, 0.005f)]
        [TestCase(false, 0.01f)]
        public void Transport_SurfaceOnAPageFace_EveryFrontHitFindsASurfel(bool facesUp, float height)
        {
            var scene = new BakeScene { volumeMin = new Vector3(0.0f, -8.0f, 0.0f), volumeMax = new Vector3(32.0f, 8.0f, 32.0f) };
            Vector3 a = new Vector3(0.0f, height, 0.0f), b = new Vector3(0.0f, height, 32.0f), c = new Vector3(32.0f, height, 32.0f), d = new Vector3(32.0f, height, 0.0f);
            var surface = new BakeSurface { albedo = new Vector3(0.5f), owner = 1 };
            if (facesUp)
            {
                scene.AddQuad(a, b, c, d, surface);
            }
            else
            {
                scene.AddQuad(a, d, c, b, surface);
            }
            Assert.AreEqual(facesUp ? 1.0f : -1.0f, scene.TriangleNormal(0).Y);
            BakeReport report = TraceTransport(scene, out List<BakePage> pages);
            foreach (BakePage page in pages)
            {
                Assert.AreEqual(page.coord.y == (facesUp ? 0 : -1), page.surfels.Count > 0, $"page {page.coord} holds the surfels of its own side only");
            }
            Assert.Greater(SurfelSources(pages, p => facesUp ? p.Y > 0.5f : p.Y < -0.5f), 0);
            Assert.AreEqual(0, report.noSurfelAbsorptions);
            Assert.AreEqual(0, report.outsideVolumeAbsorptions);
        }

        // A thin two-sided sheet has a surfel on each side, absorbs no ray and invalidates no probe.
        [Test]
        public void TwoSidedSheet_IsRelitFromBothSides()
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f) };
            scene.AddQuad(new Vector3(15.5f, 10.0f, 10.0f), new Vector3(15.5f, 18.0f, 10.0f), new Vector3(15.5f, 18.0f, 18.0f), new Vector3(15.5f, 10.0f, 18.0f),
                new BakeSurface { albedo = new Vector3(0.5f), owner = 1, doubleSided = true });
            BakeReport report = TraceTransport(scene, out List<BakePage> pages);
            int left = 0, right = 0;
            foreach (BakeSurfel surfel in pages[0].surfels)
            {
                left += surfel.normal.X < -0.99f ? 1 : 0;
                right += surfel.normal.X > 0.99f ? 1 : 0;
            }
            Assert.AreEqual(64, left, "8 x 8 m at a spacing of 1 m, seen from -X");
            Assert.AreEqual(64, right, "the same sheet seen from +X");
            Assert.AreEqual(0, report.noSurfelAbsorptions);
            Assert.AreEqual(0, report.backFaceAbsorptions);
            Assert.Greater(SurfelSources(pages, p => p.X < 15.5f), 0);
            Assert.Greater(SurfelSources(pages, p => p.X > 15.5f), 0);
            foreach (BakeBrick brick in pages[0].bricks)
            {
                CollectionAssert.DoesNotContain(brick.valid, false);
            }
        }

        // The captures of a scene whose probes are all usable: placement and binding without the probe stages.
        private static List<BakeReflectionCapture> PlaceCaptures(BakeScene scene, int maxCaptures)
        {
            var caster = new BvhRayCaster(scene);
            List<BakePage> pages = ProbePlacement.Place(scene, SurfelGeneration.Generate(scene, caster, s_Profile.surfelSpacing), s_Profile);
            foreach (BakePage page in pages)
            {
                foreach (BakeBrick brick in page.bricks)
                {
                    Array.Fill(brick.valid, true);
                }
            }
            return ReflectionPlacement.Place(scene, pages, caster, s_Profile, maxCaptures);
        }

        // One capture reaches 8 m: a small share of any large volume's surface, which still deserves captures.
        [Test]
        public void ReflectionPlacement_CoversOpenGroundLargerThanOneCapture()
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(64.0f, 32.0f, 64.0f) };
            scene.AddQuad(new Vector3(0.0f, 0.37f, 0.0f), new Vector3(0.0f, 0.37f, 64.0f), new Vector3(64.0f, 0.37f, 64.0f), new Vector3(64.0f, 0.37f, 0.0f),
                new BakeSurface { albedo = new Vector3(0.5f), owner = 1 });
            List<BakeReflectionCapture> captures = PlaceCaptures(scene, 32);
            Assert.Greater(captures.Count, 8, "64 x 64 m of ground holds more than eight discs of 8 m radius.");
            for (int i = 0; i < captures.Count; ++i)
            {
                for (int j = 0; j < i; ++j)
                {
                    Assert.Greater(Vector3.Distance(captures[i].center, captures[j].center), 4.0f, "Captures spread over the ground.");
                }
            }
        }

        // A closed hall of 70 m: from every capture one end wall lies beyond the 32 m a texel's ray reaches.
        [Test]
        public void ReflectionCapture_InAHallLongerThanItsRays_NeverSeesTheSky()
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(96.0f, 32.0f, 32.0f) };
            // No two walls stand equally far from a capture: a texel's diagonal ray would then run along their shared edge.
            BakeTestScenes.AddRoom(scene, new Vector3(4.3f, 4.6f, 4.1f), new Vector3(74.3f, 9.7f, 12.5f), new Vector3(0.5f), Vector3.Zero, 1);
            List<BakeReflectionCapture> captures = PlaceCaptures(scene, 2);
            Assert.Greater(captures.Count, 0);
            int absorbed = 0;
            foreach (BakeReflectionCapture capture in captures)
            {
                foreach (ReflectionBinding binding in capture.bindings)
                {
                    Assert.AreNotEqual(ProbeSourceReference.Sky, binding.surfelReference, $"capture {capture.center} sees the sky through a closed hall");
                    Assert.AreEqual(0u, binding.detail >> 24, "no texel has a sky fraction");
                    absorbed += binding.surfelReference == ProbeSourceReference.Absorb ? 1 : 0;
                }
            }
            Assert.Greater(absorbed, 0, "The far end wall absorbs.");
        }

        // The cooked visibility of one light at the floor's surfels, by position: a 32 x 32 m floor under a horizontal blocker.
        private static List<(Vector3 position, byte value)> FloorVisibility(BakeLight light, Vector2 blockerMin, Vector2 blockerMax, float blockerHeight)
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f) };
            BakeSurface Surface(uint owner) => new BakeSurface { albedo = new Vector3(0.5f), owner = owner, castsShadow = true, renderingLayers = 1 };
            void Slab(float x0, float z0, float x1, float z1, float y, uint owner)
                => scene.AddQuad(new Vector3(x0, y, z0), new Vector3(x0, y, z1), new Vector3(x1, y, z1), new Vector3(x1, y, z0), Surface(owner));
            Slab(0.0f, 0.0f, 32.0f, 32.0f, 0.37f, 1);
            Slab(blockerMin.X, blockerMin.Y, blockerMax.X, blockerMax.Y, blockerHeight, 2);
            light.castShadows = true;
            light.cullingMask = -1;
            light.casterLayers = 1;
            scene.lights.Add(light);
            var caster = new BvhRayCaster(scene);
            List<BakePage> pages = ProbePlacement.Place(scene, SurfelGeneration.Generate(scene, caster, s_Profile.surfelSpacing), s_Profile);
            VisibilityBake.Bake(scene, pages, caster, BakeSettings.Default(EGlobalIlluminationProfile.Mobile));
            var values = new List<(Vector3, byte)>();
            for (int s = 0; s < pages[0].surfels.Count; ++s)
            {
                if (pages[0].surfels[s].position.Y < 1.0f)
                {
                    values.Add((pages[0].surfels[s].position, pages[0].visibility[0][s]));
                }
            }
            Assert.AreEqual(1024, values.Count);
            return values;
        }

        // A box spot's rays are parallel: a 4 x 4 m blocker shadows the 4 x 4 m of floor below it, not its projection from the light.
        [Test]
        public void Visibility_OfABoxSpot_IsCastAlongItsAxis()
        {
            var light = new BakeLight { kind = EBakeLightKind.Point, position = new Vector3(16.0f, 10.0f, 16.0f), direction = -Vector3.UnitY, right = Vector3.UnitX,
                range = 40.0f, collimated = true };
            foreach ((Vector3 position, byte value) in FloorVisibility(light, new Vector2(8.0f, 14.0f), new Vector2(12.0f, 18.0f), 5.0f))
            {
                bool below = position.X > 8.0f && position.X < 12.0f && position.Z > 14.0f && position.Z < 18.0f;
                Assert.AreEqual(below ? 0 : 255, value, $"surfel {position}");
            }
        }

        // A 4 x 4 m rectangle over the edge of a blocker leaves a penumbra on the floor, where the same light as a point is all or nothing.
        [Test]
        public void Visibility_OfARectangle_HasAPenumbra()
        {
            var light = new BakeLight { kind = EBakeLightKind.Point, position = new Vector3(16.0f, 10.0f, 16.0f), direction = -Vector3.UnitY, right = Vector3.UnitX,
                range = 40.0f, rectangle = new Vector2(4.0f) };
            int partial = 0;
            foreach ((Vector3 position, byte value) in FloorVisibility(light, Vector2.Zero, new Vector2(16.0f, 32.0f), 5.0f))
            {
                // Seen from the floor, the blocker's edge projects the emitter's 14..18 m in x onto about 14..18 m.
                if (position.X < 13.0f || position.X > 19.0f)
                {
                    Assert.AreEqual(position.X < 13.0f ? 0 : 255, value, $"surfel {position}");
                }
                partial += value > 0 && value < 255 ? 1 : 0;
            }
            Assert.Greater(partial, 64, "The penumbra spans several rows of 32 surfels.");
            light.rectangle = Vector2.Zero;
            foreach ((Vector3 _, byte value) in FloorVisibility(light, Vector2.Zero, new Vector2(16.0f, 32.0f), 5.0f))
            {
                Assert.IsTrue(value == 0 || value == 255);
            }
        }

        [Test]
        public void Transport_UnderOpenSky_SeesTheSky()
        {
            BakeScene scene = BakeTestScenes.SkyFloor(0.5f, 1.0f);
            BakeResult result = BakeTestScenes.Bake(scene);
            int skySources = 0;
            int count = s_Profile.sourcesPerProbe;
            foreach (BakePage page in result.pages)
            {
                foreach (BakeBrick brick in page.bricks)
                {
                    for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                    {
                        if (brick.probePositions[p].Y < 2.0f)
                        {
                            continue;
                        }
                        for (int i = 0; i < count; ++i)
                        {
                            skySources += brick.sources[p * count + i].reference == ProbeSourceReference.Sky ? 1 : 0;
                        }
                    }
                }
                Assert.Greater(page.surfels.Count, 0);
                foreach (BakeSurfel surfel in page.surfels)
                {
                    Assert.Greater(surfel.skyTransfer.X, 0.2f, $"floor surfel at {surfel.position}");
                }
            }
            Assert.Greater(skySources, 0);
        }

        // A 4 x 4 m quad on y = 0 facing +Y, uv (0,0)-(2,2) and vertex colors affine over the quad.
        [Test]
        public void Surfels_CarryTheTriangleUvDensityAndBlendedVertexColor()
        {
            var scene = new BakeScene { volumeMin = new Vector3(-2.0f), volumeMax = new Vector3(6.0f) };
            var surface = new BakeSurface { albedo = new Vector3(0.5f), owner = 1 };
            // Corners A (0,0), B (0,4), C (4,4), D (4,0) in (x, z); D = A + C - B keeps the color affine across both triangles.
            Vector3[] corners = { new Vector3(0, 0, 0), new Vector3(0, 0, 4), new Vector3(4, 0, 4), new Vector3(4, 0, 0) };
            uint[] colors = { Pack(20, 40, 60, 255), Pack(220, 40, 100, 255), Pack(220, 200, 180, 255), Pack(20, 200, 140, 255) };
            Vector2[] uvs = new Vector2[4];
            for (int i = 0; i < 4; ++i)
            {
                uvs[i] = new Vector2(corners[i].X, corners[i].Z) * 0.5f;
            }
            scene.AddTriangle(corners[0], corners[1], corners[2], uvs[0], uvs[1], uvs[2], colors[0], colors[1], colors[2], surface);
            scene.AddTriangle(corners[0], corners[2], corners[3], uvs[0], uvs[2], uvs[3], colors[0], colors[2], colors[3], surface);
            Assert.Greater(scene.TriangleNormal(0).Y, 0.99f);

            List<BakeSurfel> surfels = SurfelGeneration.Generate(scene, new BvhRayCaster(scene), s_Profile.surfelSpacing);
            Assert.AreEqual(16, surfels.Count);
            foreach (BakeSurfel surfel in surfels)
            {
                Assert.AreEqual(0.5f, surfel.uvDensity, 1e-3f);
                Assert.AreEqual(surfel.position.X * 0.5f, surfel.uv.X, 1e-3f, $"uv.x at {surfel.position}");
                Assert.AreEqual(surfel.position.Z * 0.5f, surfel.uv.Y, 1e-3f, $"uv.y at {surfel.position}");
                // The triangle (A, B, C) holds z >= x, (A, C, D) holds z <= x.
                bool upper = surfel.position.Z >= surfel.position.X;
                int[] triangle = upper ? new[] { 0, 1, 2 } : new[] { 0, 2, 3 };
                Vector3 weights = BarycentricXZ(corners[triangle[0]], corners[triangle[1]], corners[triangle[2]], surfel.position);
                for (int shift = 0; shift < 32; shift += 8)
                {
                    float expected = Channel(colors[triangle[0]], shift) * weights.X + Channel(colors[triangle[1]], shift) * weights.Y + Channel(colors[triangle[2]], shift) * weights.Z;
                    Assert.AreEqual(expected, Channel(surfel.vertexColor, shift), 1.0f, $"color channel {shift / 8} at {surfel.position}");
                }
            }
        }

        // Each coplanar strip keeps the capture coordinates of its own renderer and submesh.
        [TestCase(5u, 9u)]
        [TestCase(9u, 5u)]
        public void Surfels_KeepEachOwnersCaptureUv(uint largeOwner, uint smallOwner)
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f) };
            // Large owner: uv in [0, 1]; small owner: uv in [100, 101].
            AddStrip(scene, 2.0f, 2.7f, new Vector2(0.0f, 0.0f), largeOwner);
            AddStrip(scene, 2.7f, 3.0f, new Vector2(100.0f, 100.0f), smallOwner);
            List<BakeSurfel> surfels = SurfelGeneration.Generate(scene, new BvhRayCaster(scene), 1.0f);
            Assert.AreEqual(2, surfels.Count);
            foreach (BakeSurfel surfel in surfels)
            {
                if (surfel.owner == largeOwner)
                {
                    Assert.Less(surfel.uv.X, 10.0f);
                    Assert.Less(surfel.uv.Y, 10.0f);
                }
                else
                {
                    Assert.AreEqual(smallOwner, surfel.owner);
                    Assert.Greater(surfel.uv.X, 90.0f);
                    Assert.Greater(surfel.uv.Y, 90.0f);
                }
            }
        }

        // An upward strip over x0..x1, z 2..3 at y 0.5 with uv = base + (x - 2, z - 2).
        private static void AddStrip(BakeScene scene, float x0, float x1, Vector2 uvBase, uint owner)
        {
            var surface = new BakeSurface { albedo = new Vector3(0.5f), owner = owner };
            Vector3 a = new Vector3(x0, 0.5f, 2.0f), b = new Vector3(x0, 0.5f, 3.0f), c = new Vector3(x1, 0.5f, 3.0f), d = new Vector3(x1, 0.5f, 2.0f);
            Vector2 Uv(Vector3 p) => uvBase + new Vector2(p.X - 2.0f, p.Z - 2.0f);
            scene.AddTriangle(a, b, c, Uv(a), Uv(b), Uv(c), BakeScene.White, BakeScene.White, BakeScene.White, surface);
            scene.AddTriangle(a, c, d, Uv(a), Uv(c), Uv(d), BakeScene.White, BakeScene.White, BakeScene.White, surface);
        }

        // Only the probe at (10, 10, 10) is invalid: small back-facing triangles stand 3 m away along 24 of its 64 validity ray
        // directions. No ray of its 26 offset rays (1.73 m) reaches them, and no segment between the corners of its cells does.
        [Test]
        public void Classify_CellsWithAnInvalidCorner_AreBoundary()
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f) };
            var target = new Vector3(10.0f);
            BakeSettings settings = BakeSettings.Default(EGlobalIlluminationProfile.Mobile);
            for (int i = 0; i < 24; ++i)
            {
                Vector3 direction = ProbeDirections.Fibonacci(i, settings.validityRayCount);
                Vector3 tangent = Vector3.Normalize(Vector3.Cross(direction, MathF.Abs(direction.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
                Vector3 bitangent = Vector3.Cross(direction, tangent);
                Vector3 center = target + direction * 3.0f;
                Vector3 Corner(float angle) => center + 0.4f * (MathF.Cos(angle) * tangent + MathF.Sin(angle) * bitangent);
                // Counter-clockwise about +direction: the front face looks away from the probe, which sees the back.
                scene.AddTriangle(Corner(0.0f), Corner(2.0943952f), Corner(4.1887904f), new BakeSurface { albedo = new Vector3(0.5f), owner = (uint)(i + 1) });
            }
            var caster = new BvhRayCaster(scene);
            List<BakeSurfel> surfels = SurfelGeneration.Generate(scene, caster, s_Profile.surfelSpacing);
            List<BakePage> pages = ProbePlacement.Place(scene, surfels, s_Profile);
            ProbeStaticBake.Bake(pages, caster, s_Profile, settings);

            int checkedBricks = 0;
            foreach (BakePage page in pages)
            {
                foreach (BakeBrick brick in page.bricks)
                {
                    for (int p = 0; p < BrickLayout.ProbesPerBrick; ++p)
                    {
                        if (Vector3.Distance(brick.probePositions[p], target) > 1e-4f)
                        {
                            continue;
                        }
                        checkedBricks++;
                        Assert.AreEqual(0, brick.level, "The quads refine the bricks around the probe to the finest level.");
                        Assert.IsFalse(brick.valid[p], "More than a quarter of the rays hit a back face.");
                        int px = p % 5, py = p / 5 % 5, pz = p / 25;
                        for (int cz = 0; cz < BrickLayout.CellsPerAxis; ++cz)
                            for (int cy = 0; cy < BrickLayout.CellsPerAxis; ++cy)
                                for (int cx = 0; cx < BrickLayout.CellsPerAxis; ++cx)
                                {
                                    bool touches = px - cx >= 0 && px - cx <= 1 && py - cy >= 0 && py - cy <= 1 && pz - cz >= 0 && pz - cz <= 1;
                                    if (!touches)
                                    {
                                        continue;
                                    }
                                    AssertOtherCornersAreClean(caster, brick, p, cx, cy, cz);
                                    ulong bit = 1ul << ((cz * BrickLayout.CellsPerAxis + cy) * BrickLayout.CellsPerAxis + cx);
                                    Assert.AreNotEqual(0ul, brick.boundaryCells & bit, $"cell {cx},{cy},{cz} has the invalid probe as a corner");
                                }
                    }
                }
            }
            Assert.Greater(checkedBricks, 0);
        }

        // The precondition that makes the classification test discriminate: the invalid probe is the only reason for Boundary.
        private static void AssertOtherCornersAreClean(IRayCaster caster, BakeBrick brick, int invalidProbe, int cx, int cy, int cz)
        {
            var corners = new List<int>();
            for (int c = 0; c < 8; ++c)
            {
                int corner = BrickLayout.ProbeIndex(cx + (c & 1), cy + ((c >> 1) & 1), cz + (c >> 2));
                corners.Add(corner);
                Assert.AreEqual(Vector3.Zero, brick.virtualOffsets[corner], "no corner is offset");
                Assert.AreEqual(corner != invalidProbe, brick.valid[corner], "only the target is invalid");
            }
            foreach (int i in corners)
            {
                foreach (int j in corners)
                {
                    Vector3 delta = brick.probePositions[j] - brick.probePositions[i];
                    float length = delta.Length();
                    if (i < j)
                    {
                        Assert.IsFalse(caster.TraceAny(brick.probePositions[i], delta / length, length), "no segment between the corners is blocked");
                    }
                }
            }
        }

        private static uint Pack(uint r, uint g, uint b, uint a) => r | g << 8 | b << 16 | a << 24;

        private static float Channel(uint color, int shift) => (color >> shift) & 0xFFu;

        // Barycentric weights of the point's (x, z) in the triangle (a, b, c).
        private static Vector3 BarycentricXZ(Vector3 a, Vector3 b, Vector3 c, Vector3 p)
        {
            float denominator = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            float u = ((b.Z - c.Z) * (p.X - c.X) + (c.X - b.X) * (p.Z - c.Z)) / denominator;
            float v = ((c.Z - a.Z) * (p.X - c.X) + (a.X - c.X) * (p.Z - c.Z)) / denominator;
            return new Vector3(u, v, 1.0f - u - v);
        }
    }
}
