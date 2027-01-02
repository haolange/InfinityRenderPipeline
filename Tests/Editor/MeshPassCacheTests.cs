using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using InfinityTech.Rendering.Pipeline;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.MeshPipeline.Tests
{
    public class MeshPassCacheTests
    {
        private static bool ExpectedElement(MeshWorld world, in MeshPassDesc desc, in MeshElementSetElement element, out MeshDrawCommandKey key)
        {
            key = default;
            if (element.materialIndex < 0) return false;
            MeshMaterialState state = world.materials[element.materialIndex].state;
            if (!MaterialRouteUtility.RouteEnablesPass(state.route, state.stage, desc.lightMode, state.emissive != 0)) return false;
            if (state.renderQueue < desc.queueMin || state.renderQueue > desc.queueMax) return false;
            key = new MeshDrawCommandKey(element.sectionIndex, element.materialIndex);
            return true;
        }

        private static Dictionary<MeshDrawCommandKey, int> LiveCommandRefCounts(MeshPassCache cache)
        {
            var result = new Dictionary<MeshDrawCommandKey, int>();
            NativeArray<MeshDrawCommand> commands = cache.commands;
            for (int i = 0; i < commands.Length; ++i)
                if (commands[i].refCount > 0) result.Add(commands[i].key, commands[i].refCount);
            return result;
        }

        private static void AssertMatchesRule(MeshWorld world, MeshPassCache cache)
        {
            var eligibleCounts = new Dictionary<int, int>();
            for (int e = 0; e < world.entityHighWater; ++e)
            {
                if (!world.IsEntitySlotLive(e)) continue;
                MeshEntity entity = world.entities[e];
                if (entity.elementSetIndex >= 0 && (entity.desc.flags & cache.desc.requireEntityFlags) == cache.desc.requireEntityFlags)
                {
                    eligibleCounts[entity.elementSetIndex] = eligibleCounts.TryGetValue(entity.elementSetIndex, out int count) ? count + 1 : 1;
                }
            }

            var expectedSetTotal = new Dictionary<int, int>();
            var expectedSetFading = new Dictionary<int, int>();
            var expectedSetHasAny = new Dictionary<int, bool>();
            NativeArray<int> elemToCmd = cache.elementToCommand;

            for (int s = 0; s < world.elementSetHighWater; ++s)
            {
                if (!world.IsElementSetSlotLive(s) || world.elementSets[s].refCount <= 0) continue;
                MeshElementSet set = world.elementSets[s];
                bool hasEligibleEntity = eligibleCounts.TryGetValue(s, out int eligible) && eligible > 0;
                var perLevel = new int[set.lod.count];
                for (int i = 0; i < set.elementCount; ++i)
                {
                    int globalElem = set.elementOffset + i;
                    MeshElementSetElement element = world.setElements[globalElem];
                    MeshDrawCommandKey key = default;
                    bool expected = hasEligibleEntity && ExpectedElement(world, cache.desc, element, out key);
                    int cmd = globalElem < elemToCmd.Length ? elemToCmd[globalElem] : MeshPassCache.NoCommand;
                    Assert.AreEqual(expected, cmd != MeshPassCache.NoCommand, $"{cache.desc}: set {s} elem {i}");
                    if (!expected) continue;
                    Assert.AreEqual(key, cache.commands[cmd].key, $"{cache.desc}: command of set {s} elem {i}");
                    perLevel[element.level]++;
                }
                int maxStable = 0;
                for (int l = 0; l < set.lod.count; ++l) maxStable = math.max(maxStable, perLevel[l]);
                bool canFade = cache.desc.ditherLODTransitions && set.lod.hasFadeBand && maxStable > 0;
                int maxFading = 0;
                if (canFade)
                {
                    for (int l = 0; l < set.lod.count; ++l)
                        maxFading = math.max(maxFading, perLevel[l] + (l + 1 < set.lod.count ? perLevel[l + 1] : 0));
                }
                expectedSetHasAny[s] = maxStable > 0;
                expectedSetTotal[s] = canFade ? math.max(maxStable, maxFading) : maxStable;
                expectedSetFading[s] = maxFading;
            }

            int expectedMemberEntities = 0, expectedMaxInstances = 0, expectedMaxFading = 0;
            for (int e = 0; e < world.entityHighWater; ++e)
            {
                bool expectedMember = false;
                if (world.IsEntitySlotLive(e))
                {
                    MeshEntity entity = world.entities[e];
                    if (entity.elementSetIndex >= 0
                        && (entity.desc.flags & cache.desc.requireEntityFlags) == cache.desc.requireEntityFlags
                        && expectedSetHasAny.TryGetValue(entity.elementSetIndex, out bool hasAny) && hasAny)
                    {
                        expectedMember = true;
                        expectedMemberEntities++;
                        expectedMaxInstances += expectedSetTotal[entity.elementSetIndex];
                        expectedMaxFading += expectedSetFading[entity.elementSetIndex];
                    }
                }
                bool actualMember = world.IsEntitySlotLive(e) && cache.IsMember(world.entities[e]);
                Assert.AreEqual(expectedMember, actualMember, $"{cache.desc}: entity {e} membership");
            }

            Assert.AreEqual(expectedMemberEntities, cache.memberEntityCount, $"{cache.desc}: memberEntityCount");
            Assert.AreEqual(expectedMaxInstances, cache.maxInstanceCount, $"{cache.desc}: maxInstanceCount");
            Assert.AreEqual(expectedMaxFading, cache.maxFadingInstanceCount, $"{cache.desc}: maxFadingInstanceCount");
        }

        private static void AssertSameContent(MeshWorld world, MeshPassCache incremental, MeshPassCache fresh)
        {
            AssertMatchesRule(world, incremental);
            AssertMatchesRule(world, fresh);
            Assert.AreEqual(fresh.commandCount, incremental.commandCount, $"{incremental.desc}: commandCount");
            Assert.AreEqual(fresh.memberEntityCount, incremental.memberEntityCount, $"{incremental.desc}: memberEntityCount");
            Assert.AreEqual(fresh.maxInstanceCount, incremental.maxInstanceCount, $"{incremental.desc}: maxInstanceCount");
            Assert.AreEqual(fresh.maxFadingInstanceCount, incremental.maxFadingInstanceCount, $"{incremental.desc}: maxFadingInstanceCount");
            CollectionAssert.AreEquivalent(LiveCommandRefCounts(fresh), LiveCommandRefCounts(incremental), $"{incremental.desc}: command references");
        }

        [Test]
        public void Membership_FollowsRouteQueueAndRequiredFlags_NotViewMasks()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh mesh = fixture.Mesh(1);
                Material deferred = fixture.Material(0, 0);
                Material forward = fixture.Material(1, 0);
                Material translucent = fixture.Material(0, 2);
                Material late = fixture.Material(0, 0);
                ulong meshId = MeshTestUtility.Id(mesh);
                ulong lateId = MeshTestUtility.Id(late);
                var entities = new MeshEntityId[8];
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    entities[0] = MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.Visible);
                    MeshTestUtility.SetSingleElement(update, entities[0], meshId, 0, MeshTestUtility.Id(deferred), MeshTestUtility.StateOf(deferred));
                    entities[1] = MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow | EMeshEntityFlags.ObjectMotion);
                    MeshTestUtility.SetSingleElement(update, entities[1], meshId, 0, MeshTestUtility.Id(forward), MeshTestUtility.StateOf(forward));
                    entities[2] = MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow);
                    MeshTestUtility.SetSingleElement(update, entities[2], meshId, 0, MeshTestUtility.Id(translucent), MeshTestUtility.StateOf(translucent));
                    entities[3] = MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.Visible);
                    MeshTestUtility.SetSingleElement(update, entities[3], meshId, 0, lateId, MeshTestUtility.StateOf(late, 3500));
                    entities[4] = MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.Visible);
                    MeshTestUtility.SetSingleElement(update, entities[4], meshId, 0, 0, default);
                    // View masks and the Visible flag belong to visibility, not to pass membership.
                    entities[5] = MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.None, layerMask: 0, renderingLayerMask: 0, sceneCullingMask: 0);
                    MeshTestUtility.SetSingleElement(update, entities[5], meshId, 0, MeshTestUtility.Id(deferred), MeshTestUtility.StateOf(deferred));
                    for (int index = 6; index <= 7; ++index)
                    {
                        Material half = fixture.Material(1, index == 6 ? 1 : 3);
                        entities[index] = MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.Visible);
                        MeshTestUtility.SetSingleElement(update, entities[index], meshId, 0, MeshTestUtility.Id(half),
                            MeshTestUtility.StateOf(half, InfinityMeshPasses.HalfQueue));
                    }
                    update.Commit();
                }

                var expected = new (MeshPassId pass, int[] members)[]
                {
                    (InfinityMeshPasses.Depth, new[] { 0, 1, 5 }),
                    (InfinityMeshPasses.GBuffer, new[] { 0, 1, 5 }),
                    (InfinityMeshPasses.Forward, new[] { 1 }),
                    (InfinityMeshPasses.Motion, new[] { 1 }),
                    (InfinityMeshPasses.Shadow, new[] { 1 }),
                    (InfinityMeshPasses.TranslucentDepth, new[] { 2, 6, 7 }),
                    (InfinityMeshPasses.TranslucentHalfT0, new[] { 6 }),
                    (InfinityMeshPasses.TranslucentHalfT2, new[] { 7 }),
                    (InfinityMeshPasses.TranslucentT0, new int[0]),
                    (InfinityMeshPasses.TranslucentT1, new[] { 2 }),
                    (InfinityMeshPasses.TranslucentT2, new int[0]),
                    (InfinityMeshPasses.Emissive, new int[0])
                };
                foreach ((MeshPassId pass, int[] members) in expected)
                {
                    MeshPassCache cache = world.GetPassCache(pass);
                    var actual = new List<int>();
                    for (int i = 0; i < entities.Length; ++i)
                        if (cache.IsMember(world.entities[(int)entities[i].Index])) actual.Add(i);
                    CollectionAssert.AreEqual(members, actual, cache.desc.ToString());
                    AssertMatchesRule(world, cache);
                }

                MeshPassCache shadow = world.GetPassCache(InfinityMeshPasses.Shadow);
                MeshPassCache gbuffer = world.GetPassCache(InfinityMeshPasses.GBuffer);
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.SetEntityDesc(entities[0], MeshTestUtility.Desc(EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow));
                    update.Commit();
                }
                Assert.IsTrue(shadow.IsMember(world.entities[(int)entities[0].Index]), "A required flag admits the entity.");

                uint shadowRevision = shadow.revision;
                uint gbufferRevision = gbuffer.revision;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.SetMaterialState(lateId, MeshTestUtility.StateOf(late, 2000));
                    update.Commit();
                }
                Assert.IsTrue(gbuffer.IsMember(world.entities[(int)entities[3].Index]), "A queue change into range admits the set.");
                Assert.AreNotEqual(gbufferRevision, gbuffer.revision);
                Assert.AreEqual(shadowRevision, shadow.revision, "An edit outside a pass leaves that pass unchanged.");
                AssertMatchesRule(world, shadow);
                AssertMatchesRule(world, gbuffer);
            }
        }

        [Test]
        public void IncrementalApply_EqualsAFreshBuild_AfterADeterministicEditSequence()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh[] meshes = { fixture.Mesh(3), fixture.Mesh(2) };
                Material[] materials = { fixture.Material(0, 0), fixture.Material(1, 0), fixture.Material(0, 1), fixture.Material(1, 3) };
                MeshLODChain[] chains =
                {
                    MeshLODChain.Single,
                    MeshLODChain.Create(new[] { 0.4f, 0f }, 0.2f),
                    MeshLODChain.Create(new[] { 0.5f, 0.25f, 0.1f }, 0.3f)
                };
                var random = new System.Random(20261107);
                var liveEntities = new List<MeshEntityId>();
                int commits = 0, rollbacks = 0;

                for (int transaction = 0; transaction < 48; ++transaction)
                {
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        int operations = 1 + random.Next(4);
                        for (int operation = 0; operation < operations; ++operation)
                        {
                            CollectLive(world, liveEntities);
                            switch (liveEntities.Count == 0 ? 0 : random.Next(6))
                            {
                                case 0:
                                {
                                    MeshEntityId entity = MeshTestUtility.CreateEntity(update, new float3(random.Next(8), 0, 0), RandomFlags(random));
                                    AssignRandomSet(update, entity, meshes, materials, chains, random);
                                    break;
                                }
                                case 1:
                                    update.RemoveEntity(liveEntities[random.Next(liveEntities.Count)]);
                                    break;
                                case 2:
                                    AssignRandomSet(update, liveEntities[random.Next(liveEntities.Count)], meshes, materials, chains, random);
                                    break;
                                case 3:
                                    update.SetEntityDesc(liveEntities[random.Next(liveEntities.Count)], MeshTestUtility.Desc(RandomFlags(random)));
                                    break;
                                case 4:
                                    update.SetMaterialState(MeshTestUtility.Id(materials[0]),
                                        MeshTestUtility.StateOf(materials[0], random.Next(2) == 0 ? 2000 : 3500));
                                    break;
                                default:
                                    update.SetEntityPriority(liveEntities[random.Next(liveEntities.Count)], random.Next(5));
                                    break;
                            }
                        }
                        if (random.Next(5) != 0)
                        {
                            update.Commit();
                            commits++;
                        }
                        else rollbacks++;
                    }
                }
                Assert.Greater(commits, 0);
                Assert.Greater(rollbacks, 0);
                Assert.Greater(world.setElementCount, 0);

                AssertPassesMatchFullBuild(world);
            }
        }

        [Test]
        public void OneEntity_EditedSeveralTimesInOneTransaction_MatchesAFullBuild()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh mesh = fixture.Mesh(1);
                Material matA = fixture.Material(0, 0);
                Material matB = fixture.Material(1, 0);
                ulong meshId = MeshTestUtility.Id(mesh);
                MeshEntityId entity;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    entity = MeshTestUtility.CreateEntity(update, float3.zero, EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow);
                    MeshTestUtility.SetSingleElement(update, entity, meshId, 0, MeshTestUtility.Id(matA), MeshTestUtility.StateOf(matA));
                    update.Commit();
                }
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.SetEntityDesc(entity, MeshTestUtility.Desc(EMeshEntityFlags.Visible));
                    MeshTestUtility.SetSingleElement(update, entity, meshId, 0, MeshTestUtility.Id(matB), MeshTestUtility.StateOf(matB));
                    MeshTestUtility.SetSingleElement(update, entity, meshId, 0, MeshTestUtility.Id(matA), MeshTestUtility.StateOf(matA));
                    update.SetEntityDesc(entity, MeshTestUtility.Desc(EMeshEntityFlags.Visible | EMeshEntityFlags.CastShadow));
                    update.Commit();
                }
                AssertPassesMatchFullBuild(world);
            }
        }

        private static void AssertPassesMatchFullBuild(MeshWorld world)
        {
            for (int pass = 0; pass < world.passes.Length; ++pass)
            {
                var fresh = new MeshPassCache(world.passes[pass]);
                try
                {
                    fresh.Build(world);
                    MeshPassCache incremental = world.GetPassCache(new MeshPassId(pass));
                    AssertSameContent(world, incremental, fresh);
                    int sets = math.max(fresh.setInfo.Length, incremental.setInfo.Length);
                    for (int s = 0; s < sets; ++s)
                    {
                        int freshEligible = s < fresh.setInfo.Length ? fresh.setInfo[s].eligibleEntityCount : 0;
                        int incrementalEligible = s < incremental.setInfo.Length ? incremental.setInfo[s].eligibleEntityCount : 0;
                        Assert.AreEqual(freshEligible, incrementalEligible, $"{incremental.desc}: set {s} eligibleEntityCount");
                    }
                }
                finally
                {
                    fresh.Dispose();
                }
            }
        }

        private static void AssignRandomSet(in MeshWorldUpdate update, MeshEntityId entity, Mesh[] meshes, Material[] materials,
            MeshLODChain[] chains, System.Random random)
        {
            if (random.Next(10) == 0)
            {
                update.SetEntityElementSet(entity, MeshLODChain.Single, ReadOnlySpan<MeshElementDesc>.Empty);
                return;
            }
            MeshLODChain chain = chains[random.Next(chains.Length)];
            var list = new List<MeshElementDesc>();
            for (int lod = 0; lod < chain.count; ++lod)
            {
                int mesh = random.Next(meshes.Length);
                int submeshes = 1 + random.Next(meshes[mesh].subMeshCount);
                for (int subMesh = 0; subMesh < submeshes; ++subMesh)
                {
                    int material = random.Next(materials.Length + 1) - 1;
                    list.Add(new MeshElementDesc
                    {
                        meshId = MeshTestUtility.Id(meshes[mesh]),
                        submesh = subMesh,
                        level = (byte)lod,
                        materialId = material < 0 ? 0 : MeshTestUtility.Id(materials[material]),
                        materialState = material < 0 ? default : MeshTestUtility.StateOf(materials[material])
                    });
                }
            }
            update.SetEntityElementSet(entity, chain, list.ToArray());
        }

        private static EMeshEntityFlags RandomFlags(System.Random random)
        {
            EMeshEntityFlags flags = EMeshEntityFlags.Visible;
            if (random.Next(2) == 0) flags |= EMeshEntityFlags.CastShadow;
            if (random.Next(2) == 0) flags |= EMeshEntityFlags.ObjectMotion;
            return flags;
        }

        private static void CollectLive(MeshWorld world, List<MeshEntityId> entities)
        {
            entities.Clear();
            for (int i = 0; i < world.entityHighWater; ++i)
                if (world.IsEntitySlotLive(i)) entities.Add(new MeshEntityId((uint)i, world.entityGenerations[i]));
        }

        [Test]
        public void CommandKey_EqualityIsFieldLevel_UnderHashCollision()
        {
            Assert.IsTrue(TryFindCollision(out MeshDrawCommandKey first, out MeshDrawCommandKey second), "No colliding key pair in the searched range.");
            Assert.AreEqual(first.GetHashCode(), second.GetHashCode());
            Assert.IsFalse(first.Equals(second));
            var lookup = new NativeParallelHashMap<MeshDrawCommandKey, int>(2, Allocator.Temp);
            try
            {
                lookup.Add(first, 11);
                lookup.Add(second, 22);
                Assert.IsTrue(lookup.TryGetValue(first, out int a));
                Assert.IsTrue(lookup.TryGetValue(second, out int b));
                Assert.AreEqual((11, 22), (a, b));
            }
            finally { lookup.Dispose(); }
        }

        private static bool TryFindCollision(out MeshDrawCommandKey first, out MeshDrawCommandKey second)
        {
            var seen = new Dictionary<int, MeshDrawCommandKey>(1 << 16);
            for (int section = 0; section < 1024; ++section)
            {
                for (int material = 0; material < 1024; ++material)
                {
                    var key = new MeshDrawCommandKey(section, material);
                    if (seen.TryGetValue(key.GetHashCode(), out MeshDrawCommandKey prior))
                    {
                        first = prior;
                        second = key;
                        return true;
                    }
                    seen.Add(key.GetHashCode(), key);
                }
            }
            first = second = default;
            return false;
        }

        [Test]
        public void PassCaches_FollowThePipelinesTable_AndTheWorldRejectsAnInvalidTable()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Assert.AreEqual(InfinityMeshPasses.all.Length, world.passes.Length);
                Assert.AreEqual(InfinityMeshPasses.all.Length, world.stats.passCacheCount, "Every pass of the table exists at construction.");
                for (int pass = 0; pass < world.passes.Length; ++pass)
                    Assert.AreEqual(InfinityMeshPasses.all[pass].lightMode, world.GetPassCache(new MeshPassId(pass)).desc.lightMode, "A pass id indexes the table.");
                int builds = world.stats.passCacheBuilds;
                Assert.AreSame(world.GetPassCache(InfinityMeshPasses.GBuffer), world.GetPassCache(InfinityMeshPasses.GBuffer));
                Assert.AreEqual(builds, world.stats.passCacheBuilds, "Looking up a pass does not build another cache.");
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    Assert.AreSame(world.GetPassCache(InfinityMeshPasses.Depth), world.GetPassCache(InfinityMeshPasses.Depth));
                }
                Assert.Throws<ArgumentOutOfRangeException>(() => world.GetPassCache(new MeshPassId(InfinityMeshPasses.all.Length)));
            }

            ComputeShader shader = MeshTestUtility.LoadMeshDrawShader();
            var pool = new ResourcePool();
            try
            {
                var depth = new MeshPassDesc("RasterDepthPass", "Depth", 0, InfinityMeshPasses.OpaqueQueueMax);
                Assert.Throws<ArgumentException>(() => new MeshWorld(pool, shader, null));
                Assert.Throws<ArgumentException>(() => new MeshWorld(pool, shader, new MeshPassDesc[0]));
                Assert.Throws<ArgumentException>(() => new MeshWorld(pool, shader, new[] { depth, new MeshPassDesc("RasterDepthPass", "Depth", 0, 10) }),
                    "A pass token appears once in a table.");
                using (var world = new MeshWorld(pool, shader, new[] { depth, new MeshPassDesc("RasterDepthPass", "DepthAgain", 0, 10) }))
                {
                    Assert.AreEqual(2, world.passes.Length, "Distinct passes can share a LightMode.");
                }
                Assert.Throws<ArgumentException>(() => new MeshWorld(pool, shader, new[] { new MeshPassDesc("RasterDepthPass", "Depth", 20, 10) }));
                Assert.Throws<ArgumentException>(() => new MeshWorld(pool, shader, new[] { new MeshPassDesc("RasterDepthPass", "Depth", -1, 10) }));
                Assert.Throws<ArgumentException>(() => new MeshWorld(pool, shader, new[] { new MeshPassDesc("RasterDepthPass", "Depth", 0, 5001) }));
            }
            finally { pool.Dispose(); }
            Assert.Catch<ArgumentException>(() => new MeshPassCache(new MeshPassDesc("UnknownLightMode", "Unknown", 0, 10)));
        }

        [Test]
        public void InfinityMeshPassIds_IndexTheirDescriptors()
        {
            var expected = new (MeshPassId pass, string lightMode)[]
            {
                (InfinityMeshPasses.Depth, "RasterDepthPass"), (InfinityMeshPasses.GBuffer, "RasterGBufferPass"),
                (InfinityMeshPasses.Forward, "RasterForwardPass"), (InfinityMeshPasses.Motion, "MotionVectors"),
                (InfinityMeshPasses.Shadow, "RasterShadowPass"), (InfinityMeshPasses.TranslucentDepth, "RasterTranslucentDepthPass"),
                (InfinityMeshPasses.TranslucentT0, "RasterTranslucentT0Pass"), (InfinityMeshPasses.TranslucentT1, "RasterTranslucentT1Pass"),
                (InfinityMeshPasses.TranslucentT2, "RasterTranslucentT2Pass"),
                (InfinityMeshPasses.Emissive, "RasterEmissivePass"),
                (InfinityMeshPasses.GlobalIlluminationOccluder, "RasterShadowPass"),
                (InfinityMeshPasses.TranslucentHalfT0, "RasterTranslucentT0Pass"),
                (InfinityMeshPasses.TranslucentHalfT2, "RasterTranslucentT2Pass")
            };
            Assert.AreEqual(expected.Length, InfinityMeshPasses.all.Length);
            foreach ((MeshPassId pass, string lightMode) in expected)
                Assert.AreEqual(lightMode, InfinityMeshPasses.all[pass.index].lightMode);
            foreach (MeshPassDesc desc in InfinityMeshPasses.all)
                Assert.AreEqual(desc.queueMax < InfinityMeshPasses.TranslucentQueueMin, desc.ditherLODTransitions, desc.lightMode);
        }

        [Test]
        public void Commands_ShareOneSlotPerSectionAndMaterial_AndResolveBindingsWhenCreated()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh mesh = fixture.Mesh(1);
                Material first = fixture.Material(0, 0);
                Material second = fixture.Material(0, 0);
                ulong meshId = MeshTestUtility.Id(mesh);
                var entities = new MeshEntityId[3];
                MeshElementSetId sharedSet;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    for (int i = 0; i < 3; ++i)
                    {
                        entities[i] = MeshTestUtility.CreateEntity(update, new float3(i, 0, 0),
                            i == 2 ? EMeshEntityFlags.Visible | EMeshEntityFlags.ReceiveShadow : EMeshEntityFlags.Visible, layerMask: 1 << i, priority: i * 5);
                        MeshTestUtility.SetSingleElement(update, entities[i], meshId, 0, MeshTestUtility.Id(first), MeshTestUtility.StateOf(first));
                    }
                    sharedSet = world.GetEntityElementSet(entities[0]);
                    update.Commit();
                }
                MeshPassCache cache = world.GetPassCache(InfinityMeshPasses.GBuffer);
                MeshPassCache shadow = world.GetPassCache(InfinityMeshPasses.Shadow);
                uint shadowRevision = shadow.revision;
                Assert.AreEqual(1, world.elementSetCount);
                Assert.AreEqual(1, cache.commandCount);
                Assert.AreEqual(3, cache.memberEntityCount);
                int setElem = world.elementSets[(int)sharedSet.Index].elementOffset;
                int command = cache.elementToCommand[setElem];
                Assert.GreaterOrEqual(command, 0);
                Assert.AreEqual(1, cache.commands[command].refCount);
                MeshDrawCommandBinding binding = cache.GetBinding(command);
                Assert.AreSame(mesh, binding.mesh);
                Assert.AreSame(first, binding.material);
                Assert.AreEqual(MeshPassShaderUtility.FindPassIndex(first, "RasterGBufferPass"), binding.passIndex);
                Assert.GreaterOrEqual(binding.passIndex, 0);
                Assert.AreEqual(3u, binding.indexCount);

                uint revision = cache.revision;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.SetEntityPriority(entities[0], 42);
                    update.Commit();
                }
                Assert.AreEqual(revision, cache.revision, "Priority is read at draw-list build; it does not change membership.");

                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.RemoveEntity(entities[0]);
                    update.RemoveEntity(entities[1]);
                    update.Commit();
                }
                Assert.AreEqual(1, cache.commands[command].refCount);
                Assert.AreEqual(1, cache.memberEntityCount);

                MeshElementSetId switchedSet;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    switchedSet = MeshTestUtility.SetSingleElement(update, entities[2], meshId, 0, MeshTestUtility.Id(second), MeshTestUtility.StateOf(second));
                    update.Commit();
                }
                Assert.AreEqual(1, cache.commandCount);
                Assert.AreEqual(1, cache.commandHighWater, "The freed command slot is reused.");
                int switchedElem = world.elementSets[(int)switchedSet.Index].elementOffset;
                Assert.AreEqual(command, cache.elementToCommand[switchedElem]);
                Assert.AreSame(second, cache.GetBinding(command).material, "A reused slot resolves the binding of its new key.");
                Assert.AreEqual(world.setElements[switchedElem].materialIndex, cache.commands[command].key.material);

                // A geometry edit recreates the entity in one transaction, as MeshComponent does on a geometry revision.
                mesh.SetTriangles(new[] { 0, 1, 2, 2, 1, 0 }, 0);
                MeshEntityId recreated;
                MeshElementSetId recreatedSet;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.RemoveEntity(entities[2]);
                    recreated = MeshTestUtility.CreateEntity(update, float3.zero);
                    recreatedSet = MeshTestUtility.SetSingleElement(update, recreated, meshId, 0, MeshTestUtility.Id(second), MeshTestUtility.StateOf(second));
                    update.Commit();
                }
                command = cache.elementToCommand[world.elementSets[(int)recreatedSet.Index].elementOffset];
                Assert.AreEqual(1, cache.commandCount);
                Assert.AreEqual(6u, cache.GetBinding(command).indexCount, "A command created again resolves the current submesh range.");
                Assert.AreEqual(6u, cache.commandGeometry[command].x);
                Assert.AreEqual(shadowRevision, shadow.revision, "Elements outside the Shadow pass never touched its cache.");

                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.RemoveEntity(recreated);
                    update.Commit();
                }
                Assert.AreEqual(0, cache.commandCount);
                Assert.AreEqual(0, cache.memberEntityCount);
                Assert.IsNull(cache.GetBinding(command).material, "A freed command keeps no stale binding.");
                AssertMatchesRule(world, cache);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Commit_ThatCannotResolveAnEnabledPass_LeavesWorldAndCachesUnchanged(bool missingSubMesh)
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh mesh = fixture.Mesh(1);
                Material material = fixture.Material(0, 0);
                Shader fullscreen = Shader.Find("InfinityPipeline/Utility/DrawFullScreen");
                Assert.IsNotNull(fullscreen);
                Material passless = fixture.Own(new Material(fullscreen) { hideFlags = HideFlags.DontSave });
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    MeshEntityId entity = MeshTestUtility.CreateEntity(update, float3.zero);
                    MeshTestUtility.SetSingleElement(update, entity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(material), MeshTestUtility.StateOf(material));
                    update.Commit();
                }
                MeshPassCache cache = world.GetPassCache(InfinityMeshPasses.GBuffer);
                uint revision = cache.revision;
                int entities = world.entityCount, structural = world.structuralRevision;

                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    MeshEntityId entity = MeshTestUtility.CreateEntity(update, float3.zero);
                    if (missingSubMesh)
                        MeshTestUtility.SetSingleElement(update, entity, MeshTestUtility.Id(mesh), 3, MeshTestUtility.Id(material), MeshTestUtility.StateOf(material));
                    else
                        MeshTestUtility.SetSingleElement(update, entity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(passless),
                            new MeshMaterialState(2000, 0, 0, MeshTestUtility.Id(fullscreen)));
                    Assert.Throws<InvalidOperationException>(() => update.Commit());
                }

                Assert.AreEqual(entities, world.entityCount);
                Assert.AreEqual(structural, world.structuralRevision);
                Assert.AreEqual(revision, cache.revision);
                Assert.AreEqual(1, cache.memberEntityCount);
                AssertMatchesRule(world, cache);
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    MeshTestUtility.CreateEntity(update, float3.zero);
                    update.Commit();
                }
                Assert.AreEqual(entities + 1, world.entityCount, "The failed transaction was closed by its rollback.");
            }
        }
    }
}
