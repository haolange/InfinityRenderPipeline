using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.MeshPipeline
{
    /// <summary>Command identity inside one pass cache: the world's section and material slots.</summary>
    internal struct MeshDrawCommandKey : IEquatable<MeshDrawCommandKey>
    {
        public int section;
        public int material;

        public MeshDrawCommandKey(int section, int material)
        {
            this.section = section;
            this.material = material;
        }
        public bool Equals(MeshDrawCommandKey other) => section == other.section && material == other.material;
        public override bool Equals(object obj) => obj is MeshDrawCommandKey other && Equals(other);
        public override int GetHashCode() => unchecked(section * 397 ^ material);
    }

    /// <summary>A cached draw command of one pass: one mesh section with one material. A slot with refCount 0 is free.</summary>
    internal struct MeshDrawCommand
    {
        public MeshDrawCommandKey key;
        public int refCount;
        /// <summary>Shader-state rank, material slot and section slot, each saturated into its segment.</summary>
        public ulong stateKey;
    }

    /// <summary>Managed objects and submesh range a command draws with, resolved when the command is created.</summary>
    internal struct MeshDrawCommandBinding
    {
        public Mesh mesh;
        public Material material;
        public int passIndex;
        public int submesh;
        public uint indexCount, indexStart, baseVertex;
        public bool reportedMissing;
    }

    internal struct ShaderState : IEquatable<ShaderState>
    {
        public ulong shader;
        public int pass;
        public bool Equals(ShaderState other) => shader == other.shader && pass == other.pass;
        public override bool Equals(object obj) => obj is ShaderState other && Equals(other);
        public override int GetHashCode() => unchecked(shader.GetHashCode() * 397 ^ pass);
    }

    /// <summary>Per-pass summary of one deduplicated <see cref="MeshElementSet"/>.</summary>
    internal struct PassElementSetInfo
    {
        public byte hasAny;
        public int maxTotal;
        public int maxFading;
        public int eligibleEntityCount;
    }

    struct PendingEntityTransition
    {
        public byte oldHasAny;
        public int newSet;
    }

    /// <summary>
    /// The cached commands of one <see cref="MeshPassDesc"/>: maps deduplicated set elements to pass commands, tracks per-set
    /// stable/fading worst-case instance bounds, and tracks per-entity membership in O(dirty entities + dirty sets).
    /// </summary>
    internal sealed class MeshPassCache : IDisposable
    {
        public const int NoCommand = -1;
        public const int MaxCommandSlots = 0x00FFFFFF;

        public readonly MeshPassDesc desc;
        internal readonly ProfilingSampler passSampler;
        internal readonly ProfilerMarker scheduleMarker, completeMarker, uploadMarker, drawMarker;
        readonly uint m_RouteMask;
        NativeList<int> m_ElementToCommand;
        NativeList<PassElementSetInfo> m_SetInfo;
        NativeList<int> m_EntityActiveSet;
        NativeList<MeshDrawCommand> m_Commands;
        NativeList<uint3> m_CommandGeometry;
        readonly List<MeshDrawCommandBinding> m_Bindings = new List<MeshDrawCommandBinding>(64);
        NativeParallelHashMap<MeshDrawCommandKey, int> m_Lookup;
        NativeList<int> m_FreeCommands;
        NativeList<int> m_PendingEntities;
        NativeList<int> m_RebuildSets;
        NativeList<PassElementSetInfo> m_RebuildOldInfo;
        NativeList<PendingEntityTransition> m_EntityTransitions;
        NativeParallelHashMap<int, int> m_EligibleDelta;
        NativeParallelHashMap<int, byte> m_SeenRebuildSets;
        NativeList<int> m_CommandOrder;
        uint m_CommandOrderRevision = uint.MaxValue;
        uint m_SetTableRevision;
        uint m_UploadedSetTableRevision = uint.MaxValue;
        readonly Dictionary<ShaderState, int> m_StateRanks = new Dictionary<ShaderState, int>(16);
        readonly Dictionary<MeshDrawCommandKey, MeshDrawCommandBinding> m_Prepared = new Dictionary<MeshDrawCommandKey, MeshDrawCommandBinding>(16);
        int m_ShaderEpoch;
        BufferHandle m_ElementToCommandBufferHandle;
        int m_ElementToCommandCapacity;
        bool m_Disposed;

        public int memberEntityCount
        {
            get;
            private set;
        }
        public int maxInstanceCount
        {
            get;
            private set;
        }
        public int maxFadingInstanceCount
        {
            get;
            private set;
        }
        public int commandCount
        {
            get;
            private set;
        }
        public int commandHighWater => m_Commands.Length;
        /// <summary>Advances whenever pass membership, commands or instance bounds change.</summary>
        public uint revision
        {
            get;
            private set;
        }

        internal NativeArray<int> elementToCommand => m_ElementToCommand.AsArray();
        internal NativeArray<MeshDrawCommand> commands => m_Commands.AsArray();
        internal NativeArray<uint3> commandGeometry => m_CommandGeometry.AsArray();
        internal BufferHandle elementToCommandBufferHandle => m_ElementToCommandBufferHandle;

        // The world validates its pass table; the route authority throws for a LightMode it does not route, before any
        // native allocation.
        internal MeshPassCache(in MeshPassDesc desc)
        {
            this.desc = desc;
            passSampler = MeshDrawProfiling.PassSampler(desc);
            scheduleMarker = MeshDrawProfiling.CpuMarker("Schedule", desc);
            completeMarker = MeshDrawProfiling.CpuMarker("Complete", desc);
            uploadMarker = MeshDrawProfiling.CpuMarker("Upload", desc);
            drawMarker = MeshDrawProfiling.CpuMarker("Draw", desc);
            for (int route = 0; route <= 1; ++route)
                for (int stage = 0; stage <= 3; ++stage)
                    if (MaterialRouteUtility.RouteEnablesPass(route, stage, desc.lightMode, true))
                    {
                        m_RouteMask |= 1u << (route * 4 + stage);
                    }
            m_ElementToCommand = new NativeList<int>(256, Allocator.Persistent);
            m_SetInfo = new NativeList<PassElementSetInfo>(64, Allocator.Persistent);
            m_EntityActiveSet = new NativeList<int>(1024, Allocator.Persistent);
            m_Commands = new NativeList<MeshDrawCommand>(64, Allocator.Persistent);
            m_CommandGeometry = new NativeList<uint3>(64, Allocator.Persistent);
            m_Lookup = new NativeParallelHashMap<MeshDrawCommandKey, int>(64, Allocator.Persistent);
            m_FreeCommands = new NativeList<int>(16, Allocator.Persistent);
            m_PendingEntities = new NativeList<int>(64, Allocator.Persistent);
            m_RebuildSets = new NativeList<int>(32, Allocator.Persistent);
            m_RebuildOldInfo = new NativeList<PassElementSetInfo>(32, Allocator.Persistent);
            m_EntityTransitions = new NativeList<PendingEntityTransition>(64, Allocator.Persistent);
            m_EligibleDelta = new NativeParallelHashMap<int, int>(64, Allocator.Persistent);
            m_SeenRebuildSets = new NativeParallelHashMap<int, byte>(64, Allocator.Persistent);
            m_CommandOrder = new NativeList<int>(64, Allocator.Persistent);
            m_ShaderEpoch = MeshPassShaderUtility.shaderEpoch;
        }

        public MeshDrawCommandBinding GetBinding(int command) => m_Bindings[command];

        public bool IsMember(int entityIndex)
        {
            if ((uint)entityIndex >= (uint)m_EntityActiveSet.Length)
            {
                return false;
            }
            int setIndex = m_EntityActiveSet[entityIndex];
            return (uint)setIndex < (uint)m_SetInfo.Length && m_SetInfo[setIndex].hasAny != 0;
        }

        internal void ReportMissing(int command)
        {
            MeshDrawCommandBinding binding = m_Bindings[command];
            if (binding.reportedMissing)
            {
                return;
            }
            binding.reportedMissing = true;
            m_Bindings[command] = binding;
            Debug.LogError($"Mesh pass '{desc.lightMode}' command {command} skips its draws: its mesh or material was destroyed without a MeshComponent update.");
        }

        /// <summary>Rebuilds the cache from every live entity and element set of the world.</summary>
        internal void Build(MeshWorld world)
        {
            m_ElementToCommand.Clear();
            m_SetInfo.Clear();
            m_EntityActiveSet.Clear();
            m_Commands.Clear();
            m_CommandGeometry.Clear();
            m_Lookup.Clear();
            m_FreeCommands.Clear();
            m_Bindings.Clear();
            m_CommandOrder.Clear();
            m_StateRanks.Clear();
            memberEntityCount = 0;
            maxInstanceCount = 0;
            maxFadingInstanceCount = 0;
            commandCount = 0;

            var allEntities = new NativeList<int>(math.max(1, world.entityHighWater), Allocator.Temp);
            var allSets = new NativeList<int>(math.max(1, world.elementSetHighWater), Allocator.Temp);
            for (int e = 0; e < world.entityHighWater; ++e)
            {
                if (world.IsEntitySlotLive(e))
                {
                    allEntities.Add(e);
                }
            }
            for (int s = 0; s < world.elementSetHighWater; ++s)
            {
                if (world.IsElementSetSlotLive(s) && world.elementSets[s].refCount > 0)
                {
                    allSets.Add(s);
                }
            }
            try
            {
                Prepare(world, allEntities.AsArray(), allSets.AsArray());
                Apply(world);
                unchecked
                {
                    m_SetTableRevision++;
                    revision++;
                }
                m_CommandOrderRevision = uint.MaxValue;
            }
            finally
            {
                allEntities.Dispose();
                allSets.Dispose();
            }
        }

        bool ElementQualifies(MeshWorld world, in MeshElementSetElement element, out MeshDrawCommandKey key)
        {
            key = default;
            if (element.materialIndex < 0)
            {
                return false;
            }
            MeshMaterialState state = world.materials[element.materialIndex].state;
            if ((m_RouteMask & (1u << (state.route * 4 + state.stage))) == 0)
            {
                return false;
            }
            if (!MaterialRouteUtility.RouteEnablesPass(state.route, state.stage, desc.lightMode, state.emissive != 0))
            {
                return false;
            }
            if (state.renderQueue < desc.queueMin || state.renderQueue > desc.queueMax)
            {
                return false;
            }
            key = new MeshDrawCommandKey(element.sectionIndex, element.materialIndex);
            return true;
        }

        /// <summary>
        /// Resolves every command that active dirty sets will draw with, without changing cache state. Throws when an element's
        /// route enables this pass on an eligible entity set, but its mesh, submesh or shader pass cannot be drawn.
        /// </summary>
        internal void Prepare(MeshWorld world, NativeArray<int> dirtyEntities, NativeArray<int> dirtySets)
        {
            ClearPendingState();
            NativeArray<MeshEntity> entities = world.entities;
            for (int i = 0; i < dirtyEntities.Length; ++i)
            {
                int entityIndex = dirtyEntities[i];
                m_PendingEntities.Add(entityIndex);
                int oldSet = entityIndex < m_EntityActiveSet.Length ? m_EntityActiveSet[entityIndex] : -1;
                int newSet = -1;
                if (world.IsEntitySlotLive(entityIndex))
                {
                    MeshEntity entity = entities[entityIndex];
                    if (entity.elementSetIndex >= 0 && (entity.desc.flags & desc.requireEntityFlags) == desc.requireEntityFlags)
                    {
                        newSet = entity.elementSetIndex;
                    }
                }
                if (oldSet != newSet)
                {
                    if (oldSet >= 0)
                    {
                        AddEligibleDelta(oldSet, -1);
                    }
                    if (newSet >= 0)
                    {
                        AddEligibleDelta(newSet, 1);
                    }
                }
            }
            int newCommands = 0;
            for (int i = 0; i < dirtySets.Length; ++i)
            {
                PrepareCandidateSet(world, dirtySets[i], true, ref newCommands);
            }
            if (m_EligibleDelta.Count() > 0)
            {
                using (NativeArray<int> deltaSets = m_EligibleDelta.GetKeyArray(Allocator.Temp))
                {
                    for (int i = 0; i < deltaSets.Length; ++i)
                    {
                        PrepareCandidateSet(world, deltaSets[i], false, ref newCommands);
                    }
                }
            }
            if ((long)commandCount + newCommands > MaxCommandSlots)
            {
                throw new InvalidOperationException($"Mesh pass '{desc.lightMode}' would hold more than {MaxCommandSlots} commands.");
            }
        }

        void AddEligibleDelta(int setIndex, int delta)
        {
            if (m_EligibleDelta.TryGetValue(setIndex, out int existing))
            {
                m_EligibleDelta[setIndex] = existing + delta;
                return;
            }
            if (m_EligibleDelta.Count() >= m_EligibleDelta.Capacity)
            {
                m_EligibleDelta.Capacity = math.max(64, m_EligibleDelta.Capacity * 2);
            }
            m_EligibleDelta.Add(setIndex, delta);
        }

        void MarkRebuildSet(int setIndex)
        {
            if (m_SeenRebuildSets.Count() >= m_SeenRebuildSets.Capacity)
            {
                m_SeenRebuildSets.Capacity = math.max(64, m_SeenRebuildSets.Capacity * 2);
            }
            m_SeenRebuildSets.Add(setIndex, 1);
            m_RebuildSets.Add(setIndex);
        }

        void PrepareCandidateSet(MeshWorld world, int setIndex, bool explicitlyDirty, ref int newCommands)
        {
            if (m_SeenRebuildSets.ContainsKey(setIndex))
            {
                return;
            }
            int oldEligible = setIndex < m_SetInfo.Length ? m_SetInfo[setIndex].eligibleEntityCount : 0;
            int delta = m_EligibleDelta.TryGetValue(setIndex, out int d) ? d : 0;
            int futureEligible = oldEligible + delta;
            bool wasEligible = oldEligible > 0;
            bool isEligible = futureEligible > 0 && world.IsElementSetSlotLive(setIndex) && world.elementSets[setIndex].refCount > 0;
            if (!wasEligible && !isEligible)
            {
                return;
            }
            if (wasEligible && isEligible && !explicitlyDirty)
            {
                return;
            }
            MarkRebuildSet(setIndex);
            if (!isEligible)
            {
                return;
            }
            MeshElementSet set = world.elementSets[setIndex];
            NativeArray<MeshElementSetElement> setElements = world.setElements;
            int end = set.elementOffset + set.elementCount;
            for (int e = set.elementOffset; e < end; ++e)
            {
                if (ElementQualifies(world, setElements[e], out MeshDrawCommandKey key) && !m_Prepared.ContainsKey(key))
                {
                    m_Prepared.Add(key, Resolve(world, key));
                    if (!m_Lookup.ContainsKey(key))
                    {
                        newCommands++;
                    }
                }
            }
        }

        void ClearPendingState()
        {
            m_Prepared.Clear();
            m_PendingEntities.Clear();
            m_RebuildSets.Clear();
            m_RebuildOldInfo.Clear();
            m_EntityTransitions.Clear();
            m_EligibleDelta.Clear();
            m_SeenRebuildSets.Clear();
        }

        internal void DiscardPrepared() => ClearPendingState();

        /// <summary>
        /// Publishes prepared changes: updates entity set assignments, releases all replaced sets' commands before acquiring
        /// new commands so freed command slots reuse immediately, and advances revision only when this pass actually changes.
        /// </summary>
        internal void Apply(MeshWorld world)
        {
            bool changed = false;
            bool setTableChanged = false;
            while (m_EntityActiveSet.Length < world.entityHighWater)
            {
                m_EntityActiveSet.Add(-1);
            }
            while (m_SetInfo.Length < world.elementSetHighWater)
            {
                m_SetInfo.Add(default);
            }
            while (m_ElementToCommand.Length < world.setElementHighWater)
            {
                m_ElementToCommand.Add(NoCommand);
            }

            NativeArray<MeshEntity> entities = world.entities;
            for (int i = 0; i < m_PendingEntities.Length; ++i)
            {
                int entityIndex = m_PendingEntities[i];
                int oldSet = m_EntityActiveSet[entityIndex];
                int newSet = -1;
                if (world.IsEntitySlotLive(entityIndex))
                {
                    MeshEntity entity = entities[entityIndex];
                    if (entity.elementSetIndex >= 0 && (entity.desc.flags & desc.requireEntityFlags) == desc.requireEntityFlags)
                    {
                        newSet = entity.elementSetIndex;
                    }
                }
                if (oldSet == newSet)
                {
                    continue;
                }
                byte oldHasAny = 0;
                if (oldSet >= 0)
                {
                    PassElementSetInfo oldInfo = m_SetInfo[oldSet];
                    oldInfo.eligibleEntityCount--;
                    m_SetInfo[oldSet] = oldInfo;
                    oldHasAny = oldInfo.hasAny;
                    if (oldInfo.hasAny != 0)
                    {
                        memberEntityCount--;
                        maxInstanceCount -= oldInfo.maxTotal;
                        maxFadingInstanceCount -= oldInfo.maxFading;
                    }
                }
                if (newSet >= 0)
                {
                    PassElementSetInfo newInfo = m_SetInfo[newSet];
                    newInfo.eligibleEntityCount++;
                    m_SetInfo[newSet] = newInfo;
                    if (newInfo.hasAny != 0)
                    {
                        memberEntityCount++;
                        maxInstanceCount += newInfo.maxTotal;
                        maxFadingInstanceCount += newInfo.maxFading;
                    }
                }
                m_EntityActiveSet[entityIndex] = newSet;
                m_EntityTransitions.Add(new PendingEntityTransition { oldHasAny = oldHasAny, newSet = newSet });
            }

            NativeArray<MeshElementSet> sets = world.elementSets;
            NativeArray<MeshElementSetElement> setElements = world.setElements;
            m_RebuildOldInfo.Clear();
            for (int r = 0; r < m_RebuildSets.Length; ++r)
            {
                int setIndex = m_RebuildSets[r];
                if ((uint)setIndex >= (uint)m_SetInfo.Length || !world.IsElementSetSlotLive(setIndex))
                {
                    m_RebuildOldInfo.Add(default);
                    continue;
                }
                PassElementSetInfo oldInfo = m_SetInfo[setIndex];
                m_RebuildOldInfo.Add(oldInfo);
                if (oldInfo.hasAny != 0)
                {
                    memberEntityCount -= oldInfo.eligibleEntityCount;
                    maxInstanceCount -= oldInfo.eligibleEntityCount * oldInfo.maxTotal;
                    maxFadingInstanceCount -= oldInfo.eligibleEntityCount * oldInfo.maxFading;
                    m_SetInfo[setIndex] = new PassElementSetInfo { eligibleEntityCount = oldInfo.eligibleEntityCount };
                }
                MeshElementSet set = sets[setIndex];
                int end = set.elementOffset + set.elementCount;
                for (int e = set.elementOffset; e < end; ++e)
                {
                    int oldCmd = m_ElementToCommand[e];
                    if (oldCmd == NoCommand)
                    {
                        continue;
                    }
                    ReleaseCommand(oldCmd);
                    m_ElementToCommand[e] = NoCommand;
                    setTableChanged = true;
                }
            }

            Span<int> levelCounts = stackalloc int[MeshLODChain.MaxLevels];
            for (int r = 0; r < m_RebuildSets.Length; ++r)
            {
                int setIndex = m_RebuildSets[r];
                if ((uint)setIndex >= (uint)m_SetInfo.Length || !world.IsElementSetSlotLive(setIndex))
                {
                    continue;
                }
                PassElementSetInfo oldInfo = m_RebuildOldInfo[r];
                PassElementSetInfo newInfo = new PassElementSetInfo { eligibleEntityCount = m_SetInfo[setIndex].eligibleEntityCount };
                MeshElementSet set = sets[setIndex];
                if (set.refCount > 0 && newInfo.eligibleEntityCount > 0)
                {
                    levelCounts.Clear();
                    int end = set.elementOffset + set.elementCount;
                    for (int e = set.elementOffset; e < end; ++e)
                    {
                        MeshElementSetElement elem = setElements[e];
                        if (!ElementQualifies(world, elem, out MeshDrawCommandKey key))
                        {
                            continue;
                        }
                        MeshDrawCommandBinding binding = m_Prepared[key];
                        int command = AcquireCommand(key, binding);
                        m_ElementToCommand[e] = command;
                        levelCounts[elem.level]++;
                        setTableChanged = true;
                    }

                    int maxStable = 0;
                    for (int l = 0; l < set.lod.count; ++l)
                    {
                        if (levelCounts[l] > maxStable)
                        {
                            maxStable = levelCounts[l];
                        }
                    }
                    if (maxStable > 0)
                    {
                        newInfo.hasAny = 1;
                        if (desc.ditherLODTransitions && set.lod.hasFadeBand)
                        {
                            int maxFading = 0;
                            for (int l = 0; l < set.lod.count; ++l)
                            {
                                int pair = levelCounts[l] + (l + 1 < set.lod.count ? levelCounts[l + 1] : 0);
                                if (pair > maxFading)
                                {
                                    maxFading = pair;
                                }
                            }
                            newInfo.maxFading = maxFading;
                            newInfo.maxTotal = math.max(maxStable, maxFading);
                        }
                        else
                        {
                            newInfo.maxFading = 0;
                            newInfo.maxTotal = maxStable;
                        }
                        memberEntityCount += newInfo.eligibleEntityCount;
                        maxInstanceCount += newInfo.eligibleEntityCount * newInfo.maxTotal;
                        maxFadingInstanceCount += newInfo.eligibleEntityCount * newInfo.maxFading;
                    }
                }

                if (oldInfo.hasAny != newInfo.hasAny || oldInfo.maxTotal != newInfo.maxTotal || oldInfo.maxFading != newInfo.maxFading)
                {
                    changed = true;
                }
                m_SetInfo[setIndex] = newInfo;
            }

            for (int i = 0; i < m_EntityTransitions.Length; ++i)
            {
                PendingEntityTransition transition = m_EntityTransitions[i];
                if (transition.oldHasAny != 0)
                {
                    changed = true;
                    break;
                }
                if (transition.newSet >= 0 && transition.newSet < m_SetInfo.Length && m_SetInfo[transition.newSet].hasAny != 0)
                {
                    changed = true;
                    break;
                }
            }

            ClearPendingState();
            if (setTableChanged)
            {
                unchecked
                {
                    m_SetTableRevision++;
                }
                m_CommandOrderRevision = uint.MaxValue;
                changed = true;
            }
            if (changed)
            {
                unchecked
                {
                    revision++;
                }
            }
        }

        int AcquireCommand(in MeshDrawCommandKey key, in MeshDrawCommandBinding binding)
        {
            int command;
            if (m_Lookup.TryGetValue(key, out command))
            {
                m_Bindings[command] = binding;
            }
            else if (m_FreeCommands.Length > 0)
            {
                command = m_FreeCommands[m_FreeCommands.Length - 1];
                m_FreeCommands.RemoveAt(m_FreeCommands.Length - 1);
                m_Commands[command] = new MeshDrawCommand { key = key };
                m_CommandGeometry[command] = default;
                m_Bindings[command] = binding;
                if (m_Lookup.Count() >= m_Lookup.Capacity)
                {
                    m_Lookup.Capacity = math.max(64, m_Lookup.Capacity * 2);
                }
                m_Lookup.Add(key, command);
                commandCount++;
            }
            else
            {
                command = m_Commands.Length;
                m_Commands.Add(new MeshDrawCommand { key = key });
                m_CommandGeometry.Add(default);
                m_Bindings.Add(binding);
                if (m_Lookup.Count() >= m_Lookup.Capacity)
                {
                    m_Lookup.Capacity = math.max(64, m_Lookup.Capacity * 2);
                }
                m_Lookup.Add(key, command);
                commandCount++;
            }

            MeshDrawCommand record = m_Commands[command];
            record.refCount++;
            record.stateKey = StateKey(binding, key);
            m_Commands[command] = record;
            m_CommandGeometry[command] = new uint3(binding.indexCount, binding.indexStart, binding.baseVertex);
            return command;
        }

        void ReleaseCommand(int command)
        {
            MeshDrawCommand record = m_Commands[command];
            record.refCount--;
            if (record.refCount == 0)
            {
                m_Lookup.Remove(record.key);
                m_FreeCommands.Add(command);
                m_Bindings[command] = default;
                m_CommandGeometry[command] = default;
                commandCount--;
            }
            m_Commands[command] = record;
        }

        MeshDrawCommandBinding Resolve(MeshWorld world, in MeshDrawCommandKey key)
        {
            MeshSection section = world.sections[key.section];
            MeshMaterial record = world.materials[key.material];
            Mesh mesh = UnityEntityId.ToObject<Mesh>(section.meshId);
            Material material = UnityEntityId.ToObject<Material>(record.materialId);
            if (mesh == null)
            {
                throw new InvalidOperationException($"Mesh pass '{desc.lightMode}': mesh {section.meshId} no longer exists.");
            }
            if (material == null)
            {
                throw new InvalidOperationException($"Mesh pass '{desc.lightMode}': material {record.materialId} no longer exists.");
            }
            if (section.submesh >= mesh.subMeshCount)
                throw new InvalidOperationException($"Mesh '{mesh.name}' has {mesh.subMeshCount} submeshes; an element draws submesh {section.submesh}.");
            int passIndex = MeshPassShaderUtility.FindPassIndex(material, desc.lightMode);
            if (passIndex < 0)
                throw new InvalidOperationException($"Material '{material.name}' routes to '{desc.lightMode}', but shader '{material.shader.name}' has no such pass.");
            SubMeshDescriptor subMesh = mesh.GetSubMesh(section.submesh);
            return new MeshDrawCommandBinding
            {
                mesh = mesh,
                material = material,
                passIndex = passIndex,
                submesh = section.submesh,
                indexCount = (uint)math.max(0, subMesh.indexCount),
                indexStart = (uint)math.max(0, subMesh.indexStart),
                baseVertex = (uint)math.max(0, subMesh.baseVertex)
            };
        }

        ulong StateKey(in MeshDrawCommandBinding binding, in MeshDrawCommandKey key)
        {
            var state = new ShaderState { shader = UnityEntityId.ToUInt64(binding.material.shader), pass = binding.passIndex };
            if (!m_StateRanks.TryGetValue(state, out int rank))
            {
                rank = m_StateRanks.Count;
                m_StateRanks.Add(state, rank);
            }
            // Rank uses 15 bits so bit 63 stays clear. Translucent keys sit outside State keys.
            return SortKeyPacking.Pack(SortKeyPacking.SaturateUnsigned(rank, 15), 48)
                | SortKeyPacking.Pack(SortKeyPacking.SaturateUnsigned(key.material, 24), 24)
                | SortKeyPacking.Pack(SortKeyPacking.SaturateUnsigned(key.section, 24), 0);
        }

        /// <summary>After a shader import, pass indices are resolved again before the next draw list records.</summary>
        internal void EnsureShaderBindings()
        {
            if (m_ShaderEpoch == MeshPassShaderUtility.shaderEpoch)
            {
                return;
            }
            m_StateRanks.Clear();
            for (int command = 0; command < m_Commands.Length; ++command)
            {
                MeshDrawCommand record = m_Commands[command];
                if (record.refCount == 0)
                {
                    continue;
                }
                MeshDrawCommandBinding binding = m_Bindings[command];
                if (binding.material == null)
                {
                    continue;
                }
                binding.passIndex = MeshPassShaderUtility.FindPassIndex(binding.material, desc.lightMode);
                if (binding.passIndex < 0)
                    throw new InvalidOperationException($"Material '{binding.material.name}' routes to '{desc.lightMode}', but shader '{binding.material.shader.name}' no longer has that pass.");
                m_Bindings[command] = binding;
                record.stateKey = StateKey(binding, record.key);
                m_Commands[command] = record;
            }
            m_ShaderEpoch = MeshPassShaderUtility.shaderEpoch;
            m_CommandOrderRevision = uint.MaxValue;
        }

        struct StateKeyOrder : IComparer<int>
        {
            public NativeArray<MeshDrawCommand> commands;
            public int Compare(int a, int b)
            {
                int c = commands[a].stateKey.CompareTo(commands[b].stateKey);
                return c != 0 ? c : a.CompareTo(b);
            }
        }

        /// <summary>Live command slots in state-key order.</summary>
        internal NativeArray<int> GetCommandOrder()
        {
            if (m_CommandOrderRevision != m_SetTableRevision)
            {
                m_CommandOrder.Clear();
                for (int command = 0; command < m_Commands.Length; ++command)
                {
                    if (m_Commands[command].refCount > 0)
                    {
                        m_CommandOrder.Add(command);
                    }
                }
                m_CommandOrder.AsArray().Sort(new StateKeyOrder { commands = m_Commands.AsArray() });
                m_CommandOrderRevision = m_SetTableRevision;
            }
            return m_CommandOrder.AsArray();
        }

        /// <summary>
        /// Uploads the deduplicated element-to-command map when element sets or material states changed. Entity spawns
        /// that reuse existing sets skip GPU uploads completely.
        /// </summary>
        internal void UploadTables(ResourcePool pool, MeshWorldStats stats)
        {
            bool stale = m_UploadedSetTableRevision != m_SetTableRevision
                || m_ElementToCommandBufferHandle.buffer == null
                || m_ElementToCommandCapacity < m_ElementToCommand.Length;
            if (!stale)
            {
                return;
            }
            Ensure(pool, ref m_ElementToCommandBufferHandle, ref m_ElementToCommandCapacity, math.max(64, m_ElementToCommand.Length), sizeof(int), "MeshElementToCommand");
            if (m_ElementToCommand.Length > 0)
            {
                m_ElementToCommandBufferHandle.buffer.SetData(m_ElementToCommand.AsArray(), 0, 0, m_ElementToCommand.Length);
                stats.uploadedBytes += (long)m_ElementToCommand.Length * sizeof(int);
            }
            m_UploadedSetTableRevision = m_SetTableRevision;
        }

        // A buffer still read by submitted GPU work is replaced, not written.
        static void Ensure(ResourcePool pool, ref BufferHandle bufferHandle, ref int capacity, int needed, int stride, string name)
        {
            if (bufferHandle.buffer != null && capacity >= needed && pool.CanWriteBuffer(bufferHandle))
            {
                return;
            }
            BufferHandle previousHandle = bufferHandle;
            capacity = math.max(needed, capacity);
            bufferHandle = pool.GetBuffer(new BufferDescriptor(capacity, stride) { name = name });
            if (previousHandle.buffer != null)
            {
                pool.ReleaseBuffer(previousHandle);
            }
        }

        internal void ReleaseGPU(ResourcePool pool)
        {
            if (m_ElementToCommandBufferHandle.buffer != null)
            {
                pool.ReleaseBuffer(m_ElementToCommandBufferHandle);
            }
            m_ElementToCommandBufferHandle = default;
            m_ElementToCommandCapacity = 0;
            m_UploadedSetTableRevision = uint.MaxValue;
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        internal MeshPassMemorySnapshot ReadMemorySnapshot()
        {
            long elementToCommandCpu = (long)m_ElementToCommand.Length * sizeof(int);
            long setInfoCpu = (long)m_SetInfo.Length * Marshal.SizeOf<PassElementSetInfo>();
            long entityActiveSetCpu = (long)m_EntityActiveSet.Length * sizeof(int);
            long commandsCpu = (long)m_Commands.Length * Marshal.SizeOf<MeshDrawCommand>();
            long commandGeomCpu = (long)m_CommandGeometry.Length * Marshal.SizeOf<uint3>();
            long elementToCommandGpu = m_ElementToCommandBufferHandle.buffer != null
                ? (long)m_ElementToCommandBufferHandle.buffer.count * m_ElementToCommandBufferHandle.buffer.stride
                : 0L;
            int gpuDraws = math.ceilpow2(math.max(64, m_Commands.Length * (maxFadingInstanceCount > 0 ? 2 : 1)));
            int gpuInstances = math.ceilpow2(math.max(256, maxInstanceCount));
            int gpuFades = maxFadingInstanceCount > 0 ? math.ceilpow2(math.max(256, maxFadingInstanceCount)) : 0;
            long estGpuPayload = memberEntityCount == 0 ? 0L
                : (long)gpuDraws * 5 * sizeof(uint)
                + (long)math.ceilpow2(math.max(64, m_Commands.Length)) * Marshal.SizeOf<uint4>()
                + (long)gpuInstances * sizeof(uint)
                + (long)gpuFades * sizeof(float);
            long estCpuPayload = memberEntityCount == 0 ? 0L
                : (long)math.max(16, maxInstanceCount) * sizeof(uint)
                + (maxFadingInstanceCount > 0 ? (long)math.max(16, maxFadingInstanceCount) * sizeof(float) : 0L);
            return new MeshPassMemorySnapshot
            {
                passName = desc.ToString(),
                passToken = desc.token,
                memberEntityCount = memberEntityCount,
                maxInstanceCount = maxInstanceCount,
                maxFadingInstanceCount = maxFadingInstanceCount,
                commandCount = commandCount,
                commandHighWater = m_Commands.Length,
                setElementLength = m_ElementToCommand.Length,
                elementToCommandCpuBytes = elementToCommandCpu,
                setInfoCpuBytes = setInfoCpu,
                entityActiveSetCpuBytes = entityActiveSetCpu,
                commandsCpuBytes = commandsCpu,
                commandGeometryCpuBytes = commandGeomCpu,
                cpuTotalBytes = elementToCommandCpu + setInfoCpu + entityActiveSetCpu + commandsCpu + commandGeomCpu,
                elementToCommandGpuBytes = elementToCommandGpu,
                gpuTotalBytes = elementToCommandGpu,
                estimatedGpuListPayloadBytes = estGpuPayload,
                estimatedCpuListInstanceBytes = estCpuPayload
            };
        }
#endif

        public void Dispose()
        {
            if (m_Disposed)
            {
                return;
            }
            m_Disposed = true;
            m_ElementToCommand.Dispose();
            m_SetInfo.Dispose();
            m_EntityActiveSet.Dispose();
            m_Commands.Dispose();
            m_CommandGeometry.Dispose();
            m_Lookup.Dispose();
            m_FreeCommands.Dispose();
            m_PendingEntities.Dispose();
            m_RebuildSets.Dispose();
            m_RebuildOldInfo.Dispose();
            m_EntityTransitions.Dispose();
            m_EligibleDelta.Dispose();
            m_SeenRebuildSets.Dispose();
            m_CommandOrder.Dispose();
            m_Bindings.Clear();
        }
    }
}
