using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class PageAddressTests
    {
        [Test]
        public void Coordinates_FloorTowardNegativeInfinity()
        {
            Assert.AreEqual(new PageCoord(0, 0, 0), PageAddress.CoordOf(new Vector3(0.1f, 31.9f, 0)));
            Assert.AreEqual(new PageCoord(-1, -1, 1), PageAddress.CoordOf(new Vector3(-0.1f, -32.0f, 32.0f)));
        }

        [Test]
        public void PackedCoordinates_RoundTripOverTheWholeRange()
        {
            for (int x = PageAddress.CoordinateMin; x <= PageAddress.CoordinateMax; x += 37)
            {
                var coord = new PageCoord(x, -x - 1 < PageAddress.CoordinateMin ? 0 : -x - 1, x / 2);
                Assert.AreEqual(coord, PageAddress.Unpack(PageAddress.Pack(coord)));
            }
        }

        // Every coordinate of the representable range that maps to one toroidal texel has a distinct tag, so an entry answers
        // only for the page written into it.
        [Test]
        public void ToroidalTag_IsExact()
        {
            var written = new PageCoord(5, 3, -60);
            uint entry = PageAddress.TableEntry(written, 17);
            Assert.AreEqual(17, PageAddress.SlotOf(entry, written));
            var texel = PageAddress.TableTexel(written);
            int aliases = 0;
            for (int x = PageAddress.CoordinateMin; x <= PageAddress.CoordinateMax; ++x)
            {
                if ((x & 63) != texel.x) continue;
                for (int y = PageAddress.CoordinateMin; y <= PageAddress.CoordinateMax; ++y)
                {
                    if ((y & 31) != texel.y) continue;
                    for (int z = PageAddress.CoordinateMin; z <= PageAddress.CoordinateMax; z += 64)
                    {
                        var other = new PageCoord(x, y, (z & ~63) | texel.z);
                        if (other.Equals(written)) continue;
                        aliases++;
                        Assert.AreEqual(-1, PageAddress.SlotOf(entry, other), $"{other} aliases {written}");
                    }
                }
            }
            Assert.Greater(aliases, 1000);
            Assert.AreEqual(-1, PageAddress.SlotOf(0u, written), "An empty entry holds no page.");
        }
    }
}
