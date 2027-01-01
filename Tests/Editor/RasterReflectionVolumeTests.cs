using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using InfinityTech.Component;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.Reflection;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // Raster reflection volumes: the record they share with reflection probes (ReflectionRecordPack) and the slot and
    // property-block record ProbeModule gives each volume. No cube is filtered and nothing is drawn.
    public class RasterReflectionVolumeTests
    {
        private static Cubemap CreateCube() => new Cubemap(16, TextureFormat.RGBAHalf, false) { hideFlags = HideFlags.HideAndDontSave };

        [Test]
        public void RecordPack_PlacesInfluenceProjectionAndCaptureInBoxSpace()
        {
            var influence = new ReflectionInfluence
            {
                center = new Vector3(10, 0, 0),
                rotation = Quaternion.Euler(0, 90, 0),
                extents = new Vector3(1, 2, 3),
                blendDistance = 0.5f,
            };
            var projection = new ReflectionProjection
            {
                proxy = EReflectionProjectionProxy.Auto,
                autoProjects = true,
                captureWS = new Vector3(10, 1, 0),
            };
            ReflectionProbeRecord record = ReflectionRecordPack.Build(influence, projection, 2.0f, 12, 6, 0.25f);

            Assert.AreEqual(new Vector4(1.5f, 2.5f, 3.5f, 0.5f), record.extents, "the influence extents include the fade band");
            Assert.AreEqual(1.0f, record.capture.w, "Auto projects onto the box");
            Assert.AreEqual(new Vector4(1, 2, 3, 0.25f), record.projection);
            Assert.AreEqual(new Vector4(2.0f, 12.0f, 5.0f, 0.0f), record.parameters);
            // The capture point one meter above the center stays one meter up in box space; the center maps to the origin.
            Assert.That(record.capture.y, Is.EqualTo(1.0f).Within(1e-5f));
            Assert.That(record.worldToBox0.x * 10 + record.worldToBox0.w, Is.EqualTo(0.0f).Within(1e-4f));
            Assert.That(record.worldToBox2.x * 10 + record.worldToBox2.w, Is.EqualTo(0.0f).Within(1e-4f));

            projection.autoProjects = false;
            Assert.AreEqual(0.0f, ReflectionRecordPack.Build(influence, projection, 1, 0, 6, 0).capture.w, "a probe without Box Projection samples the ray");
            projection.proxy = EReflectionProjectionProxy.Sphere;
            ReflectionProbeRecord sphere = ReflectionRecordPack.Build(influence, projection, 1, 0, 6, 0);
            Assert.AreEqual(2.0f, sphere.capture.w);
            Assert.AreEqual(3.0f, sphere.projection.x, "a sphere proxy without a radius takes the largest extent");
        }

        [Test]
        public void RoomInfluence_OnGpu_SeparatesAdjacentRoomsAndFadesOpenEnds()
        {
            ReflectionProbeRecord Room(Vector3 center)
            {
                var room = new Bounds(center, new Vector3(4, 4, 12));
                ReflectionInfluence influence = ReflectionInfluence.CreateRoomBox(room, 8);
                var projection = new ReflectionProjection
                {
                    proxy = EReflectionProjectionProxy.Box,
                    boxExtents = room.extents,
                    captureWS = center - 2 * Vector3.forward,
                };
                return ReflectionRecordPack.Build(influence, projection, 1, 0, 6, 0);
            }

            ReflectionProbeRecord left = Room(2 * Vector3.forward);
            ReflectionProbeRecord right = Room(2 * Vector3.forward + 4 * Vector3.right);
            Assert.AreEqual(new Vector4(2, 2, 6, 0), left.projection);
            Assert.AreEqual(new Vector4(2.5f, 2.5f, 6.5f, 0.5f), left.extents);

            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.infinity.render-pipeline/Tests/Editor/Shaders/Compute_ReflectionInfluenceContract.compute");
            int kernel = shader.FindKernel("EvaluateContract");
            using var records = new ComputeBuffer(2, System.Runtime.InteropServices.Marshal.SizeOf<ReflectionProbeRecord>());
            using var weights = new ComputeBuffer(8, sizeof(float) * 4);
            records.SetData(new[] { left, right });
            shader.SetBuffer(kernel, "SRV_Records", records);
            shader.SetBuffer(kernel, "UAV_Weights", weights);
            shader.Dispatch(kernel, 1, 1, 1);
            var results = new Vector4[8];
            weights.GetData(results);
            Assert.AreEqual(new Vector4(1, 0, 0, 1), results[0], "shared wall receives only from the facing room");
            Assert.AreEqual(new Vector4(0, 0, 0, 1), results[1], "outside, tangent and floor contact");
            Assert.That(Vector4.Distance(new Vector4(0, 0.5f, 0.5f, 1), results[2]), Is.LessThan(0.0002f), "open end, inner fades and reconstruction tolerance");
            Assert.AreEqual(Vector4.zero, results[3], "back faces stay dark throughout the reconstruction tolerance");
            Assert.AreEqual(Vector4.zero, results[4], "absent field permits sky");
            Assert.AreEqual(new Vector4(0, 0, 0, 1), results[5], "a hidden cell cannot expose sky");
            Assert.AreEqual(new Vector4(1.75f, 1, 0, 1), results[6], "directional radiance with nonnegative channels");
            Assert.AreEqual(new Vector4(1, 0, 2, 0.5f), results[7], "Equal energy, black, bounded gain and dim receiver");
        }

        [Test]
        public void Module_AcquiresForEveryCamera_SoAFailedCameraKeepsTheCubeFiltering()
        {
            var pool = new ResourcePool();
            var module = new ProbeModule(pool);
            Cubemap cube = CreateCube();
            var go = new GameObject("RasterReflectionVolume");
            try
            {
                go.AddComponent<InfinityRasterReflectionVolume>().cubemap = cube;
                module.atlas.Configure(32, 2);
                module.Prepare();
                module.Commit();

                module.atlas.BeginFrame();
                module.UpdateVolumes(1);
                Assert.IsTrue(module.atlas.TakeUploads(out _, out int recorded));
                Assert.AreEqual(1, recorded, "the first camera records the filter");
                // The camera fails before its filter pass is queued: the reservation returns, and the next camera of the same
                // frame queues the filter again.
                module.atlas.GraphFailed(false);
                module.UpdateVolumes(1);
                Assert.IsTrue(module.atlas.TakeUploads(out _, out int again));
                Assert.AreEqual(1, again);
                Assert.AreEqual(1, module.RasterReflectionCount);
                module.atlas.CommitFrame();
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(cube);
                module.Dispose();
                pool.Dispose();
            }
        }

        [Test]
        public void Module_PinsASlot_AndWritesTheVolumeRecord_UntilTheVolumeLeaves()
        {
            var pool = new ResourcePool();
            var module = new ProbeModule(pool);
            Cubemap cube = CreateCube();
            var go = new GameObject("RasterReflectionVolume");
            go.transform.position = new Vector3(0, 1, 0);
            go.transform.localScale = new Vector3(4, 2, 6);
            var volume = go.AddComponent<InfinityRasterReflectionVolume>();
            var block = new MaterialPropertyBlock();
            try
            {
                volume.cubemap = cube;
                volume.intensity = 1.5f;
                volume.blendDistance = 0.5f;
                module.atlas.Configure(32, 2);
                module.Prepare();
                module.Commit();

                module.atlas.BeginFrame();
                module.UpdateVolumes(1);
                Assert.AreEqual(1, module.RasterReflectionCount);
                go.GetComponent<MeshRenderer>().GetPropertyBlock(block);
                Vector4 parameters = block.GetVector(ReflectionVolumeShaderIDs.Parameters);
                Assert.AreEqual(1.5f, parameters.x);
                Assert.GreaterOrEqual(parameters.y, 0.0f, "the volume has a slot");
                Assert.AreEqual(0.0f, parameters.y % 6.0f);
                // Half extents 2, 1, 3 m with the 0.5 m band inside them.
                Assert.AreEqual(new Vector4(2, 1, 3, 0.5f), block.GetVector(ReflectionVolumeShaderIDs.Extents));
                Assert.AreEqual(new Vector4(2, 1, 3, 0), block.GetVector(ReflectionVolumeShaderIDs.Projection), "Auto projects onto the whole drawn box");
                Assert.AreEqual(1.0f, block.GetVector(ReflectionVolumeShaderIDs.Capture).w, "a box proxy");
                module.atlas.CommitFrame();

                // A sphere proxy without a radius takes the sphere inside the box.
                volume.projectionProxy = EReflectionProjectionProxy.Sphere;
                volume.projectionSphereRadius = 0.0f;
                module.atlas.BeginFrame();
                module.UpdateVolumes(2);
                go.GetComponent<MeshRenderer>().GetPropertyBlock(block);
                Assert.AreEqual(1.0f, block.GetVector(ReflectionVolumeShaderIDs.Projection).x);
                Assert.AreEqual(2.0f, block.GetVector(ReflectionVolumeShaderIDs.Capture).w, "a sphere proxy");
                module.atlas.CommitFrame();
                volume.projectionProxy = EReflectionProjectionProxy.Auto;

                // A later frame keeps the slot; the record is unchanged.
                module.atlas.BeginFrame();
                module.UpdateVolumes(3);
                go.GetComponent<MeshRenderer>().GetPropertyBlock(block);
                Assert.AreEqual(parameters, block.GetVector(ReflectionVolumeShaderIDs.Parameters));
                module.atlas.CommitFrame();

                // Without a cube the volume reflects nothing.
                volume.cubemap = null;
                module.atlas.BeginFrame();
                module.UpdateVolumes(4);
                Assert.AreEqual(0, module.RasterReflectionCount);
                go.GetComponent<MeshRenderer>().GetPropertyBlock(block);
                Assert.Less(block.GetVector(ReflectionVolumeShaderIDs.Parameters).y, 0.0f);
                module.atlas.CommitFrame();

                // A disabled volume leaves the table; its renderer keeps a record without a slice.
                volume.cubemap = cube;
                module.atlas.BeginFrame();
                module.UpdateVolumes(5);
                module.atlas.CommitFrame();
                volume.enabled = false;
                module.Prepare();
                module.Commit();
                go.GetComponent<MeshRenderer>().GetPropertyBlock(block);
                Assert.Less(block.GetVector(ReflectionVolumeShaderIDs.Parameters).y, 0.0f);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(cube);
                module.Dispose();
                pool.Dispose();
            }
        }
    }
}
