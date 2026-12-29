using System;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class VisibilityResolveTests
    {
        // A caster covering the left half of the map at distance 1; receivers at distance 2. The 3x3 filter is fully shadowed
        // deep in the left half, fully lit deep in the right half, and partial within the filter radius of the edge.
        [Test]
        public void HalfPlaneCaster_MatchesTheAnalyticCoverage()
        {
            const int resolution = 64;
            var depth = new float[resolution * resolution];
            for (int y = 0; y < resolution; ++y)
                for (int x = 0; x < resolution; ++x)
                    depth[y * resolution + x] = x < resolution / 2 ? 1.0f : 1000.0f;
            Assert.AreEqual(0.0f, VisibilityResolve.PercentageCloser(depth, resolution, 0.25f, 0.5f, 2.0f, 1.0f));
            Assert.AreEqual(1.0f, VisibilityResolve.PercentageCloser(depth, resolution, 0.75f, 0.5f, 2.0f, 1.0f));
            float edge = VisibilityResolve.PercentageCloser(depth, resolution, (resolution / 2 + 0.5f) / resolution, 0.5f, 2.0f, 1.0f);
            Assert.AreEqual(2.0f / 3.0f, edge, 1e-6f, "At the first lit column one of three tap columns is shadowed.");
            Assert.AreEqual(1.0f, VisibilityResolve.PercentageCloser(depth, resolution, 0.25f, 0.5f, 0.5f, 1.0f), "A receiver in front of the caster is lit.");
        }
    }
}
