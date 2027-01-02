using UnityEditor;
using UnityEngine;
using InfinityTech.Component;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.MeshPipeline;

namespace InfinityTech.Rendering.Editor.Validation
{
    // Global Illumination volume fixtures: five small scenes, each with a camera, a Global Illumination Volume sized to it
    // and a "Validation Notes" object whose children state the expected result. The creators never bake: with Light Probe
    // System set to Global Illumination on the RP Asset, press Bake on the volume (or Window > Infinity > Lighting > Bake
    // Global Illumination) in each scene, then enter Play mode.
    //   GlobalIlluminationFurnace: closed grey room, one emissive panel; energy conservation, no leak in or out.
    //   GlobalIlluminationThinWall: two closed rooms split by a 5 cm wall, a light in one; no light behind the wall.
    //   GlobalIlluminationMovingLight: a point light moved by a Temporal Validation Camera animator; relit bounce.
    //   GlobalIlluminationSky: open courtyard, no local light, the sun shaded by the back wall; the Sky Light term.
    //   GlobalIlluminationDynamicOccluder: spot-lit room, a moving Mesh Component between the light and the floor.
    public static class CreateGlobalIlluminationValidationScene
    {
        private const float k_WallThickness = 0.2f;

        [MenuItem("Window/Infinity/Developer Tools/Fixtures/Create/Global Illumination", false, 59)]
        public static void Create() => CreateInDirectory("Assets/Scenes/Validation");

        internal static void CreateInDirectory(string sceneDirectory)
        {
            if (!ValidationFixture.LeavePlayMode(() => CreateInDirectory(sceneDirectory)))
            {
                return;
            }
            CreateFurnace(sceneDirectory);
            CreateThinWall(sceneDirectory);
            CreateMovingLight(sceneDirectory);
            CreateSky(sceneDirectory);
            CreateDynamicOccluder(sceneDirectory);
        }

        private static void CreateFurnace(string sceneDirectory)
        {
            var fixture = new ValidationFixture("GlobalIlluminationFurnace", sceneDirectory);
            Material grey = fixture.Lit("Grey", new Color(0.5f, 0.5f, 0.5f), 1.0f);
            Material panel = fixture.Lit("Emissive Panel", Color.black, 1.0f, 0, new Color(4, 4, 4));

            Room(fixture, "Room", Vector3.zero, new Vector3(10, 4, 10), grey, grey, grey);
            StaticBox(fixture, "Emissive Panel", new Vector3(0, 3.95f, 0), new Vector3(3, 0.05f, 3), panel);

            Volume(new Vector3(0, 2, 0), new Vector3(11, 5, 11));
            Notes("Furnace: closed room, all surfaces albedo 0.5, only the ceiling panel emits; no light and no sky.",
                "Expected: every grey surface is lit by bounces only; brightness falls smoothly with distance from the panel, with no dark or bright seam at corners or edges.",
                "Expected: no light leaks in or out; a bake with the room closed and the volume covering it keeps the inside lit and the outside black.");
            fixture.Camera(new Vector3(0, 2, -4.5f), new Vector3(0, 1.8f, 4), Color.black);
            fixture.Save();
        }

        private static void CreateThinWall(string sceneDirectory)
        {
            var fixture = new ValidationFixture("GlobalIlluminationThinWall", sceneDirectory);
            Material grey = fixture.Lit("Grey", new Color(0.6f, 0.6f, 0.6f), 1.0f);
            Material wall = fixture.Lit("Thin Wall", new Color(0.7f, 0.2f, 0.15f), 1.0f);

            // One shell 12 m wide (x -6..6), 4 m high, 10 m deep, split by a 5 cm wall at x = 0.
            Room(fixture, "Shell", Vector3.zero, new Vector3(12, 4, 10), grey, grey, grey);
            StaticBox(fixture, "Thin Wall (5 cm)", new Vector3(0, 2, 0), new Vector3(0.05f, 4, 10), wall);

            Light lamp = fixture.Light("Lamp (left room)", new Vector3(-3, 2.5f, 0), Vector3.zero,
                LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional),
                new Color(1, 0.9f, 0.75f), 60, 12, (ref LightSourceShape s) => s.sourceRadius = 0.1f);
            lamp.GetComponent<InfinityAdditionalLightData>().castShadows = true;

