using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using InfinityTech.Core;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering.MaterialPipeline;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.MeshPipeline.Tests;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.SceneModules;
using Object = UnityEngine.Object;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // The ray tracing geometry table and the instance record fields it feeds: one entry per (mesh, submesh) shared by its
    // instances, one position range per mesh shared by its submeshes, ranges that return only after the reuse fence, copies
    // that stay pending until a frame that queued them is accepted, and records that carry the section's geometry ranges, its
    // material's constants (the bake's rule) and whether the bake cooks the instance.
    public class RayTracingGeometryTableTests
    {
        private static Mesh TwoSubmeshQuad()
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up, new Vector3(1, 1, 0) }, subMeshCount = 2 };
            mesh.SetTriangles(new[] { 0, 2, 1 }, 0);
            mesh.SetTriangles(new[] { 1, 2, 3 }, 1);
            return mesh;
        }

        [Test]
        public void SectionsShareEntries_AndRangesReturnOnlyAfterTheReuseFence()
        {
            Mesh mesh = TwoSubmeshQuad();
            var table = new RayTracingGeometryTable(null);
            try
            {
                int first = table.Acquire(mesh, 0);
                Assert.AreEqual(first, table.Acquire(mesh, 0), "Instances of one section share its entry.");
                int second = table.Acquire(mesh, 1);
                Assert.AreNotEqual(first, second);
                table.GetBases(first, out uint firstVertices, out uint firstIndices);
                table.GetBases(second, out uint secondVertices, out uint secondIndices);
                Assert.AreEqual(firstVertices, secondVertices, "The sections of one mesh share its positions.");
                Assert.AreNotEqual(firstIndices, secondIndices);
                Assert.AreEqual(3, table.pendingCount, "The mesh's positions and both triangle lists are queued for copy.");

                table.Release(first);
                table.Release(first);
                int again = table.Acquire(mesh, 0);
                table.GetBases(again, out _, out uint againIndices);
                Assert.AreNotEqual(firstIndices, againIndices, "A range an in-flight frame may still read is not reused before the fence.");

                table.Release(again);
                table.FlushRetired(default);
                int reused = table.Acquire(mesh, 0);
                table.GetBases(reused, out _, out uint reusedIndices);
                Assert.IsTrue(reusedIndices == firstIndices || reusedIndices == againIndices, "After the fence a retired range is reused.");

                table.GetBases(-1, out uint noVertices, out uint noIndices);
                Assert.AreEqual(RayTracingInstanceRecord.NoGeometry, noVertices);
                Assert.AreEqual(RayTracingInstanceRecord.NoGeometry, noIndices);
            }
            finally
            {
                table.Dispose();
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void UnsupportedTopology_HasNoGeometry()
        {
            var mesh = new Mesh { vertices = new[] { Vector3.zero, Vector3.right } };
            mesh.SetIndices(new[] { 0, 1 }, MeshTopology.Lines, 0);
            var table = new RayTracingGeometryTable(null);
            try
            {
                LogAssert.Expect(LogType.Error, new Regex("no geometry of submesh 0 .*topology is not triangles"));
                Assert.AreEqual(-1, table.Acquire(mesh, 0));
                Assert.AreEqual(-1, table.Acquire(mesh, 0), "The second instance is not reported again.");
                Assert.AreEqual(0, table.pendingCount);
            }
            finally
            {
                table.Dispose();
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void CopiesStayPending_UntilAQueuedFrameIsAccepted()
        {
            Mesh mesh = TwoSubmeshQuad();
            var table = new RayTracingGeometryTable(null);
            try
            {
                table.Acquire(mesh, 0);
                Assert.AreEqual(GraphicsBuffer.Target.Raw, mesh.vertexBufferTarget & GraphicsBuffer.Target.Raw, "The copy reads the mesh's buffers raw.");
                Assert.AreEqual(GraphicsBuffer.Target.Raw, mesh.indexBufferTarget & GraphicsBuffer.Target.Raw);

                Assert.AreEqual(2, table.RecordCopies().Count);
                table.CompleteFrame(true);
                Assert.AreEqual(2, table.pendingCount, "A copy pass that was not queued did nothing.");

                table.RecordCopies();
                ((IRGPassQueueObserver)table).OnQueued();
                table.CompleteFrame(false);
                Assert.AreEqual(2, table.pendingCount, "A frame that is not accepted completes nothing.");

                Assert.AreEqual(2, table.RecordCopies().Count);
                ((IRGPassQueueObserver)table).OnQueued();
                table.CompleteFrame(true);
                Assert.AreEqual(0, table.pendingCount);
                Assert.AreEqual(0, table.RecordCopies().Count);

                table.Acquire(mesh, 1);
                Assert.AreEqual(1, table.RecordCopies().Count, "A new section of a copied mesh copies only its triangle list.");
                table.CompleteFrame(false);
            }
            finally
            {
                table.Dispose();
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void MaterialConstants_FollowTheBakeRule()
        {
            RayTracingMaterialConstants none = RayTracingMaterialConstants.Resolve(null);
            Assert.AreEqual(0xFF808080u, none.albedo, "No material reflects mid gray.");
            Assert.AreEqual(0u, none.emissionRG);
            Assert.AreEqual(0u, none.emissionB);

            RayTracingMaterialConstants packed = RayTracingMaterialConstants.Pack(new Color(1.0f, 0.75f, 0.0f), new Color(2.0f, 0.5f, 1.0f), false);
            Assert.AreEqual(0xFF00BFFFu, packed.albedo, "Red in bits 0-7, alpha 255.");
            Assert.AreEqual(0x38004000u, packed.emissionRG, "Half red low, half green high.");
            Assert.AreEqual(0x3C00u, packed.emissionB);

            Shader surface = Shader.Find("InfinityPipeline/Surface");
            Assert.NotNull(surface);
            var material = new Material(surface);
            try
            {
                material.SetColor("_BaseColor", Color.white);
                material.SetFloat("_Metallic", 0.25f);
                material.SetColor("_EmissionColor", new Color(2.0f, 0.5f, 0.0f));
                RayTracingMaterialConstants constants = RayTracingMaterialConstants.Resolve(material);
                Assert.AreEqual(0xFFBFBFBFu, constants.albedo, "Base color times one minus metallic.");
                Assert.AreEqual(0x38004000u, constants.emissionRG, "The HDR emission color as stored.");
                Assert.AreEqual(0u, constants.emissionB);
                Assert.IsFalse(constants.twoSided, "Surface culls back faces by default.");
                material.SetFloat("_CullMode", (float)CullMode.Off);
                Assert.IsTrue(RayTracingMaterialConstants.Resolve(material).twoSided);
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void NativeRecords_CarryGeometryMaterialsTransformsAndTheCookedFlag()
        {
            Mesh mesh = TwoSubmeshQuad();
            Shader surface = Shader.Find("InfinityPipeline/Surface");
            Assert.NotNull(surface);
            var red = new Material(surface);
            red.SetColor("_BaseColor", Color.red);
            var blue = new Material(surface);
            blue.SetColor("_BaseColor", Color.blue);
            var go = new GameObject("GeometryRecords");
            var env = new InfinityRayTracingEnvironment();
            var natives = new NativeRendererTable();
            try
            {
                using (var fixture = new MeshWorldFixture())
                {
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    MeshRenderer renderer = go.AddComponent<MeshRenderer>();
                    renderer.sharedMaterials = new[] { red, blue };
                    renderer.staticShadowCaster = true;
                    renderer.shadowCastingMode = ShadowCastingMode.On;
                    natives.Sync();
                    env.CollectGeometry(fixture.world, natives);
                    ulong owner = UnityEntityId.ToUInt64(renderer);
                    var sections = env.Geometry.Where(x => x.native && x.owner == owner).OrderBy(x => x.section).ToArray();
                    Assert.AreEqual(2, sections.Length);
                    RayTracingInstanceRecord first = env.InstanceRecords[sections[0].slot];
                    RayTracingInstanceRecord second = env.InstanceRecords[sections[1].slot];
                    Assert.AreEqual(RayTracingInstanceRecord.CookedGeometryFlag, first.flags & RayTracingInstanceRecord.CookedGeometryFlag, "A static shadow caster that casts shadows is cooked.");
                    Assert.AreNotEqual(RayTracingInstanceRecord.NoGeometry, first.geometryVertexBase);
                    Assert.AreEqual(first.geometryVertexBase, second.geometryVertexBase);
                    Assert.AreNotEqual(first.geometryIndexBase, second.geometryIndexBase);
                    Assert.AreEqual(RayTracingMaterialConstants.Resolve(red).albedo, first.albedo, "Each submesh reads its own material.");
                    Assert.AreEqual(RayTracingMaterialConstants.Resolve(blue).albedo, second.albedo);

                    // A material swap builds the records again in place; a move uploads the transform by slot.
                    env.instanceUploadObserver.OnQueued();
                    renderer.sharedMaterials = new[] { blue };
                    go.transform.position = new Vector3(3, 0, 0);
                    natives.Sync();
                    env.CollectGeometry(fixture.world, natives);
                    var moved = env.Geometry.Where(x => x.native && x.owner == owner).OrderBy(x => x.section).ToArray();
                    Assert.AreEqual(sections[0].slot, moved[0].slot);
                    Assert.AreEqual(RayTracingMaterialConstants.Resolve(blue).albedo, env.InstanceRecords[moved[0].slot].albedo, "Past the material list the last material draws.");
                    Assert.IsTrue(env.InstanceRecordsDirty);
                    Assert.AreEqual(3.0f, env.InstanceTransforms[moved[0].slot].row0.w);
                    Assert.Greater(env.DirtyTransformCount, 0);
                    Assert.AreEqual(1, env.MaterialEdits.Count, "Only the first submesh changed its material: global illumination traces again around it.");
                    Assert.IsTrue(env.MaterialEdits[0].cookedGeometry);
                    Assert.IsFalse(env.MaterialEdits[0].changesSources, "Another color is the material capture's: the gather sources still name the same surfels.");
                    Assert.AreEqual(((BoundingBox)renderer.bounds).center.x, env.MaterialEdits[0].box.center.x, 1e-4f, "The edit is where the renderer is now.");
                    natives.Sync();
                    env.CollectGeometry(fixture.world, natives);
                    Assert.AreEqual(0, env.MaterialEdits.Count, "A sync that changes no material has no edits.");

                    // A lamp turned on: sources name emissive surfaces apart, so every page traces again around it.
                    blue.SetColor("_EmissionColor", new Color(2, 2, 2));
                    MaterialChanges.Notify(blue);
                    env.CollectGeometry(fixture.world, natives);
                    Assert.AreEqual(2, env.MaterialEdits.Count);
                    Assert.IsTrue(env.MaterialEdits.All(edit => edit.cookedGeometry && edit.changesSources));

                    renderer.staticShadowCaster = false;
                    natives.Sync();
                    env.CollectGeometry(fixture.world, natives);
                    Assert.AreEqual(0u, env.InstanceRecords[moved[0].slot].flags & RayTracingInstanceRecord.CookedGeometryFlag, "A dynamic renderer is not cooked.");
                }
            }
            finally
            {
                env.Dispose();
                natives.Dispose();
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(red);
                Object.DestroyImmediate(blue);
            }
        }

        [Test]
        public void EntityRecords_ReadTheWorldMaterial_AndOnlyStaticIndirectEntitiesAreCooked()
        {
            Mesh mesh = TwoSubmeshQuad();
            Shader surface = Shader.Find("InfinityPipeline/Surface");
            Assert.NotNull(surface);
            var material = new Material(surface);
            material.SetColor("_BaseColor", Color.green);
            var env = new InfinityRayTracingEnvironment();
            var natives = new NativeRendererTable();
            try
            {
                using (var fixture = new MeshWorldFixture())
                {
                    MeshWorld world = fixture.world;
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        MeshEntityId cooked = MeshTestUtility.CreateEntity(update, new float3(0, 0, 0), EMeshEntityFlags.Visible | EMeshEntityFlags.AffectIndirect);
                        MeshTestUtility.SetSingleElement(update, cooked, UnityEntityId.ToUInt64(mesh), 1, UnityEntityId.ToUInt64(material), default);
                        MeshEntityId plain = MeshTestUtility.CreateEntity(update, new float3(1, 0, 0), EMeshEntityFlags.Visible);
                        MeshTestUtility.SetSingleElement(update, plain, UnityEntityId.ToUInt64(mesh), 1, 0, default);
                        update.Commit();
                    }
                    natives.Sync();
                    env.CollectGeometry(world, natives);
                    var custom = env.Geometry.Where(x => !x.native && x.mesh == mesh).OrderBy(x => x.matrix.m03).ToArray();
                    Assert.AreEqual(2, custom.Length);
                    RayTracingInstanceRecord cookedRecord = env.InstanceRecords[custom[0].slot];
                    RayTracingInstanceRecord plainRecord = env.InstanceRecords[custom[1].slot];
                    Assert.AreEqual(RayTracingInstanceRecord.CookedGeometryFlag, cookedRecord.flags);
                    Assert.AreEqual(0u, plainRecord.flags);
                    Assert.AreEqual(RayTracingMaterialConstants.Resolve(material).albedo, cookedRecord.albedo);
                    Assert.AreEqual(0xFF808080u, plainRecord.albedo, "An element without a material reflects mid gray.");
                    Assert.AreEqual(cookedRecord.geometryIndexBase, plainRecord.geometryIndexBase, "One section's instances share its triangles.");
                    Assert.IsFalse(RayTracingInstanceRecord.IsCookedGeometry(EMeshEntityFlags.AffectIndirect, true), "A dynamic entity is not cooked.");
                }
            }
            finally
            {
                env.Dispose();
                natives.Dispose();
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(material);
            }
        }
    }
}
