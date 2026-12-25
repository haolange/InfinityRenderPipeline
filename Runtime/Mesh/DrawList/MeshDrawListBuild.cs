using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Jobs.LowLevel.Unsafe;
using Unity.Mathematics;
using InfinityTech.Core.Geometry;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>Sort-key segment packing. Values saturate to their segment; nothing is silently truncated.</summary>
    internal static class SortKeyPacking
    {
        public static ulong SaturateUnsigned(int value, int bits)
        {
            ulong max = (1ul << bits) - 1ul;
            return value <= 0 ? 0ul : math.min((ulong)value, max);
        }

        public static ulong SaturateSigned(int value, int bits)
        {
            long bias = 1L << (bits - 1);
            return (ulong)(math.clamp((long)value, -bias, bias - 1) + bias);
        }

        public static ulong Pack(ulong segment, int shift) => segment << shift;
    }

    /// <summary>
    /// One visible (entity, command) pair of a translucent draw list. <c>fade</c> is 0 for the stable LOD and the signed
    /// dither factor inside a cross-fade band: +f for the outgoing level, -f for the incoming one.
    /// </summary>
    internal struct MeshDrawInstance
    {
        public ulong key;
        public int command;
        public int entity;
        public float fade;

        public bool fading => fade != 0;
    }

    /// <summary>
    /// A run of instances that one draw call submits: <c>instanceToEntity[instanceOffset .. +instanceCount)</c>. A fading run
    /// draws with INFINITY_LOD_DITHER and reads its per-instance factor from the parallel fade table offset by fade base.
    /// </summary>
    internal struct MeshDrawCall
    {
        public int command;
        public int instanceOffset;
        public int instanceCount;
        public bool fading;
    }

    /// <summary>Total order of translucent draw items: key, command, entity, then fade.</summary>
    internal struct MeshDrawInstanceComparer : IComparer<MeshDrawInstance>
    {
        public int Compare(MeshDrawInstance a, MeshDrawInstance b)
        {
            int c = a.key.CompareTo(b.key);
            if (c != 0)
            {
                return c;
            }
            c = a.command.CompareTo(b.command);
            if (c != 0)
            {
                return c;
            }
            c = a.entity.CompareTo(b.entity);
            // The same mesh may fill two LOD levels: one entity then has an outgoing and an incoming item of one command.
            return c != 0 ? c : a.fade.CompareTo(b.fade);
        }
    }

    /// <summary>Which range of its command one element fills.</summary>
    internal static class MeshDrawLod
    {
        /// <summary>
        /// Whether an element of LOD level <paramref name="elementLod"/> draws under its entity's packed view visibility, and
        /// its signed dither factor (0 = stable). Inside the band of the selected level a dithering pass draws the outgoing
        /// level +f and the next level -f, so the two patterns are complementary; at fade bits 0 only the incoming level draws.
        /// Without dithering only the selected level draws. Mirrors <c>Compute_MeshDrawPipeline.compute</c>.
        /// </summary>
        public static bool Range(uint visibility, uint elementLod, bool dither, out float factor)
        {
            factor = 0;
            if (visibility == 0u)
            {
                return false;
            }
            uint level = (visibility >> MeshLODSelection.LevelShift) & 0xFFu;
            uint fadeBits = visibility >> MeshLODSelection.FadeShift;
            bool fading = dither && fadeBits != MeshLODSelection.StableFade;
            float fade = fadeBits / MeshLODSelection.FadeScale;
            if (elementLod == level)
            {
                if (!fading)
                {
                    return true;
                }
                if (fadeBits == 0u)
                {
                    return false;
                }
                factor = fade;
                return true;
            }
            if (fading && elementLod == level + 1u)
            {
                factor = -math.max(fade, 1e-6f);
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Parallel chunk counter for State-key draw lists: inspects visible, eligible entities and visits only the entity's
    /// active LOD level(s) in its shared <see cref="MeshElementSet"/>, incrementing lock-free per-chunk command counters.
    /// </summary>
    [BurstCompile]
    internal struct MeshStateCountJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<MeshEntity> entities;
        [ReadOnly] public NativeArray<MeshElementSet> elementSets;
        [ReadOnly] public NativeArray<int> elementToCommand;
        [ReadOnly] public NativeArray<uint> viewMask;
        [ReadOnly] public NativeArray<uint> lodSelection;
        public int entityCount;
        public int chunkSize;
        public int commandHighWater;
        public uint viewBitMask;
        public EMeshEntityFlags requireEntityFlags;
        public bool ditherLod;
        [NativeDisableParallelForRestriction] public NativeArray<int> chunkCounts;

        public void Execute(int chunk)
        {
            int begin = chunk * chunkSize;
            int end = math.min(entityCount, begin + chunkSize);
            int chunkBase = chunk * commandHighWater * 2;
            int row = commandHighWater * 2;
            for (int i = 0; i < row; ++i)
            {
                chunkCounts[chunkBase + i] = 0;
            }
            for (int entity = begin; entity < end; ++entity)
            {
                if ((viewMask[entity] & viewBitMask) == 0u)
                {
                    continue;
                }
                uint packed = lodSelection[entity];
                if (packed == 0u)
                {
                    continue;
                }
                MeshEntity record = entities[entity];
                if (record.elementSetIndex < 0 || (record.desc.flags & requireEntityFlags) != requireEntityFlags)
                {
                    continue;
                }
                MeshElementSet set = elementSets[record.elementSetIndex];
                uint level = (packed >> MeshLODSelection.LevelShift) & 0xFFu;
                uint fadeBits = packed >> MeshLODSelection.FadeShift;
                bool fading = ditherLod && fadeBits != MeshLODSelection.StableFade;
                if (!fading)
                {
                    CountLevel(set, (int)level, chunkBase, 0);
                }
                else
                {
                    if (fadeBits > 0u)
                    {
                        CountLevel(set, (int)level, chunkBase, 1);
                    }
                    if ((int)level + 1 < set.lod.count)
                    {
                        CountLevel(set, (int)level + 1, chunkBase, 1);
                    }
                }
            }
        }

        private void CountLevel(in MeshElementSet set, int level, int chunkBase, int range)
        {
            set.GetLevelRange(level, out int offset, out int count);
            for (int i = 0; i < count; ++i)
            {
                int cmd = elementToCommand[offset + i];
                if (cmd >= 0)
                {
                    int index = chunkBase + cmd * 2 + range;
                    chunkCounts[index]++;
                }
            }
        }
    }

    internal static class MeshStateAllocateCore
    {
        public static void Execute(
            bool gpu,
            in NativeArray<int> commandOrder,
            in NativeArray<uint3> commandGeometry,
            NativeArray<int> chunkCounts,
            NativeArray<int> sums,
            int chunkCount,
            int commandHighWater,
            ref NativeList<MeshDrawCall> draws,
            NativeArray<int> totals,
            NativeArray<uint4> commandSlotInfo,
            ref NativeList<uint> indirectArgs)
        {
            draws.Clear();
            if (gpu)
            {
                indirectArgs.Clear();
                for (int cmd = 0; cmd < commandHighWater; ++cmd)
                {
                    commandSlotInfo[cmd] = new uint4(0xFFFFFFFFu, 0u, 0xFFFFFFFFu, 0u);
                }
            }

            int row = commandHighWater * 2;
            for (int i = 0; i < row; ++i)
            {
                sums[i] = 0;
            }
            for (int c = 0; c < chunkCount; ++c)
            {
                int chunkBase = c * row;
                for (int i = 0; i < row; ++i)
                {
                    sums[i] += chunkCounts[chunkBase + i];
                }
            }

            int runningOffset = 0;
            int totalStable = 0;
            for (int range = 0; range < 2; ++range)
            {
                for (int i = 0; i < commandOrder.Length; ++i)
                {
                    int cmd = commandOrder[i];
                    int sumIndex = cmd * 2 + range;
                    int sum = sums[sumIndex];
                    sums[sumIndex] = runningOffset;
                    if (sum == 0)
                    {
                        continue;
                    }
                    if (gpu)
                    {
                        uint drawIndex = (uint)draws.Length;
                        uint4 info = commandSlotInfo[cmd];
                        if (range == 0)
                        {
                            info.x = drawIndex;
                            info.y = (uint)runningOffset;
                        }
                        else
                        {
                            info.z = drawIndex;
                            info.w = (uint)runningOffset;
                        }
                        commandSlotInfo[cmd] = info;
                        uint3 geom = commandGeometry[cmd];
                        indirectArgs.Add(geom.x);
                        indirectArgs.Add(0u);
                        indirectArgs.Add(geom.y);
                        indirectArgs.Add(geom.z);
                        indirectArgs.Add(0u);
                    }
                    draws.Add(new MeshDrawCall
                    {
                        command = cmd,
                        instanceOffset = runningOffset,
                        instanceCount = sum,
                        fading = range == 1
                    });
                    runningOffset += sum;
                }
                if (range == 0)
                {
                    totalStable = runningOffset;
                    totals[0] = totalStable;
                }
            }
            totals[1] = runningOffset - totalStable;

            for (int c = 0; c < chunkCount; ++c)
            {
                int chunkBase = c * row;
                for (int i = 0; i < row; ++i)
                {
                    int count = chunkCounts[chunkBase + i];
                    chunkCounts[chunkBase + i] = sums[i];
                    sums[i] += count;
                }
            }
        }
    }

    [BurstCompile]
    internal struct MeshStateCPUAllocateJob : IJob
    {
        [ReadOnly] public NativeArray<int> commandOrder;
        public NativeArray<int> chunkCounts;
        public NativeArray<int> sums;
        public int chunkCount;
        public int commandHighWater;
        public NativeList<MeshDrawCall> draws;
        [WriteOnly] public NativeArray<int> totals;

        public void Execute()
        {
            NativeArray<uint3> noGeom = default;
            NativeArray<uint4> noSlotInfo = default;
            NativeList<uint> noArgs = default;
            MeshStateAllocateCore.Execute(false, commandOrder, noGeom, chunkCounts, sums, chunkCount, commandHighWater,
                ref draws, totals, noSlotInfo, ref noArgs);
        }
    }

    [BurstCompile]
    internal struct MeshStateGPUAllocateJob : IJob
    {
        [ReadOnly] public NativeArray<int> commandOrder;
        [ReadOnly] public NativeArray<uint3> commandGeometry;
        public NativeArray<int> chunkCounts;
        public NativeArray<int> sums;
        public int chunkCount;
        public int commandHighWater;
        public NativeList<MeshDrawCall> draws;
        [WriteOnly] public NativeArray<int> totals;
        public NativeArray<uint4> commandSlotInfo;
        public NativeList<uint> indirectArgs;

        public void Execute()
        {
            MeshStateAllocateCore.Execute(true, commandOrder, commandGeometry, chunkCounts, sums, chunkCount, commandHighWater,
                ref draws, totals, commandSlotInfo, ref indirectArgs);
        }
    }

    /// <summary>Parallel chunk writer for CPU State-key draw lists: scatters directly into exact instance ranges.</summary>
    [BurstCompile]
    internal struct MeshStateCPUWriteJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<MeshEntity> entities;
        [ReadOnly] public NativeArray<MeshElementSet> elementSets;
        [ReadOnly] public NativeArray<int> elementToCommand;
        [ReadOnly] public NativeArray<uint> viewMask;
        [ReadOnly] public NativeArray<uint> lodSelection;
        [ReadOnly] public NativeArray<int> totals;
        public int entityCount;
        public int chunkSize;
        public int commandHighWater;
        public uint viewBitMask;
        public EMeshEntityFlags requireEntityFlags;
        public bool ditherLod;
        [NativeDisableParallelForRestriction] public NativeArray<int> chunkCounts;
        [NativeDisableParallelForRestriction] [WriteOnly] public NativeArray<uint> instanceToEntity;
        [NativeDisableParallelForRestriction] [WriteOnly] public NativeArray<float> instanceFade;

        public void Execute(int chunk)
        {
            int totalStable = totals[0];
            int totalFading = totals[1];
            if (totalStable + totalFading == 0)
            {
                return;
            }
            bool hasFade = totalFading > 0 && instanceFade.Length > 0;
            int begin = chunk * chunkSize;
            int end = math.min(entityCount, begin + chunkSize);
            int chunkBase = chunk * commandHighWater * 2;
            for (int entity = begin; entity < end; ++entity)
            {
                if ((viewMask[entity] & viewBitMask) == 0u)
                {
                    continue;
                }
                uint packed = lodSelection[entity];
                if (packed == 0u)
                {
                    continue;
                }
                MeshEntity record = entities[entity];
                if (record.elementSetIndex < 0 || (record.desc.flags & requireEntityFlags) != requireEntityFlags)
                {
                    continue;
                }
                MeshElementSet set = elementSets[record.elementSetIndex];
                uint level = (packed >> MeshLODSelection.LevelShift) & 0xFFu;
                uint fadeBits = packed >> MeshLODSelection.FadeShift;
                bool fading = ditherLod && fadeBits != MeshLODSelection.StableFade;
                if (!fading)
                {
                    WriteLevel(set, (int)level, entity, chunkBase, 0, totalStable, 0f, false);
                }
                else
                {
                    float fade = fadeBits / MeshLODSelection.FadeScale;
                    if (fadeBits > 0u)
                    {
                        WriteLevel(set, (int)level, entity, chunkBase, 1, totalStable, fade, hasFade);
                    }
                    if ((int)level + 1 < set.lod.count)
                    {
                        WriteLevel(set, (int)level + 1, entity, chunkBase, 1, totalStable, -math.max(fade, 1e-6f), hasFade);
                    }
                }
            }
        }

        private void WriteLevel(in MeshElementSet set, int level, int entity, int chunkBase, int range, int totalStable, float factor, bool writeFade)
        {
            set.GetLevelRange(level, out int offset, out int count);
            for (int i = 0; i < count; ++i)
            {
                int cmd = elementToCommand[offset + i];
                if (cmd < 0)
                {
                    continue;
                }
                int cursorIndex = chunkBase + cmd * 2 + range;
                int dst = chunkCounts[cursorIndex];
                chunkCounts[cursorIndex] = dst + 1;
                instanceToEntity[dst] = (uint)entity;
                if (writeFade)
                {
                    instanceFade[dst - totalStable] = factor;
                }
            }
        }
    }

    /// <summary>Entity-level gather for translucent draw lists; evaluates distance once per visible entity and only drawn LODs.</summary>
    [BurstCompile]
    internal struct MeshTranslucentGatherJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<MeshEntity> entities;
        [ReadOnly] public NativeArray<MeshElementSet> elementSets;
        [ReadOnly] public NativeArray<int> elementToCommand;
        [ReadOnly] public NativeArray<BoundingBox> bounds;
        [ReadOnly] public NativeArray<uint> viewMask;
        [ReadOnly] public NativeArray<uint> lodSelection;
        public uint viewBitMask;
        public EMeshEntityFlags requireEntityFlags;
        public float3 origin;
        public bool ditherLod;
        public NativeList<MeshDrawInstance>.ParallelWriter items;

        public void Execute(int entity)
        {
            if ((viewMask[entity] & viewBitMask) == 0u)
            {
                return;
            }
            uint packed = lodSelection[entity];
            if (packed == 0u)
            {
                return;
            }
            MeshEntity record = entities[entity];
            if (record.elementSetIndex < 0 || (record.desc.flags & requireEntityFlags) != requireEntityFlags)
            {
                return;
            }
            ulong sortKey = TranslucentColorSortKey.Eval(record.priority, math.length(bounds[entity].center - origin));
            MeshElementSet set = elementSets[record.elementSetIndex];
            uint level = (packed >> MeshLODSelection.LevelShift) & 0xFFu;
            uint fadeBits = packed >> MeshLODSelection.FadeShift;
            bool fading = ditherLod && fadeBits != MeshLODSelection.StableFade;
            if (!fading)
            {
                EmitLevel(set, (int)level, entity, sortKey, 0f);
            }
            else
            {
                float fade = fadeBits / MeshLODSelection.FadeScale;
                if (fadeBits > 0u)
                {
                    EmitLevel(set, (int)level, entity, sortKey, fade);
                }
                if ((int)level + 1 < set.lod.count)
                {
                    EmitLevel(set, (int)level + 1, entity, sortKey, -math.max(fade, 1e-6f));
                }
            }
        }

        private void EmitLevel(in MeshElementSet set, int level, int entity, ulong sortKey, float factor)
        {
            set.GetLevelRange(level, out int offset, out int count);
            for (int i = 0; i < count; ++i)
            {
                int cmd = elementToCommand[offset + i];
                if (cmd >= 0)
                {
                    items.AddNoResize(new MeshDrawInstance
                    {
                        key = sortKey,
                        command = cmd,
                        entity = entity,
                        fade = factor
                    });
                }
            }
        }
    }

    [BurstCompile]
    internal struct MeshDrawSortJob : IJob
    {
        public NativeList<MeshDrawInstance> items;
        public MeshDrawInstanceComparer comparer;

        public void Execute() => items.AsArray().Sort(comparer);
    }

    [BurstCompile]
    internal struct MeshDrawMergeJob : IJob
    {
        [ReadOnly] public NativeList<MeshDrawInstance> items;
        public NativeList<MeshDrawCall> draws;
        [WriteOnly] public NativeArray<uint> instanceToEntity;
        [WriteOnly] public NativeArray<float> instanceFade;

        public void Execute()
        {
            draws.Clear();
            bool hasFade = instanceFade.Length > 0;
            for (int instance = 0; instance < items.Length; ++instance)
            {
                MeshDrawInstance item = items[instance];
                instanceToEntity[instance] = (uint)item.entity;
                if (hasFade)
                {
                    instanceFade[instance] = item.fade;
                }
                int last = draws.Length - 1;
                if (last >= 0 && draws[last].command == item.command && draws[last].fading == item.fading)
                {
                    MeshDrawCall run = draws[last];
                    run.instanceCount++;
                    draws[last] = run;
                }
                else
                {
                    draws.Add(new MeshDrawCall
                    {
                        command = item.command,
                        instanceOffset = instance,
                        instanceCount = 1,
                        fading = item.fading
                    });
                }
            }
        }
    }

    /// <summary>
    /// Per-list CPU product scheduled when the graph compiles after its view's culling job: State lists build lock-free
    /// chunk counts and occupied draw metadata (plus tight instance/fade arrays on CPU Direct); TranslucentColor lists gather,
    /// sort, and merge visible entity draws on CPU Direct.
    /// </summary>
    internal struct MeshDrawListBuild : IDisposable
    {
        public bool isState;
        public NativeArray<int> chunkCounts;
        public NativeArray<int> allocateSums;
        public NativeArray<int> totals;
        public NativeArray<uint4> commandSlotInfo;
        public NativeList<uint> indirectArgs;
        public NativeList<MeshDrawInstance> items;
        public NativeList<MeshDrawCall> draws;
        public NativeArray<uint> instanceToEntity;
        public NativeArray<float> instanceFade;
        public JobHandle job;

        public bool isCreated => draws.IsCreated;
        public int totalStable => totals.IsCreated && totals.Length >= 2 ? totals[0] : 0;
        public int totalFading => totals.IsCreated && totals.Length >= 2 ? totals[1] : 0;
        public int instanceCount => isState ? totalStable + totalFading : (items.IsCreated ? items.Length : 0);
        public int fadeCount => isState ? totalFading : (instanceFade.IsCreated && instanceFade.Length > 0 && items.IsCreated ? items.Length : 0);
        public int fadeBase => isState ? totalStable : 0;

        private static void ComputeChunks(int entityCount, int cmdHW, out int chunkCount, out int chunkSize)
        {
            int maxChunksByMem = math.max(1, (4 * 1024 * 1024) / (math.max(1, cmdHW) * 2 * sizeof(int)));
            int workers = math.max(1, JobsUtility.JobWorkerCount);
            int targetChunks = entityCount <= 0 ? 1 : math.min(workers, entityCount);
            chunkCount = math.min(targetChunks, maxChunksByMem);
            chunkSize = entityCount <= 0 ? 0 : math.max(1, (entityCount + chunkCount - 1) / chunkCount);
        }

        public static MeshDrawListBuild ScheduleCPU(MeshPassCache cache, MeshWorld world, NativeArray<uint> viewMask, NativeArray<uint> lodSelection,
            uint viewBitMask, float3 origin, JobHandle cullingJob)
        {
            if (cache.desc.sortKey == EMeshSortKey.State)
            {
                return ScheduleStateCPU(cache, world, viewMask, lodSelection, viewBitMask, cullingJob);
            }
            if (cache.desc.sortKey == EMeshSortKey.TranslucentColor)
            {
                return ScheduleTranslucentCPU(cache, world, viewMask, lodSelection, viewBitMask, origin, cullingJob);
            }
            throw new ArgumentOutOfRangeException(nameof(cache.desc.sortKey));
        }

        private static MeshDrawListBuild ScheduleStateCPU(MeshPassCache cache, MeshWorld world, NativeArray<uint> viewMask, NativeArray<uint> lodSelection,
            uint viewBitMask, JobHandle cullingJob)
        {
            int entityCount = world.entityHighWater;
            int cmdHW = math.max(1, cache.commandHighWater);
            ComputeChunks(entityCount, cmdHW, out int chunkCount, out int chunkSize);
            NativeArray<int> commandOrder = cache.GetCommandOrder();
            int maxDraws = math.max(1, commandOrder.Length * (cache.desc.ditherLODTransitions ? 2 : 1));
            int instCap = math.max(1, cache.maxInstanceCount);
            int fadeCap = cache.maxFadingInstanceCount > 0 ? cache.maxFadingInstanceCount : 0;

            var build = new MeshDrawListBuild
            {
                isState = true,
                chunkCounts = new NativeArray<int>(chunkCount * cmdHW * 2, Allocator.TempJob, NativeArrayOptions.UninitializedMemory),
                allocateSums = new NativeArray<int>(cmdHW * 2, Allocator.TempJob, NativeArrayOptions.UninitializedMemory),
                totals = new NativeArray<int>(2, Allocator.TempJob, NativeArrayOptions.UninitializedMemory),
                draws = new NativeList<MeshDrawCall>(maxDraws, Allocator.TempJob),
                instanceToEntity = new NativeArray<uint>(instCap, Allocator.TempJob, NativeArrayOptions.UninitializedMemory),
                instanceFade = new NativeArray<float>(fadeCap, Allocator.TempJob, NativeArrayOptions.UninitializedMemory)
            };

            JobHandle handle = new MeshStateCountJob
            {
                entities = world.entities,
                elementSets = world.elementSets,
                elementToCommand = cache.elementToCommand,
                viewMask = viewMask,
                lodSelection = lodSelection,
                entityCount = entityCount,
                chunkSize = chunkSize,
                commandHighWater = cmdHW,
                viewBitMask = viewBitMask,
                requireEntityFlags = cache.desc.requireEntityFlags,
                ditherLod = cache.desc.ditherLODTransitions,
                chunkCounts = build.chunkCounts
            }.Schedule(chunkCount, 1, cullingJob);

            handle = new MeshStateCPUAllocateJob
            {
                commandOrder = commandOrder,
                chunkCounts = build.chunkCounts,
                sums = build.allocateSums,
                chunkCount = chunkCount,
                commandHighWater = cmdHW,
                draws = build.draws,
                totals = build.totals
            }.Schedule(handle);

            build.job = new MeshStateCPUWriteJob
            {
                entities = world.entities,
                elementSets = world.elementSets,
                elementToCommand = cache.elementToCommand,
                viewMask = viewMask,
                lodSelection = lodSelection,
                totals = build.totals,
                entityCount = entityCount,
                chunkSize = chunkSize,
                commandHighWater = cmdHW,
                viewBitMask = viewBitMask,
                requireEntityFlags = cache.desc.requireEntityFlags,
                ditherLod = cache.desc.ditherLODTransitions,
                chunkCounts = build.chunkCounts,
                instanceToEntity = build.instanceToEntity,
                instanceFade = build.instanceFade
            }.Schedule(chunkCount, 1, handle);

            return build;
        }

        public static MeshDrawListBuild ScheduleStateGPU(MeshPassCache cache, MeshWorld world, NativeArray<uint> viewMask, NativeArray<uint> lodSelection,
            uint viewBitMask, JobHandle cullingJob)
        {
            if (cache.desc.sortKey != EMeshSortKey.State)
            {
                throw new InvalidOperationException($"GPU indirect build requires a State pass, got '{cache.desc.sortKey}'.");
            }
            int entityCount = world.entityHighWater;
            int cmdHW = math.max(1, cache.commandHighWater);
            ComputeChunks(entityCount, cmdHW, out int chunkCount, out int chunkSize);
            NativeArray<int> commandOrder = cache.GetCommandOrder();
            int maxDraws = math.max(1, commandOrder.Length * (cache.desc.ditherLODTransitions ? 2 : 1));

            var build = new MeshDrawListBuild
            {
                isState = true,
                chunkCounts = new NativeArray<int>(chunkCount * cmdHW * 2, Allocator.TempJob, NativeArrayOptions.UninitializedMemory),
                allocateSums = new NativeArray<int>(cmdHW * 2, Allocator.TempJob, NativeArrayOptions.UninitializedMemory),
                totals = new NativeArray<int>(2, Allocator.TempJob, NativeArrayOptions.UninitializedMemory),
                commandSlotInfo = new NativeArray<uint4>(cmdHW, Allocator.TempJob, NativeArrayOptions.UninitializedMemory),
                indirectArgs = new NativeList<uint>(maxDraws * 5, Allocator.TempJob),
                draws = new NativeList<MeshDrawCall>(maxDraws, Allocator.TempJob)
            };

            JobHandle handle = new MeshStateCountJob
            {
                entities = world.entities,
                elementSets = world.elementSets,
                elementToCommand = cache.elementToCommand,
                viewMask = viewMask,
                lodSelection = lodSelection,
                entityCount = entityCount,
                chunkSize = chunkSize,
                commandHighWater = cmdHW,
                viewBitMask = viewBitMask,
                requireEntityFlags = cache.desc.requireEntityFlags,
                ditherLod = cache.desc.ditherLODTransitions,
                chunkCounts = build.chunkCounts
            }.Schedule(chunkCount, 1, cullingJob);

            build.job = new MeshStateGPUAllocateJob
            {
                commandOrder = commandOrder,
                commandGeometry = cache.commandGeometry,
                chunkCounts = build.chunkCounts,
                sums = build.allocateSums,
                chunkCount = chunkCount,
                commandHighWater = cmdHW,
                draws = build.draws,
                totals = build.totals,
                commandSlotInfo = build.commandSlotInfo,
                indirectArgs = build.indirectArgs
            }.Schedule(handle);

            return build;
        }

        private static MeshDrawListBuild ScheduleTranslucentCPU(MeshPassCache cache, MeshWorld world, NativeArray<uint> viewMask, NativeArray<uint> lodSelection,
            uint viewBitMask, float3 origin, JobHandle cullingJob)
        {
            int capacity = math.max(1, cache.maxInstanceCount);
            int fadeCapacity = cache.maxFadingInstanceCount > 0 ? cache.maxFadingInstanceCount : 0;
            var build = new MeshDrawListBuild
            {
                isState = false,
                items = new NativeList<MeshDrawInstance>(capacity, Allocator.TempJob),
                draws = new NativeList<MeshDrawCall>(capacity, Allocator.TempJob),
                instanceToEntity = new NativeArray<uint>(capacity, Allocator.TempJob, NativeArrayOptions.UninitializedMemory),
                instanceFade = new NativeArray<float>(fadeCapacity, Allocator.TempJob, NativeArrayOptions.UninitializedMemory)
            };
            JobHandle handle = new MeshTranslucentGatherJob
            {
                entities = world.entities,
                elementSets = world.elementSets,
                elementToCommand = cache.elementToCommand,
                bounds = world.entityBounds,
                viewMask = viewMask,
                lodSelection = lodSelection,
                viewBitMask = viewBitMask,
                requireEntityFlags = cache.desc.requireEntityFlags,
                origin = origin,
                ditherLod = cache.desc.ditherLODTransitions,
                items = build.items.AsParallelWriter()
            }.Schedule(world.entityHighWater, 64, cullingJob);

            handle = new MeshDrawSortJob
            {
                items = build.items,
                comparer = default
            }.Schedule(handle);

            build.job = new MeshDrawMergeJob
            {
                items = build.items,
                draws = build.draws,
                instanceToEntity = build.instanceToEntity,
                instanceFade = build.instanceFade
            }.Schedule(handle);
            return build;
        }

        public void Dispose()
        {
            if (isCreated)
            {
                using (MeshDrawProfiling.cpuCleanup.Auto())
                {
                    job.Complete();
                }
            }
            else
            {
                job.Complete();
            }
            if (chunkCounts.IsCreated)
            {
                chunkCounts.Dispose();
            }
            if (allocateSums.IsCreated)
            {
                allocateSums.Dispose();
            }
            if (totals.IsCreated)
            {
                totals.Dispose();
            }
            if (commandSlotInfo.IsCreated)
            {
                commandSlotInfo.Dispose();
            }
            if (indirectArgs.IsCreated)
            {
                indirectArgs.Dispose();
            }
            if (items.IsCreated)
            {
                items.Dispose();
            }
            if (draws.IsCreated)
            {
                draws.Dispose();
            }
            if (instanceToEntity.IsCreated)
            {
                instanceToEntity.Dispose();
            }
            if (instanceFade.IsCreated)
            {
                instanceFade.Dispose();
            }
            this = default;
        }
    }
}
