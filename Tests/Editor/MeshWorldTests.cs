using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering.Pipeline;

namespace InfinityTech.Rendering.MeshPipeline.Tests
{
    public class MeshWorldTests
    {
        private static readonly MeshMaterialState s_Unrouted = MeshTestUtility.Unrouted;

        private struct ElementRecord
        {
            public int sectionIndex;
            public int materialIndex;
            public byte level;
        }

        private sealed class WorldSnapshot
        {
            public int entityCount, elementSetCount, setElementCount, sectionCount, materialCount;
            public int structuralRevision;
            public ulong transformRevision;
            public MeshEntityDesc desc;
            public int priority;
            public int elementSetIndex;
            public MeshLODChain lod;
            public readonly List<ElementRecord> elements = new List<ElementRecord>();
            public readonly List<MeshSection> sections = new List<MeshSection>();
            public readonly List<MeshMaterial> materials = new List<MeshMaterial>();
        }

        private static WorldSnapshot Capture(MeshWorld world, MeshEntityId entity)
        {
            var snapshot = new WorldSnapshot
            {
                entityCount = world.entityCount,
                elementSetCount = world.elementSetCount,
                setElementCount = world.setElementCount,
                sectionCount = world.sectionCount,
                materialCount = world.materialCount,
                structuralRevision = world.structuralRevision,
                transformRevision = world.transformRevision
            };
            Assert.IsTrue(world.TryGetEntity(entity, out MeshEntity record));
            snapshot.desc = record.desc;
            snapshot.priority = record.priority;
            snapshot.elementSetIndex = record.elementSetIndex;
            if (record.elementSetIndex >= 0)
            {
                MeshElementSet set = world.elementSets[record.elementSetIndex];
                snapshot.lod = set.lod;
                for (int i = 0; i < set.elementCount; ++i)
                {
                    MeshElementSetElement element = world.setElements[set.elementOffset + i];
                    snapshot.elements.Add(new ElementRecord { sectionIndex = element.sectionIndex, materialIndex = element.materialIndex, level = element.level });
                    snapshot.sections.Add(world.sections[element.sectionIndex]);
                    if (element.materialIndex >= 0)
                    {
                        snapshot.materials.Add(world.materials[element.materialIndex]);
                    }
                }
            }
            return snapshot;
        }

        private static void AssertEqual(WorldSnapshot expected, WorldSnapshot actual)
        {
            Assert.AreEqual(expected.entityCount, actual.entityCount, "entityCount");
            Assert.AreEqual(expected.elementSetCount, actual.elementSetCount, "elementSetCount");
            Assert.AreEqual(expected.setElementCount, actual.setElementCount, "setElementCount");
            Assert.AreEqual(expected.sectionCount, actual.sectionCount, "sectionCount");
            Assert.AreEqual(expected.materialCount, actual.materialCount, "materialCount");
            Assert.AreEqual(expected.structuralRevision, actual.structuralRevision, "structuralRevision");
            Assert.AreEqual(expected.transformRevision, actual.transformRevision, "transformRevision");
            Assert.AreEqual(expected.desc, actual.desc, "entity desc");
            Assert.AreEqual(expected.priority, actual.priority, "entity priority");
            Assert.AreEqual(expected.elementSetIndex, actual.elementSetIndex, "elementSetIndex");
            Assert.AreEqual(expected.lod, actual.lod, "lod chain");
            Assert.AreEqual(expected.elements.Count, actual.elements.Count, "set elements count");
            for (int i = 0; i < expected.elements.Count; ++i)
            {
                Assert.AreEqual(expected.elements[i].sectionIndex, actual.elements[i].sectionIndex);
                Assert.AreEqual(expected.elements[i].materialIndex, actual.elements[i].materialIndex);
                Assert.AreEqual(expected.elements[i].level, actual.elements[i].level);
            }
            for (int i = 0; i < expected.sections.Count; ++i)
                Assert.AreEqual(expected.sections[i].refCount, actual.sections[i].refCount, "section refCount");
            for (int i = 0; i < expected.materials.Count; ++i)
            {
                Assert.AreEqual(expected.materials[i].refCount, actual.materials[i].refCount, "material refCount");
                Assert.AreEqual(expected.materials[i].state, actual.materials[i].state, "material state");
            }
        }

