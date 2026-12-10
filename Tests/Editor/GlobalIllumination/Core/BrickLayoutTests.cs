using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class BrickLayoutTests
    {
        [TestCase(EGlobalIlluminationProfile.Mobile, 8, 4)]
        [TestCase(EGlobalIlluminationProfile.Standard, 16, 5)]
        [TestCase(EGlobalIlluminationProfile.High, 32, 6)]
        public void Profiles_IndexAndLevelsFitOnePage(EGlobalIlluminationProfile kind, int indexResolution, int levelCount)
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(kind);
            Assert.AreEqual(indexResolution, profile.indexResolution);
            Assert.AreEqual(levelCount, profile.levelCount);
            float coarsest = profile.finestBrickSize * (1 << (profile.levelCount - 1));
            Assert.AreEqual(PageAddress.PageSize, coarsest, "The coarsest brick spans exactly one page.");
            Assert.LessOrEqual(profile.atlasBricksX * BrickLayout.ProbesPerAxis, 1024, "Atlas texel coordinates fit 10 bits.");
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
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Standard);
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
