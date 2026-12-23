using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.Pipeline;
using Object = UnityEngine.Object;

namespace InfinityTech.Rendering.MeshPipeline.Tests
{
    public class MeshDrawListTests
    {
        [Test]
        public void SortKeySegments_Saturate_WithoutTruncation()
        {
            Assert.AreEqual(0xFFFFul, SortKeyPacking.SaturateUnsigned(0x10001, 16), "Truncation would wrap 0x10001 to 1.");
            Assert.AreEqual(0xFFFFul, SortKeyPacking.SaturateUnsigned(int.MaxValue, 16));
            Assert.AreEqual(0ul, SortKeyPacking.SaturateUnsigned(-5, 16));
            Assert.AreEqual(0xFFFFFFul, SortKeyPacking.SaturateUnsigned(1 << 24, 24));

            int[] priorities = { int.MinValue, -32769, -32768, -1, 0, 1, 32767, 32768, int.MaxValue };
            for (int i = 1; i < priorities.Length; ++i)
                Assert.LessOrEqual(SortKeyPacking.SaturateSigned(priorities[i - 1], 16), SortKeyPacking.SaturateSigned(priorities[i], 16),
                    $"Signed priority order {priorities[i - 1]} <= {priorities[i]}");
            Assert.Less(SortKeyPacking.SaturateSigned(-1, 16), SortKeyPacking.SaturateSigned(0, 16));
            Assert.AreEqual(0ul, SortKeyPacking.SaturateSigned(int.MinValue, 16));
            Assert.AreEqual(0xFFFFul, SortKeyPacking.SaturateSigned(int.MaxValue, 16));
        }

        [Test]
        public void StateAllocate_OrdersStableThenFadingByCommandOrder_AndSkipsEmptyDraws()
        {
            const int commandHW = 3;
            const int chunkCount = 2;
            var commandOrder = new NativeArray<int>(new[] { 2, 0 }, Allocator.Temp);
            var commandGeometry = new NativeArray<uint3>(new[] { new uint3(3, 0, 0), default, new uint3(6, 3, 1) }, Allocator.Temp);
            var chunkCounts = new NativeArray<int>(chunkCount * commandHW * 2, Allocator.Temp);
            var sums = new NativeArray<int>(commandHW * 2, Allocator.Temp);
            var draws = new NativeList<MeshDrawCall>(8, Allocator.Temp);
            var totals = new NativeArray<int>(2, Allocator.Temp);
            var slotInfo = new NativeArray<uint4>(commandHW, Allocator.Temp);
            var indirectArgs = new NativeList<uint>(32, Allocator.Temp);
            try
            {
                // Command 2 has only fading instances across chunks; command 0 has only stable instances; command 1 is free/empty.
                chunkCounts[(0 * commandHW + 2) * 2 + 1] = 2;
                chunkCounts[(1 * commandHW + 2) * 2 + 1] = 3;
                chunkCounts[(0 * commandHW + 0) * 2 + 0] = 4;
                MeshStateAllocateCore.Execute(true, commandOrder, commandGeometry, chunkCounts, sums, chunkCount, commandHW,
                    ref draws, totals, slotInfo, ref indirectArgs);

                Assert.AreEqual(2, draws.Length, "Empty command-range pairs emit zero draw calls.");
                Assert.AreEqual((0, 0, 4, false), (draws[0].command, draws[0].instanceOffset, draws[0].instanceCount, draws[0].fading));
                Assert.AreEqual((2, 4, 5, true), (draws[1].command, draws[1].instanceOffset, draws[1].instanceCount, draws[1].fading));
                Assert.AreEqual(4, totals[0]);
                Assert.AreEqual(5, totals[1]);
                Assert.AreEqual(new uint4(0u, 0u, 0xFFFFFFFFu, 0u), slotInfo[0]);
                Assert.AreEqual(new uint4(0xFFFFFFFFu, 0u, 0xFFFFFFFFu, 0u), slotInfo[1]);
                Assert.AreEqual(new uint4(0xFFFFFFFFu, 0u, 1u, 4u), slotInfo[2]);
            }
            finally
            {
                commandOrder.Dispose();
                commandGeometry.Dispose();
                chunkCounts.Dispose();
                sums.Dispose();
                draws.Dispose();
                totals.Dispose();
                slotInfo.Dispose();
                indirectArgs.Dispose();
            }
        }

