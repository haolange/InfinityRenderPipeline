using NUnit.Framework;
using UnityEngine;
using InfinityTech.Rendering.Reflection;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class ReflectionProbeTransactionTests
    {
        private Cubemap m_Texture;
        private ResourcePool m_Pool;
        private ReflectionProbeAtlas m_Atlas;
        private const ulong TextureId = 17;
        private static ProbeCubeKey Key => new ProbeCubeKey(7, TextureId);

        [SetUp]
        public void SetUp()
        {
            m_Texture = new Cubemap(16, TextureFormat.RGBAHalf, true);
            m_Pool = new ResourcePool();
            m_Atlas = new ReflectionProbeAtlas(m_Pool);
            m_Atlas.Configure(32, 2);
            m_Atlas.BeginFrame();
        }

        [TearDown]
        public void TearDown()
        {
            try { m_Atlas.Dispose(); }
            finally { m_Pool.Dispose(); Object.DestroyImmediate(m_Texture); }
        }

        private int Acquire(uint version, int frame = 1, bool realtime = false)
        {
            Assert.IsTrue(m_Atlas.Acquire(Key, m_Texture, version, realtime, false, frame, out int slot));
            return slot;
        }

        // A camera's filter pass records the queued filters (TakeUploads): how many it runs.
        private int RecordUploads()
        {
            m_Atlas.TakeUploads(out _, out int count);
            return count;
        }

        // The pass records one filter and reaches the queue: its observer marks the recorded filters produced.
        private void AcceptQueuedUpload()
        {
            Assert.AreEqual(1, RecordUploads());
            m_Atlas.MarkRecordedProduced();
        }

        // The camera fails before its pass reaches the queue.
        private void FailCamera() => m_Atlas.GraphFailed(false);

        [Test]
        public void FailedCamera_RequeuesConsumedUnacceptedUploadInSameFrame()
        {
            int slot = Acquire(1);
            Assert.AreEqual(1, RecordUploads());
            FailCamera();
            Assert.IsFalse(m_Atlas.IsValid(Key));
            Assert.AreEqual(slot, Acquire(1));
            Assert.AreEqual(1, RecordUploads(), "the next camera must produce the missing version");
        }

        [Test]
        public void FailedCamera_PreservesAcceptedProductionForSecondCamera()
        {
            int slot = Acquire(1);
            AcceptQueuedUpload();
            FailCamera();
            Assert.AreEqual(slot, Acquire(1));
            Assert.AreEqual(0, RecordUploads());
            m_Atlas.CommitFrame();
            Assert.IsTrue(m_Atlas.IsValid(Key));
        }

        [Test]
        public void SharedProbe_DeduplicatesUnrecordedUploadWithinCamera()
        {
            int slot = Acquire(1);
            Assert.AreEqual(slot, Acquire(1));
            Assert.AreEqual(1, RecordUploads());
        }

        [Test]
        public void SecondCamera_OnlyFiltersNewlyVisibleRealtimeProbe()
        {
            int firstSlot = Acquire(1, realtime: true);
            AcceptQueuedUpload();

            Assert.AreEqual(firstSlot, Acquire(1, realtime: true));
            var secondKey = new ProbeCubeKey(8, TextureId);
            Assert.IsTrue(m_Atlas.Acquire(secondKey, m_Texture, 1, true, false, 1, out int secondSlot));
            Assert.AreNotEqual(firstSlot, secondSlot);
            Assert.IsTrue(m_Atlas.TakeUploads(out ProbeCubeUpload[] uploads, out int count));
            Assert.AreEqual(1, count);
            Assert.AreEqual(secondKey, uploads[0].key);
            m_Atlas.MarkRecordedProduced();
            m_Atlas.CommitFrame();
            Assert.IsTrue(m_Atlas.IsValid(Key));
            Assert.IsTrue(m_Atlas.IsValid(secondKey));
        }

        [Test]
        public void Discard_RemovesUnrecordedUploadsButKeepsOtherAcceptedSlots()
        {
            Acquire(1);
            AcceptQueuedUpload();
            const ulong secondId = 18;
            var secondKey = new ProbeCubeKey(8, secondId);
            Assert.IsTrue(m_Atlas.Acquire(secondKey, m_Texture, 1, false, false, 1, out _));
            // The camera fails before recording the second filter: it leaves the queue, and the next camera queues it again.
            FailCamera();
            Assert.AreEqual(0, RecordUploads(), "the failed camera's unrecorded filter leaves the queue");
            Assert.IsTrue(m_Atlas.Acquire(secondKey, m_Texture, 1, false, false, 1, out _));
            Assert.AreEqual(1, RecordUploads());
            m_Atlas.CommitFrame();
            Assert.IsTrue(m_Atlas.IsValid(Key));
            Assert.IsFalse(m_Atlas.IsValid(secondKey));
        }

        [Test]
        public void FailedUpdate_PreservesCommittedVersionAndRetriesNewVersion()
        {
            int slot = Acquire(1);
            AcceptQueuedUpload();
            m_Atlas.CommitFrame();
            m_Atlas.BeginFrame();
            Acquire(2, 2);
            Assert.AreEqual(1, RecordUploads());
            FailCamera();
            Assert.IsTrue(m_Atlas.IsValid(Key), "the unqueued update did not overwrite committed contents");
            Assert.AreEqual(slot, Acquire(1, 2));
            Assert.AreEqual(0, RecordUploads());
            Assert.AreEqual(slot, Acquire(2, 2));
            Assert.AreEqual(1, RecordUploads());
        }

        [Test]
        public void FailedLaterUpdate_DoesNotReviveOverwrittenCommittedVersion()
        {
            int slot = Acquire(1);
            AcceptQueuedUpload();
            m_Atlas.CommitFrame();
            m_Atlas.BeginFrame();
            Acquire(2, 2);
            AcceptQueuedUpload();
            Acquire(3, 2);
            Assert.AreEqual(1, RecordUploads());
            FailCamera();
            Assert.IsFalse(m_Atlas.IsValid(Key), "queued version 2 already overwrites the committed version 1 slot");
            Assert.AreEqual(slot, Acquire(1, 2));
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
            m_Atlas.GraphFailed(true);
            if (submitted) m_Atlas.CommitFrame();
            else m_Atlas.RollbackPending();
            Assert.IsFalse(m_Atlas.IsValid(Key));
            m_Atlas.BeginFrame();
            Acquire(1, 3);
            Assert.AreEqual(1, RecordUploads());
        }

        [Test]
        public void RealtimeProbe_FiltersOncePerFrameButAgainForChangedVersion()
        {
            Acquire(1, 1, true);
            AcceptQueuedUpload();
            Acquire(1, 1, true);
            Assert.AreEqual(0, RecordUploads());
            Acquire(2, 1, true);
            AcceptQueuedUpload();
            m_Atlas.CommitFrame();
            m_Atlas.BeginFrame();
            Acquire(2, 2, true);
            Assert.AreEqual(1, RecordUploads());
        }
        [Test]
        public void CommittedCube_ReimportsWithChangedSamplingFormatAtSameVersion()
        {
            Acquire(1);
            AcceptQueuedUpload();
            m_Atlas.CommitFrame();
            m_Atlas.BeginFrame();
            var changed = new Cubemap(16, TextureFormat.RGBA32, true);
            try
            {
                Assert.AreNotEqual(m_Texture.graphicsFormat, changed.graphicsFormat);
                Assert.IsTrue(m_Atlas.Acquire(Key, changed, 1, false, false, 2, out _));
                AcceptQueuedUpload();
                m_Atlas.CommitFrame();
                m_Atlas.BeginFrame();
                Assert.IsTrue(m_Atlas.Acquire(Key, changed, 1, false, false, 3, out _));
                Assert.AreEqual(0, RecordUploads());
            }
            finally { Object.DestroyImmediate(changed); }
        }

        [Test]
        public void FailedContentChange_PreservesUnwrittenContentsAndRetriesChangedHash()
        {
            Hash128 original = m_Texture.imageContentsHash;
            Hash128 changed = new Hash128(1, 2, 3, 4);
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
            Assert.AreEqual(0, RecordUploads());
        }
    }
}
