using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class TransportCoreTests
    {
        // ---- PageSynthesis ----

        private static readonly HashSet<PageCoord> s_NoPages = new HashSet<PageCoord>();

        private static Vector3 CenterOf(int x, int y, int z) => new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * PageAddress.PageSize;

        [Test]
        public void Synthesis_Collect_TakesTheRadiusOneCubeAroundTheViewerPage()
        {
            var output = new HashSet<PageCoord>();
            PageSynthesis.Collect(new[] { CenterOf(4, 5, 6) }, 1, new HashSet<PageCoord>(), s_NoPages, output);
            Assert.AreEqual(27, output.Count);
            for (int z = 5; z <= 7; ++z)
                for (int y = 4; y <= 6; ++y)
                    for (int x = 3; x <= 5; ++x)
                        Assert.IsTrue(output.Contains(new PageCoord(x, y, z)), $"({x}, {y}, {z})");
            Assert.IsFalse(output.Contains(new PageCoord(6, 5, 6)), "Two pages away is outside the radius.");
        }

        [Test]
        public void Synthesis_Collect_NegativePositionsFloorToTheirPage()
        {
            var output = new HashSet<PageCoord>();
            PageSynthesis.Collect(new[] { new Vector3(-1.0f, -0.5f, -31.5f) }, 1, new HashSet<PageCoord>(), s_NoPages, output);
            Assert.AreEqual(27, output.Count);
            Assert.IsTrue(output.Contains(new PageCoord(-1, -1, -1)), "The viewer's own page.");
            Assert.IsTrue(output.Contains(new PageCoord(-2, -2, -2)));
            Assert.IsTrue(output.Contains(new PageCoord(0, 0, 0)));
            Assert.IsFalse(output.Contains(new PageCoord(1, 0, 0)));
        }

        [Test]
        public void Synthesis_Collect_SkipsCookedCoordinates()
        {
            var cooked = new HashSet<PageCoord> { new PageCoord(0, 0, 0), new PageCoord(1, 0, 0), new PageCoord(9, 9, 9) };
            var output = new HashSet<PageCoord>();
            PageSynthesis.Collect(new[] { CenterOf(0, 0, 0) }, 1, cooked, s_NoPages, output);
            Assert.AreEqual(25, output.Count, "Two cooked pages inside the cube, one outside it that changes nothing.");
            Assert.IsFalse(output.Contains(new PageCoord(0, 0, 0)));
            Assert.IsFalse(output.Contains(new PageCoord(1, 0, 0)));
            Assert.IsTrue(output.Contains(new PageCoord(-1, 0, 0)));
        }

        [Test]
        public void Synthesis_Collect_SeveralViewersUnionAndOutputIsReplaced()
        {
            var output = new HashSet<PageCoord> { new PageCoord(100, 100, 100) };
            PageSynthesis.Collect(new[] { CenterOf(0, 0, 0), CenterOf(1, 0, 0) }, 1, new HashSet<PageCoord>(), s_NoPages, output);
            Assert.AreEqual(36, output.Count, "Overlapping cubes of 27 share 18 pages: a 4 x 3 x 3 block.");
            Assert.IsFalse(output.Contains(new PageCoord(100, 100, 100)), "A previous result does not survive.");

            PageSynthesis.Collect(new[] { CenterOf(0, 0, 0), CenterOf(10, 0, 0) }, 1, new HashSet<PageCoord>(), s_NoPages, output);
            Assert.AreEqual(54, output.Count, "Distant viewers do not share pages.");

            PageSynthesis.Collect(ReadOnlySpan<Vector3>.Empty, 1, new HashSet<PageCoord>(), s_NoPages, output);
            Assert.AreEqual(0, output.Count, "No viewer synthesizes nothing.");
        }

        // A viewer at the world origin, the corner of eight pages, that sways by half a meter: the set grows to both sides'
        // pages once and then stays.
        [Test]
        public void Synthesis_Collect_AViewerSwayingAcrossAPageFaceChangesTheSetOnce()
        {
            var cooked = new HashSet<PageCoord>();
            HashSet<PageCoord> current = new HashSet<PageCoord>(), next = new HashSet<PageCoord>();
            int changes = 0;
            for (int frame = 0; frame < 20; ++frame)
            {
                PageSynthesis.Collect(new[] { new Vector3(frame % 2 == 0 ? 0.5f : -0.5f, 1.6f, 3.0f) }, 2, cooked, current, next);
                changes += next.SetEquals(current) ? 0 : 1;
                (current, next) = (next, current);
            }
            Assert.AreEqual(2, changes, "The first frame enters 125 pages, the first crossing 25 more.");
            Assert.AreEqual(150, current.Count);
        }

        [Test]
        public void Synthesis_Collect_KeepsAPageUntilTheViewerIsHalfAPageBeyondItsEntry()
        {
            var cooked = new HashSet<PageCoord>();
            var behind = new PageCoord(-1, 0, 0);
            HashSet<PageCoord> previous = new HashSet<PageCoord>(), output = new HashSet<PageCoord>();
            PageSynthesis.Collect(new[] { CenterOf(0, 0, 0) }, 1, cooked, s_NoPages, previous);
            Assert.IsTrue(previous.Contains(behind));

            // The page's face is at x = 0: it enters at up to 32 m from it and leaves beyond 48 m.
            PageSynthesis.Collect(new[] { new Vector3(47.0f, 16.0f, 16.0f) }, 1, cooked, previous, output);
            Assert.IsTrue(output.Contains(behind));
            PageSynthesis.Collect(new[] { new Vector3(49.0f, 16.0f, 16.0f) }, 1, cooked, previous, output);
            Assert.IsFalse(output.Contains(behind));
            Assert.IsTrue(output.Contains(new PageCoord(0, 0, 0)));

            PageSynthesis.Collect(new[] { new Vector3(47.0f, 16.0f, 16.0f) }, 1, new HashSet<PageCoord> { behind }, previous, output);
            Assert.IsFalse(output.Contains(behind), "A page a volume now covers does not stay synthesized.");
            PageSynthesis.Collect(ReadOnlySpan<Vector3>.Empty, 1, cooked, previous, output);
            Assert.AreEqual(0, output.Count, "Without a viewer nothing holds a page.");
        }

        [TestCase(EGlobalIlluminationProfile.Mobile)]
        [TestCase(EGlobalIlluminationProfile.Standard)]
        [TestCase(EGlobalIlluminationProfile.High)]
        public void Synthesis_BrickCounts_FollowLevelOneTiling(EGlobalIlluminationProfile kind)
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(kind);
            int perAxis = PageSynthesis.BricksPerAxis(profile);
            Assert.AreEqual(profile.indexResolution / 2, perAxis, "A level-1 brick spans two index cells per axis.");
            Assert.AreEqual(perAxis * perAxis * perAxis, PageSynthesis.BrickCount(profile));
            Assert.AreEqual(PageSynthesis.BrickCount(profile), PageSynthesis.CreateBricks(profile).Length);
        }

        [TestCase(EGlobalIlluminationProfile.Mobile)]
        [TestCase(EGlobalIlluminationProfile.Standard)]
        [TestCase(EGlobalIlluminationProfile.High)]
        public void Synthesis_Index_EveryCellNamesTheLevelOneBrickCoveringIt(EGlobalIlluminationProfile kind)
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(kind);
            int resolution = profile.indexResolution, perAxis = PageSynthesis.BricksPerAxis(profile), brickCount = PageSynthesis.BrickCount(profile);
            uint[] index = PageSynthesis.CreateIndex(profile);
            Assert.AreEqual(resolution * resolution * resolution, index.Length);
            var cellsPerBrick = new int[brickCount];
            for (int z = 0; z < resolution; ++z)
                for (int y = 0; y < resolution; ++y)
                    for (int x = 0; x < resolution; ++x)
                    {
                        uint entry = index[BrickLayout.IndexOf(x, y, z, resolution)];
                        Assert.IsTrue(BrickLayout.TryDecodeIndexEntry(entry, out int brick, out int level, out bool allFast), $"cell ({x}, {y}, {z}) names no brick");
                        Assert.Less(brick, brickCount, $"cell ({x}, {y}, {z})");
                        Assert.AreEqual(1, level, $"cell ({x}, {y}, {z})");
                        Assert.IsFalse(allFast, $"cell ({x}, {y}, {z}): a synthesized brick is never All-Fast");
                        Assert.AreEqual(((z / 2) * perAxis + y / 2) * perAxis + x / 2, brick, $"cell ({x}, {y}, {z})");
                        ++cellsPerBrick[brick];
                    }
            Assert.IsTrue(cellsPerBrick.All(count => count == 8), "Every brick covers exactly 2 x 2 x 2 cells.");
        }

        [TestCase(EGlobalIlluminationProfile.Mobile)]
        [TestCase(EGlobalIlluminationProfile.Standard)]
        [TestCase(EGlobalIlluminationProfile.High)]
        public void Synthesis_Bricks_AreLevelOneAllBoundaryAndOriginsMatchTheIndex(EGlobalIlluminationProfile kind)
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(kind);
            int resolution = profile.indexResolution;
            uint[] index = PageSynthesis.CreateIndex(profile);
            PayloadBrick[] bricks = PageSynthesis.CreateBricks(profile);
            var origins = new HashSet<(int, int, int)>();
            for (int b = 0; b < bricks.Length; ++b)
            {
                uint packed = bricks[b].levelOrigin;
                Assert.AreEqual(0u, packed & 0xFFFu, $"brick {b} page slot");
                Assert.AreEqual(1u, (packed >> 12) & 7u, $"brick {b} level");
                int ox = (int)((packed >> 15) & 31u), oy = (int)((packed >> 20) & 31u), oz = (int)((packed >> 25) & 31u);
                Assert.IsTrue(ox % 2 == 0 && oy % 2 == 0 && oz % 2 == 0, $"brick {b} origin ({ox}, {oy}, {oz}) is not a multiple of 2 cells");
                Assert.IsTrue(ox + 2 <= resolution && oy + 2 <= resolution && oz + 2 <= resolution, $"brick {b} leaves the page");
                Assert.IsTrue(origins.Add((ox, oy, oz)), $"brick {b} repeats an origin");
                Assert.AreEqual(uint.MaxValue, bricks[b].boundaryLow, $"brick {b}: every cell is Boundary");
                Assert.AreEqual(uint.MaxValue, bricks[b].boundaryHigh, $"brick {b}: every cell is Boundary");
            }
            // Each index cell lies inside the box of the brick it names; with 8 cells per brick (previous test) the sets are equal.
            for (int z = 0; z < resolution; ++z)
                for (int y = 0; y < resolution; ++y)
                    for (int x = 0; x < resolution; ++x)
                    {
                        BrickLayout.TryDecodeIndexEntry(index[BrickLayout.IndexOf(x, y, z, resolution)], out int brick, out _, out _);
                        uint packed = bricks[brick].levelOrigin;
                        int ox = (int)((packed >> 15) & 31u), oy = (int)((packed >> 20) & 31u), oz = (int)((packed >> 25) & 31u);
                        Assert.IsTrue(x >= ox && x < ox + 2 && y >= oy && y < oy + 2 && z >= oz && z < oz + 2,
                            $"cell ({x}, {y}, {z}) names brick {brick} at ({ox}, {oy}, {oz})");
                    }
        }

        // ---- BrickTransportTable ----

        private static BrickTransportTable Table(int pageCount)
        {
            var table = new BrickTransportTable();
            table.Resize(pageCount);
            return table;
        }

        // One committed frame that enters a page.
        private static void EnterPage(BrickTransportTable table, int page, int brickCount, bool produced, int frame)
        {
            table.Begin();
            table.Enter(page, brickCount, produced, frame);
            table.Commit();
        }

        // One frame that only schedules; commit false abandons it the way a failed frame does.
        private static List<(int page, int brick)> Schedule(BrickTransportTable table, int[] pages, int budget, int frame, bool commit = true)
        {
            table.Begin();
            var output = new List<(int page, int brick)>();
            table.Schedule(pages, budget, frame, output);
            if (commit)
            {
                table.Commit();
            }
            else
            {
                table.Rollback();
            }
            return output;
        }

        [Test]
        public void Transport_Enter_ProducedIsValidAndUnproducedWaits_OnlyAfterCommit()
        {
            BrickTransportTable table = Table(2);
            table.Begin();
            table.Enter(0, 4, produced: true, frame: 3);
            table.Enter(1, 4, produced: false, frame: 3);
            table.Commit();
            Assert.IsTrue(table.IsProduced(0));
            Assert.AreEqual(3, table.ProducedFrame(0));
            Assert.IsFalse(table.IsProduced(1));
            Assert.AreEqual(int.MaxValue, table.ProducedFrame(1), "A page with an untraced brick has no produced frame.");
            for (int brick = 0; brick < 4; ++brick)
            {
                Assert.AreEqual(EBrickTransport.Valid, table.State(0, brick));
                Assert.AreEqual(EBrickTransport.Unproduced, table.State(1, brick));
            }
        }

        [Test]
        public void Transport_Enter_IsNotVisibleBeforeCommit_AndRollbackDropsIt()
        {
            BrickTransportTable table = Table(1);
            table.Begin();
            table.Enter(0, 4, produced: true, frame: 1);
            Assert.IsFalse(table.IsProduced(0), "A staged entry is not produced.");
            table.Begin();
            table.Commit();
            Assert.IsFalse(table.IsProduced(0), "A page whose entry was rolled back never had bricks.");
        }

        [Test]
        public void Transport_Schedule_TakesUnproducedBeforeStaleAcrossPagesWithinTheBudget()
        {
            BrickTransportTable table = Table(3);
            EnterPage(table, 0, 4, produced: true, frame: 0);
            EnterPage(table, 1, 4, produced: false, frame: 0);
            EnterPage(table, 2, 4, produced: false, frame: 0);
            table.MarkStale(0, 1);
            table.MarkStale(0, 2);

            List<(int page, int brick)> output = Schedule(table, new[] { 0, 2, 1 }, 6, frame: 1);
            Assert.AreEqual(new[] { (2, 0), (2, 1), (2, 2), (2, 3), (1, 0), (1, 1) }, output.ToArray(),
                "Unproduced bricks first in the given page order, although page 0 comes first and has stale bricks.");

            output = Schedule(table, new[] { 0, 2, 1 }, 3, frame: 2);
            Assert.AreEqual(new[] { (1, 2), (1, 3), (0, 1) }, output.ToArray(), "The last unproduced bricks, then the first stale brick.");

            output = Schedule(table, new[] { 0, 2, 1 }, 10, frame: 3);
            Assert.AreEqual(new[] { (0, 2) }, output.ToArray(), "Only the remaining stale brick is left.");
            Assert.AreEqual(0, Schedule(table, new[] { 0, 2, 1 }, 10, frame: 4).Count, "Nothing is stale or unproduced any more.");
        }

        // Geometry that moves every frame marks every brick within its reach again every frame, more than the budget traces: each
        // brick still has its turn within the cycle the budget allows, whichever frame commits.
        [TestCase(1, false)]
        [TestCase(3, false)]
        [TestCase(7, false)]
        [TestCase(3, true)]
        public void Transport_Schedule_ContinuousMotionStarvesNoBrick(int budget, bool someFramesFail)
        {
            int[] counts = { 10, 4, 25 };
            int total = counts.Sum();
            BrickTransportTable table = Table(3);
            for (int page = 0; page < 3; ++page)
            {
                EnterPage(table, page, counts[page], produced: true, frame: 0);
            }
            var lastTraced = new Dictionary<(int, int), int>();
            int cycle = (total + budget - 1) / budget, longest = 0, committed = 0;
            for (int frame = 1; committed < 12 * cycle; ++frame)
            {
                for (int page = 0; page < 3; ++page)
                {
                    for (int brick = 0; brick < counts[page]; ++brick)
                    {
                        table.MarkStale(page, brick);
                    }
                }
                bool commit = !someFramesFail || frame % 5 != 0;
                List<(int page, int brick)> output = Schedule(table, new[] { 0, 1, 2 }, budget, frame, commit);
                Assert.AreEqual(budget, output.Count);
                if (!commit)
                {
                    continue;
                }
                ++committed;
                foreach ((int page, int brick) entry in output)
                {
                    longest = Math.Max(longest, committed - (lastTraced.TryGetValue(entry, out int last) ? last : 0));
                    lastTraced[entry] = committed;
                }
            }
            Assert.AreEqual(total, lastTraced.Count, "Every brick was traced.");
            Assert.LessOrEqual(longest, 2 * cycle, "No brick waited longer than two cycles.");
        }

        // One change reaches several pages at once: the nearest pages of the caller's order still come first, and a page that was
        // marked again during its turn waits for the others.
        [Test]
        public void Transport_Schedule_PagesWaitingLongestComeFirst_TiesInTheCallersOrder()
        {
            BrickTransportTable table = Table(3);
            for (int page = 0; page < 3; ++page)
            {
                EnterPage(table, page, 2, produced: true, frame: 0);
            }
            for (int page = 0; page < 3; ++page)
            {
                table.MarkStale(page, 0);
                table.MarkStale(page, 1);
            }
            Assert.AreEqual(new[] { (2, 0), (2, 1) }, Schedule(table, new[] { 2, 0, 1 }, 2, frame: 1).ToArray());
            table.MarkStale(2, 0);
            table.MarkStale(2, 1);
            Assert.AreEqual(new[] { (0, 0), (0, 1), (1, 0) }, Schedule(table, new[] { 2, 0, 1 }, 3, frame: 2).ToArray(), "Pages 0 and 1 wait since the first change.");
            Assert.AreEqual(new[] { (1, 1), (2, 0), (2, 1) }, Schedule(table, new[] { 2, 0, 1 }, 10, frame: 3).ToArray());
            Assert.AreEqual(0, Schedule(table, new[] { 2, 0, 1 }, 10, frame: 4).Count);
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(5)]
        [TestCase(11)]
        [TestCase(12)]
        [TestCase(40)]
        public void Transport_Schedule_NeverExceedsTheBudgetAndRepeatsNoBrick(int budget)
        {
            BrickTransportTable table = Table(3);
            for (int page = 0; page < 3; ++page)
            {
                EnterPage(table, page, 4, produced: page == 1, frame: 0);
            }
            for (int brick = 0; brick < 4; ++brick)
            {
                table.MarkStale(1, brick);
            }
            List<(int page, int brick)> output = Schedule(table, new[] { 0, 1, 2 }, budget, frame: 1);
            Assert.AreEqual(Math.Min(budget, 12), output.Count);
            Assert.AreEqual(output.Count, output.Distinct().Count());
        }

        [Test]
        public void Transport_Schedule_PageIsProducedInTheFrameItsLastUnproducedBrickCommits()
        {
            BrickTransportTable table = Table(1);
            EnterPage(table, 0, 5, produced: false, frame: 0);
            Assert.AreEqual(2, Schedule(table, new[] { 0 }, 2, frame: 10).Count);
            Assert.IsFalse(table.IsProduced(0));
            Assert.AreEqual(EBrickTransport.Valid, table.State(0, 1));
            Assert.AreEqual(EBrickTransport.Unproduced, table.State(0, 2));
            Assert.AreEqual(2, Schedule(table, new[] { 0 }, 2, frame: 11).Count);
            Assert.IsFalse(table.IsProduced(0), "One brick is still untraced.");
            Assert.AreEqual(1, Schedule(table, new[] { 0 }, 2, frame: 12).Count);
            Assert.IsTrue(table.IsProduced(0));
            Assert.AreEqual(12, table.ProducedFrame(0));
            Schedule(table, new[] { 0 }, 2, frame: 13);
            Assert.AreEqual(12, table.ProducedFrame(0), "Later frames do not move the produced frame.");
        }

        [Test]
        public void Transport_Schedule_EnterAndFullBudgetInOneFrameProducesThatFrame()
        {
            BrickTransportTable table = Table(1);
            table.Begin();
            table.Enter(0, 3, produced: false, frame: 7);
            var output = new List<(int page, int brick)>();
            table.Schedule(new[] { 0 }, 3, 7, output);
            Assert.IsFalse(table.IsProduced(0), "Not before the commit.");
            table.Commit();
            Assert.AreEqual(3, output.Count);
            Assert.IsTrue(table.IsProduced(0));
            Assert.AreEqual(7, table.ProducedFrame(0));
        }

        [Test]
        public void Transport_Schedule_StaleBricksDoNotProduceAPage()
        {
            BrickTransportTable table = Table(1);
            EnterPage(table, 0, 4, produced: false, frame: 0);
            table.MarkStale(0, 0);
            Assert.AreEqual(EBrickTransport.Unproduced, table.State(0, 0), "Marking never turns an Unproduced brick Stale.");
            Assert.AreEqual(4, Schedule(table, new[] { 0 }, 4, frame: 3).Count);
            Assert.AreEqual(3, table.ProducedFrame(0));
        }

        [Test]
        public void Transport_RolledBackSchedule_LeavesTheBricksAsTheyWere()
        {
            BrickTransportTable table = Table(1);
            EnterPage(table, 0, 4, produced: false, frame: 0);
            Assert.AreEqual(4, Schedule(table, new[] { 0 }, 4, frame: 5, commit: false).Count);
            Assert.IsFalse(table.IsProduced(0));
            Assert.AreEqual(int.MaxValue, table.ProducedFrame(0));
            for (int brick = 0; brick < 4; ++brick)
            {
                Assert.AreEqual(EBrickTransport.Unproduced, table.State(0, brick));
            }
            List<(int page, int brick)> retry = Schedule(table, new[] { 0 }, 4, frame: 6);
            Assert.AreEqual(new[] { (0, 0), (0, 1), (0, 2), (0, 3) }, retry.ToArray(), "The abandoned frame's bricks come again.");
            Assert.AreEqual(6, table.ProducedFrame(0));
        }

        [Test]
        public void Transport_MarkStale_TurnsValidStaleAndSurvivesARollback()
        {
            BrickTransportTable table = Table(1);
            EnterPage(table, 0, 4, produced: true, frame: 0);
            table.Begin();
            table.MarkStale(0, 2);
            Assert.AreEqual(EBrickTransport.Stale, table.State(0, 2), "The committed state records the change at once.");
            Assert.AreEqual(EBrickTransport.Valid, table.State(0, 1));
            var output = new List<(int page, int brick)>();
            table.Schedule(new[] { 0 }, 4, 1, output);
            Assert.AreEqual(new[] { (0, 2) }, output.ToArray());
            table.Rollback();
            Assert.AreEqual(EBrickTransport.Stale, table.State(0, 2), "A rolled-back trace does not clear the mark.");
            Assert.AreEqual(new[] { (0, 2) }, Schedule(table, new[] { 0 }, 4, frame: 2).ToArray());
            Assert.AreEqual(EBrickTransport.Valid, table.State(0, 2));
        }

        [Test]
        public void Transport_MarkStale_AfterThePageIsStaged_ReachesStagedAndCommittedStates()
        {
            BrickTransportTable table = Table(1);
            EnterPage(table, 0, 4, produced: true, frame: 0);
            table.MarkStale(0, 3);
            table.Begin();
            var output = new List<(int page, int brick)>();
            table.Schedule(new[] { 0 }, 1, 1, output);
            Assert.AreEqual(new[] { (0, 3) }, output.ToArray(), "The page is staged now.");
            table.MarkStale(0, 1);
            table.Schedule(new[] { 0 }, 1, 1, output);
            Assert.AreEqual(new[] { (0, 3), (0, 1) }, output.ToArray(), "A mark made after staging reaches the staged states.");
            table.Rollback();
            Assert.AreEqual(EBrickTransport.Stale, table.State(0, 1), "And the committed state, so a rollback keeps it.");
            Assert.AreEqual(EBrickTransport.Stale, table.State(0, 3));
        }

        [Test]
        public void Transport_Leave_RemovesThePageOnCommit()
        {
            BrickTransportTable table = Table(2);
            EnterPage(table, 0, 4, produced: false, frame: 0);
            EnterPage(table, 1, 4, produced: true, frame: 0);
            table.Begin();
            table.Leave(0);
            var staged = new List<(int page, int brick)>();
            table.Schedule(new[] { 0, 1 }, 10, 1, staged);
            Assert.IsTrue(staged.All(pair => pair.page != 0), "A page that left in this frame is not scheduled.");
            table.Commit();
            Assert.IsFalse(table.IsProduced(0));
            Assert.AreEqual(0, Schedule(table, new[] { 0, 1 }, 10, frame: 2).Count, "A page without bricks is skipped; the other has nothing left.");
            Assert.IsTrue(table.IsProduced(1));
        }

        [Test]
        public void Transport_Leave_OfAProducedPageClearsIsProduced_AndRollbackKeepsIt()
        {
            BrickTransportTable table = Table(1);
            EnterPage(table, 0, 4, produced: true, frame: 2);
            table.Begin();
            table.Leave(0);
            table.Rollback();
            Assert.IsTrue(table.IsProduced(0), "An abandoned leave changes nothing.");
            table.Begin();
            table.Leave(0);
            table.Commit();
            Assert.IsFalse(table.IsProduced(0));
        }

        [Test]
        public void Transport_Remap_MovesStatesAndProducedFrames_AndDropsUnmappedPages()
        {
            BrickTransportTable table = Table(3);
            EnterPage(table, 0, 2, produced: true, frame: 7);
            EnterPage(table, 1, 3, produced: false, frame: 7);
            table.MarkStale(0, 1);

            table.Remap(new[] { 1, -1, 0 });
            Assert.IsFalse(table.IsProduced(0));
            Assert.AreEqual(int.MaxValue, table.ProducedFrame(0));
            Assert.AreEqual(EBrickTransport.Unproduced, table.State(0, 2), "Old page 1 moved to 0 with its 3 bricks.");
            Assert.IsFalse(table.IsProduced(1), "A new page has no bricks.");
            Assert.IsTrue(table.IsProduced(2));
            Assert.AreEqual(7, table.ProducedFrame(2));
            Assert.AreEqual(EBrickTransport.Valid, table.State(2, 0));
            Assert.AreEqual(EBrickTransport.Stale, table.State(2, 1));

            List<(int page, int brick)> output = Schedule(table, new[] { 0, 1, 2 }, 10, frame: 8);
            Assert.AreEqual(new[] { (0, 0), (0, 1), (0, 2), (2, 1) }, output.ToArray(), "The remapped table keeps scheduling and skips the new page.");
            Assert.AreEqual(8, table.ProducedFrame(0));
            Assert.AreEqual(7, table.ProducedFrame(2));

            table.Remap(new[] { 2 });
            Assert.IsTrue(table.IsProduced(0), "The kept page is the old page 2; the others are dropped.");
            Assert.AreEqual(7, table.ProducedFrame(0));
        }

        // ---- PageResidency.ReplaceDirectory ----

        private static ResidencyPage[] Directory(params int[] xs)
        {
            var pages = new ResidencyPage[xs.Length];
            for (int i = 0; i < xs.Length; ++i)
            {
                pages[i] = new ResidencyPage { coord = new PageCoord(xs[i], 0, 0), surfelCount = 10, brickCount = 4, seamCount = 1 };
            }
            return pages;
        }

        private static void ResidencyFrame(PageResidency residency, Vector3 point)
        {
            residency.Stage(new[] { point });
            residency.Commit();
            for (int page = 0; page < residency.pageCount; ++page)
            {
                if (residency.Level(page) != EPageResidency.None)
                {
                    residency.MarkReady(page);
                }
            }
        }

        [Test]
        public void ReplaceDirectory_KeptPageKeepsLevelAllocationAndReadiness_UnderItsNewIndex()
        {
            var residency = new PageResidency(1, 3, 30, 100, 100);
            residency.SetDirectory(Directory(0, 1, 2), 3, Array.Empty<int>());
            Vector3 point = new Vector3(1.5f * PageAddress.PageSize, 1, 1);
            ResidencyFrame(residency, point);
            ResidencyFrame(residency, point);
            Assert.AreEqual(EPageResidency.Shading, residency.Level(1));
            PageAllocation shading = residency.Allocation(1);
            PageAllocation transport = residency.Allocation(2);
            Assert.AreEqual(EPageResidency.Transport, residency.Level(2));

            // Old page 1 (shading) moves to index 2, old page 2 (transport) to 0, a new page takes 1.
            residency.ReplaceDirectory(Directory(2, 9, 1), 3, Array.Empty<int>(), new[] { 2, -1, 1 });
            Assert.AreEqual(3, residency.pageCount);
            Assert.AreEqual(EPageResidency.Shading, residency.Level(2));
            Assert.AreEqual(shading, residency.Allocation(2));
            Assert.IsTrue(residency.IsReady(2));
            Assert.AreEqual(EPageResidency.Transport, residency.Level(0));
            Assert.AreEqual(transport, residency.Allocation(0));
            Assert.IsTrue(residency.IsReady(0));
            Assert.AreEqual(EPageResidency.None, residency.Level(1), "A new page starts not resident.");
            Assert.IsFalse(residency.IsReady(1));
        }

        [Test]
        public void ReplaceDirectory_ResidentPageNotKeptIsRetired_AndItsRangesReturnOnlyAfterTheFence()
        {
            // Transport holds exactly 3 slots and 30 surfels: a new page enters only with a retired page's slot and range.
            var residency = new PageResidency(1, 3, 30, 100, 100);
            residency.SetDirectory(Directory(0, 1, 2), 3, Array.Empty<int>());
            Vector3 point = new Vector3(1.5f * PageAddress.PageSize, 1, 1);
            ResidencyFrame(residency, point);
            ResidencyFrame(residency, point);
            PageAllocation keptBefore = residency.Allocation(1);
            Assert.AreEqual(EPageResidency.Shading, residency.Level(1));
            PageAllocation retiredA = residency.Allocation(0), retiredB = residency.Allocation(2);

            // Only old page 1 is kept, now at index 1; old pages 0 and 2 are not kept.
            residency.ReplaceDirectory(Directory(7, 1), 2, Array.Empty<int>(), new[] { -1, 1 });
            Assert.AreEqual(EPageResidency.Shading, residency.Level(1));
            Assert.AreEqual(keptBefore, residency.Allocation(1), "The kept page is untouched.");
            Vector3 farPoint = new Vector3(7.5f * PageAddress.PageSize, 1, 1);

            residency.Stage(new[] { farPoint });
            Assert.AreEqual(EPageResidency.None, residency.StagedLevel(0), "The retired slots wait for the fence.");
            Assert.AreEqual(1, residency.allocationFailures);
            residency.Rollback();

            residency.ReleaseRetireBatch(residency.CloseRetireBatch());
            residency.Stage(new[] { farPoint });
            Assert.AreEqual(EPageResidency.Transport, residency.StagedLevel(0));
            Assert.AreEqual(0, residency.allocationFailures);
            PageAllocation entered = residency.StagedAllocation(0);
            Assert.IsTrue(entered.slot == retiredA.slot || entered.slot == retiredB.slot, "The new page takes a retired slot.");
            Assert.AreNotEqual(keptBefore.slot, entered.slot);
            Assert.IsTrue(entered.surfelBase == retiredA.surfelBase || entered.surfelBase == retiredB.surfelBase, "And a retired surfel range.");
            Assert.IsTrue(entered.generation > 0u);
            residency.Commit();
        }

        [Test]
        public void ReplaceDirectory_KeptPageWithOtherCounts_ThrowsAndChangesNothing()
        {
            var residency = new PageResidency(1, 3, 30, 100, 100);
            residency.SetDirectory(Directory(0, 1), 2, Array.Empty<int>());
            ResidencyFrame(residency, new Vector3(1, 1, 1));
            PageAllocation before = residency.Allocation(0);
            Assert.AreNotEqual(EPageResidency.None, residency.Level(0));

            ResidencyPage[] changed = Directory(0, 1);
            changed[0].brickCount = 5;
            Assert.Throws<InvalidOperationException>(() => residency.ReplaceDirectory(changed, 2, Array.Empty<int>(), new[] { 0, 1 }));
            changed[0].brickCount = 4;
            changed[1].surfelCount = 11;
            Assert.Throws<InvalidOperationException>(() => residency.ReplaceDirectory(changed, 2, Array.Empty<int>(), new[] { 0, 1 }));
            changed[1].surfelCount = 10;
            changed[1].seamCount = 2;
            Assert.Throws<InvalidOperationException>(() => residency.ReplaceDirectory(changed, 2, Array.Empty<int>(), new[] { 0, 1 }));

            Assert.AreEqual(2, residency.pageCount);
            Assert.AreNotEqual(EPageResidency.None, residency.Level(0), "The residency is as before the failed call.");
            Assert.AreEqual(before, residency.Allocation(0));
        }

        [Test]
        public void ReplaceDirectory_WhileStaging_Throws_AndTheTransactionStillCommits()
        {
            var residency = new PageResidency(1, 3, 30, 100, 100);
            residency.SetDirectory(Directory(0, 1), 2, Array.Empty<int>());
            residency.Stage(new[] { new Vector3(1, 1, 1) });
            Assert.Throws<InvalidOperationException>(() => residency.ReplaceDirectory(Directory(0, 1), 2, Array.Empty<int>(), new[] { 0, 1 }));
            Assert.DoesNotThrow(() => residency.Commit(), "The open transaction is untouched.");
            Assert.AreNotEqual(EPageResidency.None, residency.Level(0));
        }

        // ---- PageWorkSchedule.Remap and LastCompleted ----

        // One committed frame over the given pages (each with the same unit count); entering pages owe a full pass.
        private static List<(int page, int unit)> WorkFrame(PageWorkSchedule schedule, int[] pages, int units, int budget, int frame, int[] entering = null, bool commit = true)
        {
            schedule.Begin();
            foreach (int page in entering ?? Array.Empty<int>())
            {
                schedule.Enter(page, units);
            }
            var output = new List<(int page, int unit)>();
            schedule.Schedule(pages, pages.Select(_ => units).ToArray(), budget, frame, output);
            if (commit)
            {
                schedule.Commit();
            }
            return output;
        }

        [Test]
        public void WorkSchedule_LastCompleted_IsTheFrameThePassEndedAndReadsOnlyCommittedState()
        {
            var schedule = new PageWorkSchedule();
            schedule.Resize(1);
            WorkFrame(schedule, new[] { 0 }, 4, 2, frame: 5, entering: new[] { 0 });
            Assert.IsFalse(schedule.IsComplete(0));
            Assert.AreEqual(int.MinValue / 2, schedule.LastCompleted(0), "An entered page has completed no pass.");
            WorkFrame(schedule, new[] { 0 }, 4, 2, frame: 6, commit: false);
            Assert.IsFalse(schedule.IsComplete(0), "An uncommitted frame leaves the committed state.");
            Assert.AreEqual(int.MinValue / 2, schedule.LastCompleted(0));
            WorkFrame(schedule, new[] { 0 }, 4, 2, frame: 7);
            Assert.IsTrue(schedule.IsComplete(0));
            Assert.AreEqual(7, schedule.LastCompleted(0));
        }

        [Test]
        public void WorkSchedule_Remap_MovesStatesToTheNewIndices()
        {
            var schedule = new PageWorkSchedule();
            schedule.Resize(3);
            WorkFrame(schedule, new[] { 0 }, 4, 4, frame: 3, entering: new[] { 0 });
            WorkFrame(schedule, new[] { 2 }, 4, 4, frame: 9, entering: new[] { 2 });
            WorkFrame(schedule, new[] { 1 }, 4, 2, frame: 10, entering: new[] { 1 });
            Assert.AreEqual(3, schedule.LastCompleted(0));
            Assert.AreEqual(9, schedule.LastCompleted(2));
            Assert.IsFalse(schedule.IsComplete(1));

            schedule.Remap(new[] { 2, -1, 0, 1 });
            Assert.IsTrue(schedule.IsComplete(0));
            Assert.AreEqual(9, schedule.LastCompleted(0), "Old page 2.");
            Assert.IsTrue(schedule.IsComplete(1), "A new page owes nothing.");
            Assert.AreEqual(0, schedule.LastCompleted(1));
            Assert.IsTrue(schedule.IsComplete(2));
            Assert.AreEqual(3, schedule.LastCompleted(2), "Old page 0.");
            Assert.IsFalse(schedule.IsComplete(3), "Old page 1 still owes two units.");
            Assert.AreEqual(int.MinValue / 2, schedule.LastCompleted(3));

            List<(int page, int unit)> output = WorkFrame(schedule, new[] { 3 }, 4, 10, frame: 11);
            Assert.AreEqual(new[] { (3, 2), (3, 3) }, output.ToArray(), "The moved page resumes where its pass stopped.");
            Assert.IsTrue(schedule.IsComplete(3));
            Assert.AreEqual(11, schedule.LastCompleted(3));
        }

        // ---- VisibilityRunTable.RemapPages and Restale ----

        [Test]
        public void VisibilityRuns_RemapPages_MovesAliveRunsAndLeavesRemovedRunsAlone()
        {
            var table = new VisibilityRunTable(100);
            int run0 = table.Add(page: 0, lightKey: 10, surfelCount: 10, castsShadow: true);
            int run1 = table.Add(page: 1, lightKey: 11, surfelCount: 10, castsShadow: true);
            int run2 = table.Add(page: 2, lightKey: 12, surfelCount: 10, castsShadow: true);
            VisibilityRun before0 = table.Run(run0);
            table.Remove(run1);

            // New page of old page: 0 -> 2, 1 -> 0, 2 -> 1.
            table.RemapPages(new[] { 2, 0, 1 });
            Assert.AreEqual(2, table.Run(run0).page);
            Assert.AreEqual(1, table.Run(run2).page);
            Assert.AreEqual(1, table.Run(run1).page, "A removed run keeps its field: it is not part of any page.");
            Assert.IsFalse(table.IsAlive(run1));
            Assert.AreEqual(before0.lightKey, table.Run(run0).lightKey);
            Assert.AreEqual(before0.valueBase, table.Run(run0).valueBase);
            Assert.AreEqual(before0.surfelCount, table.Run(run0).surfelCount);
        }

        [Test]
        public void VisibilityRuns_Restale_TurnsAProducedRunStaleButNotUnproduced()
        {
            var table = new VisibilityRunTable(100);
            int run = table.Add(page: 0, lightKey: 1, surfelCount: 40, castsShadow: true);
            table.StageProduced(run, 5, 1, true);
            table.Commit();
            Assert.AreEqual(EVisibilityRunState.Valid, table.Evaluate(run, 5, 1));
            table.Restale(run);
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 5, 1), "Same hash and revision, yet an input changed.");
            Assert.IsTrue(VisibilityRunTable.Weight(EVisibilityRunState.Stale, refreshing: true));
            Assert.IsFalse(VisibilityRunTable.Weight(EVisibilityRunState.Stale, refreshing: false));
            // A production staged in the frame of the change was made before the change was seen: it stays Stale.
            table.StageProduced(run, 5, 1, true);
            table.Commit();
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(run, 5, 1), "A production in the restale's own frame is not clean.");
            table.StageProduced(run, 5, 1, true);
            table.Commit();
            Assert.AreEqual(EVisibilityRunState.Valid, table.Evaluate(run, 5, 1), "A new production in a later frame makes it Valid again.");
        }

        [Test]
        public void VisibilityRuns_Restale_DuringASweepMakesTheCompletedRunStale()
        {
            var table = new VisibilityRunTable(100);
            int control = table.Add(page: 0, lightKey: 1, surfelCount: 40, castsShadow: true);
            int restaled = table.Add(page: 0, lightKey: 2, surfelCount: 40, castsShadow: true);
            foreach (int run in new[] { control, restaled })
            {
                table.StageSegment(run, 5, 1, 20);
                table.Commit();
            }
            table.Restale(restaled);
            foreach (int run in new[] { control, restaled })
            {
                Assert.IsTrue(table.StageSegment(run, 5, 1, 20), "The segment reaches the run's end.");
                table.Commit();
            }
            Assert.AreEqual(EVisibilityRunState.Valid, table.Evaluate(control, 5, 1), "An undisturbed sweep completes clean.");
            Assert.AreEqual(EVisibilityRunState.Stale, table.Evaluate(restaled, 5, 1), "A sweep that saw a change cannot complete clean.");
        }
    }
}
