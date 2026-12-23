using NUnit.Framework;
using UnityEngine;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class LightCookieTransactionTests
    {
        private Texture2D m_Texture;
        private ResourcePool m_Pool;
        private LightCookieAtlas m_Atlas;
        private const ulong TextureId = 17;
        private static CookieKey Key => new CookieKey(TextureId, ECookieLayout.Projected);

        [SetUp]
        public void SetUp()
        {
            m_Texture = new Texture2D(16, 16, TextureFormat.RGBA32, false, true);
            m_Pool = new ResourcePool();
            m_Atlas = new LightCookieAtlas(m_Pool);
            m_Atlas.Configure(64, 16);
            m_Atlas.BeginFrame();
        }

        [TearDown]
        public void TearDown()
        {
            try { m_Atlas.Dispose(); }
            finally { m_Pool.Dispose(); Object.DestroyImmediate(m_Texture); }
        }

        private Vector4 Acquire(uint version, int frame = 1)
        {
            Assert.IsTrue(m_Atlas.Acquire(m_Texture, ECookieLayout.Projected, ECookieChannels.RGB,
                TextureId, version, 16, 16, frame, out Vector4 rect));
            return rect;
        }

        // A camera's cookie pass records the queued uploads (TakeUploads): how many it copies.
        private int RecordUploads()
        {
            m_Atlas.TakeUploads(out _, out int count);
            return count;
        }

        // The pass records one upload and reaches the queue: its observer marks the recorded uploads produced.
        private void AcceptQueuedUpload()
        {
            Assert.AreEqual(1, RecordUploads());
            m_Atlas.MarkRecordedProduced();
        }

        // The camera fails before its pass reaches the queue.
        private void FailCamera() => m_Atlas.CameraFailed(false);

        [Test]
        public void FailedCamera_RequeuesConsumedUnacceptedUploadInSameFrame()
        {
            Vector4 rect = Acquire(1);
            Assert.AreEqual(1, RecordUploads());
            FailCamera();
            Assert.IsFalse(m_Atlas.IsValid(Key));
            Assert.AreEqual(rect, Acquire(1));
            Assert.AreEqual(1, RecordUploads(), "the next camera must produce the missing version");
        }

        [Test]
        public void FailedCamera_PreservesAcceptedProductionForSecondCamera()
        {
            Vector4 rect = Acquire(1);
            AcceptQueuedUpload();
            FailCamera();
            Assert.AreEqual(rect, Acquire(1));
            Assert.AreEqual(0, RecordUploads());
            m_Atlas.CommitFrame();
            Assert.IsTrue(m_Atlas.IsValid(Key));
        }

        [Test]
        public void SharedTexture_DeduplicatesUnrecordedUploadWithinCamera()
        {
            Vector4 rect = Acquire(1);
            Assert.AreEqual(rect, Acquire(1));
            Assert.AreEqual(1, RecordUploads());
        }

        [Test]
        public void Discard_RemovesUnrecordedUploadsButKeepsOtherAcceptedBlocks()
        {
            Acquire(1);
            AcceptQueuedUpload();
            const ulong secondId = 18;
            var secondKey = new CookieKey(secondId, ECookieLayout.Projected);
            Assert.IsTrue(m_Atlas.Acquire(m_Texture, ECookieLayout.Projected, ECookieChannels.RGB,
                secondId, 1, 16, 16, 1, out _));
            // The camera fails before recording the second upload: it leaves the queue, and the next camera queues it again.
            FailCamera();
            Assert.AreEqual(0, RecordUploads(), "the failed camera's unrecorded upload leaves the queue");
            Assert.IsTrue(m_Atlas.Acquire(m_Texture, ECookieLayout.Projected, ECookieChannels.RGB,
                secondId, 1, 16, 16, 1, out _));
            Assert.AreEqual(1, RecordUploads());
            m_Atlas.CommitFrame();
            Assert.IsTrue(m_Atlas.IsValid(Key));
            Assert.IsFalse(m_Atlas.IsValid(secondKey));
        }

        [Test]
        public void FailedUpdate_PreservesCommittedVersionAndRetriesNewVersion()
        {
            Vector4 rect = Acquire(1);
            AcceptQueuedUpload();
            m_Atlas.CommitFrame();
            m_Atlas.BeginFrame();
            Acquire(2, 2);
            Assert.AreEqual(1, RecordUploads());
            FailCamera();
            Assert.IsTrue(m_Atlas.IsValid(Key), "the unqueued update did not overwrite committed contents");
            Assert.AreEqual(rect, Acquire(1, 2));
            Assert.AreEqual(0, RecordUploads());
            Assert.AreEqual(rect, Acquire(2, 2));
            Assert.AreEqual(1, RecordUploads());
        }

        [Test]
        public void FailedLaterUpdate_DoesNotReviveOverwrittenCommittedVersion()
        {
            Vector4 rect = Acquire(1);
            AcceptQueuedUpload();
            m_Atlas.CommitFrame();
            m_Atlas.BeginFrame();
            Acquire(2, 2);
            AcceptQueuedUpload();
            Acquire(3, 2);
            Assert.AreEqual(1, RecordUploads());
            FailCamera();
            Assert.IsFalse(m_Atlas.IsValid(Key), "queued version 2 already overwrites the committed version 1 block");
            Assert.AreEqual(rect, Acquire(1, 2));
            Assert.AreEqual(1, RecordUploads(), "version 1 must be produced again after its block was overwritten");
        }

        [TestCase(true), TestCase(false)]
        public void UncertainQueueAcceptance_InvalidatesOldVersionAtFrameCompletion(bool submitted)
        {
            Acquire(1);
            AcceptQueuedUpload();
            m_Atlas.CommitFrame();
            m_Atlas.BeginFrame();
            Acquire(2, 2);
            // Queue failure may occur after the GPU write is accepted but before OnQueued.
            // The camera catch must retain pending state instead of discarding this uncertain write.
            Assert.AreEqual(1, RecordUploads());
            m_Atlas.CameraFailed(true);
            if (submitted) m_Atlas.CommitFrame();
            else m_Atlas.RollbackPending();
            Assert.IsFalse(m_Atlas.IsValid(Key));
            m_Atlas.BeginFrame();
            Acquire(1, 3);
            Assert.AreEqual(1, RecordUploads());
        }

        [Test]
        public void CommittedTexture_ReuploadsWhenImageContentsChangeWithoutUpdateCount()
        {
            Acquire(1);
            AcceptQueuedUpload();
            m_Atlas.CommitFrame();
            m_Atlas.BeginFrame();
            m_Texture.imageContentsHash = new Hash128(1, 2, 3, 4);
            Acquire(1, 2);
            Assert.AreEqual(1, RecordUploads(), "asset reimport need not increment Texture.updateCount");
        }

        [Test]
        public void CommittedTexture_ReuploadsWhenSamplingFormatChangesWithoutUpdateCount()
        {
            Acquire(1);
            AcceptQueuedUpload();
            m_Atlas.CommitFrame();
            m_Atlas.BeginFrame();
            var srgb = new Texture2D(16, 16, TextureFormat.RGBA32, false, false);
            try
            {
                Assert.AreNotEqual(m_Texture.graphicsFormat, srgb.graphicsFormat);
                Assert.IsTrue(m_Atlas.Acquire(srgb, ECookieLayout.Projected, ECookieChannels.RGB,
                    TextureId, 1, 16, 16, 2, out _));
                Assert.AreEqual(1, RecordUploads(), "sRGB decoding changes the atlas contents");
            }
            finally { Object.DestroyImmediate(srgb); }
        }

        [Test]
        public void FailedContentChange_RetriesNewContentsAndPreservesUnwrittenOldContents()
        {
            Hash128 original = m_Texture.imageContentsHash;
            var changed = new Hash128(5, 6, 7, 8);
            Acquire(1);
            AcceptQueuedUpload();
            m_Atlas.CommitFrame();
            m_Atlas.BeginFrame();
            m_Texture.imageContentsHash = changed;
            Acquire(1, 2);
            Assert.AreEqual(1, RecordUploads());
            FailCamera();
            m_Texture.imageContentsHash = original;
            Acquire(1, 2);
            Assert.AreEqual(0, RecordUploads());
            m_Texture.imageContentsHash = changed;
            Acquire(1, 2);
            AcceptQueuedUpload();
            m_Atlas.CommitFrame();
            m_Atlas.BeginFrame();
            Acquire(1, 3);
            Assert.AreEqual(0, RecordUploads(), "the committed content state must be reused");
        }
    }
}
