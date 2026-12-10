using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class BrickLayoutTests
    {
        [TestCase(EGlobalIlluminationProfile.Mobile, 8, 4)]
        [TestCase(EGlobalIlluminationProfile.Standard, 8, 4)]
        [TestCase(EGlobalIlluminationProfile.High, 16, 5)]
        public void Profiles_IndexAndLevelsFitOnePage(EGlobalIlluminationProfile kind, int indexResolution, int levelCount)
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(kind);
            Assert.AreEqual(indexResolution, profile.indexResolution);
            Assert.AreEqual(levelCount, profile.levelCount);
            float coarsest = profile.finestBrickSize * (1 << (profile.levelCount - 1));
            Assert.AreEqual(PageAddress.PageSize, coarsest, "The coarsest brick spans exactly one page.");
            Assert.LessOrEqual(profile.atlasBricksX * BrickLayout.ProbesPerAxis, 1024, "Atlas texel coordinates fit 10 bits.");
            Assert.LessOrEqual(profile.atlasBrickCount, 1 << 20, "Brick slots fit the index entry's 20 bits.");
            long sourceBytes = (long)profile.atlasBrickCount * BrickLayout.ProbesPerBrick * profile.gatherDirectionCount * 4;
            Assert.LessOrEqual(sourceBytes, 512L << 20, "The gather sources of a full atlas stay within 512 MiB.");
            Assert.AreEqual(0, profile.surfelCapacity % GlobalIlluminationProfile.SurfelStateWidth);
        }

        [Test]
        public void IndexEntries_RoundTrip()
        {
            uint entry = BrickLayout.IndexEntry(12345, 3, true);
            Assert.IsTrue(BrickLayout.TryDecodeIndexEntry(entry, out int slot, out int level, out bool allFast));
            Assert.AreEqual((12345, 3, true), (slot, level, allFast));
            Assert.IsFalse(BrickLayout.TryDecodeIndexEntry(0u, out _, out _, out _));
        }

        [Test]
        public void BrickOrigin_RoundsTheIndexCellDownToItsLevel()
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.High);
            var cell = BrickLayout.IndexCell(new Vector3(13.7f, 2.1f, 31.99f), profile.finestBrickSize, profile.indexResolution);
            Assert.AreEqual((6, 1, 15), cell);
            Assert.AreEqual(new Vector3(12, 0, 28), BrickLayout.BrickOrigin(cell, 1, profile.finestBrickSize));
            Assert.AreEqual(new Vector3(8, 0, 24), BrickLayout.BrickOrigin(cell, 2, profile.finestBrickSize));
        }

        [Test]
        public void AtlasOrigins_AreDisjoint()
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile);
            var seen = new System.Collections.Generic.HashSet<(int, int, int)>();
            for (int slot = 0; slot < profile.atlasBrickCount; ++slot)
            {
                var origin = BrickLayout.AtlasOrigin(slot, profile.atlasBricksX, profile.atlasBricksY);
                Assert.IsTrue(seen.Add(origin));
                Assert.Less(origin.z, profile.atlasBricksZ * BrickLayout.ProbesPerAxis);
            }
        }
    }
}
