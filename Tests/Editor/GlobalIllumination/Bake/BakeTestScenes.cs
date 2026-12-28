using System.Numerics;
using InfinityTech.Rendering.GlobalIllumination.Editor;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    // Scenes built in code for the baker tests. The rooms' walls sit off the 1 m probe lattice so no probe lies on a surface;
    // Furnace is the validation scene's room, whose walls lie on the lattice as grid-snapped geometry does.
    internal static class BakeTestScenes
    {
        // An axis-aligned room whose six walls face inward, each wall its own owner (firstOwner .. firstOwner + 5).
        public static void AddRoom(BakeScene scene, Vector3 min, Vector3 max, Vector3 albedo, Vector3 emission, uint firstOwner, bool doubleSided = false)
        {
            Vector3 a = min, b = max;
            BakeSurface Surface(uint owner) => new BakeSurface { albedo = albedo, emission = emission, owner = owner, doubleSided = doubleSided };
            // Floor (+y), ceiling (-y), and the four side walls, counter-clockwise seen from inside.
            scene.AddQuad(new Vector3(a.X, a.Y, a.Z), new Vector3(a.X, a.Y, b.Z), new Vector3(b.X, a.Y, b.Z), new Vector3(b.X, a.Y, a.Z), Surface(firstOwner));
            scene.AddQuad(new Vector3(a.X, b.Y, a.Z), new Vector3(b.X, b.Y, a.Z), new Vector3(b.X, b.Y, b.Z), new Vector3(a.X, b.Y, b.Z), Surface(firstOwner + 1));
            scene.AddQuad(new Vector3(a.X, a.Y, a.Z), new Vector3(b.X, a.Y, a.Z), new Vector3(b.X, b.Y, a.Z), new Vector3(a.X, b.Y, a.Z), Surface(firstOwner + 2));
            scene.AddQuad(new Vector3(a.X, a.Y, b.Z), new Vector3(a.X, b.Y, b.Z), new Vector3(b.X, b.Y, b.Z), new Vector3(b.X, a.Y, b.Z), Surface(firstOwner + 3));
            scene.AddQuad(new Vector3(a.X, a.Y, a.Z), new Vector3(a.X, b.Y, a.Z), new Vector3(a.X, b.Y, b.Z), new Vector3(a.X, a.Y, b.Z), Surface(firstOwner + 4));
            scene.AddQuad(new Vector3(b.X, a.Y, a.Z), new Vector3(b.X, a.Y, b.Z), new Vector3(b.X, b.Y, b.Z), new Vector3(b.X, b.Y, a.Z), Surface(firstOwner + 5));
        }

        public static BakeScene ClosedBox(float albedo, float emission)
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f) };
            AddRoom(scene, new Vector3(0.3f), new Vector3(3.7f), new Vector3(albedo), new Vector3(emission), 1);
            return scene;
        }

        // Two rooms sharing a 0.05 m double wall at x = 3.7 .. 3.75; only the first room emits.
        public static BakeScene TwoRooms(float albedo, float emission)
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f) };
            AddRoom(scene, new Vector3(0.3f), new Vector3(3.7f, 3.7f, 3.7f), new Vector3(albedo), new Vector3(emission), 1);
            AddRoom(scene, new Vector3(3.75f, 0.3f, 0.3f), new Vector3(7.15f, 3.7f, 3.7f), new Vector3(albedo), Vector3.Zero, 11);
            return scene;
        }

        // An upward floor over the whole page under a uniform sky.
        public static BakeScene SkyFloor(float albedo, float sky)
        {
            var scene = new BakeScene { volumeMin = Vector3.Zero, volumeMax = new Vector3(32.0f), skyRadiance = new Vector3(sky) };
            scene.AddQuad(new Vector3(0.0f, 0.37f, 0.0f), new Vector3(0.0f, 0.37f, 32.0f), new Vector3(32.0f, 0.37f, 32.0f), new Vector3(32.0f, 0.37f, 0.0f),
                new BakeSurface { albedo = new Vector3(albedo), owner = 1 });
            return scene;
        }

        // A solid box, its six faces outward, of one owner (one renderer).
        public static void AddBox(BakeScene scene, Vector3 center, Vector3 size, Vector3 albedo, Vector3 emission, uint owner)
        {
            var surface = new BakeSurface { albedo = albedo, emission = emission, owner = owner };
            Vector3 h = 0.5f * size;
            for (int axis = 0; axis < 3; ++axis)
            {
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    Vector3 normal = sign * (axis == 0 ? Vector3.UnitX : axis == 1 ? Vector3.UnitY : Vector3.UnitZ);
                    Vector3 u = axis == 0 ? Vector3.UnitY : axis == 1 ? Vector3.UnitZ : Vector3.UnitX;
                    Vector3 v = Vector3.Cross(normal, u);
                    Vector3 face = center + normal * h, du = u * h, dv = v * h;
                    scene.AddQuad(face - du - dv, face + du - dv, face + du + dv, face - du + dv, surface);
                }
            }
        }

        public const float FurnaceAlbedo = 0.214f;
        public const uint FurnacePanelOwner = 7;

        // CreateGlobalIlluminationValidationScene's furnace: a closed grey room 10 x 4 x 10 m of boxes, 0.2 m thick there (owners 1-6: floor,
        // ceiling, x-, x+, z+, z-), lit only by a 3 x 3 m panel of radiance 4 (owner 7) that hangs 2.5 cm below the ceiling.
        public static BakeScene Furnace(Vector3 origin, float wall = 0.2f)
        {
            float T = wall;
            var scene = new BakeScene { volumeMin = origin + new Vector3(-5.5f, -0.5f, -5.5f), volumeMax = origin + new Vector3(5.5f, 4.5f, 5.5f) };
            var grey = new Vector3(FurnaceAlbedo);
            AddBox(scene, origin + new Vector3(0, -T / 2, 0), new Vector3(10 + 2 * T, T, 10 + 2 * T), grey, Vector3.Zero, 1);
            AddBox(scene, origin + new Vector3(0, 4 + T / 2, 0), new Vector3(10 + 2 * T, T, 10 + 2 * T), grey, Vector3.Zero, 2);
            AddBox(scene, origin + new Vector3(-(5 + T / 2), 2, 0), new Vector3(T, 4, 10), grey, Vector3.Zero, 3);
            AddBox(scene, origin + new Vector3(5 + T / 2, 2, 0), new Vector3(T, 4, 10), grey, Vector3.Zero, 4);
            AddBox(scene, origin + new Vector3(0, 2, 5 + T / 2), new Vector3(10 + 2 * T, 4, T), grey, Vector3.Zero, 5);
            AddBox(scene, origin + new Vector3(0, 2, -(5 + T / 2)), new Vector3(10 + 2 * T, 4, T), grey, Vector3.Zero, 6);
            AddBox(scene, origin + new Vector3(0, 3.95f, 0), new Vector3(3, 0.05f, 3), Vector3.Zero, new Vector3(4.0f), FurnacePanelOwner);
            return scene;
        }

        // The validation scenes' closed grey room of 0.2 m thick boxes, 4 m high and 10 m deep.
        public static BakeScene ClosedRoom(float width, Vector3 albedo, Vector3 floorAlbedo)
        {
            const float T = 0.2f;
            var scene = new BakeScene { volumeMin = new Vector3(-0.5f * width - 0.5f, -0.5f, -5.5f), volumeMax = new Vector3(0.5f * width + 0.5f, 4.5f, 5.5f) };
            AddBox(scene, new Vector3(0, -T / 2, 0), new Vector3(width + 2 * T, T, 10 + 2 * T), floorAlbedo, Vector3.Zero, 1);
            AddBox(scene, new Vector3(0, 4 + T / 2, 0), new Vector3(width + 2 * T, T, 10 + 2 * T), albedo, Vector3.Zero, 2);
            AddBox(scene, new Vector3(-0.5f * (width + T), 2, 0), new Vector3(T, 4, 10), albedo, Vector3.Zero, 3);
            AddBox(scene, new Vector3(0.5f * (width + T), 2, 0), new Vector3(T, 4, 10), albedo, Vector3.Zero, 4);
            AddBox(scene, new Vector3(0, 2, 5 + T / 2), new Vector3(width + 2 * T, 4, T), albedo, Vector3.Zero, 5);
            AddBox(scene, new Vector3(0, 2, -(5 + T / 2)), new Vector3(width + 2 * T, 4, T), albedo, Vector3.Zero, 6);
            return scene;
        }

        // The thin wall validation scene: a room 12 m wide split by a wall at x = center, lit by one lamp. The
        // doorway is 2 x 2.5 m around z = 0.
        public static BakeScene DividedRoom(float center, float thickness, bool doorway, float lampX = -3.0f)
        {
            BakeScene scene = ClosedRoom(12.0f, new Vector3(0.32f), new Vector3(0.32f));
            var wall = new Vector3(0.45f);
            if (doorway)
            {
                AddBox(scene, new Vector3(center, 2, -3), new Vector3(thickness, 4, 4), wall, Vector3.Zero, 7);
                AddBox(scene, new Vector3(center, 2, 3), new Vector3(thickness, 4, 4), wall, Vector3.Zero, 8);
                AddBox(scene, new Vector3(center, 3.25f, 0), new Vector3(thickness, 1.5f, 2), wall, Vector3.Zero, 9);
            }
            else
            {
                AddBox(scene, new Vector3(center, 2, 0), new Vector3(thickness, 4, 10), wall, Vector3.Zero, 7);
            }
            AddBox(scene, new Vector3(lampX, 2.5f, 0), new Vector3(1.0f), Vector3.Zero, new Vector3(5.0f), 10);
            return scene;
        }

        public const float LitPatchAlbedo = 0.38f;
        public const uint LitPatchOwner = 7;

        // A closed room 10 m wide in which a 1.8 m square of the floor alone reflects a directional light from above (E / pi = 1;
        // nothing casts a shadow): the light a spot makes on a floor.
        public static BakeScene LitPatchRoom(float offset)
        {
            BakeScene scene = ClosedRoom(10.0f, new Vector3(LitPatchAlbedo), Vector3.Zero);
            AddBox(scene, new Vector3(offset, 0.01f, offset), new Vector3(1.8f, 0.02f, 1.8f), new Vector3(LitPatchAlbedo), Vector3.Zero, LitPatchOwner);
            scene.lights.Add(new BakeLight { kind = EBakeLightKind.Directional, direction = -Vector3.UnitY, right = Vector3.UnitX, intensity = Vector3.One });
            return scene;
        }

        // A closed room 6 x 4 x 6 m of boxes with one window of `window` m squared in its x- wall, sky radiance 10 outside. No
        // wall reflects, so the room holds the sky's own light only.
        public static BakeScene WindowRoom(float window)
        {
            const float T = 0.2f;
            Vector3 o = new Vector3(8.4f, 8.4f, 8.4f), s = new Vector3(6.0f, 4.0f, 6.0f);
            var scene = new BakeScene { volumeMin = o - new Vector3(0.5f), volumeMax = o + s + new Vector3(0.5f), skyRadiance = new Vector3(10.0f) };
            uint owner = 1;
            void Box(Vector3 min, Vector3 max) => AddBox(scene, 0.5f * (min + max), max - min, Vector3.Zero, Vector3.Zero, owner++);
            Box(o + new Vector3(-T, -T, -T), o + new Vector3(s.X + T, 0, s.Z + T));
            Box(o + new Vector3(-T, s.Y, -T), o + new Vector3(s.X + T, s.Y + T, s.Z + T));
            Box(o + new Vector3(s.X, 0, -T), o + new Vector3(s.X + T, s.Y, s.Z + T));
            Box(o + new Vector3(0, 0, s.Z), o + new Vector3(s.X, s.Y, s.Z + T));
            Box(o + new Vector3(0, 0, -T), o + new Vector3(s.X, s.Y, 0));
            float low = 0.5f * (s.Y - window), side = 0.5f * (s.Z - window);
            Box(o + new Vector3(-T, 0, -T), o + new Vector3(0, low, s.Z + T));
            Box(o + new Vector3(-T, low + window, -T), o + new Vector3(0, s.Y, s.Z + T));
            Box(o + new Vector3(-T, low, -T), o + new Vector3(0, low + window, side));
            Box(o + new Vector3(-T, low, side + window), o + new Vector3(0, low + window, s.Z + T));
            return scene;
        }

        public static BakeResult Bake(BakeScene scene)
        {
            BakeSettings settings = BakeSettings.Default(EGlobalIlluminationProfile.Mobile);
            settings.maxReflectionCaptures = 2;
            return GlobalIlluminationBaker.Bake(scene, new BvhRayCaster(scene), settings);
        }

        // Area-weighted mean outgoing radiance (red) of the surfels whose position satisfies the filter.
        public static double MeanOutgoing(ReferenceSolver solver, BakeResult result, System.Func<Vector3, bool> filter)
        {
            double sum = 0.0, area = 0.0;
            for (int p = 0; p < result.pages.Count; ++p)
            {
                for (int s = 0; s < result.pages[p].surfels.Count; ++s)
                {
                    BakeSurfel surfel = result.pages[p].surfels[s];
                    if (!filter(surfel.position))
                    {
                        continue;
                    }
                    double weight = surfel.radius * surfel.radius;
                    sum += solver.SurfelOutgoing(p, s).X * weight;
                    area += weight;
                }
            }
            return area > 0.0 ? sum / area : 0.0;
        }
    }
}
