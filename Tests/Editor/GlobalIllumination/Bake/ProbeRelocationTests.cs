using System;
using System.Numerics;
using NUnit.Framework;
using InfinityTech.Rendering.GlobalIllumination.Editor;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    // ProbeStaticBake.Relocate: a probe moves no farther than makes it valid.
    public class ProbeRelocationTests
    {
        private const float Spacing = 1.0f;
        private const int Rays = 64;

        private static bool Relocate(BakeScene scene, Vector3 position, out Vector3 offset)
        {
            bool valid = ProbeStaticBake.Relocate(new BvhRayCaster(scene), position, Spacing, Rays, out offset);
            Assert.LessOrEqual(offset.Length(), ProbeStaticBake.MaxOffset * Spacing + 1e-5f, "A probe stays by its lattice point.");
            return valid;
        }

        // Every lattice point of the furnace's walls, edges and corners moves off its surfaces into the room, whether a probe's
        // rays pass through the walls, end inside them or barely reach their far side.
        [TestCase(0.2f)]
        [TestCase(0.9f)]
        [TestCase(1.8f)]
        [TestCase(2.6f)]
        [TestCase(4.0f)]
        public void ProbesOnTheRoomsSurfaces_MoveOffIntoTheRoom(float wall)
        {
            BakeScene scene = BakeTestScenes.Furnace(Vector3.Zero, wall);
            for (int x = -5; x <= 5; ++x)
                for (int y = 0; y <= 4; ++y)
                    for (int z = -5; z <= 5; ++z)
                    {
                        // The ceiling above the panel faces a 2.5 cm gap.
                        if (y == 4 && Math.Abs(x) < 2 && Math.Abs(z) < 2)
                        {
                            continue;
                        }
                        var position = new Vector3(x, y, z);
                        Assert.IsTrue(Relocate(scene, position, out Vector3 offset), $"{position} is valid");
                        bool surface = Math.Abs(x) == 5 || y == 0 || y == 4 || Math.Abs(z) == 5;
                        Assert.AreEqual(surface, offset != Vector3.Zero, $"{position} moves only when it lies on a surface");
                        Vector3 moved = position + offset;
                        Assert.IsTrue(MathF.Abs(moved.X) <= 5 && moved.Y >= 0 && moved.Y <= 4 && MathF.Abs(moved.Z) <= 5, $"{position} stays in the room: {moved}");
                        Assert.Less(offset.Length(), 0.2f, $"{position} moves to the clearance only");
                    }
        }

        // A lattice point on a face of a thin wall belongs to the room that face looks into, not to the one behind the wall.
        [TestCase(-0.05f, -1.0f)]
        [TestCase(0.05f, 1.0f)]
        public void ProbeOnAThinWall_StaysOnItsSide(float wallCenter, float side)
        {
            var scene = new BakeScene { volumeMin = new Vector3(-16.0f), volumeMax = new Vector3(16.0f) };
            BakeTestScenes.AddBox(scene, new Vector3(-wallCenter, 0.0f, 0.0f), new Vector3(0.1f, 8.0f, 8.0f), new Vector3(0.5f), Vector3.Zero, 1);
            Assert.IsTrue(Relocate(scene, Vector3.Zero, out Vector3 offset));
            Assert.Greater(offset.X * side, 0.1f, $"offset {offset}");
        }

        // Unity's Plane: nothing is behind it, so a probe on it meets no back face and would take half its light from below.
        [Test]
        public void ProbeOnAnOpenPlane_MovesToItsFront()
        {
            var scene = new BakeScene { volumeMin = new Vector3(-16.0f), volumeMax = new Vector3(16.0f) };
            scene.AddQuad(new Vector3(-20, 0, -20), new Vector3(-20, 0, 20), new Vector3(20, 0, 20), new Vector3(20, 0, -20), new BakeSurface { owner = 1 });
            Assert.IsTrue(Relocate(scene, new Vector3(3.0f, 0.0f, 2.0f), out Vector3 offset));
            Assert.AreEqual(0.15f, offset.Y, 1e-3f);
            Assert.IsTrue(Relocate(scene, new Vector3(3.0f, 1.0f, 2.0f), out offset));
            Assert.AreEqual(Vector3.Zero, offset, "A probe in the open stays.");
        }

        [Test]
        public void ProbesOnATwoSidedRoom_MoveInside()
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(16.0f) };
            Vector3 min = new Vector3(4.0f), max = new Vector3(9.0f, 8.0f, 10.0f);
            BakeTestScenes.AddRoom(scene, min, max, new Vector3(0.5f), Vector3.Zero, 1, true);
            for (int x = 4; x <= 9; ++x)
                for (int y = 4; y <= 8; ++y)
                    for (int z = 4; z <= 10; ++z)
                    {
                        var position = new Vector3(x, y, z);
                        Assert.IsTrue(Relocate(scene, position, out Vector3 offset));
                        Vector3 moved = position + offset;
                        Assert.IsTrue(moved.X > min.X && moved.Y > min.Y && moved.Z > min.Z && moved.X < max.X && moved.Y < max.Y && moved.Z < max.Z, $"{position} -> {moved}");
                    }
        }

        [Test]
        public void ProbeInsideAWall_LeavesThroughTheNearestFace()
        {
            var scene = new BakeScene { volumeMin = new Vector3(-16.0f), volumeMax = new Vector3(16.0f) };
            // x -0.4 to 0.1: the near face is 0.1 m away.
            BakeTestScenes.AddBox(scene, new Vector3(-0.15f, 0.0f, 0.0f), new Vector3(0.5f, 8.0f, 8.0f), new Vector3(0.5f), Vector3.Zero, 1);
            Assert.IsTrue(Relocate(scene, Vector3.Zero, out Vector3 offset));
            Assert.Greater(offset.X, 0.1f);
        }

        [Test]
        public void ProbeDeepInsideGeometry_IsInvalidWhereItStands()
        {
            var scene = new BakeScene { volumeMin = new Vector3(-16.0f), volumeMax = new Vector3(16.0f) };
            BakeTestScenes.AddBox(scene, Vector3.Zero, new Vector3(2.0f), new Vector3(0.5f), Vector3.Zero, 1);
            Assert.IsFalse(Relocate(scene, Vector3.Zero, out Vector3 offset));
            Assert.AreEqual(Vector3.Zero, offset);
        }
    }
}
