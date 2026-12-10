using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.MeshPipeline.Tests;
using Object = UnityEngine.Object;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // The ray tracing instance table: every instance's instance ID is its table slot, the record carries its caster filters,
    // the caster set is the static geometry that affects indirect lighting, and a removed slot returns only after the reuse
    // fence of the frame that removed it.
    public class RayTracingInstanceTableTests
    {
        static Mesh Triangle() => new Mesh { vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };

        [Test]
        public void SlotsAreInstanceIDs_AndReturnOnlyAfterTheReuseFence()
        {
            Mesh mesh = Triangle();
            var a = new GameObject("TableA");
            var b = new GameObject("TableB");
            var env = new InfinityRayTracingEnvironment();
            try
            {
                using (var fixture = new MeshWorldFixture())
                {
                    a.AddComponent<MeshFilter>().sharedMesh = mesh;
                    a.AddComponent<MeshRenderer>();
                    b.AddComponent<MeshFilter>().sharedMesh = mesh;
                    b.AddComponent<MeshRenderer>();
                    env.CollectGeometry(fixture.world);
                    int[] slots = env.Geometry.Where(x => x.mesh == mesh).Select(x => x.slot).OrderBy(x => x).ToArray();
                    // Other renderers of the loaded scenes hold slots too: count from the table as it is.
                    Assert.AreEqual(2, slots.Length);
                    Assert.AreNotEqual(slots[0], slots[1], "Each instance has its own slot.");
                    int tableLength = env.InstanceRecords.Length;
                    Assert.Less(slots[1], tableLength);

                    int removedSlot = env.Geometry.Single(x => x.mesh == mesh && x.owner == UnityEntityId.ToUInt64(a.GetComponent<MeshRenderer>())).slot;
                    a.SetActive(false);
                    env.CollectGeometry(fixture.world);
                    a.SetActive(true);
                    env.CollectGeometry(fixture.world);
                    int readded = env.Geometry.Single(x => x.mesh == mesh && x.owner == UnityEntityId.ToUInt64(a.GetComponent<MeshRenderer>())).slot;
                    Assert.AreNotEqual(removedSlot, readded, "A slot an in-flight frame may still trace is not reused before the fence.");
                    Assert.AreEqual(tableLength + 1, env.InstanceRecords.Length);

                    env.FlushRetired(default);
                    b.SetActive(false);
                    env.CollectGeometry(fixture.world);
                    b.SetActive(true);
                    env.CollectGeometry(fixture.world);
                    int reused = env.Geometry.Single(x => x.mesh == mesh && x.owner == UnityEntityId.ToUInt64(b.GetComponent<MeshRenderer>())).slot;
                    Assert.AreEqual(removedSlot, reused, "After the fence the retired slot is reused.");
                    Assert.AreEqual(tableLength + 1, env.InstanceRecords.Length, "Reuse does not grow the table.");
                }
            }
            finally
            {
                env.Dispose();
                Object.DestroyImmediate(a);
                Object.DestroyImmediate(b);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void CasterSet_IsStaticGeometryThatAffectsIndirectLighting()
        {
            Mesh mesh = Triangle();
            var nativeCaster = new GameObject("StaticCaster") { layer = 4 };
            var nativeDynamic = new GameObject("DynamicRenderer");
            var env = new InfinityRayTracingEnvironment();
            try
            {
                using (var fixture = new MeshWorldFixture())
                {
                    nativeCaster.AddComponent<MeshFilter>().sharedMesh = mesh;
                    MeshRenderer casterRenderer = nativeCaster.AddComponent<MeshRenderer>();
                    casterRenderer.staticShadowCaster = true;
                    casterRenderer.shadowCastingMode = ShadowCastingMode.On;
                    casterRenderer.renderingLayerMask = 0x4;
                    nativeDynamic.AddComponent<MeshFilter>().sharedMesh = mesh;
                    nativeDynamic.AddComponent<MeshRenderer>().staticShadowCaster = false;

                    MeshWorld world = fixture.world;
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        MeshEntityId caster = MeshTestUtility.CreateEntity(update, new float3(0, 0, 0), EMeshEntityFlags.Visible | EMeshEntityFlags.AffectIndirect, 1 << 3, 0x2);
                        MeshTestUtility.SetSingleElement(update, caster, UnityEntityId.ToUInt64(mesh), 0, 0, default);
                        MeshEntityId receiver = MeshTestUtility.CreateEntity(update, new float3(1, 0, 0), EMeshEntityFlags.Visible);
                        MeshTestUtility.SetSingleElement(update, receiver, UnityEntityId.ToUInt64(mesh), 0, 0, default);
                        update.Commit();
                    }
                    env.CollectGeometry(world);

                    var casterNative = env.Geometry.Single(x => x.native && x.owner == UnityEntityId.ToUInt64(casterRenderer));
                    Assert.IsTrue(casterNative.caster, "A static shadow caster that casts shadows is a caster.");
                    RayTracingInstanceRecord casterRecord = env.InstanceRecords[casterNative.slot];
                    Assert.AreEqual(4u, casterRecord.layer);
                    Assert.AreEqual(0x4u, casterRecord.renderingLayerMask);
                    Assert.AreEqual(RayTracingInstanceRecord.NoSurfelOwner, casterRecord.surfelOwner);
                    Assert.IsFalse(env.Geometry.Single(x => x.native && x.owner == UnityEntityId.ToUInt64(nativeDynamic.GetComponent<MeshRenderer>())).caster);

                    var custom = env.Geometry.Where(x => !x.native).OrderBy(x => x.matrix.m03).ToArray();
                    Assert.IsTrue(custom[0].caster, "A custom entity flagged AffectIndirect is a caster.");
                    Assert.AreEqual(3u, env.InstanceRecords[custom[0].slot].layer, "The record's layer is the entity layer mask's bit.");
                    Assert.AreEqual(0x2u, env.InstanceRecords[custom[0].slot].renderingLayerMask);
                    Assert.IsFalse(custom[1].caster);

                    Assert.AreEqual(RayTracingInstanceRecord.AllInstancesMask | RayTracingInstanceRecord.CasterMask, RayTracingInstanceRecord.InstanceMask(true));
                    Assert.AreEqual(RayTracingInstanceRecord.AllInstancesMask, RayTracingInstanceRecord.InstanceMask(false));

                    // A caster that stops casting shadows leaves the set and keeps its slot. The table counts as uploaded first,
                    // so the dirty flag below comes from this change.
                    env.instanceUploadObserver.OnQueued();
                    Assert.IsFalse(env.InstanceRecordsDirty);
                    casterRenderer.shadowCastingMode = ShadowCastingMode.Off;
                    env.CollectGeometry(world);
                    var updated = env.Geometry.Single(x => x.native && x.owner == UnityEntityId.ToUInt64(casterRenderer));
                    Assert.IsFalse(updated.caster);
                    Assert.AreEqual(casterNative.slot, updated.slot);
                    Assert.IsTrue(env.InstanceRecordsDirty, "A changed record dirties the table for upload.");
                }
            }
            finally
            {
                env.Dispose();
                Object.DestroyImmediate(nativeCaster);
                Object.DestroyImmediate(nativeDynamic);
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