            Volume(new Vector3(0, 2, 0), new Vector3(13, 5, 11));
            Notes("Thin wall: two closed rooms (x < 0 lit, x > 0 unlit) separated by a 5 cm wall; the only light is in the left room.",
                "Expected: the right room stays dark; its face of the thin wall shows no glow along the wall or at the floor and ceiling seams.",
                "Expected: the left room is lit evenly by the lamp and its bounce. The camera is in the right room; look from the Scene view into the left room to compare.");
            fixture.Camera(new Vector3(4.5f, 2, -4.5f), new Vector3(0.05f, 1.5f, 1), Color.black);
            fixture.Save();
        }

        private static void CreateMovingLight(string sceneDirectory)
        {
            var fixture = new ValidationFixture("GlobalIlluminationMovingLight", sceneDirectory);
            Material white = fixture.Lit("White", new Color(0.7f, 0.7f, 0.7f), 1.0f);
            Material red = fixture.Lit("Red", new Color(0.75f, 0.08f, 0.06f), 1.0f);
            Material green = fixture.Lit("Green", new Color(0.08f, 0.7f, 0.1f), 1.0f);

            Room(fixture, "Room", Vector3.zero, new Vector3(10, 4, 10), white, red, green);
            StaticBox(fixture, "Center Box", new Vector3(0, 0.75f, 1.5f), new Vector3(1.5f, 1.5f, 1.5f), white);

            Light bulb = fixture.Light("Moving Point Light", new Vector3(0, 2.2f, 0), Vector3.zero,
                LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional),
                new Color(1, 0.9f, 0.8f), 60, 12, (ref LightSourceShape s) => s.sourceRadius = 0.1f);
            bulb.GetComponent<InfinityAdditionalLightData>().castShadows = true;
            // Moves along its local +X axis (the room's width) in Play mode, amplitude 3.5 m, period 6 s.
            var animator = bulb.gameObject.AddComponent<TemporalValidationCamera>();
            animator.amplitude = 3.5f;
            animator.period = 6.0f;

