using System.Numerics;
using InfinityTech.Rendering.GlobalIllumination.Editor;

namespace InfinityTech.Rendering.GlobalIllumination.Tests
{
    // Scenes built in code for the baker tests. Walls sit off the 1 m probe lattice so no probe lies on a surface.
    internal static class BakeTestScenes
    {
        // An axis-aligned room whose six walls face inward, each wall its own owner (firstOwner .. firstOwner + 5).
        public static void AddRoom(BakeScene scene, Vector3 min, Vector3 max, Vector3 albedo, Vector3 emission, uint firstOwner)
        {
            Vector3 a = min, b = max;
            BakeSurface Surface(uint owner) => new BakeSurface { albedo = albedo, emission = emission, owner = owner };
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
