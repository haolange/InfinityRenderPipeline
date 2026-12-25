using System;
using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class ResidencyTests
    {
        [Test]
        public void RangeAllocator_FirstFit_CoalescesAndRejectsDoubleRelease()
        {
            var allocator = new RangeAllocator(10);
            Assert.IsTrue(allocator.TryAllocate(4, out int a));
            Assert.IsTrue(allocator.TryAllocate(4, out int b));
            Assert.IsFalse(allocator.TryAllocate(3, out _));
            allocator.Release(a, 4);
            allocator.Release(b, 4);
            Assert.AreEqual(10, allocator.freeCount);
            Assert.IsTrue(allocator.TryAllocate(10, out int whole), "Released neighbours coalesce.");
            Assert.AreEqual(0, whole);
            allocator.Release(whole, 10);
            Assert.Throws<InvalidOperationException>(() => allocator.Release(2, 3));
        }

        // A row of pages along x: page i reads its neighbours i-1 and i+1 when they exist.
        private static PageResidency Row(int pageCount, int shading, int transport, out ResidencyPage[] pages)
        {
            pages = new ResidencyPage[pageCount];
            var dependencies = new System.Collections.Generic.List<int>();
            for (int i = 0; i < pageCount; ++i)
            {
                pages[i] = new ResidencyPage { coord = new PageCoord(i, 0, 0), surfelCount = 10, brickCount = 4, seamCount = 1, dependencyFirst = dependencies.Count };
                if (i > 0) dependencies.Add(i - 1);
                if (i + 1 < pageCount) dependencies.Add(i + 1);
                pages[i].dependencyCount = dependencies.Count - pages[i].dependencyFirst;
            }
            var residency = new PageResidency(shading, transport, 1000, 100, 100);
            residency.SetDirectory(pages, pageCount, dependencies.ToArray());
            return residency;
        }

        private static void Frame(PageResidency residency, Vector3 point, bool markReady = true)
        {
            residency.Stage(new[] { point });
            residency.Commit();
            for (int page = 0; page < residency.pageCount; ++page)
            {
                if (markReady && residency.Level(page) != EPageResidency.None)
                {
                    residency.MarkReady(page);
                }
            }
        }

        [Test]
        public void ShadingWaitsUntilThePageAndItsSourcesAreReady()
        {
            PageResidency residency = Row(8, 1, 3, out _);
            var camera = new Vector3(3.5f * PageAddress.PageSize, 1, 1);
            residency.Stage(new[] { camera });
            Assert.AreEqual(EPageResidency.Transport, residency.StagedLevel(3), "The first frame only brings the transport in.");
            Assert.AreEqual(EPageResidency.Transport, residency.StagedLevel(2));
            Assert.AreEqual(EPageResidency.Transport, residency.StagedLevel(4));
            Assert.AreEqual(1, residency.pagesWaitingDependencies);
            residency.Commit();
            Frame(residency, camera, markReady: false);
            Assert.AreEqual(EPageResidency.Transport, residency.Level(3), "Not ready: still waiting.");
            for (int page = 2; page <= 4; ++page) residency.MarkReady(page);
            Frame(residency, camera);
            Assert.AreEqual(EPageResidency.Shading, residency.Level(3));
            Assert.AreEqual(EPageResidency.None, residency.Level(6));
        }

        [Test]
        public void MovingAway_RetiresAfterTheFence_AndSlotsComeBackWithANewGeneration()
        {
            PageResidency residency = Row(16, 1, 3, out _);
            Frame(residency, new Vector3(1.5f * PageAddress.PageSize, 1, 1));
            Frame(residency, new Vector3(1.5f * PageAddress.PageSize, 1, 1));
            Assert.AreEqual(EPageResidency.Shading, residency.Level(1));
            PageAllocation first = residency.Allocation(1);

            // Far away: the transport capacity is full of held-back slots until the fence releases them.
            residency.Stage(new[] { new Vector3(12.5f * PageAddress.PageSize, 1, 1) });
            Assert.AreEqual(EPageResidency.None, residency.StagedLevel(12), "No slot is free before the retire batch returns.");
            Assert.Greater(residency.allocationFailures, 0);
            residency.Commit();
            residency.ReleaseRetireBatch(residency.CloseRetireBatch());
            Frame(residency, new Vector3(12.5f * PageAddress.PageSize, 1, 1));
            Assert.AreEqual(EPageResidency.Transport, residency.Level(12));
            Assert.AreEqual(EPageResidency.None, residency.Level(1));
            bool reused = false;
            for (int page = 11; page <= 13; ++page)
            {
                PageAllocation allocation = residency.Allocation(page);
                if (allocation.slot == first.slot)
                {
                    reused = true;
                    Assert.AreNotEqual(first.generation, allocation.generation, "A reused slot carries a new generation.");
                }
            }
            Assert.IsTrue(reused);
        }

        [Test]
        public void Rollback_FreesWhatWasStaged()
        {
            PageResidency residency = Row(4, 1, 3, out _);
            residency.Stage(new[] { new Vector3(1.5f * PageAddress.PageSize, 1, 1) });
            Assert.AreEqual(3, residency.enteredPages.Count);
            residency.Rollback();
            for (int page = 0; page < 4; ++page) Assert.AreEqual(EPageResidency.None, residency.Level(page));
            Frame(residency, new Vector3(1.5f * PageAddress.PageSize, 1, 1));
            Assert.AreEqual(EPageResidency.Transport, residency.Level(1), "The rolled-back slots and ranges were free again.");
        }

        [Test]
        public void MissingDependency_NeverShades()
        {
            var pages = new[] { new ResidencyPage { coord = new PageCoord(0, 0, 0), surfelCount = 1, brickCount = 1, dependencyFirst = 0, dependencyCount = 1 } };
            var residency = new PageResidency(1, 2, 10, 10, 10);
            residency.SetDirectory(pages, 1, new[] { -1 });
            Assert.AreEqual(1, residency.pagesMissingDependencies);
            for (int frame = 0; frame < 3; ++frame) Frame(residency, Vector3.One);
            Assert.AreNotEqual(EPageResidency.Shading, residency.Level(0));
        }

        [Test]
        public void VisibilityRuns_StateFollowsHashAndCasterRevision()
        {
            var table = new VisibilityRunTable(100);
            int run = table.Add(page: 0, lightKey: 7, surfelCount: 40, castsShadow: true);
            Assert.AreEqual(EVisibilityRunState.Unproduced, table.Evaluate(run, 11, 1));
            table.StageProduced(run, 11, 1, true);
            table.Commit();
            Assert.AreEqual(EVisibilityRunState.Valid, table.Evaluate(run, 11, 1));
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 12, 1), "The light moved.");
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 11, 2), "A static caster changed.");
            Assert.IsTrue(VisibilityRunTable.Weight(EVisibilityRunState.Stale, refreshing: true));
            Assert.IsFalse(VisibilityRunTable.Weight(EVisibilityRunState.Stale, refreshing: false));

            table.StageProduced(run, 12, 1, true);
            table.Rollback();
            Assert.AreEqual(EVisibilityRunState.Unproduced, table.Evaluate(run, 12, 1), "A rolled-back production may be half written.");

            int unshadowed = table.Add(page: 0, lightKey: 8, surfelCount: 40, castsShadow: false);
            Assert.AreEqual(EVisibilityRunState.Constant, table.Evaluate(unshadowed, 0, 0));
            int dropped = table.Add(page: 0, lightKey: 9, surfelCount: 80, castsShadow: true);
            Assert.AreEqual(EVisibilityRunState.Dropped, table.Evaluate(dropped, 0, 0), "60 values are left of 100.");

            table.Remove(run);
            int stillDropped = table.Add(page: 1, lightKey: 10, surfelCount: 80, castsShadow: true);
            Assert.AreEqual(EVisibilityRunState.Dropped, table.Evaluate(stillDropped, 0, 0), "Removed values wait for the fence.");
            table.ReleaseRetireBatch(table.CloseRetireBatch());
            int fits = table.Add(page: 1, lightKey: 11, surfelCount: 80, castsShadow: true);
            Assert.AreEqual(EVisibilityRunState.Unproduced, table.Evaluate(fits, 0, 0));
        }

        // A dropped run is not dropped for good: it takes its values once the cache has room, and is then unproduced.
        [Test]
        public void VisibilityRuns_ADroppedRunGainsItsValuesWhenTheCacheHasRoom()
        {
            var table = new VisibilityRunTable(100);
            int holder = table.Add(page: 0, lightKey: 1, surfelCount: 80, castsShadow: true);
            int dropped = table.Add(page: 1, lightKey: 2, surfelCount: 60, castsShadow: true);
            Assert.AreEqual(EVisibilityRunState.Dropped, table.Evaluate(dropped, 5, 1));
            Assert.IsFalse(table.TryAllocateValues(dropped), "Still no room.");
            table.Remove(holder);
            Assert.IsFalse(table.TryAllocateValues(dropped), "The removed values wait for the fence.");
            table.ReleaseRetireBatch(table.CloseRetireBatch());
            Assert.IsTrue(table.TryAllocateValues(dropped));
            Assert.AreEqual(EVisibilityRunState.Unproduced, table.Evaluate(dropped, 5, 1));
            Assert.IsTrue(table.TryAllocateValues(dropped), "A run with values keeps them.");
            int unshadowed = table.Add(page: 1, lightKey: 3, surfelCount: 10, castsShadow: false);
            Assert.IsFalse(table.TryAllocateValues(unshadowed), "A light without shadows needs none.");
        }

        // An uncertain queue invalidates the content, not the runs: they keep their value ranges.
        [Test]
        public void VisibilityRuns_InvalidateAllKeepsTheValueRanges()
        {
            var table = new VisibilityRunTable(100);
            int run = table.Add(page: 0, lightKey: 1, surfelCount: 90, castsShadow: true);
            table.StageProduced(run, 3, 1, true);
            table.Commit();
            int valueBase = table.Run(run).valueBase;
            table.InvalidateAll();
            Assert.AreEqual(EVisibilityRunState.Unproduced, table.Evaluate(run, 3, 1));
            Assert.AreEqual(valueBase, table.Run(run).valueBase);
        }
    }
}
