using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.MeshPipeline.Tests;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class ShadowCasterAllocationTests
    {
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        public void CascadeFit_ContainsActualReceiverCornersAndUpstreamCaster(bool orthographic, bool customView)
        {
            var cameraObject = new GameObject("Shadow fit camera");
            var lightObject = new GameObject("Shadow fit light");
            var allocator = new ShadowAllocator();
            try
            {
                Camera camera = cameraObject.AddComponent<Camera>();
                camera.transform.SetPositionAndRotation(new Vector3(2, 3, -8), Quaternion.Euler(12, 23, 0));
                camera.transform.localScale = new Vector3(2, 3, 4);
                camera.aspect = 1.7f;
                camera.orthographic = orthographic;
                camera.orthographicSize = 4;
                camera.fieldOfView = 55;
                if (customView) camera.worldToCameraMatrix = Matrix4x4.Scale(new Vector3(1, 1, -1))
                    * Matrix4x4.TRS(new Vector3(-3, 1, -6), Quaternion.Euler(3, -12, 0), Vector3.one).inverse;
                lightObject.AddComponent<Light>();
                var lightData = lightObject.AddComponent<InfinityAdditionalLightData>();
                lightData.SetShape(LightSourceShape.DefaultDirectional());
                lightData.transform.rotation = Quaternion.Euler(35, 17, 0);
                var corners = new Vector3[4];
                var points = new Vector3[8];
                for (int d = 0; d < 2; d++)
                {
                    camera.CalculateFrustumCorners(new Rect(0, 0, 1, 1), d == 0 ? 2 : 20,
                        Camera.MonoOrStereoscopicEye.Mono, corners);
                    for (int i = 0; i < 4; i++)
                    {
                        Vector3 p = corners[i]; p.z = -p.z;
                        points[d * 4 + i] = camera.cameraToWorldMatrix.MultiplyPoint3x4(p);
                    }
                }
                Vector3 receiver = points[0];
                Bounds caster = new Bounds(receiver - lightData.transform.forward * 50, Vector3.one);
                allocator.FitCascade(camera, lightData, caster, 2, 20, 256, 4, out var view, out var projection, out var split);
                foreach (Vector3 p in points) AssertInside(projection * view, p);
                // An offscreen upstream caster projects onto a visible receiver and must survive shadow culling.
                AssertInside(projection * view, caster.center);
                Assert.AreEqual(6, split.cullingPlaneCount);
                Assert.AreEqual(0, split.shadowCascadeBlendCullingFactor);
                Assert.Greater(split.cullingSphere.w, 0);
            }
            finally { Object.DestroyImmediate(cameraObject); Object.DestroyImmediate(lightObject); }
        }

        private static void AssertInside(Matrix4x4 matrix, Vector3 point)
        {
            Vector4 clip = matrix * new Vector4(point.x, point.y, point.z, 1);
            Assert.That(Mathf.Abs(clip.x / clip.w), Is.LessThanOrEqualTo(1.00001f));
            Assert.That(Mathf.Abs(clip.y / clip.w), Is.LessThanOrEqualTo(1.00001f));
            Assert.That(Mathf.Abs(clip.z / clip.w), Is.LessThanOrEqualTo(1.00001f));
        }

        [TestCase(LightRecordFlags.SpotCone)]
        [TestCase(LightRecordFlags.SpotPyramid)]
        [TestCase(LightRecordFlags.SpotBox)]
        [TestCase(LightRecordFlags.Planar)]
        public void LocalEligibility_RejectsBehindCasterBeforeBudget(int shapeFlags)
        {
            GameObject cameraObject = null, lightObject = null;
            try
            {
                using (var fixture = new MeshWorldFixture())
                {
                    MeshWorld world = fixture.world;
                    cameraObject = new GameObject("Caster filter camera");
                    lightObject = new GameObject("Caster filter light");
                    Mesh mesh = fixture.Mesh(1);
                    Material material = fixture.Material(0, 0);
                    Camera camera = cameraObject.AddComponent<Camera>();
                    // The culling mask stays the native Light's own fact; the caster layers are the component's.
                    Light light = lightObject.AddComponent<Light>(); light.cullingMask = 1;
                    var lightData = lightObject.AddComponent<InfinityAdditionalLightData>();
                    lightData.range = 20;
                    lightData.shadowLayer = ERenderingLayer.LightLayerDefault;
                    MeshEntityId entity;
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        entity = update.CreateEntity(float4x4.identity, new BoundingBox(new float3(0, 0, -5), new float3(.25f)),
                            MeshTestUtility.Desc(EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow, layerMask: 1));
                        MeshTestUtility.SetSingleElement(update, entity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(material), MeshTestUtility.StateOf(material));
                        update.Commit();
                    }
                    var bounds = new ShadowCasterBounds(); bounds.Collect(world, InfinityMeshPasses.Shadow, 0);
                    var record = new LightRecord { flags = shapeFlags | LightRecordFlags.EnableShadow,
                        positionRange = new Vector4(0, 0, 0, 20), forward = new Vector4(0, 0, 1, .7f),
                        right = new Vector4(1, 0, 0, 0), area = new Vector4(2, 2, 0, 0) };
                    Assert.IsTrue(bounds.TryGetBounds(lightData, camera, out _), "Caster is eligible before local frustum filtering.");
                    Assert.IsFalse(bounds.HasLocalCaster(record, lightData, camera, 128, 3), "Behind emitter cannot occupy local shadow budget.");
                    world.WriteEntityPose(entity, float4x4.identity, new BoundingBox(new float3(0, 0, 5), new float3(.25f)));
                    bounds.Collect(world, InfinityMeshPasses.Shadow, 0);
                    Assert.IsTrue(bounds.HasLocalCaster(record, lightData, camera, 128, 3));
                    light.cullingMask = 2;
                    Assert.IsFalse(bounds.HasLocalCaster(record, lightData, camera, 128, 3));
                    light.cullingMask = 1; lightData.shadowLayer = ERenderingLayer.LightLayer1;
                    Assert.IsFalse(bounds.HasLocalCaster(record, lightData, camera, 128, 3));
                    lightData.shadowLayer = ERenderingLayer.LightLayerDefault;
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        update.SetEntityDesc(entity, MeshTestUtility.Desc(EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow, layerMask: 1, sceneCullingMask: 0));
                        update.Commit();
                    }
                    bounds.Collect(world, InfinityMeshPasses.Shadow, 0);
                    Assert.IsFalse(bounds.HasLocalCaster(record, lightData, camera, 128, 3));
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        update.SetEntityDesc(entity, MeshTestUtility.Desc(EMeshEntityFlags.Visible, layerMask: 1));
                        update.Commit();
                    }
                    bounds.Collect(world, InfinityMeshPasses.Shadow, 0);
                    Assert.IsFalse(bounds.TryGetBounds(lightData, camera, out _), "Only Shadow-pass members are casters.");
                }
            }
            finally
            {
                Object.DestroyImmediate(cameraObject); Object.DestroyImmediate(lightObject);
            }
        }

        [Test]
        public void BoundsSlots_DropLightsNotQueriedForMoreThanOneFrame()
        {
            var lights = new GameObject[100];
            GameObject cameraObject = null;
            try
            {
                using (var fixture = new MeshWorldFixture())
                {
                    cameraObject = new GameObject("Slot bound camera");
                    Camera camera = cameraObject.AddComponent<Camera>();
                    var bounds = new ShadowCasterBounds();
                    bounds.Collect(fixture.world, InfinityMeshPasses.Shadow, 1);
                    for (int i = 0; i < lights.Length; ++i)
                    {
                        lights[i] = new GameObject("Slot bound light " + i);
                        lights[i].AddComponent<Light>();
                        var lightData = lights[i].AddComponent<InfinityAdditionalLightData>();
                        Assert.IsFalse(bounds.TryGetBounds(lightData, camera, out _));
                    }
                    Assert.AreEqual(100, bounds.BoundsSlotCount);
                    for (int i = 10; i < lights.Length; ++i)
                    {
                        Object.DestroyImmediate(lights[i]);
                        lights[i] = null;
                    }
                    bounds.Collect(fixture.world, InfinityMeshPasses.Shadow, 3);
                    for (int i = 0; i < 10; ++i)
                    {
                        Assert.IsFalse(bounds.TryGetBounds(lights[i].GetComponent<InfinityAdditionalLightData>(), camera, out _));
                    }
                    Assert.LessOrEqual(bounds.BoundsSlotCount, 10);
                    Assert.AreEqual(0, bounds.LocalSlotCount);
                }
            }
            finally
            {
                for (int i = 0; i < lights.Length; ++i)
                {
                    if (lights[i] != null)
                    {
                        Object.DestroyImmediate(lights[i]);
                    }
                }
                Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void CasterQuery_MatchesEligibleMemberBounds()
        {
            GameObject cameraObject = null, lightObject = null, otherLightObject = null, dynGo = null;
            try
            {
                using (var fixture = new MeshWorldFixture())
                {
                    MeshWorld world = fixture.world;
                    Mesh mesh = fixture.Mesh(1);
                    Material material = fixture.Material(0, 0);
                    ulong meshId = MeshTestUtility.Id(mesh);
                    ulong materialId = MeshTestUtility.Id(material);
                    MeshMaterialState state = MeshTestUtility.StateOf(material);
                    cameraObject = new GameObject("Caster query camera");
                    lightObject = new GameObject("Caster query light");
                    otherLightObject = new GameObject("Caster query other light");
                    dynGo = new GameObject("Caster query dynamic");
                    Camera camera = cameraObject.AddComponent<Camera>();
                    lightObject.AddComponent<Light>().cullingMask = 1;
                    var lightData = lightObject.AddComponent<InfinityAdditionalLightData>();
                    lightData.shadowLayer = ERenderingLayer.LightLayerDefault;
                    lightData.range = 40;
                    otherLightObject.AddComponent<Light>().cullingMask = 4;
                    var otherData = otherLightObject.AddComponent<InfinityAdditionalLightData>();
                    otherData.shadowLayer = ERenderingLayer.LightLayerDefault;
                    dynGo.transform.position = new Vector3(-20f, 2f, 6f);
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        AddCaster(update, meshId, materialId, state, new float3(0, 0, 0), new float3(0.5f), EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow, 1, 1);
                        AddCaster(update, meshId, materialId, state, new float3(4, 1, -2), new float3(0.25f), EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow, 1, 1);
                        AddCaster(update, meshId, materialId, state, new float3(80, 0, 0), new float3(0.5f), EMeshEntityFlags.Visible, 1, 1);
                        AddCaster(update, meshId, materialId, state, new float3(100, 0, 0), new float3(0.5f), EMeshEntityFlags.CastShadow, 1, 1);
                        AddCaster(update, meshId, materialId, state, new float3(3, 0, 3), new float3(0.5f), EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow, 2, 1);
                        AddCaster(update, meshId, materialId, state, new float3(-8, 0, 8), new float3(24, 24, 24), EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow, 1, 1);
                        MeshEntityId dynamicEntity = update.CreateEntity(float4x4.Translate((float3)dynGo.transform.position),
                            new BoundingBox((float3)dynGo.transform.position, new float3(0.5f)),
                            MeshTestUtility.Desc(EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow, layerMask: 1, renderingLayerMask: 1));
                        MeshTestUtility.SetSingleElement(update, dynamicEntity, meshId, 0, materialId, state);
                        update.SetEntityMobility(dynamicEntity, dynGo.transform, new MeshEntityBounds(new BoundingBox(float3.zero, new float3(0.5f)), 0.0f));
                        update.Commit();
                    }
                    dynGo.transform.position = new Vector3(1f, 0f, 5f);
                    world.UpdateDynamicPoses();
                    var casters = new ShadowCasterBounds();
                    casters.Collect(world, InfinityMeshPasses.Shadow, 0);
                    AssertBoundsMatch(world, casters, lightData, camera);
                    AssertBoundsMatch(world, casters, otherData, camera);
                    var record = new LightRecord
                    {
                        flags = LightRecordFlags.SpotCone | LightRecordFlags.EnableShadow,
                        positionRange = new Vector4(0, 0, 0, 40),
                        forward = new Vector4(0, 0, 1, 0.7f),
                        right = new Vector4(1, 0, 0, 0),
                        area = new Vector4(2, 2, 0, 0)
                    };
                    Assert.AreEqual(ReferenceLocal(world, lightData, camera, record, 128, 3f), casters.HasLocalCaster(record, lightData, camera, 128, 3f));
                    Assert.AreEqual(ReferenceLocal(world, otherData, camera, record, 128, 3f), casters.HasLocalCaster(record, otherData, camera, 128, 3f));
                }
            }
            finally
            {
                Object.DestroyImmediate(cameraObject);
                Object.DestroyImmediate(lightObject);
                Object.DestroyImmediate(otherLightObject);
                Object.DestroyImmediate(dynGo);
            }
        }

        [Test]
        public void CasterQuery_ReusesTheStaticHalf_WhenOnlyDynamicEntitiesMove()
        {
            GameObject cameraObject = null, lightObject = null, dynGo = null;
            try
            {
                using (var fixture = new MeshWorldFixture())
                {
                    MeshWorld world = fixture.world;
                    Mesh mesh = fixture.Mesh(1);
                    Material material = fixture.Material(0, 0);
                    ulong meshId = MeshTestUtility.Id(mesh);
                    ulong materialId = MeshTestUtility.Id(material);
                    MeshMaterialState state = MeshTestUtility.StateOf(material);
                    cameraObject = new GameObject("Caster half camera");
                    lightObject = new GameObject("Caster half light");
                    dynGo = new GameObject("Caster half dynamic");
                    Camera camera = cameraObject.AddComponent<Camera>();
                    lightObject.AddComponent<Light>().cullingMask = 1;
                    var lightData = lightObject.AddComponent<InfinityAdditionalLightData>();
                    lightData.shadowLayer = ERenderingLayer.LightLayerDefault;
                    lightData.range = 20;
                    const EMeshEntityFlags casterFlags = EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow;
                    // The local light sits at the origin and faces +Z. Every caster starts behind it.
                    var behind = new float3(0, 0, -6);
                    var inFront = new float3(0, 0, 9);
                    var extents = new float3(0.5f);
                    dynGo.transform.position = new Vector3(-3f, 0f, -12f);
                    MeshEntityId staticEntity;
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        staticEntity = AddCaster(update, meshId, materialId, state, behind, extents, casterFlags, 1, 1);
                        AddCaster(update, meshId, materialId, state, new float3(4, 1, -9), new float3(0.25f), casterFlags, 1, 1);
                        MeshEntityId dynamicEntity = AddCaster(update, meshId, materialId, state, (float3)dynGo.transform.position, extents, casterFlags, 1, 1);
                        update.SetEntityMobility(dynamicEntity, dynGo.transform, new MeshEntityBounds(new BoundingBox(float3.zero, extents), 0.0f));
                        update.Commit();
                    }
                    world.UpdateDynamicPoses();
                    var record = new LightRecord
                    {
                        flags = LightRecordFlags.SpotCone | LightRecordFlags.EnableShadow,
                        positionRange = new Vector4(0, 0, 0, 20),
                        forward = new Vector4(0, 0, 1, 0.7f),
                        right = new Vector4(1, 0, 0, 0),
                        area = new Vector4(2, 2, 0, 0)
                    };
                    var casters = new ShadowCasterBounds();

                    // The light has one face, so each stale half costs one bounds query and one local query.
                    casters.Collect(world, InfinityMeshPasses.Shadow, 0);
                    AssertBoundsMatch(world, casters, lightData, camera);
                    AssertQueryCounts(casters, 1, 1, "The first bounds query walks both halves.");
                    Assert.IsFalse(ReferenceLocal(world, lightData, camera, record, 128, 3f), "Every caster starts behind the local light.");
                    Assert.IsFalse(casters.HasLocalCaster(record, lightData, camera, 128, 3f));
                    AssertQueryCounts(casters, 2, 2, "The first local query without a caster walks both halves.");

                    AssertBoundsMatch(world, casters, lightData, camera);
                    Assert.IsFalse(casters.HasLocalCaster(record, lightData, camera, 128, 3f));
                    AssertQueryCounts(casters, 2, 2, "Unchanged grid revisions reuse both halves.");

                    // Dynamic motion: only the dynamic half is queried again, and the union still equals the reference.
                    dynGo.transform.position = new Vector3(0f, 0f, 5f);
                    world.UpdateDynamicPoses();
                    casters.Collect(world, InfinityMeshPasses.Shadow, 1);
                    AssertBoundsMatch(world, casters, lightData, camera);
                    AssertQueryCounts(casters, 2, 3, "Dynamic motion leaves the static bounds cached.");
                    Assert.IsTrue(ReferenceLocal(world, lightData, camera, record, 128, 3f), "The dynamic caster moved in front of the local light.");
                    Assert.IsTrue(casters.HasLocalCaster(record, lightData, camera, 128, 3f));
                    AssertQueryCounts(casters, 2, 4, "Dynamic motion leaves the static local result cached.");

                    // A static pose write: only the static half is queried again. The static hit answers the local query.
                    world.WriteEntityPose(staticEntity, float4x4.Translate(inFront), new BoundingBox(inFront, extents));
                    casters.Collect(world, InfinityMeshPasses.Shadow, 2);
                    AssertBoundsMatch(world, casters, lightData, camera);
                    AssertQueryCounts(casters, 3, 4, "A static pose write leaves the dynamic bounds cached.");
                    Assert.IsTrue(casters.HasLocalCaster(record, lightData, camera, 128, 3f));
                    AssertQueryCounts(casters, 4, 4, "A static pose write queries the static local half and its hit skips the dynamic half.");

                    // The dynamic caster leaves while the static hit still answers: the local query runs nothing.
                    dynGo.transform.position = new Vector3(-3f, 0f, -12f);
                    world.UpdateDynamicPoses();
                    casters.Collect(world, InfinityMeshPasses.Shadow, 3);
                    Assert.IsTrue(casters.HasLocalCaster(record, lightData, camera, 128, 3f));
                    AssertQueryCounts(casters, 4, 4, "A cached static hit answers the local query without the dynamic half.");
                    AssertBoundsMatch(world, casters, lightData, camera);
                    AssertQueryCounts(casters, 4, 5, "Dynamic motion queries the dynamic bounds again.");

                    // The static hit goes away: the skipped dynamic half is stale and must be queried at the current revision.
                    world.WriteEntityPose(staticEntity, float4x4.Translate(behind), new BoundingBox(behind, extents));
                    casters.Collect(world, InfinityMeshPasses.Shadow, 4);
                    Assert.IsFalse(ReferenceLocal(world, lightData, camera, record, 128, 3f), "Every caster is behind the local light again.");
                    Assert.IsFalse(casters.HasLocalCaster(record, lightData, camera, 128, 3f), "A skipped dynamic half is not reused past its revision.");
                    AssertQueryCounts(casters, 5, 6, "Losing the static hit queries the skipped dynamic half again.");
                    AssertBoundsMatch(world, casters, lightData, camera);
                    AssertQueryCounts(casters, 6, 6, "A static pose write leaves the dynamic bounds cached.");
                }
            }
            finally
            {
                Object.DestroyImmediate(cameraObject);
                Object.DestroyImmediate(lightObject);
                Object.DestroyImmediate(dynGo);
            }
        }

        private static void AssertQueryCounts(ShadowCasterBounds casters, int expectedStatic, int expectedDynamic, string message)
        {
            Assert.AreEqual(expectedStatic, casters.staticQueryCount, message + " (static half queries)");
            Assert.AreEqual(expectedDynamic, casters.dynamicQueryCount, message + " (dynamic half queries)");
        }

        private static MeshEntityId AddCaster(in MeshWorldUpdate update, ulong meshId, ulong materialId, in MeshMaterialState state, float3 center, float3 extents,
            EMeshEntityFlags flags, int layerMask, uint renderingLayerMask)
        {
            MeshEntityId entity = update.CreateEntity(float4x4.Translate(center), new BoundingBox(center, extents),
                MeshTestUtility.Desc(flags, layerMask, renderingLayerMask));
            MeshTestUtility.SetSingleElement(update, entity, meshId, 0, materialId, state);
            return entity;
        }

        private static void AssertBoundsMatch(MeshWorld world, ShadowCasterBounds casters, InfinityAdditionalLightData lightData, Camera camera)
        {
            bool actualFound = casters.TryGetBounds(lightData, camera, out Bounds actual);
            bool expectedFound = ReferenceBounds(world, lightData, camera, out Bounds expected);
            Assert.AreEqual(expectedFound, actualFound, lightData.name);
            if (expectedFound)
            {
                Assert.AreEqual(expected.center, actual.center, lightData.name);
                Assert.AreEqual(expected.size, actual.size, lightData.name);
            }
        }

        // The native Light keeps the culling mask; the component holds the caster layers.
        private static bool ReferenceBounds(MeshWorld world, InfinityAdditionalLightData lightData, Camera camera, out Bounds bounds)
        {
            ulong sceneMask = CameraSceneCulling.Mask(camera);
            uint renderingMask = RenderingLayerUtility.Validate((uint)lightData.shadowLayer);
            var context = MeshCullingContext.Create(System.ReadOnlySpan<Plane>.Empty, lightData.attachedLight.cullingMask, sceneMask, renderingMask, true,
                new MeshLODProjection { origin = float3.zero, scale = 1f, bias = 1f });
            return UnionMembers(world, context, out bounds);
        }

        private static bool ReferenceLocal(MeshWorld world, InfinityAdditionalLightData lightData, Camera camera, in LightRecord record, int tileResolution, float guardTexels)
        {
            ulong sceneMask = CameraSceneCulling.Mask(camera);
            uint renderingMask = RenderingLayerUtility.Validate((uint)lightData.shadowLayer);
            var planes = new Plane[6];
            var lod = new MeshLODProjection { origin = float3.zero, scale = 1f, bias = 1f };
            int faces = LightRecordPack.LocalShadowSliceCount(record);
            for (int face = 0; face < faces; ++face)
            {
                ShadowAllocator.LocalShadowViewProjection frustum = ShadowAllocator.LocalShadowFrustum(record, lightData.shadowNearPlane, lightData.spotAngle,
                    face, tileResolution, guardTexels);
                if (!frustum.valid)
                {
                    continue;
                }
                GeometryUtility.CalculateFrustumPlanes(frustum.projection * frustum.view, planes);
                var context = MeshCullingContext.Create(planes, lightData.attachedLight.cullingMask, sceneMask, renderingMask, true, lod);
                if (UnionMembers(world, context, out _))
                {
                    return true;
                }
            }
            return false;
        }

        // Reference, not a second culling authority: the same membership and bounds math as the grid query.
        private static bool UnionMembers(MeshWorld world, in MeshCullingContext context, out Bounds bounds)
        {
            MeshPassCache cache = world.GetPassCache(InfinityMeshPasses.Shadow);
            bool found = false;
            float3 bmin = default;
            float3 bmax = default;
            for (int e = 0; e < world.entityHighWater; ++e)
            {
                if ((world.entityGenerations[e] & 1u) == 0u)
                {
                    continue;
                }
                MeshEntity entity = world.entities[e];
                if (!cache.IsMember(entity) || !MeshCulling.Eligible(entity.desc, context))
                {
                    continue;
                }
                BoundingBox bound = world.entityBounds[e];
                if (MeshCulling.OutsidePlanes(context, bound))
                {
                    continue;
                }
                float3 cmin = bound.center - bound.extents;
                float3 cmax = bound.center + bound.extents;
                if (found)
                {
                    bmin = math.min(bmin, cmin);
                    bmax = math.max(bmax, cmax);
                }
                else
                {
                    bmin = cmin;
                    bmax = cmax;
                    found = true;
                }
            }
            if (!found)
            {
                bounds = default;
                return false;
            }
            bounds = new Bounds((Vector3)((bmin + bmax) * 0.5f), (Vector3)(bmax - bmin));
            return true;
        }
    }
}