        // Global illumination follows the static casters by the static grid's revision.
        [Test]
        public void ShadowAndIndirectFlagsOfAStaticEntity_AdvanceTheStaticGridRevision()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                const EMeshEntityFlags all = EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow | EMeshEntityFlags.AffectIndirect;
                MeshEntityId entity;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    entity = MeshTestUtility.CreateEntity(update, float3.zero);
                    update.SetEntityDesc(entity, MeshTestUtility.Desc(all));
                    update.Commit();
                }
                bool Advances(EMeshEntityFlags flags)
                {
                    int revision = world.staticGridRevision;
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        update.SetEntityDesc(entity, MeshTestUtility.Desc(flags));
                        update.Commit();
                    }
                    return world.staticGridRevision != revision;
                }
                Assert.IsTrue(Advances(all & ~EMeshEntityFlags.CastShadow));
                Assert.IsTrue(Advances(EMeshEntityFlags.Visible));
                Assert.IsFalse(Advances(EMeshEntityFlags.Visible | EMeshEntityFlags.ReceiveShadow), "Receiving shadows changes no caster.");
            }
        }

        [Test]
        public void Rollback_RestoresCountsSetsRevisionsAndLookups()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                MeshEntityId kept, removed;
                MeshElementSetId keptSet;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    kept = MeshTestUtility.CreateEntity(update, float3.zero);
                    keptSet = update.SetEntityElementSet(kept, MeshLODChain.Single, new[]
                    {
                        new MeshElementDesc { meshId = 100, submesh = 0, level = 0, materialId = 1, materialState = s_Unrouted },
                        new MeshElementDesc { meshId = 100, submesh = 1, level = 0, materialId = 2, materialState = s_Unrouted }
                    });
                    removed = MeshTestUtility.CreateEntity(update, new float3(2, 0, 0));
                    MeshTestUtility.SetSingleElement(update, removed, 100, 0, 1, s_Unrouted);
                    update.Commit();
                }
                Assert.IsTrue(world.TryGetElementSet(keptSet, out MeshElementSet beforeSet));
                WorldSnapshot before = Capture(world, kept);
                Assert.AreEqual(2, before.sections[0].refCount, "Two element sets reference (mesh 100, submesh 0).");

                MeshEntityId created;
                MeshElementSetId newSet;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    newSet = update.SetEntityElementSet(kept, MeshLODChain.Single, new[]
                    {
                        new MeshElementDesc { meshId = 300, submesh = 0, level = 0, materialId = 3, materialState = s_Unrouted }
                    });
                    update.SetEntityPriority(kept, 9);
                    update.SetEntityDesc(kept, MeshTestUtility.Desc(EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow, layerMask: 4));
                    update.SetMaterialState(1, new MeshMaterialState(InfinityMeshPasses.TranslucentQueueMax + 2, 0, 0, 0));
                    update.RemoveEntity(removed);
                    created = MeshTestUtility.CreateEntity(update, new float3(4, 0, 0));
                    MeshTestUtility.SetSingleElement(update, created, 100, 0, 1, s_Unrouted);

                    Assert.IsFalse(world.IsAlive(removed));
                    Assert.IsTrue(world.IsAlive(newSet));
                    Assert.AreEqual(before.sectionCount + 1, world.sectionCount);
                    Assert.AreNotEqual(before.structuralRevision, world.structuralRevision);
                    // Dispose without Commit rolls back.
                }

                AssertEqual(before, Capture(world, kept));
                Assert.IsTrue(world.IsAlive(removed), "Rollback revives a removed entity under its original id.");
                Assert.IsFalse(world.IsAlive(created));
                Assert.IsFalse(world.IsAlive(newSet));

                // Lookups follow restored tables: an identical descriptor deduplicates to the existing set, a rolled-back one is new.
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    MeshElementSetId matched = update.SetEntityElementSet(removed, MeshLODChain.Single, new[]
                    {
                        new MeshElementDesc { meshId = 100, submesh = 0, level = 0, materialId = 1, materialState = s_Unrouted },
                        new MeshElementDesc { meshId = 100, submesh = 1, level = 0, materialId = 2, materialState = s_Unrouted }
                    });
                    Assert.AreEqual(keptSet, matched);
                    MeshElementSetId fresh = update.SetEntityElementSet(kept, MeshLODChain.Single, new[]
                    {
                        new MeshElementDesc { meshId = 300, submesh = 0, level = 0, materialId = 3, materialState = s_Unrouted }
                    });
                    Assert.AreEqual(before.elementSetCount + 1, world.elementSetCount);
                    Assert.AreEqual(before.sectionCount + 1, world.sectionCount);
                    Assert.AreEqual(before.materialCount + 1, world.materialCount);
                    Assert.IsTrue(world.TryGetElementSet(fresh, out MeshElementSet freshSet));
                    Assert.AreEqual(1, freshSet.refCount);
                }
                AssertEqual(before, Capture(world, kept));
            }
        }

        [Test]
        public void Commit_ReclaimsSetsSectionsAndMaterialsWhoseLastReferenceWasReleased()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                MeshEntityId entity;
                MeshElementSetId firstSet;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    entity = MeshTestUtility.CreateEntity(update, float3.zero);
                    firstSet = MeshTestUtility.SetSingleElement(update, entity, 500, 0, 7, s_Unrouted);
                    update.Commit();
                }
                Assert.IsTrue(world.TryGetElementSet(firstSet, out MeshElementSet firstRecord));
                int firstMaterialIndex = world.setElements[firstRecord.elementOffset].materialIndex;
                var firstMaterialId = new MeshMaterialId((uint)firstMaterialIndex, 1u);

                MeshElementSetId secondSet;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    secondSet = MeshTestUtility.SetSingleElement(update, entity, 500, 0, 8, s_Unrouted);
                    update.Commit();
                }
                Assert.IsFalse(world.IsAlive(firstSet));
                Assert.IsTrue(world.IsAlive(secondSet));
                Assert.IsFalse(world.TryGetMaterial(firstMaterialId, out _));
                Assert.AreEqual(1, world.elementSetCount);
                Assert.AreEqual(1, world.materialCount);
                int secondMatIndex = world.setElements[world.elementSets[(int)secondSet.Index].elementOffset].materialIndex;
                Assert.AreEqual(8ul, world.materials[secondMatIndex].materialId);

                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.RemoveEntity(entity);
                    update.Commit();
                }
                Assert.AreEqual(0, world.elementSetCount);
                Assert.AreEqual(0, world.setElementCount);
                Assert.AreEqual(0, world.setElementHighWater);
                Assert.AreEqual(0, world.sectionCount);
                Assert.AreEqual(0, world.materialCount);
                Assert.IsFalse(world.IsAlive(secondSet));
            }
        }

        [Test]
        public void ElementSets_DeduplicateIdenticalEntities_ReclaimOnZeroRef_AndReuseSpans()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                var entities = new MeshEntityId[4];
                MeshElementSetId sharedSet, distinctSet;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    var desc = new[]
                    {
                        new MeshElementDesc { meshId = 100, submesh = 0, level = 0, materialId = 1, materialState = s_Unrouted },
                        new MeshElementDesc { meshId = 100, submesh = 1, level = 0, materialId = 2, materialState = s_Unrouted }
                    };
                    for (int i = 0; i < 3; ++i)
                    {
                        entities[i] = MeshTestUtility.CreateEntity(update, new float3(i, 0, 0));
                        MeshElementSetId assigned = update.SetEntityElementSet(entities[i], MeshLODChain.Single, desc);
                        Assert.AreEqual(update.SetEntityElementSet(entities[0], MeshLODChain.Single, desc), assigned);
                    }
                    sharedSet = world.GetEntityElementSet(entities[0]);
                    entities[3] = MeshTestUtility.CreateEntity(update, new float3(10, 0, 0));
                    distinctSet = MeshTestUtility.SetSingleElement(update, entities[3], 200, 0, 3, s_Unrouted);
                    update.Commit();
                }
                Assert.AreEqual(2, world.elementSetCount);
                Assert.AreEqual(3, world.setElementCount);
                Assert.AreEqual(3, world.setElementHighWater);
                Assert.AreEqual(3, world.elementSets[(int)sharedSet.Index].refCount);
                Assert.AreEqual(0, world.elementSets[(int)sharedSet.Index].elementOffset);
                Assert.AreEqual(2, world.elementSets[(int)distinctSet.Index].elementOffset);

                // Detaching all 3 entities from sharedSet frees [0, 2); allocating a 2-element set reuses span 0 cleanly.
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    for (int i = 0; i < 3; ++i) update.RemoveEntity(entities[i]);
                    update.Commit();
                }
                Assert.AreEqual(1, world.elementSetCount);
                Assert.AreEqual(1, world.setElementCount);
                Assert.AreEqual(3, world.setElementHighWater, "Span [2, 3) stays live at tail while [0, 2) sits in free list.");

                MeshElementSetId reusedSpanSet;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    MeshEntityId e = MeshTestUtility.CreateEntity(update, float3.zero);
                    reusedSpanSet = update.SetEntityElementSet(e, MeshLODChain.Single, new[]
                    {
                        new MeshElementDesc { meshId = 300, submesh = 0, level = 0, materialId = 4, materialState = s_Unrouted },
                        new MeshElementDesc { meshId = 300, submesh = 1, level = 0, materialId = 5, materialState = s_Unrouted }
                    });
                    // Rollback releases span [0, 2) back to the free list.
                }
                Assert.AreEqual(1, world.elementSetCount);

                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    MeshEntityId e = MeshTestUtility.CreateEntity(update, float3.zero);
                    reusedSpanSet = update.SetEntityElementSet(e, MeshLODChain.Single, new[]
                    {
                        new MeshElementDesc { meshId = 300, submesh = 0, level = 0, materialId = 4, materialState = s_Unrouted },
                        new MeshElementDesc { meshId = 300, submesh = 1, level = 0, materialId = 5, materialState = s_Unrouted }
                    });
                    update.Commit();
                }
                Assert.AreEqual(0, world.elementSets[(int)reusedSpanSet.Index].elementOffset, "Free span [0, 2) is reused without growing setElementHighWater.");
                Assert.AreEqual(3, world.setElementHighWater);
            }
        }

        [Test]
        public void SetMaterialState_UpdatesPassMembershipAcrossSharedEntities()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh mesh = fixture.Mesh(1);
                Material mat = fixture.Material(0, 0);
                ulong matId = MeshTestUtility.Id(mat);
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    for (int i = 0; i < 4; ++i)
                    {
                        MeshEntityId e = MeshTestUtility.CreateEntity(update, new float3(i, 0, 0));
                        MeshTestUtility.SetSingleElement(update, e, MeshTestUtility.Id(mesh), 0, matId, MeshTestUtility.StateOf(mat, 2000));
                    }
                    update.Commit();
                }
                MeshPassCache gbuffer = world.GetPassCache(InfinityMeshPasses.GBuffer);
                Assert.AreEqual(1, world.elementSetCount);
                Assert.AreEqual(4, gbuffer.memberEntityCount);
                Assert.AreEqual(4, gbuffer.maxInstanceCount);

                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.SetMaterialState(matId, MeshTestUtility.StateOf(mat, 3500));
                    update.Commit();
                }
                Assert.AreEqual(0, gbuffer.memberEntityCount);
                Assert.AreEqual(0, gbuffer.maxInstanceCount);
                Assert.AreEqual(0, gbuffer.commandCount);

                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.SetMaterialState(matId, MeshTestUtility.StateOf(mat, 2000));
                    update.Commit();
                }
                Assert.AreEqual(4, gbuffer.memberEntityCount);
                Assert.AreEqual(4, gbuffer.maxInstanceCount);
            }
        }

        [Test]
        public void EntityIds_NeverAliasAcrossRollbackAndSlotReuse()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                MeshEntityId rolledBack;
                using (MeshWorldUpdate update = world.BeginUpdate()) rolledBack = MeshTestUtility.CreateEntity(update, float3.zero);
                Assert.AreEqual(1u, rolledBack.Generation & 1u, "Live generations are odd.");
                Assert.IsFalse(world.IsAlive(rolledBack));

                MeshEntityId reused;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    reused = MeshTestUtility.CreateEntity(update, float3.zero);
                    update.Commit();
                }
                Assert.AreEqual(rolledBack.Index, reused.Index, "Rollback returns an allocated slot to the free list.");
                Assert.AreNotEqual(rolledBack.Generation, reused.Generation);
                Assert.IsFalse(world.IsAlive(rolledBack));
                Assert.IsTrue(world.IsAlive(reused));

                MeshEntityId other;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.RemoveEntity(reused);
                    other = MeshTestUtility.CreateEntity(update, float3.zero);
                    Assert.AreNotEqual(reused.Index, other.Index, "A slot killed inside a transaction is reclaimed only at commit.");
                }
                Assert.IsTrue(world.IsAlive(reused));
                Assert.IsFalse(world.IsAlive(other));

                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.RemoveEntity(reused);
                    update.Commit();
                }
                Assert.IsFalse(world.TryGetEntity(reused, out _));
                Assert.IsFalse(world.TryGetPose(reused, out _, out _));

                MeshEntityId next;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    next = MeshTestUtility.CreateEntity(update, float3.zero);
                    Assert.Throws<ArgumentException>(() => update.RemoveEntity(reused));
                    Assert.Throws<ArgumentException>(() => MeshTestUtility.SetSingleElement(update, reused, 100, 0, 0, s_Unrouted));
                    Assert.Throws<ArgumentException>(() => update.SetEntityDesc(other, MeshTestUtility.Desc()));
                    update.Commit();
                }
                Assert.AreEqual(reused.Index, next.Index);
                Assert.Greater(next.Generation, reused.Generation);
                Assert.IsFalse(world.IsAlive(reused));
                Assert.IsTrue(world.IsAlive(next));
            }
        }

        [Test]
        public void Lease_CannotEditOrCancelAnotherTransaction()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                MeshWorldUpdate first = world.BeginUpdate();
                MeshWorldUpdate copy = first;
                first.Commit();
                using (MeshWorldUpdate current = world.BeginUpdate())
                {
                    Assert.Throws<InvalidOperationException>(() => MeshTestUtility.CreateEntity(copy, float3.zero));
                    copy.Dispose();
                    Assert.Throws<InvalidOperationException>(() => world.BeginUpdate(), "One transaction at a time.");
                    MeshTestUtility.CreateEntity(current, float3.zero);
                    current.Commit();
                }
                Assert.AreEqual(1, world.entityCount);

                MeshWorldUpdate transaction = world.BeginUpdate();
                MeshWorldUpdate duplicate = transaction;
                MeshTestUtility.CreateEntity(transaction, float3.zero);
                duplicate.Dispose();
                Assert.AreEqual(1, world.entityCount, "Either copy of the lease rolls the transaction back.");
                using (MeshWorldUpdate next = world.BeginUpdate())
                {
                    MeshTestUtility.CreateEntity(next, float3.zero);
                    transaction.Dispose();
                    next.Commit();
                }
                Assert.AreEqual(2, world.entityCount, "A closed lease cannot roll back the transaction that followed it.");
                Assert.Throws<InvalidOperationException>(() => transaction.Commit());
                Assert.Throws<InvalidOperationException>(() => default(MeshWorldUpdate).Commit());
                Assert.DoesNotThrow(() => default(MeshWorldUpdate).Dispose());
            }
        }

        [Test]
        public void Poses_AreWrittenOutsideTransactions_AndDirtyOnlyTheirPages()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                var ids = new MeshEntityId[130];
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    for (int i = 0; i < ids.Length; ++i) ids[i] = MeshTestUtility.CreateEntity(update, new float3(i, 0, 0));
                    update.Commit();
                }
                world.UpdateResidency();
                // Treat the first version as produced so the next one holds only its own dirty pages.
                world.transformVersions.current.queued = true;
                ulong transformRevision = world.transformRevision;
                int structuralRevision = world.structuralRevision;

                Assert.IsTrue(world.TryGetPose(ids[0], out float4x4 unchanged, out BoundingBox unchangedBound));
                world.WriteEntityPose(ids[0], unchanged, unchangedBound);
                Assert.AreEqual(transformRevision, world.transformRevision, "Rewriting the current pose is not a change.");

                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    Assert.Throws<InvalidOperationException>(() => world.WriteEntityPose(ids[0], float4x4.identity, default));
                    Assert.Throws<InvalidOperationException>(() => world.UpdateDynamicPoses());
                }

                float4x4 moved = float4x4.Translate(new float3(0, 5, 0));
                BoundingBox movedBound = MeshTestUtility.Bound(new float3(0, 5, 0));
                world.WriteEntityPose(ids[0], moved, movedBound);
                world.WriteEntityPose(ids[129], float4x4.Translate(new float3(129, 5, 0)), MeshTestUtility.Bound(new float3(129, 5, 0)));
                Assert.Greater(world.transformRevision, transformRevision);
                Assert.AreEqual(structuralRevision, world.structuralRevision, "A pose is not a structural edit.");

                using (MeshWorldUpdate update = world.BeginUpdate())
                    update.SetEntityDesc(ids[0], MeshTestUtility.Desc(EMeshEntityFlags.None));
                Assert.IsTrue(world.TryGetPose(ids[0], out float4x4 kept, out BoundingBox keptBound));
                Assert.IsTrue(kept.Equals(moved), "Poses do not take part in undo.");
                Assert.AreEqual(movedBound, keptBound);

                var runs = new NativeList<int2>(4, Allocator.Temp);
                try
                {
                    world.CollectTransformDirtyRuns(runs);
                    CollectionAssert.AreEqual(new[] { new int2(0, 64), new int2(128, 130) }, runs.AsArray().ToArray());
                    world.CollectEntityDirtyRuns(runs);
                    CollectionAssert.AreEqual(new[] { new int2(0, 64), new int2(128, 130) }, runs.AsArray().ToArray());
                }
                finally { runs.Dispose(); }

                world.UpdateResidency();
                MeshTransformVersion version = world.transformVersions.current;
                Assert.AreEqual(64 + 2, version.changeCount, "Only the two dirty pages are patched.");
                long uploaded = world.stats.uploadedBytes;
                world.UpdateResidency();
                Assert.AreSame(version, world.transformVersions.current);
                Assert.AreEqual(uploaded, world.stats.uploadedBytes, "Residency without edits uploads nothing.");
            }
        }

        [Test]
        public void RepeatedPoseWrites_AllocateNoManagedMemoryAfterWarmup()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                MeshEntityId entity;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    entity = MeshTestUtility.CreateEntity(update, float3.zero);
                    update.Commit();
                }
                for (int i = 0; i < 8; ++i) world.WriteEntityPose(entity, float4x4.Translate(new float3(i, 0, 0)), MeshTestUtility.Bound(new float3(i, 0, 0)));
                using var allocations = new ProfilerRecorder(ProfilerCategory.Memory, "GC.Alloc", 1,
                    ProfilerRecorderOptions.CollectOnlyOnCurrentThread | ProfilerRecorderOptions.SumAllSamplesInFrame);
                allocations.Start();
                var calibration = new byte[1024];
                allocations.Stop();
                GC.KeepAlive(calibration);
                Assert.Greater(allocations.GetSample(0).Count, 0, "The allocation recorder must observe a known allocation.");
                allocations.Reset();
                allocations.Start();
                for (int i = 0; i < 512; ++i) world.WriteEntityPose(entity, float4x4.Translate(new float3(i, 1, 0)), MeshTestUtility.Bound(new float3(i, 1, 0)));
                allocations.Stop();
                Assert.AreEqual(0, allocations.Count == 0 ? 0 : allocations.GetSample(0).Count);
            }
        }

        [Test]
        public void ResidencyScratch_SecondUpdateAllocatesNothing()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                MeshEntityId entity;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    entity = MeshTestUtility.CreateEntity(update, float3.zero);
                    update.Commit();
                }
                world.UpdateResidency();
                MeshTransformVersion version = world.transformVersions.current;
                long before = GC.GetAllocatedBytesForCurrentThread();
                world.UpdateResidency();
                Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
                Assert.AreSame(version, world.transformVersions.current, "A static world does not build another transform version.");

                world.WriteEntityPose(entity, float4x4.Translate(new float3(1, 0, 0)), MeshTestUtility.Bound(new float3(1, 0, 0)));
                world.UpdateResidency();
                world.WriteEntityPose(entity, float4x4.Translate(new float3(2, 0, 0)), MeshTestUtility.Bound(new float3(2, 0, 0)));
                before = GC.GetAllocatedBytesForCurrentThread();
                world.UpdateResidency();
                Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
                MeshTransformVersion current = world.transformVersions.current;
                bool found = false;
                for (int i = 0; i < current.changeCount; ++i)
                {
                    if (current.changes[i].index == (uint)entity.Index)
                    {
                        found = true;
                    }
                }
                Assert.IsTrue(found, "The second pose stays in the reused patch array.");
            }
        }

        [Test]
        public void DynamicEntities_RegisterAtCommit_AndReadTheirTransformEachUpdate()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                GameObject owner = fixture.Own(new GameObject("MeshWorldTests.Dynamic") { hideFlags = HideFlags.DontSave });
                owner.transform.position = new Vector3(1, 2, 3);
                var bounds = new MeshEntityBounds(new BoundingBox(float3.zero, new float3(0.5f)), 0.0f);
                MeshEntityId entity;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    entity = MeshTestUtility.CreateEntity(update, float3.zero);
                    update.SetEntityMobility(entity, owner.transform, bounds);
                    Assert.IsFalse(world.IsDynamic(entity), "Mobility is published at commit.");
                    update.Commit();
                }
                Assert.IsTrue(world.IsDynamic(entity));
                Assert.AreEqual(1, world.dynamicEntityCount);

                ulong revision = world.transformRevision;
                world.UpdateDynamicPoses();
                Assert.Greater(world.transformRevision, revision);
                Assert.IsTrue(world.TryGetPose(entity, out float4x4 matrix, out BoundingBox worldBounds));
                Assert.AreEqual(new float3(1, 2, 3), matrix.c3.xyz);
                Assert.AreEqual(new float3(1, 2, 3), worldBounds.center);
                Assert.AreEqual(bounds.local.extents, worldBounds.extents);

                revision = world.transformRevision;
                world.UpdateDynamicPoses();
                Assert.AreEqual(revision, world.transformRevision, "An unchanged transform is not a pose change.");

                using (MeshWorldUpdate update = world.BeginUpdate()) update.SetEntityMobility(entity, null, bounds);
                Assert.IsTrue(world.IsDynamic(entity), "A rolled-back mobility change is discarded.");

                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.RemoveEntity(entity);
                    update.Commit();
                }
                Assert.AreEqual(0, world.dynamicEntityCount);
            }
        }

        [Test]
        public void WorldMargin_GrowsTheTransformedBox_AtAnyScale()
        {
            var bounds = new MeshEntityBounds(new BoundingBox(new float3(0, 1, 0), new float3(0.5f, 1.0f, 0.5f)), 0.75f);
            BoundingBox shrunk = bounds.ToWorld(float4x4.TRS(new float3(4, 0, 0), quaternion.RotateY(0.6f), new float3(0.01f, 2.0f, 0.5f)));
            BoundingBox unscaled = bounds.ToWorld(float4x4.TRS(new float3(4, 0, 0), quaternion.RotateY(0.6f), new float3(1.0f)));
            BoundingBox bare = BoundingBox.Transform(bounds.local, float4x4.TRS(new float3(4, 0, 0), quaternion.RotateY(0.6f), new float3(0.01f, 2.0f, 0.5f)));
            Assert.AreEqual(bare.center, shrunk.center);
            Assert.That(math.cmax(math.abs(shrunk.extents - bare.extents - 0.75f)), Is.LessThan(1e-5f), "every world axis grows by the margin, however thin the scale");
            Assert.That(math.cmin(unscaled.extents), Is.GreaterThanOrEqualTo(0.75f + 0.5f - 1e-5f));
        }

        [Test]
        public void DynamicEntity_TakesAChangedMargin_WithoutATransformChange()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                GameObject owner = fixture.Own(new GameObject("MeshWorldTests.Margin") { hideFlags = HideFlags.DontSave });
                owner.transform.position = new Vector3(1, 2, 3);
                var local = new BoundingBox(float3.zero, new float3(0.5f));
                MeshEntityId entity;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    entity = MeshTestUtility.CreateEntity(update, float3.zero);
                    update.SetEntityMobility(entity, owner.transform, new MeshEntityBounds(local, 0.0f));
                    update.Commit();
                }
                world.UpdateDynamicPoses();

                ulong revision = world.transformRevision;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.SetEntityMobility(entity, owner.transform, new MeshEntityBounds(local, 2.0f));
                    update.Commit();
                }
                Assert.Greater(world.transformRevision, revision, "the world box changed");
                Assert.IsTrue(world.TryGetPose(entity, out float4x4 _, out BoundingBox worldBounds));
                Assert.AreEqual(new float3(1, 2, 3), worldBounds.center);
                Assert.AreEqual(new float3(2.5f), worldBounds.extents, "the margin applies at the transform already read");

                revision = world.transformRevision;
                world.UpdateDynamicPoses();
                Assert.AreEqual(revision, world.transformRevision, "an unchanged transform is still not a pose change");
            }
        }

        [Test]
        public void ResolveMeshBackend_FollowsDiagnosticsThenDebuggerThenAsset()
        {
            Assert.AreEqual(EMeshDrawBackendPolicy.CPUDirect, InfinityRenderPipelineBase.ResolveMeshBackend(null, EMeshDrawBackendPolicy.CPUDirect, EMeshDrawBackendPolicy.GPUIndirect), "The debugger precedes the asset.");
            Assert.AreEqual(EMeshDrawBackendPolicy.GPUIndirect, InfinityRenderPipelineBase.ResolveMeshBackend(EMeshDrawBackendPolicy.GPUIndirect, EMeshDrawBackendPolicy.CPUDirect, EMeshDrawBackendPolicy.CPUDirect), "A diagnostics override precedes the debugger.");
            Assert.AreEqual(EMeshDrawBackendPolicy.Auto, InfinityRenderPipelineBase.ResolveMeshBackend(null, null, EMeshDrawBackendPolicy.Auto));
        }

        [Test]
        public void SelectBackend_FollowsRequestAndCapability_AndRecordsBackToFrontPassesOnCpu()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                EMeshDrawBackendPolicy indirect = world.gpuBackend.isSupported ? EMeshDrawBackendPolicy.GPUIndirect : EMeshDrawBackendPolicy.CPUDirect;
                Assert.AreEqual(indirect, world.SelectBackend(InfinityMeshPasses.GBuffer, EMeshDrawBackendPolicy.GPUIndirect));
                Assert.AreEqual(EMeshDrawBackendPolicy.CPUDirect, world.SelectBackend(InfinityMeshPasses.TranslucentT0, EMeshDrawBackendPolicy.GPUIndirect),
                    "Strict back-to-front order is a CPU sort; the GPU append does not keep it.");
                Assert.AreEqual(indirect, world.SelectBackend(InfinityMeshPasses.TranslucentDepth, EMeshDrawBackendPolicy.GPUIndirect), "Translucent depth follows device capability.");
                Assert.AreEqual(indirect, world.SelectBackend(EMeshSortKey.State, EMeshDrawBackendPolicy.GPUIndirect));
                Assert.AreEqual(EMeshDrawBackendPolicy.CPUDirect, world.SelectBackend(EMeshSortKey.TranslucentColor, EMeshDrawBackendPolicy.GPUIndirect));
                Assert.AreEqual(EMeshDrawBackendPolicy.CPUDirect, world.SelectBackend(InfinityMeshPasses.GBuffer, EMeshDrawBackendPolicy.CPUDirect));
                Assert.AreEqual(indirect, world.SelectBackend(InfinityMeshPasses.GBuffer, EMeshDrawBackendPolicy.Auto), "Auto follows device capability.");
                Assert.AreEqual(EMeshDrawBackendPolicy.CPUDirect, world.SelectBackend(InfinityMeshPasses.TranslucentT0, EMeshDrawBackendPolicy.Auto));
            }
        }
    }
}
