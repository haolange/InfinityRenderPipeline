using System;
using System.Numerics;
using NUnit.Framework;
using InfinityTech.Rendering.GlobalIllumination.Editor;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class BakeStageTests
    {
        [Test]
        public void Bvh_ClosestHitAndFaces()
        {
            BakeScene scene = BakeTestScenes.ClosedBox(0.8f, 0.0f);
            var caster = new BvhRayCaster(scene);
            Assert.IsTrue(caster.TraceClosest(new Vector3(2.0f), Vector3.UnitX, 100.0f, out RayHit inside));
            Assert.AreEqual(1.7f, inside.distance, 1e-4f);
            Assert.IsTrue(inside.frontFace, "The walls face inward.");
            Assert.IsTrue(caster.TraceClosest(new Vector3(10.0f, 2.0f, 2.0f), -Vector3.UnitX, 100.0f, out RayHit outside));
            Assert.IsFalse(outside.frontFace, "From outside the wall's back face is hit.");
            Assert.IsFalse(caster.TraceAny(new Vector3(10.0f, 2.0f, 2.0f), Vector3.UnitX, 100.0f));
        }

        [Test]
        public void Surfels_CoverTheSurfaceArea()
        {
            BakeScene scene = BakeTestScenes.ClosedBox(0.8f, 0.0f);
            var surfels = SurfelGeneration.Generate(scene, new BvhRayCaster(scene), 1.0f);
            double area = 0.0;
            foreach (BakeSurfel surfel in surfels)
            {
                area += MathF.PI * surfel.radius * surfel.radius;
                Assert.AreEqual(1.0f, surfel.normal.Length(), 1e-4f);
            }
            Assert.AreEqual(6.0 * 3.4 * 3.4, area, 6.0 * 3.4 * 3.4 * 1e-3, "Surfel discs carry the whole area.");
        }

        // The two rooms' coplanar floors share the voxel at x 3 .. 4 across the 0.05 m double wall: no surfel spans both.
        [Test]
        public void Surfels_DoNotMergeAcrossAThinWall()
        {
            BakeScene scene = BakeTestScenes.TwoRooms(0.8f, 0.1f);
            foreach (BakeSurfel surfel in SurfelGeneration.Generate(scene, new BvhRayCaster(scene), 1.0f))
            {
                bool brightSide = surfel.position.X < 3.725f;
                Assert.AreEqual(brightSide, surfel.owner < 11, $"surfel at {surfel.position} has owner {surfel.owner}");
            }
        }

        [Test]
        public void Placement_RefinesNearSurfaces_AndIndexesEveryCell()
        {
            BakeResult result = BakeTestScenes.Bake(BakeTestScenes.ClosedBox(0.8f, 0.0f));
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile);
            BakePage page = result.pages[0];
            foreach (uint entry in page.index)
            {
                Assert.IsTrue(BrickLayout.TryDecodeIndexEntry(entry, out int brick, out int level, out _));
                Assert.Less(brick, page.bricks.Count);
                Assert.AreEqual(page.bricks[brick].level, level);
            }
            Assert.AreEqual(0, page.bricks.Find(b => b.originX == 0 && b.originY == 0 && b.originZ == 0).level, "The box corner brick is finest.");
            Assert.AreEqual(profile.levelCount - 2, page.bricks.Find(b => b.originX == 4 && b.originY == 4 && b.originZ == 4).level, "Far from the box the bricks stay coarse.");
        }

        [Test]
        public void Transport_InsideTheBoxSeesOnlySurfels()
        {
            BakeResult result = BakeTestScenes.Bake(BakeTestScenes.ClosedBox(0.8f, 0.0f));
            BakePage page = result.pages[0];
            BakeBrick brick = page.bricks.Find(b => b.originX == 0 && b.originY == 0 && b.originZ == 0);
            int probe = BrickLayout.ProbeIndex(2, 2, 2);
            int count = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile).gatherDirectionCount;
            int surfelSources = 0;
            for (int i = 0; i < count; ++i)
            {
                uint source = brick.sources[probe * count + i];
                Assert.AreNotEqual(ProbeSourceReference.Sky, source, "A closed room has no sky.");
                surfelSources += ProbeSourceReference.IsSurfel(source) ? 1 : 0;
            }
            Assert.Greater(surfelSources, count * 0.95, "Nearly every ray finds a surfel.");
            Assert.IsTrue(brick.valid[probe]);
        }

        [Test]
        public void Payload_RoundTripsThroughTheReader()
        {
            BakeResult result = BakeTestScenes.Bake(BakeTestScenes.ClosedBox(0.8f, 0.0f));
            var reader = new PayloadReader(result.payload);
            Assert.AreEqual((uint)EGlobalIlluminationProfile.Mobile, reader.header.profile);
            ReadOnlySpan<PayloadPage> pages = reader.Read<PayloadPage>(EPayloadSection.Pages);
            Assert.AreEqual(result.pages.Count, pages.Length);
            Assert.AreEqual((uint)result.pages[0].surfels.Count, pages[0].surfelCount);
            Assert.AreEqual(result.report.surfelCount, reader.Read<SurfelRecord>(EPayloadSection.Surfels).Length);
            ReadOnlySpan<uint> albedo = reader.Read<uint>(EPayloadSection.SurfelAlbedo);
            Assert.AreEqual(result.report.surfelCount, albedo.Length);
            Assert.AreEqual(result.report.surfelCount, reader.Read<uint>(EPayloadSection.SurfelEmission).Length);
            Assert.AreEqual(PayloadWriter.PackAlbedo(new Vector3(0.8f)), albedo[0], "The cooked albedo is the sRGB code of 0.8.");
            int directions = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile).gatherDirectionCount;
            Assert.AreEqual(result.report.probeCount * directions, reader.Read<uint>(EPayloadSection.ProbeSources).Length);
            ReadOnlySpan<SurfelRecord> surfels = reader.Read<SurfelRecord>(EPayloadSection.Surfels);
            for (int i = 0; i < surfels.Length; ++i)
            {
                uint weights = surfels[i].probeWeights;
                uint sum = (weights & 0xFF) + (weights >> 8 & 0xFF) + (weights >> 16 & 0xFF) + (weights >> 24);
                Assert.IsTrue(sum == 255 || sum == 0, $"surfel {i} weights sum to {sum}");
            }
        }
    }
}