        [Test]
        public void TranslucentColorSortKey_OrdersPriorityThenFarther_AndPutsInvalidDistanceLast()
        {
            ulong Key(int priority, float distance) => TranslucentColorSortKey.Eval(priority, distance);
            Assert.Less(Key(0, 20f), Key(0, 5f), "Farther draws first within one priority.");
            Assert.Less(Key(-1, 1f), Key(0, 20f), "A lower priority draws first.");
            Assert.Less(Key(0, 5f), Key(1, 50f), "A higher priority draws last.");
            ulong nearest = Key(0, 0f);
            Assert.Less(Key(0, 1f), nearest);
            Assert.AreEqual(nearest, Key(0, float.NaN));
            Assert.AreEqual(nearest, Key(0, -3f));
            Assert.Less(Key(0, float.PositiveInfinity), Key(0, 1e9f));
            Assert.AreEqual(0xFFFFFFFFul, TranslucentColorSortKey.DistanceFarFirst(float.NaN));
        }

        [Test]
        public void Comparer_IsATotalOrder()
        {
            var random = new System.Random(5);
            var items = new MeshDrawInstance[64];
            for (int i = 0; i < items.Length; ++i)
            {
                bool fading = random.Next(3) == 0;
                float fade = fading ? (random.Next(2) == 0 ? 1 : -1) * (0.05f + 0.9f * (float)random.NextDouble()) : 0;
                items[i] = new MeshDrawInstance { key = (ulong)random.Next(3), command = random.Next(3), entity = i, fade = fade };
            }
            var comparer = new MeshDrawInstanceComparer();
            foreach (MeshDrawInstance a in items)
                foreach (MeshDrawInstance b in items)
                    Assert.AreEqual(Math.Sign(comparer.Compare(a, b)), -Math.Sign(comparer.Compare(b, a)));

            MeshDrawInstance[] first = items.OrderBy(_ => random.Next()).ToArray();
            MeshDrawInstance[] second = items.OrderBy(_ => random.Next()).ToArray();
            Array.Sort(first, comparer);
            Array.Sort(second, comparer);
            CollectionAssert.AreEqual(first.Select(item => item.entity), second.Select(item => item.entity), "A total order has one sorted sequence.");
            for (int i = 1; i < first.Length; ++i)
            {
                MeshDrawInstance a = first[i - 1], b = first[i];
                Assert.LessOrEqual(a.key, b.key);
                if (a.key != b.key) continue;
                Assert.LessOrEqual(a.command, b.command);
                if (a.command != b.command) continue;
                Assert.LessOrEqual(a.entity, b.entity);
            }
        }

        [Test]
        public void Merge_EmitsOneRunPerConsecutiveCommand_InSortedInstanceOrder()
        {
            var items = new NativeList<MeshDrawInstance>(6, Allocator.Temp);
            var draws = new NativeList<MeshDrawCall>(6, Allocator.Temp);
            var instanceToEntity = new NativeArray<uint>(6, Allocator.Temp);
            var instanceFade = new NativeArray<float>(6, Allocator.Temp);
            try
            {
                int[] commands = { 2, 2, 5, 2, 7, 7 };
                for (int i = 0; i < commands.Length; ++i) items.Add(new MeshDrawInstance { command = commands[i], entity = 10 + i });
                new MeshDrawMergeJob { items = items, draws = draws, instanceToEntity = instanceToEntity, instanceFade = instanceFade }.Execute();

                CollectionAssert.AreEqual(new uint[] { 10, 11, 12, 13, 14, 15 }, instanceToEntity.ToArray());
                var expected = new[] { (2, 0, 2), (5, 2, 1), (2, 3, 1), (7, 4, 2) };
                Assert.AreEqual(expected.Length, draws.Length);
                for (int i = 0; i < expected.Length; ++i)
                    Assert.AreEqual(expected[i], (draws[i].command, draws[i].instanceOffset, draws[i].instanceCount));
            }
            finally
            {
                items.Dispose();
                draws.Dispose();
                instanceToEntity.Dispose();
                instanceFade.Dispose();
            }
        }

        private struct DrawSpec
        {
            public int material, priority;
            public float depth;
            public bool visible;
            public DrawSpec(int material, int priority, float depth, bool visible = true)
            {
                this.material = material; this.priority = priority; this.depth = depth; this.visible = visible;
            }
        }

