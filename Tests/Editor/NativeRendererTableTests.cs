using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.SceneModules;
using Object = UnityEngine.Object;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // The native renderer table: one entry per MeshRenderer of the loaded scenes, whose versions advance only for the kind of
    // change that happened and whose slot is freed and reused with another generation.
    public class NativeRendererTableTests
    {
        private static Mesh Triangle(string name) => new Mesh { name = name, vertices = new[] { Vector3.zero, Vector3.right, Vector3.up }, triangles = new[] { 0, 1, 2 } };

        private static GameObject CreateNative(string name, Mesh mesh, out MeshRenderer renderer)
        {
            var go = new GameObject(name);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = go.AddComponent<MeshRenderer>();
            return go;
        }

        private static int SlotOf(NativeRendererTable table, MeshRenderer renderer)
        {
            for (int slot = 0; slot < table.slotCount; ++slot)
            {
                NativeRenderer entry = table[slot];
                if (entry.live && entry.renderer == renderer)
                {
                    return slot;
                }
            }
            Assert.Fail("The renderer has no live slot in the table.");
            return -1;
        }

        [Test]
        public void NewRenderer_AppearsLiveWithAGeneration()
        {
            Mesh mesh = Triangle("TableNewMesh");
            GameObject go = CreateNative("TableNew", mesh, out MeshRenderer renderer);
            var table = new NativeRendererTable();
            try
            {
                table.Sync();
                NativeRenderer entry = table[SlotOf(table, renderer)];
                Assert.IsTrue(entry.live);
                Assert.IsTrue(entry.active);
                Assert.Greater(entry.generation, 0u);
                Assert.AreSame(mesh, entry.mesh);
                Assert.Greater(table.revision, 0);
            }
            finally
            {
                table.Dispose();
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void MovingARenderer_AdvancesOnlyThePoseVersion()
        {
            Mesh mesh = Triangle("TableMoveMesh");
            GameObject go = CreateNative("TableMove", mesh, out MeshRenderer renderer);
            var table = new NativeRendererTable();
            try
            {
                table.Sync();
                int slot = SlotOf(table, renderer);
                NativeRenderer before = table[slot];

                go.transform.position = new Vector3(3, 2, 1);
                table.Sync();
                NativeRenderer after = table[slot];
                Assert.Greater(after.poseVersion, before.poseVersion);
                Assert.AreEqual(before.contentVersion, after.contentVersion);
                Assert.AreEqual(before.recordVersion, after.recordVersion);
                Assert.AreEqual(before.generation, after.generation);

                // A sync with nothing changed advances nothing.
                table.Sync();
                NativeRenderer idle = table[slot];
                Assert.AreEqual(after.poseVersion, idle.poseVersion);
                Assert.AreEqual(after.contentVersion, idle.contentVersion);
                Assert.AreEqual(after.recordVersion, idle.recordVersion);
            }
            finally
            {
                table.Dispose();
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void TogglingShadowCasting_AdvancesOnlyTheRecordVersion()
        {
            Mesh mesh = Triangle("TableShadowMesh");
            GameObject go = CreateNative("TableShadow", mesh, out MeshRenderer renderer);
            var table = new NativeRendererTable();
            try
            {
                table.Sync();
                int slot = SlotOf(table, renderer);
                NativeRenderer before = table[slot];
                Assert.IsTrue(before.castsShadow);

                renderer.shadowCastingMode = ShadowCastingMode.Off;
                table.Sync();
                NativeRenderer after = table[slot];
                Assert.IsFalse(after.castsShadow);
                Assert.Greater(after.recordVersion, before.recordVersion);
                Assert.AreEqual(before.contentVersion, after.contentVersion);
                Assert.AreEqual(before.poseVersion, after.poseVersion);
                Assert.AreEqual(before.generation, after.generation);
            }
            finally
            {
                table.Dispose();
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void SwappingTheMesh_AdvancesTheContentVersion()
        {
            Mesh first = Triangle("TableSwapFirst");
            Mesh second = Triangle("TableSwapSecond");
            GameObject go = CreateNative("TableSwap", first, out MeshRenderer renderer);
            var table = new NativeRendererTable();
            try
            {
                table.Sync();
                int slot = SlotOf(table, renderer);
                NativeRenderer before = table[slot];
                Assert.AreSame(first, before.mesh);

                go.GetComponent<MeshFilter>().sharedMesh = second;
                table.Sync();
                NativeRenderer after = table[slot];
                Assert.AreSame(second, after.mesh);
                Assert.Greater(after.contentVersion, before.contentVersion);
                Assert.AreEqual(before.recordVersion, after.recordVersion);
                Assert.AreEqual(before.poseVersion, after.poseVersion);
                Assert.AreEqual(before.generation, after.generation);
            }
            finally
            {
                table.Dispose();
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
            }
        }

        [Test]
        public void SwappingAMaterial_AdvancesOnlyTheMaterialVersion()
        {
            Mesh mesh = Triangle("TableMaterialMesh");
            GameObject go = CreateNative("TableMaterial", mesh, out MeshRenderer renderer);
            var first = new Material(Shader.Find("InfinityPipeline/Surface"));
            var second = new Material(Shader.Find("InfinityPipeline/Surface"));
            var table = new NativeRendererTable();
            try
            {
                renderer.sharedMaterial = first;
                table.Sync();
                int slot = SlotOf(table, renderer);
                NativeRenderer before = table[slot];
                CollectionAssert.AreEqual(new[] { first }, before.materials);

                renderer.sharedMaterial = second;
                table.Sync();
                NativeRenderer after = table[slot];
                CollectionAssert.AreEqual(new[] { second }, after.materials);
                Assert.Greater(after.materialVersion, before.materialVersion);
                Assert.AreEqual(before.contentVersion, after.contentVersion);
                Assert.AreEqual(before.recordVersion, after.recordVersion);
                Assert.AreEqual(before.poseVersion, after.poseVersion);

                // A sync with the same materials advances nothing.
                table.Sync();
                Assert.AreEqual(after.materialVersion, table[slot].materialVersion);
            }
            finally
            {
                table.Dispose();
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
            }
        }

        [Test]
        public void DestroyingARenderer_FreesTheSlotAndAReusingRendererHasAnotherGeneration()
        {
            Mesh mesh = Triangle("TableDestroyMesh");
            GameObject first = CreateNative("TableDestroyFirst", mesh, out MeshRenderer firstRenderer);
            GameObject second = null;
            var table = new NativeRendererTable();
            try
            {
                table.Sync();
                int slot = SlotOf(table, firstRenderer);
                uint firstGeneration = table[slot].generation;

                Object.DestroyImmediate(first);
                table.Sync();
                NativeRenderer freed = table[slot];
                Assert.IsFalse(freed.live);
                Assert.Greater(freed.generation, firstGeneration, "A freed slot advances its generation.");

                second = CreateNative("TableDestroySecond", mesh, out MeshRenderer secondRenderer);
                table.Sync();
                int reusedSlot = SlotOf(table, secondRenderer);
                Assert.AreEqual(slot, reusedSlot, "The freed slot is the next one a new renderer takes.");
                NativeRenderer reused = table[reusedSlot];
                Assert.AreNotEqual(firstGeneration, reused.generation, "A reader holding the old generation can tell it is another renderer.");
                Assert.Greater(reused.generation, freed.generation);
            }
            finally
            {
                table.Dispose();
                if (first != null) Object.DestroyImmediate(first);
                if (second != null) Object.DestroyImmediate(second);
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
