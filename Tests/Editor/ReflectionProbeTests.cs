using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using InfinityTech.Rendering.Reflection;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // Reflection probe list: record layout, blending priority and the slot state of the probe atlas. No cube is filtered.
    public class ReflectionProbeTests
    {
        private const string ProbePath = "Packages/com.infinity.render-pipeline/Shaders/Library/Lighting/ReflectionProjection.hlsl";

        [Test]
        public void ProbeRecord_MatchesHlslFieldForField()
        {
            string text = File.ReadAllText(Path.GetFullPath(ProbePath));
            text = Regex.Replace(text, @"//[^\r\n]*|/\*.*?\*/", string.Empty, RegexOptions.Singleline);
            Match body = Regex.Match(text, @"struct\s+ReflectionProbeRecord\s*\{(?<body>[^}]*)\}");
            Assert.IsTrue(body.Success, "ReflectionProbeRecord not found in " + ProbePath);
            var hlsl = new List<(string type, string name)>();
            foreach (Match field in Regex.Matches(body.Groups["body"].Value, @"(\w+)\s+(\w+)\s*;"))
                hlsl.Add((field.Groups[1].Value, field.Groups[2].Value));

            FieldInfo[] fields = typeof(ReflectionProbeRecord).GetFields(BindingFlags.Instance | BindingFlags.Public);
            Assert.AreEqual(hlsl.Count, fields.Length, "Field count");
            for (int i = 0; i < fields.Length; ++i)
            {
                Assert.AreEqual(hlsl[i].name, fields[i].Name, $"Field {i} name");
                Assert.AreEqual(typeof(Vector4), fields[i].FieldType, $"Field {fields[i].Name} type");
                Assert.AreEqual("float4", hlsl[i].type, $"Field {hlsl[i].name} HLSL type");
            }
            Assert.AreEqual(fields.Length * 16, Marshal.SizeOf<ReflectionProbeRecord>(), "No padding");
        }

        [Test]
        public void Priority_HigherImportanceFirst_ThenSmallerVolume()
        {
            var probes = new List<(int importance, float volume, string name)>
            {
                (1, 1000, "room"), (1, 8, "closet"), (2, 5000, "hall"), (0, 1, "tiny")
            };
            probes.Sort((a, b) => ReflectionProbePriority.Compare(a.importance, a.volume, b.importance, b.volume));
            CollectionAssert.AreEqual(new[] { "hall", "closet", "room", "tiny" }, probes.ConvertAll(p => p.name));
            Assert.AreEqual(24.0f, ReflectionProbePriority.Volume(new Bounds(Vector3.zero, new Vector3(2, 3, 4))), 1e-5f);
        }

        private static Cubemap CreateCube() => new Cubemap(16, TextureFormat.RGBAHalf, false) { hideFlags = HideFlags.HideAndDontSave };

        // A camera's filter pass records the queued filters (TakeUploads): how many it runs.
        private static int RecordUploads(ReflectionProbeAtlas atlas)
        {
            atlas.TakeUploads(out _, out int count);
            return count;
        }

        [Test]
        public void ProducedCube_UploadRetainsGraphIdentity()
        {
            var pool = new ResourcePool();
            var atlas = new ReflectionProbeAtlas(pool);
            var texture = new RenderTexture(16, 16, 0)
            {
                dimension = UnityEngine.Rendering.TextureDimension.Tex2DArray,
                volumeDepth = 6
            };
            texture.Create();
            var arrayHandle = UnityEngine.Rendering.RTHandles.Alloc(texture);
            try
            {
                atlas.Configure(64, 2);
                atlas.BeginFrame();
                Assert.IsTrue(atlas.AcquireProduced(new ProbeCubeKey(7, 8), arrayHandle, 1, 1, out _));
                Assert.IsTrue(atlas.TakeUploads(out ProbeCubeUpload[] uploads, out int count));
                Assert.AreEqual(1, count);
                Assert.AreSame(arrayHandle, uploads[0].arrayHandle);
                Assert.AreSame(texture, uploads[0].Source);
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
                arrayHandle.Release();
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void TakeUploads_ReusesTheArray_AndMarksProduced()
        {
            var pool = new ResourcePool();
            var atlas = new ReflectionProbeAtlas(pool);
            Cubemap cube = CreateCube();
            try
            {
                atlas.Configure(64, 2);
                var key = new ProbeCubeKey(5, 6);
                atlas.BeginFrame();
                Assert.IsFalse(atlas.TakeUploads(out ProbeCubeUpload[] empty, out int emptyCount));
                Assert.AreEqual(0, emptyCount);
                Assert.IsNull(empty);

                Assert.IsTrue(atlas.Acquire(key, cube, 1, true, false, 1, out _));
                Assert.IsTrue(atlas.TakeUploads(out ProbeCubeUpload[] first, out int firstCount));
                Assert.AreEqual(1, firstCount);
                Assert.AreEqual(key, first[0].key);
                Assert.IsFalse(atlas.TakeUploads(out _, out int remaining), "the camera took every queued filter");
                Assert.AreEqual(0, remaining);

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(key, cube, 1, true, false, 2, out _));
                Assert.IsTrue(atlas.TakeUploads(out ProbeCubeUpload[] second, out int secondCount));
                Assert.AreEqual(1, secondCount);
                Assert.AreSame(first, second);

                atlas.MarkRecordedProduced();
                atlas.CommitFrame();
                Assert.IsTrue(atlas.IsValid(key));
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(cube);
            }
        }

        [Test]
        public void Atlas_FiltersOnce_RefiltersOnChange_RollsBackOnFailure()
        {
            var pool = new ResourcePool();
            var atlas = new ReflectionProbeAtlas(pool);
            Cubemap cube = CreateCube();
            try
            {
                atlas.Configure(128, 4);
                Assert.AreEqual(8, atlas.MipCount);
                var key = new ProbeCubeKey(1, 2);

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(key, cube, 1, false, false, 1, out int slot));
                Assert.IsTrue(atlas.TakeUploads(out ProbeCubeUpload[] uploads, out int count));
                Assert.AreEqual(1, count);
                Assert.AreEqual(slot, uploads[0].slot);
                atlas.MarkRecordedProduced();
                atlas.CommitFrame();
                Assert.IsTrue(atlas.IsValid(key));

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(key, cube, 1, false, false, 2, out int again));
                Assert.AreEqual(slot, again, "same slot while the cube is unchanged");
                Assert.AreEqual(0, RecordUploads(atlas), "an unchanged baked cube is not refiltered");
                atlas.CommitFrame();

                atlas.BeginFrame();
                atlas.Acquire(key, cube, 2, false, false, 3, out _);
                Assert.AreEqual(1, RecordUploads(atlas), "a changed cube is refiltered");
                atlas.RollbackPending();
                Assert.IsFalse(atlas.IsValid(key), "a failed refilter leaves the slot invalid");

                atlas.BeginFrame();
                atlas.Acquire(key, cube, 2, false, false, 4, out _);
                Assert.AreEqual(1, RecordUploads(atlas), "an invalid slot is filtered again");
                atlas.CommitFrame();
                Assert.IsFalse(atlas.IsValid(key), "a filter whose pass was never queued does not validate the slot");
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(cube);
            }
        }

        [Test]
        public void Atlas_RealtimeProbe_FiltersOncePerFrameAcrossCameras()
        {
            var pool = new ResourcePool();
            var atlas = new ReflectionProbeAtlas(pool);
            Cubemap cube = CreateCube();
            try
            {
                atlas.Configure(64, 2);
                var key = new ProbeCubeKey(5, 6);
                for (int frame = 1; frame <= 2; ++frame)
                {
                    atlas.BeginFrame();
                    atlas.Acquire(key, cube, 1, true, false, frame, out _);
                    atlas.Acquire(key, cube, 1, true, false, frame, out _);
                    Assert.AreEqual(1, RecordUploads(atlas), $"frame {frame}: one filter for two cameras");
                    atlas.MarkRecordedProduced();
                    atlas.CommitFrame();
                }
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(cube);
            }
        }

        [Test]
        public void Atlas_EvictsLeastRecentlyUsed_NeverThisFrame()
        {
            var pool = new ResourcePool();
            var atlas = new ReflectionProbeAtlas(pool);
            Cubemap cube = CreateCube();
            try
            {
                atlas.Configure(32, 2);
                var a = new ProbeCubeKey(1, 1);
                var b = new ProbeCubeKey(2, 2);
                var c = new ProbeCubeKey(3, 3);

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(a, cube, 1, false, false, 1, out int slotA));
                Assert.IsTrue(atlas.Acquire(b, cube, 1, false, false, 1, out _));
                Assert.IsFalse(atlas.Acquire(c, cube, 1, false, false, 1, out _), "both slots are in use this frame");
                Assert.AreEqual(1, atlas.RejectedThisFrame);
                Assert.AreEqual(2, RecordUploads(atlas));
                atlas.MarkRecordedProduced();
                atlas.CommitFrame();

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(b, cube, 1, false, false, 2, out _));
                atlas.CommitFrame();

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(c, cube, 1, false, false, 3, out int slotC));
                Assert.AreEqual(slotA, slotC, "the least recently used probe gives up its slot");
                Assert.IsFalse(atlas.IsValid(a));
                atlas.CommitFrame();
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(cube);
            }
        }

        // A raster reflection volume pins its slot: least-recently-used reuse skips it until the volume unpins it.
        [Test]
        public void Atlas_KeepsPinnedSlots_UntilUnpinned()
        {
            var pool = new ResourcePool();
            var atlas = new ReflectionProbeAtlas(pool);
            Cubemap cube = CreateCube();
            try
            {
                atlas.Configure(32, 1);
                var volume = new ProbeCubeKey(7, 1);
                var probe = new ProbeCubeKey(8, 2);

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(volume, cube, 1, false, true, 1, out int volumeSlot));
                Assert.AreEqual(1, RecordUploads(atlas));
                atlas.MarkRecordedProduced();
                atlas.CommitFrame();

                atlas.BeginFrame();
                Assert.IsFalse(atlas.Acquire(probe, cube, 1, false, false, 2, out _), "a pinned slot unused this frame is not reclaimed");
                atlas.CommitFrame();

                atlas.Unpin(7);
                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(probe, cube, 1, false, false, 3, out int probeSlot));
                Assert.AreEqual(volumeSlot, probeSlot);
                Assert.IsFalse(atlas.IsValid(volume));
                atlas.CommitFrame();
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(cube);
            }
        }

        [Test]
        public void Atlas_DisabledOrReconfigured()
        {
            var pool = new ResourcePool();
            var atlas = new ReflectionProbeAtlas(pool);
            try
            {
                atlas.Configure(0, 8);
                Assert.IsFalse(atlas.Enabled);
                Assert.IsFalse(atlas.Acquire(new ProbeCubeKey(1, 1), null, 1, false, false, 1, out _));

                atlas.Configure(100, 8);
                Assert.AreEqual(128, atlas.Resolution, "resolution rounds to a power of two");
                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(new ProbeCubeKey(1, 1), null, 1, false, false, 1, out _));
                atlas.CommitFrame();
                Assert.AreEqual(1, atlas.EntryCount);
                atlas.Configure(256, 8);
                Assert.AreEqual(0, atlas.EntryCount, "a new resolution empties the atlas");
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
            }
        }

        [Test]
        public void StaticCubemapDeduplication_SharesSingleSlotAndSkipsProbeEviction()
        {
            var pool = new ResourcePool();
            var atlas = new ReflectionProbeAtlas(pool);
            Cubemap cube = CreateCube();
            try
            {
                atlas.Configure(64, 4);
                var sharedKey = new ProbeCubeKey(0ul, 999ul);
                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(sharedKey, cube, 1, false, false, 1, out int slotA));
                Assert.IsTrue(atlas.Acquire(sharedKey, cube, 1, false, false, 1, out int slotB));
                Assert.AreEqual(slotA, slotB);
                Assert.AreEqual(1, RecordUploads(atlas));
                atlas.MarkRecordedProduced();
                atlas.CommitFrame();

                var dynamicKey = new ProbeCubeKey(42ul, 999ul);
                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(dynamicKey, cube, 1, true, false, 2, out int dynamicSlot));
                Assert.AreNotEqual(slotA, dynamicSlot);
                Assert.AreEqual(1, RecordUploads(atlas));
                atlas.MarkRecordedProduced();
                atlas.CommitFrame();

                Assert.AreEqual(0, atlas.EvictProbe(0ul));
                Assert.IsTrue(atlas.IsValid(sharedKey));
                Assert.AreEqual(1, atlas.EvictProbe(42ul));
                Assert.IsFalse(atlas.IsValid(dynamicKey));
                Assert.IsTrue(atlas.IsValid(sharedKey));

                var table = new InfinityTech.Core.SceneTable<GameObject>();
                var reg = new InfinityTech.Core.ComponentRegistry<GameObject>();
                var go = new GameObject("ProbeTableTest");
                try
                {
                    ulong id = InfinityTech.Core.UnityEntityId.ToUInt64(go);
                    reg.Register(id, go);
                    table.Prepare(reg);
                    table.Commit();
                    Assert.AreEqual(1, table.count);
                    Assert.AreEqual(0, table.removedIds.Count);

                    reg.Unregister(id);
                    table.Prepare(reg);
                    table.Commit();
                    Assert.AreEqual(0, table.count);
                    Assert.AreEqual(1, table.removedIds.Count);
                    Assert.AreEqual(id, table.removedIds[0]);
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(cube);
            }
        }
    }
}
