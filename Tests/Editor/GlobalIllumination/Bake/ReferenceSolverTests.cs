using System;
using System.Numerics;
using NUnit.Framework;
using InfinityTech.Rendering.GlobalIllumination.Editor;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    // The closed loop on cooked data: furnace, energy decay, thin-wall leakage, the sky counted once, linearity.
    public class ReferenceSolverTests
    {
        static BakeResult s_ClosedBox;
        static BakeResult ClosedBox => s_ClosedBox ??= BakeTestScenes.Bake(BakeTestScenes.ClosedBox(0.8f, 0.1f));

        static GlobalIlluminationProfile Mobile => GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.Mobile);

        // Every surface of a closed room emits E with albedo rho: the radiosity is E / (1 - rho) everywhere (0.5 here).
        [TestCase(false)]
        [TestCase(true)]
        public void ClosedBox_ConvergesToTheFurnaceValue(bool quantized)
        {
            BakeResult result = ClosedBox;
            var solver = new ReferenceSolver(BakeTestScenes.ClosedBox(0.8f, 0.1f), result.pages, Mobile, quantized);
            solver.Iterate(80);
            double mean = BakeTestScenes.MeanOutgoing(solver, result, p => true);
            TestContext.Out.WriteLine($"furnace mean {mean:F5} (quantized {quantized}); absorbed no-surfel {result.report.noSurfelAbsorptions}, back-face {result.report.backFaceAbsorptions}");
            Assert.AreEqual(0.5, mean, quantized ? 0.5 * 0.02 : 0.5 * 0.01);
        }

        // With the lights off, 32 full iterations leave less than 0.1 % of the energy (0.8^32 = 7.9e-4): nothing holds or
        // regenerates energy, in either mode.
        [TestCase(false)]
        [TestCase(true)]
        public void LightsOff_EnergyDecaysBelowOneThousandthIn32Iterations(bool quantized)
        {
            BakeResult result = ClosedBox;
            var solver = new ReferenceSolver(BakeTestScenes.ClosedBox(0.8f, 0.1f), result.pages, Mobile, quantized);
            solver.Iterate(80);
            double initial = solver.ResolveOutgoingEnergy();
            solver.SetEmissionScale(0.0f);
            solver.Iterate(32);
            double remaining = solver.ResolveOutgoingEnergy();
            TestContext.Out.WriteLine($"remaining fraction {remaining / initial:E3} (quantized {quantized})");
            Assert.Less(remaining, 1e-3 * initial);
        }

        [Test]
        public void Linearity_DoublingTheEmissionDoublesTheResult()
        {
            BakeResult result = ClosedBox;
            var solver = new ReferenceSolver(BakeTestScenes.ClosedBox(0.8f, 0.1f), result.pages, Mobile, false);
            solver.Iterate(40);
            double single = BakeTestScenes.MeanOutgoing(solver, result, p => true);
            solver.SetEmissionScale(2.0f);
            var doubled = new ReferenceSolver(BakeTestScenes.ClosedBox(0.8f, 0.1f), result.pages, Mobile, false);
            doubled.SetEmissionScale(2.0f);
            doubled.Iterate(40);
            Assert.AreEqual(2.0 * single, BakeTestScenes.MeanOutgoing(doubled, result, p => true), 1e-5 * single);
        }

        // A dark room behind a 0.05 m double wall stays below 0.5 % of the bright room.
        [Test]
        public void ThinWall_DarkRoomStaysDark()
        {
            BakeScene scene = BakeTestScenes.TwoRooms(0.8f, 0.1f);
            BakeResult result = BakeTestScenes.Bake(scene);
            var solver = new ReferenceSolver(scene, result.pages, Mobile, false);
            solver.Iterate(60);
            double bright = BakeTestScenes.MeanOutgoing(solver, result, p => p.X < 3.72f);
            double dark = BakeTestScenes.MeanOutgoing(solver, result, p => p.X > 3.73f);
            TestContext.Out.WriteLine($"bright {bright:F5} dark {dark:E3}");
            Assert.Greater(bright, 0.3);
            Assert.Less(dark, 0.005 * bright);
        }

        // An upward floor (albedo 0.5) under a uniform sky of radiance 1 receives E/pi = 1 and sends 0.5, whether its
        // incoming comes from probe feedback (which gathers the sky) or from the sky transfer; adding both would send 1.
        [TestCase(true)]
        [TestCase(false)]
        public void SkyOnly_IsCountedOnce(bool probeFeedback)
        {
            BakeScene scene = BakeTestScenes.SkyFloor(0.5f, 1.0f);
            BakeResult result = BakeTestScenes.Bake(scene);
            var solver = new ReferenceSolver(scene, result.pages, Mobile, false) { probeFeedback = probeFeedback };
            solver.Iterate(20);
            double mean = BakeTestScenes.MeanOutgoing(solver, result, p => p.X > 4 && p.X < 28 && p.Z > 4 && p.Z < 28);
            TestContext.Out.WriteLine($"floor outgoing {mean:F5} (probe feedback {probeFeedback})");
            Assert.AreEqual(0.5, mean, 0.5 * 0.03);
        }
    }
}