            Volume(new Vector3(0, 2, 0), new Vector3(11, 5, 11));
            Notes("Moving light: closed white room with a red (-x) and a green (+x) wall; a point light slides between them in Play mode.",
                "Expected: the red and green bounce tint follows the light, strongest on the floor and the box side nearest the wall it approaches, with no stepping or delay beyond a few frames.",
                "Expected: the lit floor and walls stay attached to the light's position; no light stays behind at the places it has passed.");
            fixture.Camera(new Vector3(0, 2.5f, -4.6f), new Vector3(0, 1.5f, 2), Color.black);
            fixture.Save();
        }

        private static void CreateSky(string sceneDirectory)
        {
            var fixture = new ValidationFixture("GlobalIlluminationSky", sceneDirectory);
            Material floor = fixture.Lit("Floor", new Color(0.55f, 0.55f, 0.55f), 1.0f);
            Material white = fixture.Lit("White", new Color(0.8f, 0.8f, 0.8f), 1.0f);
            Material red = fixture.Lit("Red", new Color(0.75f, 0.08f, 0.06f), 1.0f);
            Material blue = fixture.Lit("Blue", new Color(0.08f, 0.15f, 0.75f), 1.0f);

            // Courtyard 16 x 16 m, open to the sky, walls 8 m high on three sides (the camera side stays open).
            StaticBox(fixture, "Floor", new Vector3(0, -0.1f, 0), new Vector3(16.4f, 0.2f, 16.4f), floor);
            StaticBox(fixture, "Wall Back", new Vector3(0, 4, 8.1f), new Vector3(16.4f, 8, k_WallThickness), white);
            StaticBox(fixture, "Wall Left (red)", new Vector3(-8.1f, 4, 0), new Vector3(k_WallThickness, 8, 16.4f), red);
            StaticBox(fixture, "Wall Right (blue)", new Vector3(8.1f, 4, 0), new Vector3(k_WallThickness, 8, 16.4f), blue);
            StaticBox(fixture, "Pillar", new Vector3(0, 2, 2), new Vector3(1.5f, 4, 1.5f), white);
            // Its underside, which the camera sees from below, faces away from the sky.
            StaticBox(fixture, "Canopy", new Vector3(-4.5f, 5, 3), new Vector3(4, k_WallThickness, 4), white);

            // The pipeline has no sky and no sky ambient without a directional light, so a sun exists, but it stands low
            // behind the back wall: the wall shades the courtyard, so the floor and walls are lit by the sky alone.
            Light sun = fixture.Light("Sun (shaded by the back wall)", Vector3.zero, new Vector3(12, 180, 0),
                LightSourceShape.DefaultDirectional(), new Color(1, 0.95f, 0.85f), 3);
            sun.GetComponent<InfinityAdditionalLightData>().castShadows = true;
            RenderSettings.sun = sun;
            var skyGo = new GameObject("Sky Light");
            skyGo.AddComponent<SkyLight>();

            Volume(new Vector3(0, 4, 0), new Vector3(17, 9, 17));
            Notes("Sky only: open courtyard, no local light; the Sun is hidden behind the back wall, so the Sky Light is the only light on the floor.",
                "Expected: soft sky light on the floor and the inner wall faces, darker toward the walls' feet and under the pillar's sides; red and blue bounce onto the floor next to their walls.",
                "Expected: the canopy's underside receives the bounce of the floor and the walls only: darker than the floor beside its shade, and not of the sky's color.",
                "Expected: Sky Light Diffuse Intensity and Tint scale the whole courtyard together. Yaw: assign a Cubemap, set Source Mode to Cubemap and turn Rotation; the lit side of the courtyard turns with it (the Atmosphere source has no yaw).");
            fixture.Camera(new Vector3(0, 3.5f, -9), new Vector3(0, 1.5f, 3), new Color(0.05f, 0.05f, 0.06f));
            fixture.Save();
        }

        private static void CreateDynamicOccluder(string sceneDirectory)
        {
            var fixture = new ValidationFixture("GlobalIlluminationDynamicOccluder", sceneDirectory);
            Material grey = fixture.Lit("Grey", new Color(0.65f, 0.65f, 0.65f), 1.0f);
            Material blocker = fixture.Lit("Occluder", new Color(0.9f, 0.55f, 0.2f), 1.0f);

            Room(fixture, "Room", Vector3.zero, new Vector3(10, 4, 10), grey, grey, grey);
            Light spot = fixture.Light("Spot (ceiling)", new Vector3(0, 3.8f, 0), new Vector3(90, 0, 0),
                LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Cone),
                new Color(1, 0.95f, 0.85f), 80, 10, (ref LightSourceShape s) => s.sourceRadius = 0.05f);
            spot.GetComponent<InfinityAdditionalLightData>().castShadows = true;

            // A non-static Mesh Component with Affect Indirect Lighting and shadows: not baked, it takes part at run time.
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Mesh cubeMesh = cube.GetComponent<MeshFilter>().sharedMesh;
            Object.DestroyImmediate(cube);
            var asset = ScriptableObject.CreateInstance<MeshAsset>();
            asset.name = "Occluder Mesh";
            asset.InitializeSingleLevel(cubeMesh, new[] { blocker });
            fixture.SaveAsset(asset, "Occluder Mesh.asset");
            var occluder = new GameObject("Moving Occluder (Mesh Component)");
            occluder.transform.SetPositionAndRotation(new Vector3(0, 1.8f, 0), Quaternion.identity);
            occluder.transform.localScale = new Vector3(1.6f, 0.2f, 1.6f);
            MeshComponent mesh = occluder.AddComponent<MeshComponent>();
            mesh.Mobility = EMeshMobility.Dynamic;
            mesh.MeshAsset = asset;
            mesh.SetMaterials(new[] { blocker });
            mesh.CastShadow = ECastShadowMethod.Dynamic;
            mesh.AffectIndirectLighting = true;
            // Moves along its local +X axis in Play mode, amplitude 3 m, period 6 s.
            var animator = occluder.AddComponent<TemporalValidationCamera>();
            animator.amplitude = 3.0f;
            animator.period = 6.0f;

            Volume(new Vector3(0, 2, 0), new Vector3(11, 5, 11));
            Notes("Dynamic occluder: closed grey room, a ceiling spot light pointing down, a moving non-static Mesh Component (Affect Indirect Lighting, shadows) under it.",
                "Expected: the indirect light the floor gets from the spot's lit patch dims where the occluder's shadow falls and follows the occluder; the visibility refresh keeps up within a few frames.",
                "Expected: after the occluder leaves, the indirect light returns to the baked level, with no shadow left behind. Raise Visibility Surfels Per Frame on the RP Asset if the update lags.");
            fixture.Camera(new Vector3(0, 2.5f, -4.6f), new Vector3(0, 1, 1), Color.black);
            fixture.Save();
        }

        // A closed room: floor, ceiling and four walls around an interior of the given size, bottom face at center.y; the walls at
        // -x and +x have materials of their own.
        private static void Room(ValidationFixture fixture, string name, Vector3 center, Vector3 interior, Material material, Material left, Material right)
        {
            float t = k_WallThickness;
            float halfT = t * 0.5f;
            Vector3 mid = center + new Vector3(0, interior.y * 0.5f, 0);
            StaticBox(fixture, name + " Floor", center + new Vector3(0, -halfT, 0), new Vector3(interior.x + 2 * t, t, interior.z + 2 * t), material);
            StaticBox(fixture, name + " Ceiling", center + new Vector3(0, interior.y + halfT, 0), new Vector3(interior.x + 2 * t, t, interior.z + 2 * t), material);
            StaticBox(fixture, name + " Wall Left", mid + new Vector3(-(interior.x * 0.5f + halfT), 0, 0), new Vector3(t, interior.y, interior.z), left);
            StaticBox(fixture, name + " Wall Right", mid + new Vector3(interior.x * 0.5f + halfT, 0, 0), new Vector3(t, interior.y, interior.z), right);
            StaticBox(fixture, name + " Wall Back", mid + new Vector3(0, 0, interior.z * 0.5f + halfT), new Vector3(interior.x + 2 * t, interior.y, t), material);
            StaticBox(fixture, name + " Wall Front", mid + new Vector3(0, 0, -(interior.z * 0.5f + halfT)), new Vector3(interior.x + 2 * t, interior.y, t), material);
        }

        // A static GI caster: the bake reads MeshRenderers that are static shadow casters.
        private static GameObject StaticBox(ValidationFixture fixture, string name, Vector3 position, Vector3 scale, Material material)
        {
            GameObject box = fixture.Primitive(PrimitiveType.Cube, name, position, scale, material, true);
            box.GetComponent<Renderer>().staticShadowCaster = true;
            return box;
        }

        private static void Volume(Vector3 center, Vector3 size)
        {
            var go = new GameObject("Global Illumination Volume");
            go.transform.position = center;
            GlobalIlluminationComponent volume = go.AddComponent<GlobalIlluminationComponent>();
            var serialized = new SerializedObject(volume);
            serialized.FindProperty("m_Size").vector3Value = size;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void Notes(params string[] lines)
        {
            var root = new GameObject("Validation Notes");
            for (int i = 0; i < lines.Length; i++)
            {
                new GameObject(lines[i]).transform.SetParent(root.transform, false);
            }
        }
    }
}
