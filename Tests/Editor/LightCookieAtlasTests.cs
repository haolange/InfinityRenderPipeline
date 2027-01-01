using NUnit.Framework;
using UnityEngine;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // Block allocation and slot state of the light cookie atlas; no texture is uploaded.
    public class LightCookieAtlasTests
    {
        [Test]
        public void Allocator_BlocksAreAlignedToTheirSize_AndMergeBack()
        {
            var allocator = new AtlasQuadAllocator(256, 16);
            int full = allocator.FreeArea();
            Assert.IsTrue(allocator.TryAllocate(64, out Vector2Int a));
            Assert.IsTrue(allocator.TryAllocate(16, out Vector2Int b));
            Assert.IsTrue(allocator.TryAllocate(128, out Vector2Int c));
            Assert.AreEqual(0, a.x % 64); Assert.AreEqual(0, a.y % 64);
            Assert.AreEqual(0, b.x % 16); Assert.AreEqual(0, b.y % 16);
            Assert.AreEqual(0, c.x % 128); Assert.AreEqual(0, c.y % 128);
            Assert.AreEqual(full - 64 * 64 - 16 * 16 - 128 * 128, allocator.FreeArea());
            allocator.Free(b, 16);
            allocator.Free(a, 64);
            allocator.Free(c, 128);
            Assert.AreEqual(full, allocator.FreeArea());
            Assert.IsTrue(allocator.TryAllocate(256, out Vector2Int whole), "buddies merged back into the whole atlas");
            Assert.AreEqual(Vector2Int.zero, whole);
        }

        [Test]
        public void Allocator_RejectsWhenFull()
        {
            var allocator = new AtlasQuadAllocator(64, 16);
            for (int i = 0; i < 4; ++i) Assert.IsTrue(allocator.TryAllocate(32, out _));
            Assert.IsFalse(allocator.TryAllocate(16, out _));
        }

        [Test]
        public void BlockSize_RoundsUpAndClamps()
        {
            Assert.AreEqual(128, LightCookieAtlas.RequestedSize(100, 60, ECookieLayout.Projected, 512));
            Assert.AreEqual(256, LightCookieAtlas.RequestedSize(128, 128, ECookieLayout.Octahedral, 512), "octahedral squares are twice the cube face");
            Assert.AreEqual(512, LightCookieAtlas.RequestedSize(4096, 4096, ECookieLayout.Projected, 512));
            Assert.AreEqual(LightCookieAtlas.MinBlockSize, LightCookieAtlas.RequestedSize(1, 1, ECookieLayout.Projected, 512));
        }

        [Test]
        public void TakeUploads_ReusesTheArray_AndMarksProduced()
        {
            var pool = new ResourcePool();
            var atlas = new LightCookieAtlas(pool);
            Texture2D texture = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                atlas.Configure(256, 128);
                var key = new CookieKey(7, ECookieLayout.Projected);
                atlas.BeginFrame();
                Assert.IsFalse(atlas.TakeUploads(out CookieUpload[] empty, out int emptyCount));
                Assert.AreEqual(0, emptyCount);
                Assert.IsNull(empty);

                Assert.IsTrue(atlas.Acquire(texture, ECookieLayout.Projected, ECookieChannels.RGB, 7, 1, 64, 64, 1, out _));
                Assert.IsTrue(atlas.TakeUploads(out CookieUpload[] first, out int firstCount));
                Assert.AreEqual(1, firstCount);
                Assert.AreEqual(key, first[0].key);
                Assert.IsFalse(atlas.TakeUploads(out _, out int remaining), "the camera took every queued upload");
                Assert.AreEqual(0, remaining);

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(texture, ECookieLayout.Projected, ECookieChannels.RGB, 7, 2, 64, 64, 2, out _));
                Assert.IsTrue(atlas.TakeUploads(out CookieUpload[] second, out int secondCount));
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
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void Atlas_UploadsOnce_ReuploadsOnTextureChange_RollsBackOnFailure()
        {
            var pool = new ResourcePool();
            var atlas = new LightCookieAtlas(pool);
            // A live source: a copy of a destroyed (or missing) texture writes nothing and is never produced.
            Texture2D texture = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                atlas.Configure(256, 128);
                var key = new CookieKey(7, ECookieLayout.Projected);

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(texture, ECookieLayout.Projected, ECookieChannels.RGB, 7, 1, 64, 64, 1, out Vector4 rect));
                Assert.AreEqual(64.0f / 256.0f, rect.z, 1e-6f);
                Assert.IsTrue(atlas.TakeUploads(out _, out int uploadCount));
                Assert.AreEqual(1, uploadCount);
                atlas.MarkRecordedProduced();
                atlas.CommitFrame();
                Assert.IsTrue(atlas.IsValid(key));

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(texture, ECookieLayout.Projected, ECookieChannels.RGB, 7, 1, 64, 64, 2, out Vector4 again));
                Assert.AreEqual(rect, again, "same block while the texture is unchanged");
                Assert.IsFalse(atlas.TakeUploads(out _, out _), "an unchanged texture needs no upload");
                atlas.CommitFrame();
                Assert.IsTrue(atlas.IsValid(key));

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(texture, ECookieLayout.Projected, ECookieChannels.RGB, 7, 2, 64, 64, 3, out _));
                atlas.RollbackPending();
                Assert.IsFalse(atlas.IsValid(key), "a failed re-upload leaves the block invalid");
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [Test]
        public void ACopyOfADestroyedSource_IsNotProduced()
        {
            var pool = new ResourcePool();
            var atlas = new LightCookieAtlas(pool);
            Texture2D texture = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                atlas.Configure(256, 128);
                var key = new CookieKey(7, ECookieLayout.Projected);
                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(texture, ECookieLayout.Projected, ECookieChannels.RGB, 7, 1, 64, 64, 1, out _));
                Assert.IsTrue(atlas.TakeUploads(out _, out _));
                // Destroyed after recording: the cookie pass skips it, so its block holds nothing new.
                UnityEngine.Object.DestroyImmediate(texture);
                atlas.MarkRecordedProduced();
                atlas.CommitFrame();
                Assert.IsFalse(atlas.IsValid(key));
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
                if (texture != null)
                {
                    UnityEngine.Object.DestroyImmediate(texture);
                }
            }
        }

        [Test]
        public void Atlas_EvictsBlocksUnusedThisFrame()
        {
            var pool = new ResourcePool();
            var atlas = new LightCookieAtlas(pool);
            try
            {
                // A 256 atlas holds four 128 blocks.
                atlas.Configure(256, 128);
                atlas.BeginFrame();
                for (ulong id = 1; id <= 4; ++id)
                    Assert.IsTrue(atlas.Acquire(null, ECookieLayout.Projected, ECookieChannels.RGB, id, 1, 128, 128, 1, out _));
                Assert.IsFalse(atlas.Acquire(null, ECookieLayout.Projected, ECookieChannels.RGB, 5, 1, 128, 128, 1, out _), "full with blocks of this frame");
                atlas.CommitFrame();

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(null, ECookieLayout.Projected, ECookieChannels.RGB, 5, 1, 128, 128, 2, out _), "a block of an earlier frame is evicted");
                Assert.AreEqual(4, atlas.EntryCount);
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
            }
        }

        [Test]
        public void TakeUploads_IsolatesMultipleBatchesPerFrame_AndRequeuesDiscardedBatch()
        {
            var pool = new ResourcePool();
            var atlas = new LightCookieAtlas(pool);
            Texture2D texA = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            Texture2D texB = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                atlas.Configure(256, 128);
                var keyA = new CookieKey(11, ECookieLayout.Projected);
                var keyB = new CookieKey(12, ECookieLayout.Projected);
                atlas.BeginFrame();

                Assert.IsTrue(atlas.Acquire(texA, ECookieLayout.Projected, ECookieChannels.RGB, 11, 1, 64, 64, 1, out _));
                Assert.IsTrue(atlas.TakeUploads(out CookieUpload[] batchAUploads, out int batchACount, out int batchA));
                Assert.AreEqual(1, batchACount);

                Assert.IsTrue(atlas.Acquire(texB, ECookieLayout.Projected, ECookieChannels.RGB, 12, 1, 64, 64, 1, out _));
                Assert.IsTrue(atlas.TakeUploads(out CookieUpload[] batchBUploads, out int batchBCount, out int batchB));
                Assert.AreEqual(1, batchBCount);

                Assert.AreNotEqual(batchA, batchB);
                Assert.AreNotSame(batchAUploads, batchBUploads);
                Assert.AreEqual(keyA, batchAUploads[0].key, "A second TakeUploads in the same frame must not overwrite the first batch.");
                Assert.AreEqual(keyB, batchBUploads[0].key);

                atlas.RequeueBatch(batchB);
                Assert.IsTrue(atlas.TakeUploads(out CookieUpload[] retryUploads, out int retryCount, out _));
                Assert.AreEqual(1, retryCount);
                Assert.AreEqual(keyB, retryUploads[0].key);

                atlas.MarkBatchProduced(batchA);
                atlas.CommitFrame();
                Assert.IsTrue(atlas.IsValid(keyA));
                Assert.IsFalse(atlas.IsValid(keyB), "Unqueued requeued batch must not commit.");

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(texB, ECookieLayout.Projected, ECookieChannels.RGB, 12, 1, 64, 64, 2, out _));
                Assert.IsTrue(atlas.TakeUploads(out CookieUpload[] nextFrameUploads, out int nextFrameCount, out int nextFrameBatch));
                Assert.AreEqual(1, nextFrameCount);
                Assert.AreEqual(keyB, nextFrameUploads[0].key);
                atlas.MarkBatchProduced(nextFrameBatch);
                atlas.CommitFrame();
                Assert.IsTrue(atlas.IsValid(keyB));
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(texA);
                UnityEngine.Object.DestroyImmediate(texB);
            }
        }
    }
}
