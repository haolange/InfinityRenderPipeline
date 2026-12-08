using System;
using NUnit.Framework;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class ShadowResolutionHistoryTests
    {
        const ulong CameraA = 1;
        const ulong CameraB = 2;

        [Test]
        public void ProjectedPixels_MapToPowerOfTwoTiers_AndCapSixFaceCubes()
        {
            Assert.AreEqual(128, ShadowResolutionHistory.TargetTierFromProjectedPixels(90f, 128, 1024));
            Assert.AreEqual(256, ShadowResolutionHistory.TargetTierFromProjectedPixels(260f, 128, 1024));
            Assert.AreEqual(512, ShadowResolutionHistory.TargetTierFromProjectedPixels(520f, 128, 1024));
            Assert.AreEqual(1024, ShadowResolutionHistory.TargetTierFromProjectedPixels(1200f, 128, 1024));

            var history = new ShadowResolutionHistory();
            int spotRes = history.Resolve(1, CameraA, 1200f, 1, 128, 1024, 2048, time: 0.0, frame: 1);
            int pointRes = history.Resolve(2, CameraA, 1200f, 6, 128, 1024, 2048, time: 0.0, frame: 1);
            Assert.AreEqual(1024, spotRes);
            Assert.AreEqual(512, pointRes, "Six-face cube lights are capped to atlasRes/4 so one point light cannot exhaust the atlas.");
        }

        // The frame number stays frozen (Edit mode): the cooldown runs on realtime alone.
        [Test]
        public void HysteresisAndCooldown_PreventResolutionThrashingOnCameraJitter()
        {
            var history = new ShadowResolutionHistory();
            int tier = history.Resolve(10, CameraA, 260f, 1, 128, 1024, 2048, time: 0.0, frame: 1);
            Assert.AreEqual(256, tier);

            // Above the naive 384 px threshold but inside the upgrade deadband (< 256 * 1.5 * 1.25 = 480).
            tier = history.Resolve(10, CameraA, 410f, 1, 128, 1024, 2048, time: 1.0, frame: 1);
            Assert.AreEqual(256, tier, "Upgrade hysteresis deadband must hold 256 until projectedPixels >= 480.");

            tier = history.Resolve(10, CameraA, 500f, 1, 128, 1024, 2048, time: 2.0, frame: 1);
            Assert.AreEqual(512, tier);

            tier = history.Resolve(10, CameraA, 140f, 1, 128, 1024, 2048, time: 2.1, frame: 1);
            Assert.AreEqual(512, tier, "The cooldown holds the tier for CooldownSeconds after a change.");

            // Inside the downgrade deadband (320 > 512 * 0.75 * 0.75 = 288).
            tier = history.Resolve(10, CameraA, 320f, 1, 128, 1024, 2048, time: 3.0, frame: 1);
            Assert.AreEqual(512, tier, "Downgrade hysteresis deadband must hold 512 until projectedPixels <= 288.");

            tier = history.Resolve(10, CameraA, 270f, 1, 128, 1024, 2048, time: 3.1, frame: 1);
            Assert.AreEqual(256, tier);
        }

        [Test]
        public void EachCameraKeepsItsOwnTiers()
        {
            var history = new ShadowResolutionHistory();
            Assert.AreEqual(1024, history.Resolve(10, CameraA, 1200f, 1, 128, 1024, 2048, time: 0.0, frame: 1));
            Assert.AreEqual(128, history.Resolve(10, CameraB, 90f, 1, 128, 1024, 2048, time: 0.0, frame: 1));
            history.CommitAssigned(10, CameraA, 1024, 0.0, 1);
            history.CommitAssigned(10, CameraB, 0, 0.0, 1);

            Assert.AreEqual(1024, history.Resolve(10, CameraA, 1200f, 1, 128, 1024, 2048, time: 1.0, frame: 2));
            Assert.AreEqual(1024, history.CapUpgrade(10, CameraA, 1024, 1.0, out bool incumbentA));
            Assert.IsTrue(incumbentA);
            Assert.AreEqual(1024, history.CapUpgrade(10, CameraB, 1024, 1.0, out bool incumbentB));
            Assert.IsFalse(incumbentB, "A light dropped by one camera's allocation is no incumbent there, whatever another camera holds.");
        }

        [Test]
        public void AssignedTier_CapsUpgradesForTheCooldownAndPassesDowngrades()
        {
            var history = new ShadowResolutionHistory();
            Assert.AreEqual(1024, history.CapUpgrade(7, CameraA, 1024, 0.0, out bool incumbent));
            Assert.IsFalse(incumbent, "A light that never held a tile is not capped.");

            history.CommitAssigned(7, CameraA, 512, 0.0, 1);
            Assert.AreEqual(512, history.CapUpgrade(7, CameraA, 1024, 0.1, out incumbent));
            Assert.IsTrue(incumbent);
            Assert.AreEqual(128, history.CapUpgrade(7, CameraA, 128, 0.1, out _), "Downgrades are never held back.");

            // Forced down by the budget: it may not climb back until the cooldown has elapsed.
            history.CommitAssigned(7, CameraA, 256, 0.2, 2);
            Assert.AreEqual(256, history.CapUpgrade(7, CameraA, 1024, 0.3, out _));
            Assert.AreEqual(256, history.CapUpgrade(7, CameraA, 1024, 0.2 + ShadowResolutionHistory.CooldownSeconds - 0.01, out _));
            Assert.AreEqual(1024, history.CapUpgrade(7, CameraA, 1024, 0.2 + ShadowResolutionHistory.CooldownSeconds + 0.001, out _));

            // Committing the same tier again does not restart the cooldown.
            history.CommitAssigned(7, CameraA, 256, 0.4, 3);
            Assert.AreEqual(1024, history.CapUpgrade(7, CameraA, 1024, 0.5, out _));

            // Dropped: no incumbent, no cap.
            history.CommitAssigned(7, CameraA, 0, 0.6, 4);
            Assert.AreEqual(1024, history.CapUpgrade(7, CameraA, 1024, 0.61, out incumbent));
            Assert.IsFalse(incumbent);
        }

        [Test]
        public void PrunesStaleEntriesAndAllocatesZeroManagedBytesAtSteadyState()
        {
            var history = new ShadowResolutionHistory();
            for (int id = 1; id <= 8; ++id)
                history.Resolve((ulong)id, CameraA, 300f, 1, 128, 1024, 2048, time: 0.0, frame: 1);
            Assert.AreEqual(8, history.EntryCount);

            // Keep only lights 1..2 active; entries 3..8 unseen for more than PruneFrames are pruned.
            for (int f = 100; f <= 260; f += 20)
            {
                history.Resolve(1, CameraA, 300f, 1, 128, 1024, 2048, time: f / 60.0, frame: f);
                history.Resolve(2, CameraA, 300f, 1, 128, 1024, 2048, time: f / 60.0, frame: f);
            }
            Assert.AreEqual(2, history.EntryCount);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int f = 261; f < 600; ++f)
            {
                double time = f / 60.0;
                int first = history.Resolve(1, CameraA, 300f, 1, 128, 1024, 2048, time, f);
                int second = history.Resolve(2, CameraA, 520f, 1, 128, 1024, 2048, time, f);
                first = history.CapUpgrade(1, CameraA, first, time, out _);
                second = history.CapUpgrade(2, CameraA, second, time, out _);
                history.CommitAssigned(1, CameraA, first, time, f);
                history.CommitAssigned(2, CameraA, (f & 1) == 0 ? second : 128, time, f);
            }
            long after = GC.GetAllocatedBytesForCurrentThread();
            Assert.AreEqual(0L, after - before, "Steady-state ShadowResolutionHistory must allocate 0 managed bytes.");
        }
    }
}
