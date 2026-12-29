using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    public class SurfelGridTests
    {
        private const float Spacing = 0.5f;
        private const float CellSize = 2.0f;
        private const int Resolution = 16;

        // Builds cell ranges for surfels already sorted by index cell.
        private static uint[] Ranges(List<SurfelPoint> surfels)
        {
            surfels.Sort((a, b) => Cell(a.position).CompareTo(Cell(b.position)));
            var ranges = new uint[Resolution * Resolution * Resolution];
            for (int i = 0; i < surfels.Count;)
            {
                int cell = Cell(surfels[i].position);
                int first = i;
                while (i < surfels.Count && Cell(surfels[i].position) == cell) i++;
                ranges[cell] = SurfelGrid.CellRange(first, i - first);
            }
            return ranges;
        }

        private static int Cell(Vector3 p)
        {
            var c = BrickLayout.IndexCell(p, CellSize, Resolution);
            return BrickLayout.IndexOf(c.x, c.y, c.z, Resolution);
        }

        // A thin double-sided wall at x = 10: surfels on both faces 0.05 m apart. A ray from -x hits the -x face; the +x face's
        // surfels face away from the ray and are never chosen, so light does not leak through the wall.
        [Test]
        public void ThinWall_MapsEachSideToItsOwnSurfels()
        {
            var surfels = new List<SurfelPoint>();
            for (float y = 0.25f; y < 4; y += Spacing)
                for (float z = 0.25f; z < 4; z += Spacing)
                {
                    surfels.Add(new SurfelPoint { position = new Vector3(9.975f, y, z), normal = -Vector3.UnitX, owner = 1 });
                    surfels.Add(new SurfelPoint { position = new Vector3(10.025f, y, z), normal = Vector3.UnitX, owner = 1 });
                }
            uint[] ranges = Ranges(surfels);
            var hitFromLeft = new Vector3(9.975f, 2.0f, 2.0f);
            int left = SurfelGrid.Select(hitFromLeft, -Vector3.UnitX, Vector3.UnitX, 1, ranges, surfels.ToArray(), Spacing, CellSize, Resolution);
            Assert.AreNotEqual(SurfelGrid.NoSurfel, left);
            Assert.AreEqual(-1.0f, surfels[left].normal.X);
            var hitFromRight = new Vector3(10.025f, 2.0f, 2.0f);
            int right = SurfelGrid.Select(hitFromRight, Vector3.UnitX, -Vector3.UnitX, 1, ranges, surfels.ToArray(), Spacing, CellSize, Resolution);
            Assert.AreEqual(1.0f, surfels[right].normal.X);
        }

        [Test]
        public void OwnerMatch_WinsOverACloserForeignSurfel_AndMissingOwnerAbsorbs()
        {
            var surfels = new List<SurfelPoint>
            {
                new SurfelPoint { position = new Vector3(5.05f, 5, 5), normal = Vector3.UnitY, owner = 7 },
                new SurfelPoint { position = new Vector3(5.30f, 5, 5), normal = Vector3.UnitY, owner = 3 },
            };
            uint[] ranges = Ranges(surfels);
            SurfelPoint[] array = surfels.ToArray();
            int chosen = SurfelGrid.Select(new Vector3(5.0f, 5, 5), Vector3.UnitY, -Vector3.UnitY, 3, ranges, array, Spacing, CellSize, Resolution);
            Assert.AreEqual(3u, array[chosen].owner, "A closer foreign material cannot represent the hit owner.");
            chosen = SurfelGrid.Select(new Vector3(5.0f, 5, 5), Vector3.UnitY, -Vector3.UnitY, 9, ranges, array, Spacing, CellSize, Resolution);
            Assert.AreEqual(SurfelGrid.NoSurfel, chosen, "A missing owner absorbs instead of borrowing another material.");
        }

        // Near the top edge of a wall the nearest surfel facing a downward ray is the one on its top face.
        [Test]
        public void HitBesideAnEdge_TakesItsOwnFacesSurfel()
        {
            var surfels = new List<SurfelPoint>
            {
                new SurfelPoint { position = new Vector3(5.1f, 3.0f, 5), normal = Vector3.UnitY, owner = 1 },
                new SurfelPoint { position = new Vector3(5.0f, 2.5f, 5), normal = -Vector3.UnitX, owner = 1 },
            };
            uint[] ranges = Ranges(surfels);
            SurfelPoint[] array = surfels.ToArray();
            Vector3 down = Vector3.Normalize(new Vector3(1, -1, 0));
            Assert.AreEqual(-Vector3.UnitX, array[SurfelGrid.Select(new Vector3(5.0f, 2.9f, 5), -Vector3.UnitX, down, 1, ranges, array, Spacing, CellSize, Resolution)].normal);
            array = new[] { array[SurfelGrid.Select(new Vector3(5.0f, 2.9f, 5), Vector3.UnitY, down, 1, ranges, array, Spacing, CellSize, Resolution)] };
            Assert.AreEqual(Vector3.UnitY, array[0].normal);
            Assert.AreEqual(0, SurfelGrid.Select(new Vector3(5.0f, 2.9f, 5), -Vector3.UnitX, down, 1, Ranges(new List<SurfelPoint>(array)), array, Spacing, CellSize, Resolution), "The object's other side stands in where its own has no surfel.");
        }

        [Test]
        public void SearchCrossesIntoTheNeighbourCell_AndStopsAtTwoSpacings()
        {
            var surfels = new List<SurfelPoint> { new SurfelPoint { position = new Vector3(4.2f, 1, 1), normal = Vector3.UnitY, owner = 1 } };
            uint[] ranges = Ranges(surfels);
            SurfelPoint[] array = surfels.ToArray();
            Assert.AreEqual(0, SurfelGrid.Select(new Vector3(3.9f, 1, 1), Vector3.UnitY, -Vector3.UnitY, 1, ranges, array, Spacing, CellSize, Resolution), "The surfel 0.3 m away in the next cell is found.");
            Assert.AreEqual(SurfelGrid.NoSurfel, SurfelGrid.Select(new Vector3(3.1f, 1, 1), Vector3.UnitY, -Vector3.UnitY, 1, ranges, array, Spacing, CellSize, Resolution), "1.1 m exceeds two spacings: absorbed.");
        }
    }
}