        private static void Build(MeshWorldFixture fixture, MeshPassId pass, Material[] materials, DrawSpec[] specs,
            out int[] entities, out (int command, int offset, int count)[] runs, out int[] commandOfMaterial)
        {
            MeshWorld world = fixture.world;
            Mesh mesh = fixture.Mesh(1);
            var ids = new MeshEntityId[specs.Length];
            var setIds = new MeshElementSetId[specs.Length];
            using (MeshWorldUpdate update = world.BeginUpdate())
            {
                for (int i = 0; i < specs.Length; ++i)
                {
                    ids[i] = MeshTestUtility.CreateEntity(update, new float3(specs[i].depth, 0, 0),
                        layerMask: specs[i].visible ? ~0 : 0, priority: specs[i].priority);
                    Material material = materials[specs[i].material];
                    setIds[i] = MeshTestUtility.SetSingleElement(update, ids[i], MeshTestUtility.Id(mesh), 0,
                        MeshTestUtility.Id(material), MeshTestUtility.StateOf(material));
                }
                update.Commit();
            }
            MeshPassCache cache = world.GetPassCache(pass);
            commandOfMaterial = new int[materials.Length];
            for (int i = 0; i < specs.Length; ++i)
            {
                int offset = world.elementSets[(int)setIds[i].Index].elementOffset;
                commandOfMaterial[specs[i].material] = cache.elementToCommand[offset];
            }

            MeshCullingContext context = MeshCullingContext.Create(ReadOnlySpan<Plane>.Empty, ~0, ulong.MaxValue, (uint)ERenderingLayer.Everything, false, MeshTestUtility.Lod);
            MeshDrawListBuild build = default;
            try
            {
                var specOfEntity = new Dictionary<uint, int>();
                for (int i = 0; i < ids.Length; ++i) specOfEntity.Add(ids[i].Index, i);
                build = MeshTestUtility.BuildOnCPU(world, pass, context);
                entities = new int[build.instanceCount];
                for (int i = 0; i < entities.Length; ++i)
                {
                    if (!build.isState) Assert.AreEqual((uint)build.items[i].entity, build.instanceToEntity[i]);
                    entities[i] = specOfEntity[build.instanceToEntity[i]];
                }
                runs = new (int, int, int)[build.draws.Length];
                for (int i = 0; i < runs.Length; ++i) runs[i] = (build.draws[i].command, build.draws[i].instanceOffset, build.draws[i].instanceCount);
            }
            finally
            {
                build.Dispose();
            }
        }

        [Test]
        public void BackToFrontBuild_OrdersByPriorityThenFarthest_AndSkipsInvisibleMembers()
        {
            using (var fixture = new MeshWorldFixture())
            {
                Material[] materials = { fixture.Material(0, 1), fixture.Material(1, 1) };
                DrawSpec[] specs =
                {
                    new DrawSpec(0, 0, 5f), new DrawSpec(1, 0, 20f), new DrawSpec(0, 0, 10f),
                    new DrawSpec(0, -1, 1f), new DrawSpec(0, 1, 50f), new DrawSpec(0, 0, 30f, visible: false)
                };
                Build(fixture, InfinityMeshPasses.TranslucentT0, materials, specs, out int[] order, out var runs, out int[] commands);

                CollectionAssert.AreEqual(new[] { 3, 1, 2, 0, 4 }, order);
                // Translucent passes do not dither, so the three visible members of command 0 are one run.
                CollectionAssert.AreEqual(new[] { (commands[0], 0, 1), (commands[1], 1, 1), (commands[0], 2, 3) }, runs);
            }
        }

        [Test]
        public void StateBuild_MergesOneCommandAcrossDistances()
        {
            using (var fixture = new MeshWorldFixture())
            {
                Material[] materials = { fixture.Material(0, 0), fixture.Material(0, 0) };
                DrawSpec[] specs = { new DrawSpec(0, 0, 12f), new DrawSpec(1, 0, 2f), new DrawSpec(0, 0, 2.05f), new DrawSpec(1, 0, 0.5f) };
                Build(fixture, InfinityMeshPasses.Depth, materials, specs, out int[] order, out var runs, out int[] commandOfMaterial);
                MeshPassCache cache = fixture.world.GetPassCache(InfinityMeshPasses.Depth);

                Assert.AreEqual(2, runs.Length, "One command is one run across distances.");
                int firstMaterial = cache.commands[commandOfMaterial[0]].stateKey <= cache.commands[commandOfMaterial[1]].stateKey ? 0 : 1;
                int secondMaterial = 1 - firstMaterial;
                Assert.AreEqual(commandOfMaterial[firstMaterial], runs[0].command);
                Assert.AreEqual(commandOfMaterial[secondMaterial], runs[1].command);
                Assert.AreEqual(2, runs[0].count);
                Assert.AreEqual(2, runs[1].count);
                Assert.AreEqual(0ul, cache.commands[commandOfMaterial[0]].stateKey >> 63);
                Assert.AreEqual(0ul, cache.commands[commandOfMaterial[1]].stateKey >> 63);
                Assert.AreEqual(firstMaterial == 0 ? 0 : 1, order[runs[0].offset]);
                Assert.AreEqual(firstMaterial == 0 ? 2 : 3, order[runs[0].offset + 1]);
            }
        }

