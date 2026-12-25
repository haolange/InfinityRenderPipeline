using System;
using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class ProbeInterpolationTests
    {
        private const float Spacing = 1.0f;

        private static ProbeCoefficients Constant(float value) => new ProbeCoefficients
        {
            zeroOrder = new Vector3(value, value * 2.0f, value * 3.0f),
            firstOrderRed = new Vector3(value * 0.1f, 0.0f, 0.0f),
            firstOrderGreen = new Vector3(0.0f, value * 0.2f, 0.0f),
            firstOrderBlue = new Vector3(0.0f, 0.0f, value * 0.3f),
        };

        private static ProbeCorner Clear(ProbeCoefficients coefficients) => new ProbeCorner
        {
            coefficients = coefficients,
            trilinear = 0.125f,
            valid = true,
            depthMean = 1.0f,
            depthMeanSquare = 1.0f,
            distance = 1.0f,
            facing = 1.0f,
        };

        private static ProbeCorner Occluded(ProbeCoefficients coefficients)
        {
            ProbeCorner corner = Clear(coefficients);
            corner.depthMean = 0.05f;
            corner.depthMeanSquare = 0.05f * 0.05f;
            corner.distance = 2.0f;
            return corner;
        }

        private static void AssertEqual(ProbeCoefficients expected, ProbeCoefficients actual, float relativeTolerance)
        {
            AssertEqual(expected.zeroOrder, actual.zeroOrder, relativeTolerance);
            AssertEqual(expected.firstOrderRed, actual.firstOrderRed, relativeTolerance);
            AssertEqual(expected.firstOrderGreen, actual.firstOrderGreen, relativeTolerance);
            AssertEqual(expected.firstOrderBlue, actual.firstOrderBlue, relativeTolerance);
        }

        private static void AssertEqual(Vector3 expected, Vector3 actual, float relativeTolerance)
        {
            Assert.AreEqual(expected.X, actual.X, relativeTolerance * MathF.Max(MathF.Abs(expected.X), 1e-3f));
            Assert.AreEqual(expected.Y, actual.Y, relativeTolerance * MathF.Max(MathF.Abs(expected.Y), 1e-3f));
            Assert.AreEqual(expected.Z, actual.Z, relativeTolerance * MathF.Max(MathF.Abs(expected.Z), 1e-3f));
        }

        [Test]
        public void Chebyshev_WithinMeanDistance_IsOne()
        {
            Assert.AreEqual(1.0f, ProbeInterpolation.ChebyshevVisibility(0.2f, 0.04f, 0.0f, Spacing));
            Assert.AreEqual(1.0f, ProbeInterpolation.ChebyshevVisibility(0.2f, 0.04f, 0.5f, Spacing));
            // At the mean plus the quarter spacing tolerance.
            float atMean = 0.2f * 2.0f * MathF.Sqrt(3.0f) * Spacing + 0.25f * Spacing;
            Assert.AreEqual(1.0f, ProbeInterpolation.ChebyshevVisibility(0.2f, 0.04f, atMean, Spacing));
        }

        [Test]
        public void Chebyshev_BeyondMean_DecreasesMonotonically()
        {
            float previous = 1.0f;
            for (float distance = 1.0f; distance <= 6.0f; distance += 0.25f)
            {
                float visibility = ProbeInterpolation.ChebyshevVisibility(0.2f, 0.04f, distance, Spacing);
                Assert.LessOrEqual(visibility, previous);
                Assert.GreaterOrEqual(visibility, 0.0f);
                previous = visibility;
            }
            Assert.Less(previous, 1.0f);
        }

        [Test]
        public void Chebyshev_AtTwiceMeanWithFloorVariance_IsNearZero()
        {
            // Normalized distance 0.4 = twice the mean of 0.2.
            float distance = 0.4f * 2.0f * MathF.Sqrt(3.0f) * Spacing + 0.25f * Spacing;
            float visibility = ProbeInterpolation.ChebyshevVisibility(0.2f, 0.04f, distance, Spacing);
            Assert.Less(visibility, 0.01f);
            Assert.GreaterOrEqual(visibility, 0.0f);
        }

        [Test]
        public void Blend_AllCornersInvalid_ReturnsZero()
        {
            var corners = new ProbeCorner[8];
            for (int i = 0; i < 8; ++i)
            {
                corners[i] = Clear(Constant(3.0f));
                corners[i].valid = false;
            }
            ProbeCoefficients result = ProbeInterpolation.BlendBoundary(corners, Spacing);
            Assert.AreEqual(Vector3.Zero, result.zeroOrder);
            Assert.AreEqual(Vector3.Zero, result.firstOrderRed);
            Assert.AreEqual(Vector3.Zero, result.firstOrderGreen);
            Assert.AreEqual(Vector3.Zero, result.firstOrderBlue);
        }

        [Test]
        public void Blend_OccludedCornersDoNotLeak()
        {
            ProbeCoefficients clear = Constant(1.0f);
            ProbeCoefficients bright = Constant(100.0f);
            var corners = new ProbeCorner[8];
            for (int i = 0; i < 8; ++i)
            {
                corners[i] = i < 4 ? Clear(clear) : Occluded(bright);
            }
            AssertEqual(clear, ProbeInterpolation.BlendBoundary(corners, Spacing), 0.02f);
        }

        [Test]
        public void Blend_WithoutVisibility_WouldLeak()
        {
            // Guards the test above: with every corner clear the bright corners dominate, so the no-leak result comes from the weights.
            ProbeCoefficients clear = Constant(1.0f);
            ProbeCoefficients bright = Constant(100.0f);
            var corners = new ProbeCorner[8];
            for (int i = 0; i < 8; ++i)
            {
                corners[i] = Clear(i < 4 ? clear : bright);
            }
            float blended = ProbeInterpolation.BlendBoundary(corners, Spacing).zeroOrder.X;
            Assert.AreEqual(50.5f, blended, 1e-3f);
        }

        [Test]
        public void Blend_FacingAwayCornersWeighZero()
        {
            ProbeCoefficients near = Constant(2.0f);
            ProbeCoefficients away = Constant(50.0f);
            var corners = new ProbeCorner[8];
            for (int i = 0; i < 8; ++i)
            {
                corners[i] = Clear(i < 3 ? near : away);
                if (i >= 3)
                {
                    corners[i].facing = -1.0f;
                }
            }
            AssertEqual(near, ProbeInterpolation.BlendBoundary(corners, Spacing), 1e-5f);
        }

        [Test]
        public void Blend_WeightsAreNormalized()
        {
            ProbeCoefficients coefficients = Constant(4.0f);
            var corners = new ProbeCorner[8];
            for (int i = 0; i < 8; ++i)
            {
                corners[i] = Clear(coefficients);
            }
            AssertEqual(coefficients, ProbeInterpolation.BlendBoundary(corners, Spacing), 1e-5f);

            // Unequal trilinear weights still normalize.
            for (int i = 0; i < 8; ++i)
            {
                corners[i].trilinear = 0.01f * (i + 1);
            }
            AssertEqual(coefficients, ProbeInterpolation.BlendBoundary(corners, Spacing), 1e-5f);
        }

        private static ResidencyPage Page(int surfels, int bricks, int seams) => new ResidencyPage { surfelCount = surfels, brickCount = bricks, seamCount = seams };

        [Test]
        public void Capacity_SmallPages_LowerToGranules()
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile);
            var pages = new[] { Page(10, 1, 0), Page(20, 2, 4), Page(30, 3, 8) };
            GlobalIlluminationCapacity capacity = GlobalIlluminationCapacity.Of(profile, pages);
            Assert.AreEqual(3, capacity.shadingPages);
            Assert.AreEqual(3, capacity.transportPages);
            Assert.AreEqual(GlobalIlluminationProfile.SurfelStateWidth, capacity.surfels);
            Assert.AreEqual(8 * GlobalIlluminationProfile.SurfelStateWidth, capacity.visibilityValues);
            Assert.AreEqual(1, capacity.atlasBricksZ);
            Assert.AreEqual(profile.atlasBricksX, capacity.atlasBricksX);
            Assert.AreEqual(profile.atlasBricksY, capacity.atlasBricksY);
            Assert.AreEqual(12, capacity.seams);
        }

        [Test]
        public void Capacity_SurfelsRoundUpToStateWidth()
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile);
            int width = GlobalIlluminationProfile.SurfelStateWidth;
            var pages = new[] { Page(width + 1, 1, 1) };
            Assert.AreEqual(2 * width, GlobalIlluminationCapacity.Of(profile, pages).surfels);
            pages[0] = Page(width, 1, 1);
            Assert.AreEqual(width, GlobalIlluminationCapacity.Of(profile, pages).surfels);
        }

        [Test]
        public void Capacity_EmptyDirectory_IsAtLeastOne()
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile);
            GlobalIlluminationCapacity capacity = GlobalIlluminationCapacity.Of(profile, ReadOnlySpan<ResidencyPage>.Empty);
            Assert.AreEqual(1, capacity.shadingPages);
            Assert.AreEqual(1, capacity.transportPages);
            Assert.AreEqual(GlobalIlluminationProfile.SurfelStateWidth, capacity.surfels);
            Assert.AreEqual(1, capacity.atlasBricksZ);
            Assert.GreaterOrEqual(capacity.seams, 1);
            Assert.GreaterOrEqual(capacity.visibilityValues, 1);
        }

        [Test]
        public void Capacity_HugePages_ClampToProfile()
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile);
            var pages = new ResidencyPage[10];
            for (int i = 0; i < pages.Length; ++i)
            {
                pages[i] = Page(ProbeSourceReference.MaxSurfelsPerPage, profile.atlasBrickCount, profile.seamCapacity);
            }
            GlobalIlluminationCapacity capacity = GlobalIlluminationCapacity.Of(profile, pages);
            Assert.AreEqual(profile.atlasBricksZ, capacity.atlasBricksZ);
            Assert.LessOrEqual(capacity.surfels, profile.surfelCapacity);
            Assert.AreEqual(profile.surfelCapacity, capacity.surfels);
            Assert.AreEqual(profile.seamCapacity, capacity.seams);
            Assert.AreEqual(profile.shadingPageCapacity, capacity.shadingPages);
            Assert.AreEqual(profile.atlasBrickCount, capacity.atlasBrickCount);
        }

        [Test]
        public void Capacity_SummedSurfelsBeyondIntRange_StillClampToProfile()
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile);
            var pages = new ResidencyPage[4];
            for (int i = 0; i < pages.Length; ++i)
            {
                pages[i] = Page(int.MaxValue / 2, 1, 1);
            }
            Assert.AreEqual(profile.surfelCapacity, GlobalIlluminationCapacity.Of(profile, pages).surfels);
        }

        [Test]
        public void Capacity_OfProfile_EqualsProfileLimits()
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile);
            GlobalIlluminationCapacity capacity = GlobalIlluminationCapacity.Of(profile);
            Assert.AreEqual(profile.shadingPageCapacity, capacity.shadingPages);
            Assert.AreEqual(profile.transportPageCapacity, capacity.transportPages);
            Assert.AreEqual(profile.surfelCapacity, capacity.surfels);
            Assert.AreEqual(profile.visibilityValueCapacity, capacity.visibilityValues);
            Assert.AreEqual(profile.seamCapacity, capacity.seams);
            Assert.AreEqual(profile.atlasBricksX, capacity.atlasBricksX);
            Assert.AreEqual(profile.atlasBricksY, capacity.atlasBricksY);
            Assert.AreEqual(profile.atlasBricksZ, capacity.atlasBricksZ);
        }

        [Test]
        public void Capacity_Equals_DistinguishesCapacities()
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile);
            GlobalIlluminationCapacity full = GlobalIlluminationCapacity.Of(profile);
            GlobalIlluminationCapacity small = GlobalIlluminationCapacity.Of(profile, new[] { Page(10, 1, 1) });
            GlobalIlluminationCapacity smallAgain = GlobalIlluminationCapacity.Of(profile, new[] { Page(10, 1, 1) });
            Assert.IsTrue(small.Equals(smallAgain));
            Assert.AreEqual(small.GetHashCode(), smallAgain.GetHashCode());
            Assert.IsFalse(full.Equals(small));
            Assert.IsFalse(small.Equals(full));
        }
    }
}
