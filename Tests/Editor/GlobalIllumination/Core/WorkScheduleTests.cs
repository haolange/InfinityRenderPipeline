using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class WorkScheduleTests
    {
        private static PageWorkSchedule Create(int pageCount)
        {
            var schedule = new PageWorkSchedule();
            schedule.Resize(pageCount);
            return schedule;
        }

        // One frame over every page of the schedule: Begin, the entering pages, dirty marks, Schedule, then Commit or discard.
        private static List<(int page, int unit)> Frame(PageWorkSchedule schedule, int pageCount, int unitsPerPage, int budget, int frame,
            int[] entering = null, int[] dirty = null, bool commit = true)
        {
            var pages = new int[pageCount];
            var unitCounts = new int[pageCount];
            for (int i = 0; i < pageCount; ++i)
            {
                pages[i] = i;
                unitCounts[i] = unitsPerPage;
            }
            schedule.Begin();
            foreach (int page in entering ?? Array.Empty<int>())
            {
                schedule.Enter(page, unitsPerPage);
            }
            foreach (int page in dirty ?? Array.Empty<int>())
            {
                schedule.MarkDirty(page);
            }
            var output = new List<(int page, int unit)>();
            schedule.Schedule(pages, unitCounts, budget, frame, output);
            if (commit)
            {
                schedule.Commit();
            }
            return output;
        }

        [Test]
        public void Budget_IsExactEveryFrame()
        {
            PageWorkSchedule schedule = Create(3);
            for (int frame = 0; frame < 30; ++frame)
            {
                List<(int page, int unit)> output = Frame(schedule, 3, 10, 7, frame, frame == 0 ? new[] { 0, 1, 2 } : null);
                Assert.AreEqual(7, output.Count, $"frame {frame}");
                Assert.IsTrue(output.All(pair => pair.page >= 0 && pair.page < 3 && pair.unit >= 0 && pair.unit < 10), $"frame {frame}");
                Assert.AreEqual(output.Count, output.Distinct().Count(), $"frame {frame} repeats a unit");
            }
        }

        [Test]
        public void EnteringPage_IsServedFirstAndCompletesWhenItsPassCommits()
        {
            PageWorkSchedule schedule = Create(2);
            // Page 1 is steady: entered and completed at frame 0.
            Frame(schedule, 2, 10, 10, 0, new[] { 1 });
            Assert.IsTrue(schedule.IsComplete(1));

            var served = new List<int>();
            for (int frame = 1; frame <= 3; ++frame)
            {
                List<(int page, int unit)> output = Frame(schedule, 2, 10, 4, frame, frame == 1 ? new[] { 0 } : null);
                Assert.AreEqual(4, output.Count);
                Assert.AreEqual(0, output[0].page, $"frame {frame}: the entering page goes before the steady one");
                if (frame < 3)
                {
                    Assert.IsTrue(output.All(pair => pair.page == 0), $"frame {frame}: the whole budget goes to the entering page");
                    Assert.IsFalse(schedule.IsComplete(0), $"frame {frame}");
                }
                else
                {
                    Assert.AreEqual(2, output.Count(pair => pair.page == 0));
                    Assert.AreEqual(2, output.Count(pair => pair.page == 1), "the budget left after the entering page goes to the steady one");
                }
                served.AddRange(output.Where(pair => pair.page == 0).Select(pair => pair.unit));
            }
            Assert.IsTrue(schedule.IsComplete(0));
            CollectionAssert.AreEqual(Enumerable.Range(0, 10).ToArray(), served, "each unit exactly once, in order");
        }

        [Test]
        public void IsComplete_ReadsTheCommittedStateOnly()
        {
            PageWorkSchedule schedule = Create(1);
            Frame(schedule, 1, 4, 0, 0, new[] { 0 });
            Assert.IsFalse(schedule.IsComplete(0));

            schedule.Begin();
            var output = new List<(int page, int unit)>();
            schedule.Schedule(new[] { 0 }, new[] { 4 }, 4, 1, output);
            Assert.AreEqual(4, output.Count);
            Assert.IsFalse(schedule.IsComplete(0), "a staged completion is not visible before Commit");
            schedule.Commit();
            Assert.IsTrue(schedule.IsComplete(0));
        }

        [Test]
        public void UncommittedFrame_LeavesCompletionAndCursorsUnchanged()
        {
            PageWorkSchedule schedule = Create(1);
            Frame(schedule, 1, 10, 4, 0, new[] { 0 });
            var first = Frame(schedule, 1, 10, 4, 1);
            CollectionAssert.AreEqual(new[] { 4, 5, 6, 7 }, first.Select(pair => pair.unit).ToArray());

            // The frame that would finish nothing yet is discarded: the next frame emits the same units.
            var discarded = Frame(schedule, 1, 10, 4, 2, commit: false);
            var replay = Frame(schedule, 1, 10, 4, 2);
            CollectionAssert.AreEqual(new[] { 8, 9 }, replay.Select(pair => pair.unit).Take(2).ToArray());
            CollectionAssert.AreEqual(discarded, replay);
        }

        [Test]
        public void UncommittedFinalFrame_KeepsThePageIncomplete()
        {
            PageWorkSchedule schedule = Create(1);
            Frame(schedule, 1, 4, 0, 0, new[] { 0 });
            Assert.IsFalse(schedule.IsComplete(0));

            List<(int page, int unit)> discarded = Frame(schedule, 1, 4, 4, 1, commit: false);
            Assert.IsFalse(schedule.IsComplete(0));
            List<(int page, int unit)> replay = Frame(schedule, 1, 4, 4, 1);
            CollectionAssert.AreEqual(discarded, replay);
            Assert.IsTrue(schedule.IsComplete(0));
        }

        [Test]
        public void SteadyPages_TakeTurnsOldestCompletionFirst()
        {
            PageWorkSchedule schedule = Create(4);
            // Page i completes at frame i (one pass per frame at budget 5).
            for (int frame = 0; frame < 4; ++frame)
            {
                Frame(schedule, 4, 5, 5, frame, new[] { frame });
                Assert.IsTrue(schedule.IsComplete(frame));
            }
            for (int round = 0; round < 2; ++round)
            {
                for (int i = 0; i < 4; ++i)
                {
                    List<(int page, int unit)> output = Frame(schedule, 4, 5, 5, 4 + round * 4 + i);
                    Assert.AreEqual(5, output.Count);
                    Assert.IsTrue(output.All(pair => pair.page == i), $"round {round}: page {i} has waited longest");
                    CollectionAssert.AreEquivalent(Enumerable.Range(0, 5).ToArray(), output.Select(pair => pair.unit).ToArray());
                }
            }
        }

        [Test]
        public void DirtyPage_IsServedBeforeAnEquallyOldPage()
        {
            foreach (int dirtyPage in new[] { 0, 1 })
            {
                PageWorkSchedule schedule = Create(2);
                Frame(schedule, 2, 5, 20, 0, new[] { 0, 1 });
                List<(int page, int unit)> output = Frame(schedule, 2, 5, 5, 1, dirty: new[] { dirtyPage });
                Assert.IsTrue(output.All(pair => pair.page == dirtyPage), $"dirty page {dirtyPage} goes first");
            }
        }

        [Test]
        public void AlwaysDirtyPage_CannotStarveAnotherPage()
        {
            PageWorkSchedule schedule = Create(2);
            Frame(schedule, 2, 5, 20, 0, new[] { 0, 1 });
            int firstServed = -1;
            for (int frame = 1; frame <= 3 * PageWorkSchedule.DirtyBonus; ++frame)
            {
                List<(int page, int unit)> output = Frame(schedule, 2, 5, 5, frame, dirty: new[] { 0 });
                if (firstServed < 0 && output.Any(pair => pair.page == 1))
                {
                    firstServed = frame;
                }
            }
            Assert.Greater(firstServed, 1, "the dirty page is served first");
            Assert.LessOrEqual(firstServed, PageWorkSchedule.DirtyBonus + 2);
        }

        [Test]
        public void PageWithoutUnits_CompletesImmediately()
        {
            PageWorkSchedule schedule = Create(1);
            Frame(schedule, 1, 5, 0, 0, new[] { 0 });
            Assert.IsFalse(schedule.IsComplete(0));

            schedule.Begin();
            schedule.Enter(0, 0);
            var output = new List<(int page, int unit)>();
            schedule.Schedule(new[] { 0 }, new[] { 0 }, 5, 1, output);
            schedule.Commit();
            Assert.IsEmpty(output);
            Assert.IsTrue(schedule.IsComplete(0));
        }

        private static (VisibilityRunTable table, int run) CreateRun(int surfelCount = 10)
        {
            var table = new VisibilityRunTable(100);
            int run = table.Add(0, 1ul, surfelCount, true);
            return (table, run);
        }

        private static bool Sweep(VisibilityRunTable table, int run, ulong hash, uint revision, int count)
        {
            bool reachesEnd = table.StageSegment(run, hash, revision, count);
            table.Commit();
            return reachesEnd;
        }

        [Test]
        public void Sweep_ProducesTheRunOnlyWhenItsLastSegmentCommits()
        {
            (VisibilityRunTable table, int run) = CreateRun();
            Assert.AreEqual(EVisibilityRunState.Unproduced, table.Evaluate(run, 7ul, 3u));

            Assert.IsFalse(Sweep(table, run, 7ul, 3u, 4));
            Assert.AreEqual(4, table.Run(run).sweepCursor);
            Assert.AreEqual(EVisibilityRunState.Unproduced, table.Evaluate(run, 7ul, 3u));
            Assert.IsFalse(Sweep(table, run, 7ul, 3u, 4));
            Assert.AreEqual(8, table.Run(run).sweepCursor);
            Assert.AreEqual(EVisibilityRunState.Unproduced, table.Evaluate(run, 7ul, 3u));
            Assert.IsTrue(Sweep(table, run, 7ul, 3u, 2));

            Assert.AreEqual(EVisibilityRunState.Valid, table.Evaluate(run, 7ul, 3u));
            Assert.AreEqual(0, table.Run(run).sweepCursor);
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 8ul, 3u), "another hash");
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 7ul, 4u), "another caster revision");
        }

        [Test]
        public void Sweep_WithMovingTarget_ProducesStaleUntilACleanSweepCompletes()
        {
            (VisibilityRunTable table, int run) = CreateRun();
            Sweep(table, run, 1ul, 0u, 4);
            Sweep(table, run, 2ul, 0u, 4);
            Assert.IsTrue(Sweep(table, run, 2ul, 0u, 2));
            Assert.IsTrue(table.Run(run).produced);
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 2ul, 0u), "the first segment was written for another hash");

            Sweep(table, run, 2ul, 0u, 4);
            Sweep(table, run, 2ul, 0u, 4);
            Sweep(table, run, 2ul, 0u, 2);
            Assert.AreEqual(EVisibilityRunState.Valid, table.Evaluate(run, 2ul, 0u));
        }

        [Test]
        public void Sweep_WithMovingRevision_IsNotClean()
        {
            (VisibilityRunTable table, int run) = CreateRun();
            Sweep(table, run, 1ul, 0u, 5);
            Sweep(table, run, 1ul, 1u, 5);
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 1ul, 1u));
        }

        [Test]
        public void RolledBackSegment_LeavesTheRunUnchanged()
        {
            (VisibilityRunTable table, int run) = CreateRun();
            Sweep(table, run, 1ul, 0u, 4);
            VisibilityRun before = table.Run(run);

            table.StageSegment(run, 1ul, 0u, 6);
            table.Rollback();
            table.Commit();

            VisibilityRun after = table.Run(run);
            Assert.AreEqual(4, after.sweepCursor);
            Assert.AreEqual(before.produced, after.produced);
            Assert.AreEqual(EVisibilityRunState.Unproduced, table.Evaluate(run, 1ul, 0u));
            Assert.IsTrue(Sweep(table, run, 1ul, 0u, 6), "the sweep continues where the last committed segment stopped");
            Assert.AreEqual(EVisibilityRunState.Valid, table.Evaluate(run, 1ul, 0u));
        }

        // The rolled-back segment may have written its surfels for its own target: the run stays produced, but not Valid for
        // the target it was produced for.
        [Test]
        public void RolledBackSegment_LeavesAProducedRunProducedButStale()
        {
            (VisibilityRunTable table, int run) = CreateRun();
            table.StageProduced(run, 1ul, 0u, true);
            table.Commit();
            Assert.AreEqual(EVisibilityRunState.Valid, table.Evaluate(run, 1ul, 0u));

            table.StageSegment(run, 2ul, 0u, 4);
            table.Rollback();
            Assert.AreEqual(0, table.Run(run).sweepCursor);
            Assert.IsTrue(table.Run(run).produced);
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 1ul, 0u));
        }

        // A light that moves away and back: the partial sweep for the other pose wrote some surfels, so the run is refreshed
        // again instead of turning Valid with mixed values.
        [Test]
        public void PartialSweepForAnotherTarget_KeepsTheRunStaleWhenTheTargetReturns()
        {
            (VisibilityRunTable table, int run) = CreateRun();
            table.StageProduced(run, 1ul, 0u, true);
            table.Commit();
            Sweep(table, run, 2ul, 0u, 4);
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 1ul, 0u));
            Assert.IsTrue(Sweep(table, run, 1ul, 0u, 6));
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 1ul, 0u), "the completed sweep mixed two targets");
            Assert.IsTrue(Sweep(table, run, 1ul, 0u, 10));
            Assert.AreEqual(EVisibilityRunState.Valid, table.Evaluate(run, 1ul, 0u));
        }

        // Cooked values under an occluder the bake did not see are produced but Stale.
        [Test]
        public void UncleanProduction_IsStaleForItsOwnTarget()
        {
            (VisibilityRunTable table, int run) = CreateRun();
            table.StageProduced(run, 1ul, 0u, false);
            table.Commit();
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 1ul, 0u));
        }

        [Test]
        public void InvalidateAll_ResetsTheSweepAndUnproducesTheRun()
        {
            (VisibilityRunTable table, int run) = CreateRun();
            table.StageProduced(run, 1ul, 0u, true);
            table.Commit();
            Sweep(table, run, 2ul, 0u, 4);
            Assert.AreEqual(4, table.Run(run).sweepCursor);
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 2ul, 0u));

            table.InvalidateAll();
            Assert.AreEqual(0, table.Run(run).sweepCursor);
            Assert.AreEqual(EVisibilityRunState.Unproduced, table.Evaluate(run, 2ul, 0u));
        }

        [Test]
        public void StageSegment_BeyondTheRunsRemainingSurfels_Throws()
        {
            (VisibilityRunTable table, int run) = CreateRun();
            Assert.Throws<InvalidOperationException>(() => table.StageSegment(run, 1ul, 0u, 11));
            Assert.Throws<InvalidOperationException>(() => table.StageSegment(run, 1ul, 0u, 0));
            Sweep(table, run, 1ul, 0u, 8);
            Assert.Throws<InvalidOperationException>(() => table.StageSegment(run, 1ul, 0u, 3));
            Assert.IsTrue(table.StageSegment(run, 1ul, 0u, 2));
        }
    }
}