        [Test]
        public void NonFadingPass_SkipsFadeBufferAllocationOnCpuAndGpu()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh mesh = fixture.Mesh(1);
                Material opaque = fixture.Material(0, 0);
                Material translucent = fixture.Material(0, 1);
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    MeshEntityId e = MeshTestUtility.CreateEntity(update, float3.zero);
                    update.SetEntityElementSet(e, MeshLODChain.Single, new[]
                    {
                        new MeshElementDesc { meshId = MeshTestUtility.Id(mesh), submesh = 0, level = 0, materialId = MeshTestUtility.Id(opaque), materialState = MeshTestUtility.StateOf(opaque) },
                        new MeshElementDesc { meshId = MeshTestUtility.Id(mesh), submesh = 0, level = 0, materialId = MeshTestUtility.Id(translucent), materialState = MeshTestUtility.StateOf(translucent) }
                    });
                    update.Commit();
                }
                world.UpdateResidency();
                MeshPassCache gbuffer = world.GetPassCache(InfinityMeshPasses.GBuffer);
                MeshPassCache translucentPass = world.GetPassCache(InfinityMeshPasses.TranslucentT0);
                Assert.AreEqual(0, gbuffer.maxFadingInstanceCount);
                Assert.AreEqual(0, translucentPass.maxFadingInstanceCount);

                world.cpuBackend.AllocateInstances(translucentPass.maxInstanceCount, translucentPass.maxFadingInstanceCount, out BufferHandle cpuInstHandle, out BufferHandle cpuFadeHandle);
                try
                {
                    Assert.IsNotNull(cpuInstHandle.buffer);
                    Assert.IsNull(cpuFadeHandle.buffer, "Non-fading pass allocates 0 fade buffers on CPU backend.");
                }
                finally
                {
                    world.cpuBackend.Retire(cpuInstHandle);
                    world.cpuBackend.Retire(cpuFadeHandle);
                    world.cpuBackend.FlushRetired(default);
                }

