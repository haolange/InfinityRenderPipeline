using System;
using NUnit.Framework;
using UnityEngine;
using InfinityTech.Rendering.Decal;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // The slice transaction of the clustered decal maps: a copy is queued when a map enters a slice or changes, produced
    // when its pass is queued, valid after the frame commits; a failed camera returns its reservation and a rolled-back
    // frame invalidates what it wrote. Only the memory test asks for arrays (pool textures); nothing is drawn.
    public class DecalTextureArrayTests
    {
        private ResourcePool m_Pool;
        private DecalTextureArray m_Textures;
        private Texture2D m_MapA;
        private Texture2D m_MapB;
        private Texture2D m_MapC;

        private static Texture2D CreateMap() => new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };

        [SetUp]
        public void SetUp()
        {
            m_Pool = new ResourcePool();
            m_Textures = new DecalTextureArray(m_Pool);
            m_Textures.Configure(64, 2);
            m_MapA = CreateMap();
            m_MapB = CreateMap();
            m_MapC = CreateMap();
        }

        [TearDown]
        public void TearDown()
        {
            m_Textures.Dispose();
            m_Pool.Dispose();
            UnityEngine.Object.DestroyImmediate(m_MapA);
            UnityEngine.Object.DestroyImmediate(m_MapB);
            UnityEngine.Object.DestroyImmediate(m_MapC);
        }

        private int Uploads()
        {
            m_Textures.TakeUploads(out _, out int count);
            return count;
        }

        // One camera that records its copies and is queued, then the frame commits.
        private void ProduceAndCommit()
        {
            m_Textures.TakeUploads(out _, out _);
            m_Textures.MarkRecordedProduced();
            m_Textures.CommitFrame();
        }

        [Test]
        public void Configure_SizesTheMipChain_AndZeroDisables()
        {
            Assert.AreEqual(7, m_Textures.MipCount, "64 px has 7 mips");
            Assert.IsTrue(m_Textures.Enabled);
            m_Textures.Configure(0, 2);
            Assert.IsFalse(m_Textures.Enabled);
            m_Textures.BeginFrame();
            Assert.IsFalse(m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 1, out int slice));
            Assert.AreEqual(-1, slice);
        }

        [Test]
        public void AnArray_TakesItsMemory_OnlyOnceOneOfItsMapsHasASlice()
        {
            m_Textures.BeginFrame();
            Assert.AreEqual(1, m_Textures.GetArray(EDecalTextureChannel.Normal).descriptor.width, "no normal map yet: one texel");
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.Normal, m_MapA, 1, out _));
            TextureDescriptor full = m_Textures.GetArray(EDecalTextureChannel.Normal).descriptor;
            Assert.AreEqual(64, full.width);
            Assert.AreEqual(2, full.slices, "one slice per slot");
            Assert.AreEqual(1, m_Textures.GetArray(EDecalTextureChannel.Mask).descriptor.width, "the mask array still has no map");
            m_Textures.CommitFrame();
        }

        [Test]
        public void AMap_IsCopiedOnce_ThenOnlyWhenItChanges()
        {
            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 1, out int slice));
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 1, out int again));
            Assert.AreEqual(slice, again);
            Assert.AreEqual(1, Uploads(), "a second camera of the frame queues nothing");
            m_Textures.MarkRecordedProduced();
            m_Textures.CommitFrame();

            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 2, out again));
            Assert.AreEqual(slice, again);
            Assert.AreEqual(0, Uploads(), "a committed copy is current");
            m_Textures.CommitFrame();

            m_MapA.SetPixel(0, 0, Color.red);
            m_MapA.Apply();
            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 3, out again));
            Assert.AreEqual(slice, again);
            Assert.AreEqual(1, Uploads(), "a changed map (updateCount) is copied again into its slice");
            m_Textures.CommitFrame();
        }

        [Test]
        public void AReimportedMap_IsCopiedAgain_EvenWithTheSameUpdateCount()
        {
            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.Mask, m_MapA, 1, out int slice));
            ProduceAndCommit();

            // A reimport can keep the texture's identity and updateCount; its contents hash changes (Editor only).
            m_MapA.imageContentsHash = new Hash128(1, 2, 3, 4);
            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.Mask, m_MapA, 2, out int again));
            Assert.AreEqual(slice, again);
            Assert.AreEqual(1, Uploads(), "the reimported map is copied into its slice");
            m_Textures.CommitFrame();
        }

        [Test]
        public void Channels_KeepTheirOwnSlices()
        {
            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 1, out int baseSlice));
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.Normal, m_MapA, 1, out int normalSlice));
            Assert.AreEqual(0, baseSlice);
            Assert.AreEqual(0, normalSlice, "one map in two channels takes the first slice of each array");
            Assert.AreEqual(2, Uploads());
            m_Textures.CommitFrame();
        }

        [Test]
        public void ASliceUsedThisFrame_IsNotReclaimed_ButAnOlderOneIs()
        {
            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.Mask, m_MapA, 1, out int sliceA));
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.Mask, m_MapB, 1, out _));
            Assert.IsFalse(m_Textures.Acquire(EDecalTextureChannel.Mask, m_MapC, 1, out int rejected), "both slices are in use this frame");
            Assert.AreEqual(-1, rejected);
            ProduceAndCommit();

            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.Mask, m_MapB, 2, out _));
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.Mask, m_MapC, 2, out int sliceC), "the least recently used slice is reclaimed");
            Assert.AreEqual(sliceA, sliceC);
            Assert.AreEqual(1, Uploads(), "only the new map is copied");
            m_Textures.CommitFrame();
        }

        [Test]
        public void AFailedCamera_ReturnsItsReservation_SoTheNextCameraCopiesAgain()
        {
            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 1, out _));
            Assert.AreEqual(1, Uploads());
            // The camera recorded the copy but failed before its pass was queued.
            m_Textures.CameraFailed(false);
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 1, out _));
            Assert.AreEqual(1, Uploads(), "the next camera of the frame queues the copy again");
            m_Textures.MarkRecordedProduced();
            m_Textures.CommitFrame();

            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 2, out _));
            Assert.AreEqual(0, Uploads());
            m_Textures.CommitFrame();
        }

        [Test]
        public void ARolledBackFrame_InvalidatesItsCopies_AndAnUnproducedCopyIsQueuedAgain()
        {
            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 1, out _));
            m_Textures.TakeUploads(out _, out _);
            m_Textures.MarkRecordedProduced();
            m_Textures.RollbackPending();

            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 2, out _));
            Assert.AreEqual(1, Uploads(), "a rolled-back copy is not trusted");
            // Recorded but never queued: the frame commits without it.
            m_Textures.CommitFrame();

            m_Textures.BeginFrame();
            Assert.IsTrue(m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 3, out _));
            Assert.AreEqual(1, Uploads(), "an unproduced copy is queued again");
            m_Textures.CommitFrame();
        }

        [Test]
        public void AcquireOfCurrentMaps_DoesNotAllocate()
        {
            m_Textures.BeginFrame();
            m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, 1, out _);
            m_Textures.Acquire(EDecalTextureChannel.Normal, m_MapB, 1, out _);
            ProduceAndCommit();

            for (int frame = 2; frame < 4; ++frame)
            {
                m_Textures.BeginFrame();
                long before = GC.GetAllocatedBytesForCurrentThread();
                m_Textures.Acquire(EDecalTextureChannel.BaseColor, m_MapA, frame, out _);
                m_Textures.Acquire(EDecalTextureChannel.Normal, m_MapB, frame, out _);
                long after = GC.GetAllocatedBytesForCurrentThread();
                Assert.AreEqual(0L, after - before);
                m_Textures.CommitFrame();
            }
        }
    }
}
