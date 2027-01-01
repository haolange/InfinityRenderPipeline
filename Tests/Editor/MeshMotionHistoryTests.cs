using NUnit.Framework;
using Unity.Mathematics;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.MeshPipeline.Tests;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class MeshMotionHistoryTests
    {
        private ResourcePool m_Pool;
        private MeshWorld m_World;
        private readonly MeshMotionHistory m_A = new MeshMotionHistory();
        private readonly MeshMotionHistory m_B = new MeshMotionHistory();

        [SetUp]
        public void SetUp()
        {
            var shader = MeshTestUtility.LoadMeshDrawShader();
            m_Pool = new ResourcePool();
            m_World = new MeshWorld(m_Pool, shader, InfinityMeshPasses.all);
        }

        [TearDown]
        public void TearDown()
        {
            m_A.Clear(); m_B.Clear();
            m_World?.Dispose(); m_Pool?.Dispose();
            m_World = null; m_Pool = null;
        }

        private MeshEntityId Create(float x)
        {
            using (var update = m_World.BeginUpdate())
            {
                var id = MeshTestUtility.CreateEntity(update, new float3(x, 0, 0));
                update.Commit(); return id;
            }
        }

        private void Move(MeshEntityId id, float x)
            => m_World.WriteEntityPose(id, float4x4.Translate(new float3(x, 0, 0)), MeshTestUtility.Bound(new float3(x, 0, 0)));

        private void Remove(MeshEntityId id)
        {
            using (var update = m_World.BeginUpdate()) { update.RemoveEntity(id); update.Commit(); }
        }

        private MeshTransformVersion PrepareReference()
        {
            m_World.UpdateResidency();
            // These tests verify reference transactions only. GPU production is covered separately.
            var version = m_World.transformVersions.current; version.queued = true; return version;
        }

        [Test]
        public void SparseViews_RetainIndependentAcceptedReferences_ToSharedVersions()
        {
            var id = Create(0); var first = PrepareReference();
            m_A.Prepare(first, resetHistory: false); m_A.Commit();
            Move(id, 1); var second = PrepareReference(); m_B.Prepare(second, resetHistory: false); m_B.Commit();
            Move(id, 2); var third = PrepareReference();
            Assert.AreSame(first, m_A.Prepare(third, resetHistory: false).previous);
            Assert.AreSame(second, m_B.Prepare(third, resetHistory: false).previous);
            m_A.Commit();
            Assert.AreSame(third, m_A.accepted); Assert.AreSame(second, m_B.accepted);
            Assert.AreSame(third, m_B.Prepare(third, resetHistory: false).current);
        }

        [Test]
        public void FailedSubmission_LeavesAcceptedVersionUnchanged()
        {
            var id = Create(0); var first = PrepareReference(); m_A.Prepare(first, resetHistory: false); m_A.Commit();
            Move(id, 1); m_A.Prepare(PrepareReference(), resetHistory: false); m_A.Rollback();
            Assert.AreSame(first, m_A.accepted);
        }

        [Test]
        public void UnproducedVersion_CannotAdvanceViewHistory()
        {
            Create(0); m_World.UpdateResidency(); var version = m_World.transformVersions.current;
            m_A.Prepare(version, resetHistory: false); m_A.Commit();
            Assert.IsNull(m_A.accepted); Assert.AreEqual(1, version.references);
        }

        [Test]
        public void SubmitFailure_RequiresReproduction_AndRetainsDirtyPatches()
        {
            var id = Create(0); var first = PrepareReference(); first.submitted = true;
            m_A.Prepare(first, resetHistory: false); m_A.Commit();
            Move(id, 1); m_World.UpdateResidency(); var pending = m_World.transformVersions.current;
            pending.OnQueued(); m_A.Prepare(pending, resetHistory: false);
            m_World.transformVersions.RollbackUnsubmitted(); m_A.Rollback();
            Assert.IsFalse(pending.queued); Assert.IsTrue(first.queued);
            Assert.AreEqual(1, pending.changeCount); Assert.AreSame(first, m_A.accepted);
        }

        [Test]
        public void RepeatedPoseAndRolledBackStructure_DoNotPublishAVersion()
        {
            var id = Create(3); var first = PrepareReference(); ulong revision = m_World.transformRevision;
            Move(id, 3); m_World.UpdateResidency();
            Assert.AreEqual(revision, m_World.transformRevision); Assert.AreSame(first, m_World.transformVersions.current);
            using (var update = m_World.BeginUpdate())
            {
                MeshTestUtility.CreateEntity(update, new float3(5, 0, 0));
                Assert.AreNotEqual(revision, m_World.transformRevision, "Creation advances the revision inside the transaction.");
            }
            Assert.AreEqual(revision, m_World.transformRevision);
            m_World.UpdateResidency(); Assert.AreSame(first, m_World.transformVersions.current);
        }

        [Test]
        public void MobilityChange_OfAnUnmovedEntity_PublishesNoVersion()
        {
            var id = Create(3); var first = PrepareReference(); ulong revision = m_World.transformRevision;
            var bounds = new MeshEntityBounds(MeshTestUtility.Bound(float3.zero), 0.0f);
            var owner = new UnityEngine.GameObject("MeshMotionHistoryTests.Mobility") { hideFlags = UnityEngine.HideFlags.DontSave };
            try
            {
                owner.transform.position = new UnityEngine.Vector3(3, 0, 0);
                foreach (var dynamicTransform in new[] { owner.transform, null })
                {
                    using (var update = m_World.BeginUpdate())
                    {
                        update.SetEntityMobility(id, dynamicTransform, bounds);
                        update.Commit();
                    }
                    Assert.AreEqual(dynamicTransform != null, m_World.IsDynamic(id));
                    m_World.UpdateDynamicPoses();
                    Assert.AreEqual(revision, m_World.transformRevision, "Neither the pose nor the world box changed.");
                    Assert.DoesNotThrow(() => m_World.UpdateResidency());
                    Assert.AreSame(first, m_World.transformVersions.current);
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(owner);
            }
        }

        // The second residency update folds the pending version into a larger one; the disposed pool makes its allocation fail.
        [Test]
        public void FailedVersionAllocation_KeepsThePendingVersion()
        {
            Create(1); m_World.UpdateResidency();
            var pending = m_World.transformVersions.current; ulong revision = pending.revision; int changeCount = pending.changeCount;
            UnityEngine.GraphicsBuffer matrices = pending.matricesHandle.buffer, generations = pending.generationsHandle.buffer;
            while (m_World.entityHighWater <= matrices.count) Create(2);
            m_Pool.Dispose();
            for (int attempt = 0; attempt < 2; ++attempt)
            {
                Assert.Throws<System.ObjectDisposedException>(() => m_World.UpdateResidency(), "A retry must allocate again, not skip the version.");
                Assert.AreSame(pending, m_World.transformVersions.current);
                Assert.AreEqual(revision, pending.revision);
                Assert.AreEqual(changeCount, pending.changeCount);
                Assert.AreSame(matrices, pending.matricesHandle.buffer);
                Assert.AreSame(generations, pending.generationsHandle.buffer);
            }
        }

        [Test]
        public void ResidencyRejectsOpenTransaction_WithoutPublishingVersion()
        {
            using (var update = m_World.BeginUpdate())
            {
                MeshTestUtility.CreateEntity(update, float3.zero);
                Assert.Throws<System.InvalidOperationException>(() => m_World.UpdateResidency());
                Assert.IsNull(m_World.transformVersions.current);
            }
            Assert.DoesNotThrow(() => m_World.UpdateResidency());
        }

        [Test]
        public void SlotReuseAndGrowth_ProduceNewVersion_WithoutReplacingPinnedReferences()
        {
            var id = Create(3); var first = PrepareReference(); m_A.Prepare(first, resetHistory: false); m_A.Commit();
            Remove(id); var reused = Create(100);
            Assert.AreEqual(id.Index, reused.Index); Assert.AreNotEqual(id.Generation, reused.Generation);
            for (int i = 0; i < 20; ++i) Create(i);
            var next = PrepareReference();
            Assert.AreNotSame(first, next); Assert.AreSame(first, m_A.Prepare(next, resetHistory: false).previous);
            Assert.Greater(next.count, first.count);
        }

        [Test]
        public void WorldIdentityRejectsAnotherWorldsAcceptedVersion()
        {
            Create(1); var first = PrepareReference(); m_A.Prepare(first, resetHistory: false); m_A.Commit();
            var other = new MeshWorld(m_Pool, MeshTestUtility.LoadMeshDrawShader(), InfinityMeshPasses.all);
            try
            {
                other.UpdateResidency(); Assert.IsNull(m_A.Prepare(other.transformVersions.current, resetHistory: false).previous);
                m_A.Rollback();
            }
            finally { other.Dispose(); }
        }
    }
}