                if (world.gpuBackend.isSupported)
                {
                    MeshGPUDrawPayload payload = world.gpuBackend.RentPayload(gbuffer.commandHighWater, gbuffer.maxInstanceCount, gbuffer.maxFadingInstanceCount);
                    try
                    {
                        Assert.IsNull(payload.instanceFadeHandle.buffer, "Non-fading pass allocates 0 fade buffers on GPU backend.");
                        Assert.AreEqual(0, payload.fadeCapacity);
                    }
                    finally
                    {
                        world.gpuBackend.RetirePayload(payload);
                        world.gpuBackend.FlushRetired(default);
                    }
                }
            }
        }

        [Test]
        public void GpuBuild_MatchesTheCpuBuildPerCommandRange()
        {
            MeshTestUtility.RequireComputeReadback();
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                MeshTestUtility.RequireGPUIndirect(world);
                Mesh mesh = fixture.Mesh(2);
                Material[] materials = { fixture.Material(0, 0), fixture.Material(1, 0) };
                MeshLODChain chain = MeshLODChain.Create(new[] { 0.3f, 0.1f }, 0.2f);
                float[] distances = { 0.6f, 1.25f, 1.45f, 1.2f, 2.3f, 3.8f, 5.2f, 0.85f, 1.3f, 1.75f, 4f, 4.6f };
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    for (int i = 0; i < distances.Length; ++i)
                    {
                        var center = new float3(distances[i], 0, 0);
                        EMeshEntityFlags flags = i % 5 == 3 ? EMeshEntityFlags.None : EMeshEntityFlags.Visible;
                        MeshEntityId id = update.CreateEntity(float4x4.Translate(center), MeshTestUtility.Bound(center), MeshTestUtility.Desc(flags));
                        var elements = new MeshElementDesc[4];
                        int idx = 0;
                        for (int lod = 0; lod < 2; ++lod)
                        {
                            for (int subMesh = 0; subMesh < 2; ++subMesh)
                            {
                                Material material = materials[(i + subMesh + lod) % materials.Length];
                                elements[idx++] = new MeshElementDesc
                                {
                                    meshId = MeshTestUtility.Id(mesh),
                                    submesh = subMesh,
                                    level = (byte)lod,
                                    materialId = MeshTestUtility.Id(material),
                                    materialState = MeshTestUtility.StateOf(material)
                                };
                            }
                        }
                        update.SetEntityElementSet(id, chain, elements);
                    }
                    update.Commit();
                }

                Material retiredMaterial = fixture.Material(0, 0);
                MeshEntityId retired;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    retired = MeshTestUtility.CreateEntity(update, float3.zero);
                    MeshTestUtility.SetSingleElement(update, retired, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(retiredMaterial), MeshTestUtility.StateOf(retiredMaterial));
                    update.Commit();
                }
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    update.RemoveEntity(retired);
                    update.Commit();
                }
                world.UpdateResidency();
                MeshPassCache cache = world.GetPassCache(InfinityMeshPasses.GBuffer);
                Assert.IsTrue(cache.desc.ditherLODTransitions);
                Assert.IsNotNull(cache.elementToCommandBufferHandle.buffer, "Residency uploads the element-to-command map.");
                int commandCount = cache.commandHighWater;
                Assert.Greater(commandCount, 1);
                int freeCommand = -1;
                for (int command = 0; command < commandCount; ++command)
                    if (cache.commands[command].refCount == 0) freeCommand = command;
                Assert.GreaterOrEqual(freeCommand, 0, "The fixture contains a free command slot.");

                MeshCullingContext context = MeshTestUtility.CameraContext();
                MeshTestUtility.CullBatchOnCPU(world, new[] { context }, out uint[] viewMask, out uint[] lodSelection, out _, out _);
                var cpu = new Dictionary<(int command, bool fading), List<(uint entity, float fade)>>();
                MeshDrawListBuild cpuBuild = MeshTestUtility.BuildOnCPU(world, InfinityMeshPasses.GBuffer, context);
                try
                {
                    foreach (MeshDrawCall draw in cpuBuild.draws)
                    {
                        var key = (draw.command, draw.fading);
                        if (!cpu.TryGetValue(key, out var list)) cpu.Add(key, list = new List<(uint, float)>());
                        for (int i = 0; i < draw.instanceCount; ++i)
                        {
                            int inst = draw.instanceOffset + i;
                            float fade = draw.fading && cpuBuild.fadeCount > 0 ? cpuBuild.instanceFade[inst - cpuBuild.fadeBase] : 0f;
                            list.Add((cpuBuild.instanceToEntity[inst], fade));
                        }
                    }
                }
                finally { cpuBuild.Dispose(); }
                Assert.IsTrue(cpu.Keys.Any(k => !k.fading) && cpu.Keys.Any(k => k.fading), "The fixture covers stable and fading ranges.");

                ComputeShader shader = Object.Instantiate(fixture.shader);
                var maskNative = new NativeArray<uint>(viewMask, Allocator.TempJob);
                var lodNative = new NativeArray<uint>(lodSelection, Allocator.TempJob);
                MeshDrawListBuild gpuBuild = MeshDrawListBuild.ScheduleStateGPU(cache, world, maskNative, lodNative, 1u, default);
                gpuBuild.job.Complete();
                int occupiedDraws = gpuBuild.draws.Length;
                Assert.Greater(occupiedDraws, 0);
                Assert.AreEqual(0, gpuBuild.draws.AsArray().Count(d => d.instanceCount == 0), "Non-occluded GPU build emits 0 empty draw calls.");

                var buffers = new List<GraphicsBuffer>();
                try
                {
                    GraphicsBuffer CreateStruct(int count, int stride, GraphicsBuffer.Target target = GraphicsBuffer.Target.Structured)
                    {
                        var b = new GraphicsBuffer(target, math.max(1, count), stride);
                        buffers.Add(b);
                        return b;
                    }
                    GraphicsBuffer slotInfo = CreateStruct(commandCount, sizeof(uint) * 4);
                    slotInfo.SetData(gpuBuild.commandSlotInfo, 0, 0, commandCount);
                    GraphicsBuffer args = CreateStruct(occupiedDraws * 5, sizeof(uint), GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Structured);
                    args.SetData(gpuBuild.indirectArgs.AsArray(), 0, 0, occupiedDraws * 5);
                    GraphicsBuffer instances = CreateStruct(gpuBuild.instanceCount, sizeof(uint));
                    GraphicsBuffer fades = CreateStruct(math.max(1, gpuBuild.totalFading), sizeof(float));
                    GraphicsBuffer viewMaskBuffer = CreateStruct(world.entityHighWater, sizeof(uint));
                    viewMaskBuffer.SetData(viewMask);
                    GraphicsBuffer viewLodBuffer = CreateStruct(world.entityHighWater, sizeof(uint));
                    viewLodBuffer.SetData(lodSelection);

                    int kernel = shader.FindKernel("WriteDrawList");
                    using var commands = new CommandBuffer();
                    commands.SetKeyword(shader, new LocalKeyword(shader, "MESH_FADING"), gpuBuild.totalFading > 0);
                    commands.SetComputeIntParam(shader, "_EntityCount", world.entityHighWater);
                    commands.SetComputeIntParam(shader, "_DitherLod", 1);
                    commands.SetComputeIntParam(shader, "_ViewBitMask", 1);
                    commands.SetComputeIntParam(shader, "_RequireEntityFlags", (int)cache.desc.requireEntityFlags);
                    commands.SetComputeIntParam(shader, "_InstanceFadeBase", gpuBuild.totalStable);
                    commands.SetComputeBufferParam(shader, kernel, "SRV_MeshViewMask", viewMaskBuffer);
                    commands.SetComputeBufferParam(shader, kernel, "SRV_MeshViewLod", viewLodBuffer);
                    commands.SetComputeBufferParam(shader, kernel, "_EntityElementSet", world.gpu.entityElementSetHandle.buffer);
                    commands.SetComputeBufferParam(shader, kernel, "_ElementSetLevelRanges", world.gpu.elementSetLevelRangesHandle.buffer);
                    commands.SetComputeBufferParam(shader, kernel, "_ElementToCommand", cache.elementToCommandBufferHandle.buffer);
                    commands.SetComputeBufferParam(shader, kernel, "_CommandSlotInfo", slotInfo);
                    commands.SetComputeBufferParam(shader, kernel, "_IndirectArgs", args);
                    commands.SetComputeBufferParam(shader, kernel, "_InstanceToEntity", instances);
                    if (gpuBuild.totalFading > 0) commands.SetComputeBufferParam(shader, kernel, "_InstanceFade", fades);
                    commands.DispatchCompute(shader, kernel, (world.entityHighWater + 63) / 64, 1, 1);
                    Graphics.ExecuteCommandBuffer(commands);

                    var argValues = new uint[occupiedDraws * 5];
                    var instanceValues = new uint[gpuBuild.instanceCount];
                    var fadeValues = new float[math.max(1, gpuBuild.totalFading)];
                    args.GetData(argValues);
                    instances.GetData(instanceValues);
                    if (gpuBuild.totalFading > 0) fades.GetData(fadeValues);

                    var seenKeys = new HashSet<(int, bool)>();
                    for (int d = 0; d < occupiedDraws; ++d)
                    {
                        MeshDrawCall draw = gpuBuild.draws[d];
                        MeshDrawCommandBinding binding = cache.GetBinding(draw.command);
                        string label = $"draw {d} command {draw.command}, {(draw.fading ? "fading" : "stable")}";
                        seenKeys.Add((draw.command, draw.fading));
                        List<(uint entity, float fade)> expected = cpu[(draw.command, draw.fading)];
                        int argsBase = d * 5;
                        Assert.AreEqual(binding.indexCount, argValues[argsBase + 0], label);
                        Assert.AreEqual((uint)expected.Count, argValues[argsBase + 1], label);
                        Assert.AreEqual(binding.indexStart, argValues[argsBase + 2], label);
                        Assert.AreEqual(binding.baseVertex, argValues[argsBase + 3], label);
                        Assert.AreEqual(0u, argValues[argsBase + 4], label);
                        var gpu = new List<(uint entity, float fade)>();
                        for (int i = 0; i < expected.Count; ++i)
                        {
                            int inst = draw.instanceOffset + i;
                            float factor = draw.fading ? fadeValues[inst - gpuBuild.totalStable] : 0f;
                            gpu.Add((instanceValues[inst], factor));
                        }
                        expected.Sort();
                        gpu.Sort();
                        for (int i = 0; i < expected.Count; ++i)
                        {
                            Assert.AreEqual(expected[i].entity, gpu[i].entity, label);
                            Assert.AreEqual(expected[i].fade, gpu[i].fade, label);
                        }
                    }
                    CollectionAssert.AreEquivalent(cpu.Keys, seenKeys, "Occupied draws cover exactly every CPU non-empty range.");

                    // A view mask with zero visible entities produces 0 occupied draws cleanly.
                    using var zeroMask = new NativeArray<uint>(world.entityHighWater, Allocator.TempJob);
                    using MeshDrawListBuild emptyBuild = MeshDrawListBuild.ScheduleStateGPU(cache, world, zeroMask, lodNative, 1u, default);
                    emptyBuild.job.Complete();
                    Assert.AreEqual(0, emptyBuild.draws.Length, "Zero visible entities yield 0 indirect draws.");

                    // Freed command slot is reused on the next ElementSet commit.
                    Material reusedMaterial = fixture.Material(0, 0);
                    MeshEntityId reusedEntity;
                    MeshElementSetId reusedSet;
                    using (MeshWorldUpdate update = world.BeginUpdate())
                    {
                        reusedEntity = MeshTestUtility.CreateEntity(update, new float3(0.6f, 0, 0));
                        reusedSet = MeshTestUtility.SetSingleElement(update, reusedEntity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(reusedMaterial), MeshTestUtility.StateOf(reusedMaterial));
                        update.Commit();
                    }
                    world.UpdateResidency();
                    Assert.AreEqual(commandCount, cache.commandHighWater);
                    Assert.AreEqual(freeCommand, cache.elementToCommand[world.elementSets[(int)reusedSet.Index].elementOffset]);

                    using var run = MeshProducerRun.ForWorld(shader, world, InfinityMeshPasses.GBuffer);
                    MeshTestUtility.CullBatchOnCPU(world, new[] { context }, out uint[] nextMask, out uint[] nextLod, out _, out _);
                    run.SetBatchVisibility(nextMask, nextLod);
                    List<MeshDrawnInstance> reusedGpu = run.BuildList(dither: true);
                    Assert.IsTrue(reusedGpu.Contains(new MeshDrawnInstance((int)reusedEntity.Index, freeCommand, 0f)),
                        "The reused command slot receives its new visible member.");
                }
                finally
                {
                    gpuBuild.Dispose();
                    maskNative.Dispose();
                    lodNative.Dispose();
                    foreach (GraphicsBuffer buffer in buffers) buffer.Release();
                    Object.DestroyImmediate(shader);
                }
            }
        }

        [Test]
        public void StateCount_ClearsADirtyRowBeforeCounting()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh mesh = fixture.Mesh(1);
                Material material = fixture.Material(0, 0);
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    MeshEntityId entity = MeshTestUtility.CreateEntity(update, new float3(1, 0, 0));
                    MeshTestUtility.SetSingleElement(update, entity, MeshTestUtility.Id(mesh), 0, MeshTestUtility.Id(material), MeshTestUtility.StateOf(material));
                    update.Commit();
                }
                MeshPassCache cache = world.GetPassCache(InfinityMeshPasses.GBuffer);
                MeshCullingContext context = MeshTestUtility.CameraContext();
                MeshTestUtility.CullBatchOnCPU(world, new[] { context }, out uint[] viewMask, out uint[] lodSelection, out _, out _);
                int entityCount = world.entityHighWater;
                int commandHighWater = math.max(1, cache.commandHighWater);
                int words = commandHighWater * 2;
                var masks = new NativeArray<uint>(viewMask, Allocator.TempJob);
                var lods = new NativeArray<uint>(lodSelection, Allocator.TempJob);
                var dirty = new NativeArray<int>(words, Allocator.TempJob);
                var clean = new NativeArray<int>(words, Allocator.TempJob);
                try
                {
                    for (int i = 0; i < words; ++i)
                    {
                        dirty[i] = 9;
                    }
                    ScheduleCount(world, cache, masks, lods, entityCount, commandHighWater, dirty).Complete();
                    ScheduleCount(world, cache, masks, lods, entityCount, commandHighWater, clean).Complete();
                    bool counted = false;
                    for (int i = 0; i < words; ++i)
                    {
                        Assert.AreEqual(clean[i], dirty[i], $"row {i}");
                        Assert.Less(dirty[i], 9, $"row {i} kept its uninitialized value");
                        counted |= dirty[i] > 0;
                    }
                    Assert.IsTrue(counted, "The visible entity increments a command.");
                }
                finally
                {
                    masks.Dispose();
                    lods.Dispose();
                    dirty.Dispose();
                    clean.Dispose();
                }
            }
        }

        private static JobHandle ScheduleCount(MeshWorld world, MeshPassCache cache, NativeArray<uint> masks, NativeArray<uint> lods,
            int entityCount, int commandHighWater, NativeArray<int> chunkCounts)
        {
            return new MeshStateCountJob
            {
                entities = world.entities,
                elementSets = world.elementSets,
                elementToCommand = cache.elementToCommand,
                viewMask = masks,
                lodSelection = lods,
                entityCount = entityCount,
                chunkSize = entityCount,
                commandHighWater = commandHighWater,
                viewBitMask = 1u,
                requireEntityFlags = cache.desc.requireEntityFlags,
                ditherLod = cache.desc.ditherLODTransitions,
                chunkCounts = chunkCounts
            }.Schedule(1, 1, default);
        }

        [Test]
        public void FadeBand_InstanceCountStaysWithinThePassCapacity()
        {
            using (var fixture = new MeshWorldFixture())
            {
                MeshWorld world = fixture.world;
                Mesh mesh = fixture.Mesh(2);
                Material[] materials = { fixture.Material(0, 0), fixture.Material(1, 0) };
                MeshLODChain chain = MeshLODChain.Create(new[] { 0.5f, 0f }, 0.2f);
                const int count = 4;
                using (MeshWorldUpdate update = world.BeginUpdate())
                {
                    for (int i = 0; i < count; ++i)
                    {
                        var center = new float3(0.91f, i * 0.01f, 0f);
                        MeshEntityId entity = MeshTestUtility.CreateEntity(update, center, EMeshEntityFlags.Visible);
                        var elements = new MeshElementDesc[4];
                        int index = 0;
                        for (int lod = 0; lod < 2; ++lod)
                        {
                            for (int subMesh = 0; subMesh < 2; ++subMesh)
                            {
                                Material material = materials[(subMesh + lod) % materials.Length];
                                elements[index++] = new MeshElementDesc
                                {
                                    meshId = MeshTestUtility.Id(mesh),
                                    submesh = subMesh,
                                    level = (byte)lod,
                                    materialId = MeshTestUtility.Id(material),
                                    materialState = MeshTestUtility.StateOf(material)
                                };
                            }
                        }
                        update.SetEntityElementSet(entity, chain, elements);
                    }
                    update.Commit();
                }

                MeshCullingContext context = MeshTestUtility.CameraContext();
                MeshTestUtility.CullBatchOnCPU(world, new[] { context }, out uint[] viewMask, out uint[] lodSelection, out _, out _);
                for (int e = 0; e < world.entityHighWater; ++e)
                {
                    if ((world.entityGenerations[e] & 1u) == 0u)
                    {
                        continue;
                    }
                    Assert.AreNotEqual(0u, viewMask[e] == 0u ? 0u : lodSelection[e], $"entity {e} is visible");
                    uint fadeBits = lodSelection[e] >> MeshLODSelection.FadeShift;
                    Assert.AreNotEqual(MeshLODSelection.StableFade, fadeBits, $"entity {e} is inside the LOD transition band");
                }

                MeshPassCache cache = world.GetPassCache(InfinityMeshPasses.GBuffer);
                MeshDrawListBuild cpu = MeshTestUtility.BuildOnCPU(world, InfinityMeshPasses.GBuffer, context);
                try
                {
                    Assert.LessOrEqual(cpu.instanceCount, cache.maxInstanceCount);
                    Assert.LessOrEqual(cpu.fadeCount, cache.maxFadingInstanceCount);
                    Assert.Greater(cpu.fadeCount, 0);
                }
                finally
                {
                    cpu.Dispose();
                }

                if (!world.gpuBackend.isSupported)
                {
                    return;
                }
                var masks = new NativeArray<uint>(viewMask, Allocator.TempJob);
                var lods = new NativeArray<uint>(lodSelection, Allocator.TempJob);
                MeshDrawListBuild gpu = MeshDrawListBuild.ScheduleStateGPU(cache, world, masks, lods, 1u, default);
                try
                {
                    gpu.job.Complete();
                    Assert.LessOrEqual(gpu.instanceCount, cache.maxInstanceCount);
                    Assert.LessOrEqual(gpu.fadeCount, cache.maxFadingInstanceCount);
                }
                finally
                {
                    gpu.Dispose();
                    masks.Dispose();
                    lods.Dispose();
                }
            }
        }
    }
}
