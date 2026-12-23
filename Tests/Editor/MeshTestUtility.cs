using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Core.Geometry;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.Pipeline;
using InfinityTech.Rendering.RenderGraph;
using Object = UnityEngine.Object;
using InfinityTech.Rendering.MaterialPipeline;

namespace InfinityTech.Rendering.MeshPipeline.Tests
{
    internal static unsafe class MeshTestUtility
    {
        internal const string MeshDrawShaderPath = "Packages/com.infinity.render-pipeline/Shaders/Mesh/Compute_MeshDrawPipeline.compute";
        internal const string InstancedShaderName = "InfinityPipeline/Surface";

        /// <summary>
        /// A material state that no preset accepts: opaque presets end at queue 2999 and translucent presets require a
        /// translucent stage. World bookkeeping tests use it so that commits never resolve Unity objects.
        /// </summary>
        internal static readonly MeshMaterialState Unrouted = new MeshMaterialState(InfinityMeshPasses.TranslucentQueueMax + 1, 0, 0, 0);

        internal static ComputeShader LoadMeshDrawShader()
        {
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(MeshDrawShaderPath);
            if (shader == null) Assert.Ignore("Compute_MeshDrawPipeline is not available.");
            return shader;
        }

        /// <summary>GPU fixtures run only where the world's indirect backend is real; they never pass on a CPU path.</summary>
        internal static void RequireGPUIndirect(MeshWorld world)
        {
            if (!MeshDrawGPUBackend.DeviceSupportsIndirect || !world.gpuBackend.isSupported)
                Assert.Ignore("GPU indirect mesh drawing is not supported on this device.");
        }

        internal static void RequireComputeReadback()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Compute shaders with GPU readback are not supported on this device.");
        }

        internal static Mesh CreateMesh(int subMeshCount, string name)
        {
            var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSave };
            mesh.vertices = new[] { Vector3.zero, Vector3.right, Vector3.up };
            mesh.subMeshCount = subMeshCount;
            for (int subMesh = 0; subMesh < subMeshCount; ++subMesh) mesh.SetTriangles(new[] { 0, 1, 2 }, subMesh);
            return mesh;
        }

        /// <summary>An instanced material routed through the one route authority, with its pass state applied.</summary>
        internal static Material CreateRoutedMaterial(int route, int stage, string name)
        {
            Shader shader = Shader.Find(InstancedShaderName);
            Assert.IsNotNull(shader, InstancedShaderName);
            var material = new Material(shader) { name = name, hideFlags = HideFlags.DontSave, enableInstancing = true };
            material.SetFloat("_SurfaceRoute", route);
            material.SetFloat("_TranslucentStage", stage);
            MaterialRouteUtility.ApplyPassState(material);
            return material;
        }

        internal static MeshMaterialState StateOf(Material material) => StateOf(material, material.renderQueue);

        /// <summary>The material's route, stage and shader identity with an explicit queue.</summary>
        internal static MeshMaterialState StateOf(Material material, int renderQueue)
        {
            MaterialRouteUtility.Read(material, out int route, out int stage);
            byte emissive = MaterialRouteUtility.EmissionEnables(material) ? (byte)1 : (byte)0;
            return new MeshMaterialState(renderQueue, route, stage, UnityEntityId.ToUInt64(material.shader), emissive);
        }

        internal static ulong Id(Object value) => UnityEntityId.ToUInt64(value);

        internal static MeshEntityDesc Desc(EMeshEntityFlags flags = EMeshEntityFlags.Visible, int layerMask = ~0,
            uint renderingLayerMask = 1, ulong sceneCullingMask = ulong.MaxValue)
        {
            return new MeshEntityDesc { flags = flags, layerMask = layerMask, renderingLayerMask = renderingLayerMask, sceneCullingMask = sceneCullingMask };
        }

        internal static BoundingBox Bound(float3 center) => new BoundingBox(center, new float3(0.5f));

        /// <summary>A perspective-like LOD projection from the origin (screen size = largest half-extent / distance).</summary>
        internal static readonly MeshLODProjection Lod = new MeshLODProjection { origin = float3.zero, scale = 1, bias = 1 };

        internal static MeshEntityId CreateEntity(in MeshWorldUpdate update, float3 center, EMeshEntityFlags flags = EMeshEntityFlags.Visible,
            int layerMask = ~0, uint renderingLayerMask = 1, ulong sceneCullingMask = ulong.MaxValue, int priority = 0)
        {
            return update.CreateEntity(float4x4.Translate(center), Bound(center), Desc(flags, layerMask, renderingLayerMask, sceneCullingMask), priority);
        }

        internal static MeshElementSetId SetSingleElement(in MeshWorldUpdate update, MeshEntityId entity, ulong meshId, int submesh,
            ulong materialId, in MeshMaterialState materialState)
            => SetSingleElement(update, entity, meshId, submesh, materialId, materialState, MeshLODChain.Single);

        internal static MeshElementSetId SetSingleElement(in MeshWorldUpdate update, MeshEntityId entity, ulong meshId, int submesh,
            ulong materialId, in MeshMaterialState materialState, in MeshLODChain lod)
        {
            Span<MeshElementDesc> element = stackalloc MeshElementDesc[1];
            element[0] = new MeshElementDesc
            {
                meshId = meshId,
                submesh = submesh,
                level = 0,
                materialId = materialId,
                materialState = materialState
            };
            return update.SetEntityElementSet(entity, lod, element);
        }

        /// <summary>Six planes enclosing [-10, 10] on every axis.</summary>
        internal static Plane[] BoxPlanes()
        {
            return new[]
            {
                new Plane(Vector3.right, 10f), new Plane(Vector3.left, 10f),
                new Plane(Vector3.up, 10f), new Plane(Vector3.down, 10f),
                new Plane(Vector3.forward, 10f), new Plane(Vector3.back, 10f)
            };
        }

        /// <summary>A camera-like culling context: the box planes, no mask restrictions, and <see cref="Lod"/> moved to the origin.</summary>
        internal static MeshCullingContext CameraContext(float3 origin = default)
        {
            MeshLODProjection lod = Lod;
            lod.origin = origin;
            return MeshCullingContext.Create(BoxPlanes(), ~0, ulong.MaxValue, (uint)ERenderingLayer.Everything, false, lod);
        }

        internal static uint[] UnpackVisibility(uint[] viewMask, uint[] lodSelection, int viewIndex)
        {
            uint bit = 1u << viewIndex;
            var words = new uint[viewMask.Length];
            for (int i = 0; i < words.Length; ++i)
            {
                words[i] = (viewMask[i] & bit) != 0u ? lodSelection[i] : 0u;
            }
            return words;
        }

        /// <summary>Single-view CPU culling unpacked to packed visibility words (0 or 1 | level &lt;&lt; 8 | fade &lt;&lt; 16).</summary>
        internal static uint[] CullOnCPU(MeshWorld world, in MeshCullingContext context)
        {
            CullBatchOnCPU(world, new[] { context }, out uint[] masks, out uint[] lods, out _, out _);
            return UnpackVisibility(masks, lods, 0);
        }

        /// <summary>Runs <see cref="MeshCellCullingJob"/> over up to 32 views sharing one LOD projection.</summary>
        internal static void CullBatchOnCPU(MeshWorld world, MeshCullingContext[] batchContexts,
            out uint[] viewMask, out uint[] lodSelection, out int lodEvaluations, out int planeTests)
        {
            int count = world.entityHighWater;
            var contexts = new NativeArray<MeshCullingContext>(batchContexts, Allocator.TempJob);
            var masks = new NativeArray<uint>(count, Allocator.TempJob);
            var lods = new NativeArray<uint>(count, Allocator.TempJob);
            var counters = new NativeArray<int>(2, Allocator.TempJob);
            try
            {
                uint unionLayer = 0u, unionRendering = 0u;
                ulong unionScene = 0ul;
                bool allFilterRendering = true;
                foreach (MeshCullingContext ctx in batchContexts)
                {
                    unionLayer |= ctx.layerMask;
                    unionScene |= ctx.sceneCullingMask;
                    if (ctx.filterRenderingLayers != 0u) unionRendering |= ctx.renderingLayerMask;
                    else allFilterRendering = false;
                }
                MeshCellCullingJob.Schedule(world, contexts, 0, batchContexts.Length,
                    batchContexts[0].ReadLODProjection(), unionLayer, unionScene, unionRendering, allFilterRendering,
                    masks, lods, (int*)NativeArrayUnsafeUtility.GetUnsafePtr(counters)).Complete();
                viewMask = masks.ToArray();
                lodSelection = lods.ToArray();
                lodEvaluations = counters[0];
                planeTests = counters[1];
            }
            finally
            {
                contexts.Dispose();
                masks.Dispose();
                lods.Dispose();
                counters.Dispose();
            }
        }

        /// <summary>Reference, not a second culling authority. Evaluates <see cref="MeshCulling"/> directly over explicit synthetic entities, LOD chains and bounds.</summary>
        internal static void CullExplicitOnCPU(MeshEntity[] entityArray, MeshLODChain[] chainArray, BoundingBox[] boundArray, in MeshCullingContext context,
            out uint[] viewMask, out uint[] lodSelection)
        {
            int count = entityArray.Length;
            viewMask = new uint[count];
            lodSelection = new uint[count];
            MeshLODProjection projection = context.ReadLODProjection();
            for (int i = 0; i < count; ++i)
            {
                MeshEntity entity = entityArray[i];
                if (!MeshCulling.Eligible(entity.desc, context))
                {
                    continue;
                }
                MeshLODSelection.Select(chainArray[i], boundArray[i], projection, out byte level, out float fade);
                uint packedLod = MeshLODSelection.Pack(level, fade);
                lodSelection[i] = packedLod;
                if (packedLod != 0u && !MeshCulling.OutsidePlanes(context, boundArray[i]))
                {
                    viewMask[i] = 1u;
                }
            }
        }

        internal static MeshDrawListBuild BuildOnCPU(MeshWorld world, MeshPassId pass, in MeshCullingContext context)
        {
            int count = world.entityHighWater;
            var contexts = new NativeArray<MeshCullingContext>(new[] { context }, Allocator.TempJob);
            var masks = new NativeArray<uint>(count, Allocator.TempJob);
            var lods = new NativeArray<uint>(count, Allocator.TempJob);
            JobHandle cullingJob = default;
            MeshDrawListBuild build = default;
            try
            {
                cullingJob = MeshCellCullingJob.Schedule(world, contexts, 0, 1, context.ReadLODProjection(),
                    context.layerMask, context.sceneCullingMask, context.renderingLayerMask, context.filterRenderingLayers != 0u,
                    masks, lods, null);
                build = MeshDrawListBuild.ScheduleCPU(world.GetPassCache(pass), world, masks, lods, 1u, context.lodOrigin, cullingJob);
                build.job.Complete();
                return build;
            }
            catch
            {
                build.Dispose();
                throw;
            }
            finally
            {
                cullingJob.Complete();
                contexts.Dispose();
                masks.Dispose();
                lods.Dispose();
            }
        }

        internal static List<MeshDrawnInstance> CollectDrawnInstances(in MeshDrawListBuild build)
        {
            var result = new List<MeshDrawnInstance>(build.instanceCount);
            bool hasFade = build.fadeCount > 0 && build.instanceFade.IsCreated;
            foreach (MeshDrawCall draw in build.draws)
            {
                for (int i = 0; i < draw.instanceCount; ++i)
                {
                    int inst = draw.instanceOffset + i;
                    float factor = draw.fading && hasFade ? build.instanceFade[inst - build.fadeBase] : 0f;
                    result.Add(new MeshDrawnInstance((int)build.instanceToEntity[inst], draw.command, factor));
                }
            }
            result.Sort();
            return result;
        }

        internal static List<MeshDrawnInstance> BuildCPUInstances(MeshWorld world, MeshPassId pass, in MeshCullingContext context)
        {
            MeshDrawListBuild build = BuildOnCPU(world, pass, context);
            try { return CollectDrawnInstances(build); }
            finally { build.Dispose(); }
        }

        internal static List<MeshDrawnInstance> BuildCPUInstances(MeshWorld world, MeshPassId pass, uint[] viewMask, uint[] lodSelection, uint viewBitMask, float3 origin = default)
        {
            var masks = new NativeArray<uint>(viewMask, Allocator.TempJob);
            var lods = new NativeArray<uint>(lodSelection, Allocator.TempJob);
            MeshDrawListBuild build = default;
            try
            {
                build = MeshDrawListBuild.ScheduleCPU(world.GetPassCache(pass), world, masks, lods, viewBitMask, origin, default);
                build.job.Complete();
                return CollectDrawnInstances(build);
            }
            finally
            {
                build.Dispose();
                masks.Dispose();
                lods.Dispose();
            }
        }

        /// <summary>Per entity slot, whether any of its elements was drawn.</summary>
        internal static uint[] DrawnEntities(List<MeshDrawnInstance> drawn, int entityCount)
        {
            var bits = new uint[entityCount];
            foreach (MeshDrawnInstance instance in drawn) bits[instance.entity] = 1;
            return bits;
        }

        /// <summary>Drops the recorded graph (which releases its draw lists) before disposing the builder.</summary>
        internal static void Release(RGBuilder graph)
        {
            try { graph.ClearRecordedGraph(); }
            finally { graph.Dispose(); }
        }
    }

    /// <summary>One appended instance of a draw list: entity, command and signed dither factor (0 in the stable range).</summary>
    internal readonly struct MeshDrawnInstance : IEquatable<MeshDrawnInstance>, IComparable<MeshDrawnInstance>
    {
        internal readonly int entity, command;
        internal readonly float factor;
        internal MeshDrawnInstance(int entity, int command, float factor) { this.entity = entity; this.command = command; this.factor = factor; }
        public bool Equals(MeshDrawnInstance other) => entity == other.entity && command == other.command && factor == other.factor;
        public override bool Equals(object obj) => obj is MeshDrawnInstance other && Equals(other);
        public override int GetHashCode() => (entity * 397) ^ command ^ factor.GetHashCode();
        public int CompareTo(MeshDrawnInstance other)
        {
            int c = entity.CompareTo(other.entity);
            if (c != 0) return c;
            c = command.CompareTo(other.command);
            return c != 0 ? c : factor.CompareTo(other.factor);
        }
        public override string ToString() => $"({entity}, {command}, {factor})";
    }

    /// <summary>Entity bounds columns a GPU occlusion refinement kernel reads.</summary>
    internal struct MeshEntityColumns
    {
        internal GraphicsBuffer center, extent;

        internal static MeshEntityColumns Of(MeshWorld world)
        {
            MeshWorldGPU gpu = world.gpu;
            return new MeshEntityColumns
            {
                center = gpu.boundsCenterHandle.buffer,
                extent = gpu.boundsExtentHandle.buffer
            };
        }
    }

    /// <summary>
    /// Runs GPU occlusion refinement and WriteDrawList / WriteDrawListRemainder directly using the real shader tables,
    /// either from a live <see cref="MeshWorld"/> + <see cref="MeshPassId"/> or from a synthetic single-set multi-level fixture.
    /// </summary>
    internal sealed class MeshProducerRun : IDisposable
    {
        internal const string ViewOcclusion = "MeshViewOcclusion", ViewOcclusionHistory = "MeshViewOcclusionHistory";
        private static readonly string[] s_OccludedKernels = { ViewOcclusion, ViewOcclusionHistory };

        private readonly ComputeShader m_Shader;
        private readonly LocalKeyword m_FadingKeyword;
        private readonly MeshEntityColumns m_Columns;
        private readonly MeshWorld m_World;
        private readonly MeshPassCache m_Pass;
        private readonly int m_CommandCount, m_EntityCount;
        private readonly EMeshEntityFlags m_RequireFlags;
        private readonly bool m_OwnsTables;
        private readonly GraphicsBuffer m_EntityElementSet, m_LevelRanges, m_ElementToCommand;
        private readonly GraphicsBuffer m_SlotInfo, m_Args, m_Instances, m_Fades, m_ViewMask, m_ViewLod, m_OccludedMask, m_Drawn;
        private readonly uint4[] m_SlotInfoData;
        private readonly uint[] m_InitialArgs;

        private MeshProducerRun(ComputeShader shader, in MeshEntityColumns columns, MeshWorld world, MeshPassCache pass, int entityCount, int commandCount, int levels, bool synthetic)
        {
            m_Shader = shader;
            m_FadingKeyword = new LocalKeyword(shader, "MESH_FADING");
            m_Columns = columns;
            m_World = world;
            m_Pass = pass;
            m_EntityCount = Math.Max(1, entityCount);
            m_CommandCount = Math.Max(1, commandCount);
            m_RequireFlags = pass != null ? pass.desc.requireEntityFlags : EMeshEntityFlags.Visible;
            m_OwnsTables = synthetic;

            int perRange = m_EntityCount;
            if (synthetic)
            {
                var entitySets = new uint2[m_EntityCount];
                for (int i = 0; i < m_EntityCount; ++i) entitySets[i] = new uint2(0u, (uint)m_RequireFlags);
                m_EntityElementSet = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_EntityCount, sizeof(uint) * 2);
                m_EntityElementSet.SetData(entitySets);

                var levelRanges = new uint2[MeshLODChain.MaxLevels];
                for (int l = 0; l < levels; ++l) levelRanges[l] = new uint2((uint)l, 1u);
                m_LevelRanges = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MeshLODChain.MaxLevels, sizeof(uint) * 2);
                m_LevelRanges.SetData(levelRanges);

                var elemToCmd = new int[Math.Max(1, levels)];
                for (int l = 0; l < levels; ++l) elemToCmd[l] = l;
                m_ElementToCommand = new GraphicsBuffer(GraphicsBuffer.Target.Structured, elemToCmd.Length, sizeof(int));
                m_ElementToCommand.SetData(elemToCmd);
            }
            else
            {
                m_EntityElementSet = world.gpu.entityElementSetHandle.buffer;
                m_LevelRanges = world.gpu.elementSetLevelRangesHandle.buffer;
                m_ElementToCommand = pass.elementToCommandBufferHandle.buffer;
                perRange = Math.Max(1, Math.Max(pass.maxInstanceCount, m_EntityCount));
            }

            m_SlotInfoData = new uint4[m_CommandCount];
            m_InitialArgs = new uint[m_CommandCount * 2 * 5];
            for (int c = 0; c < m_CommandCount; ++c)
            {
                uint stableDraw = (uint)c;
                uint fadingDraw = (uint)(m_CommandCount + c);
                uint stableBase = (uint)(c * perRange);
                uint fadingBase = (uint)((m_CommandCount + c) * perRange);
                m_SlotInfoData[c] = new uint4(stableDraw, stableBase, fadingDraw, fadingBase);
                m_InitialArgs[stableDraw * 5 + 0] = 3;
                m_InitialArgs[fadingDraw * 5 + 0] = 3;
            }
            m_SlotInfo = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_CommandCount, sizeof(uint) * 4);
            m_Args = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.IndirectArguments, m_CommandCount * 2 * 5, sizeof(uint));
            m_Instances = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_CommandCount * 2 * perRange, sizeof(uint));
            m_Fades = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Math.Max(1, m_CommandCount * perRange), sizeof(float));
            m_ViewMask = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_EntityCount, sizeof(uint));
            m_ViewLod = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_EntityCount, sizeof(uint));
            m_OccludedMask = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_EntityCount, sizeof(uint));
            m_Drawn = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_EntityCount, sizeof(uint));
        }

        internal static MeshProducerRun SyntheticLevels(ComputeShader shader, in MeshEntityColumns columns, int entityCount, int levels)
            => new MeshProducerRun(shader, columns, null, null, entityCount, levels, levels, true);

        internal static MeshProducerRun ForWorld(ComputeShader shader, MeshWorld world, MeshPassId pass)
        {
            MeshPassCache cache = world.GetPassCache(pass);
            return new MeshProducerRun(shader, MeshEntityColumns.Of(world), world, cache, world.entityHighWater, Math.Max(1, cache.commandHighWater), 0, false);
        }

        /// <summary>Binds an occluder for the occluded view kernels.</summary>
        internal void SetOccluder(Texture furthest, Matrix4x4 viewProjection, int width, int height, int mipCount)
        {
            foreach (string kernel in s_OccludedKernels)
                m_Shader.SetTexture(m_Shader.FindKernel(kernel), "_MeshCullFurthest", furthest);
            m_Shader.SetMatrix("_MeshCullProjection", viewProjection);
            m_Shader.SetVector("_MeshCullFullExtent", new Vector4(width, height, 0, 0));
            m_Shader.SetInt("_MeshCullMipCount", mipCount);
        }

        /// <summary>Binds the transform versions the history occlusion kernel compares.</summary>
        internal void SetHistory(GraphicsBuffer current, GraphicsBuffer currentGenerations, GraphicsBuffer previous, GraphicsBuffer previousGenerations, int currentCount, int previousCount)
        {
            int kernel = m_Shader.FindKernel(ViewOcclusionHistory);
            m_Shader.SetBuffer(kernel, "_MeshCullCurrentTransforms", current);
            m_Shader.SetBuffer(kernel, "_MeshCullCurrentGenerations", currentGenerations);
            m_Shader.SetBuffer(kernel, "_MeshCullPreviousTransforms", previous);
            m_Shader.SetBuffer(kernel, "_MeshCullPreviousGenerations", previousGenerations);
            m_Shader.SetInt("_MeshCullCurrentCount", currentCount);
            m_Shader.SetInt("_MeshCullPreviousCount", previousCount);
        }

        /// <summary>The 0/1 mask words a remainder list reads as its history view's drawn mask.</summary>
        internal void SetDrawn(uint[] historyMask) => m_Drawn.SetData(historyMask);

        /// <summary>Uploads single-view packed visibility words split into ViewMask (0/1) and ViewLod.</summary>
        internal void SetVisibility(uint[] visibility)
        {
            var mask = new uint[visibility.Length];
            for (int i = 0; i < visibility.Length; ++i) mask[i] = visibility[i] != 0u ? 1u : 0u;
            SetBatchVisibility(mask, visibility);
        }

        /// <summary>Uploads multi-view CPU bitmask and packed LOD buffers.</summary>
        internal void SetBatchVisibility(uint[] viewMask, uint[] lodSelection)
        {
            m_ViewMask.SetData(viewMask);
            m_ViewLod.SetData(lodSelection);
        }

        /// <summary>Runs one GPU occlusion kernel over the uploaded base mask and returns the 0/1 occluded mask it wrote.</summary>
        internal uint[] Occlude(string occlusionKernel, uint[] baseMask, uint viewBitMask = 1u)
        {
            m_ViewMask.SetData(baseMask);
            int kernel = m_Shader.FindKernel(occlusionKernel);
            m_Shader.SetInt("_EntityCount", m_EntityCount);
            m_Shader.SetInt("_ViewBitMask", unchecked((int)viewBitMask));
            m_Shader.SetBuffer(kernel, "SRV_MeshViewMask", m_ViewMask);
            m_Shader.SetBuffer(kernel, "_EntityBoundsCenter", m_Columns.center);
            m_Shader.SetBuffer(kernel, "_EntityBoundsExtent", m_Columns.extent);
            m_Shader.SetBuffer(kernel, "UAV_MeshViewMask", m_OccludedMask);
            m_Shader.Dispatch(kernel, Math.Max(1, (m_EntityCount + 63) / 64), 1, 1);
            var occluded = new uint[m_EntityCount];
            m_OccludedMask.GetData(occluded);
            return occluded;
        }

        /// <summary>
        /// Runs the occupied-draw GPU path (ScheduleStateGPU + WriteDrawList) when attached to a live world and non-remainder;
        /// otherwise runs WriteDrawList / WriteDrawListRemainder directly over the synthetic or pre-seeded slot layout.
        /// </summary>
        internal List<MeshDrawnInstance> BuildList(bool dither = false, bool remainder = false, uint viewBitMask = 1u, GraphicsBuffer maskOverride = null)
        {
            if (m_World != null && m_Pass != null && !remainder && maskOverride == null && m_World.entityHighWater > 0 && m_Pass.commandCount > 0)
            {
                return BuildOccupiedWorldList(dither, viewBitMask);
            }
            return BuildSyntheticOrRemainderList(dither, remainder, viewBitMask, maskOverride);
        }

        private List<MeshDrawnInstance> BuildOccupiedWorldList(bool dither, uint viewBitMask)
        {
            var viewMaskData = new uint[m_ViewMask.count];
            var viewLodData = new uint[m_ViewLod.count];
            m_ViewMask.GetData(viewMaskData);
            m_ViewLod.GetData(viewLodData);
            var maskNative = new NativeArray<uint>(viewMaskData, Allocator.TempJob);
            var lodNative = new NativeArray<uint>(viewLodData, Allocator.TempJob);
            MeshDrawListBuild build = default;
            try
            {
                build = MeshDrawListBuild.ScheduleStateGPU(m_Pass, m_World, maskNative, lodNative, viewBitMask, default);
                build.job.Complete();
                int drawCount = build.draws.Length;
                if (drawCount == 0) return new List<MeshDrawnInstance>();

                m_Args.SetData(build.indirectArgs.AsArray(), 0, 0, drawCount * 5);
                m_SlotInfo.SetData(build.commandSlotInfo, 0, 0, m_Pass.commandHighWater);
                int kernel = m_Shader.FindKernel("WriteDrawList");
                bool hasFading = build.totalFading > 0;
                using var commands = new CommandBuffer();
                commands.SetKeyword(m_Shader, m_FadingKeyword, hasFading);
                commands.SetComputeIntParam(m_Shader, "_EntityCount", m_World.entityHighWater);
                commands.SetComputeIntParam(m_Shader, "_DitherLod", dither ? 1 : 0);
                commands.SetComputeIntParam(m_Shader, "_ViewBitMask", unchecked((int)viewBitMask));
                commands.SetComputeIntParam(m_Shader, "_RequireEntityFlags", unchecked((int)m_RequireFlags));
                commands.SetComputeIntParam(m_Shader, "_InstanceFadeBase", hasFading ? build.totalStable : 0);
                commands.SetComputeBufferParam(m_Shader, kernel, "SRV_MeshViewMask", m_ViewMask);
                commands.SetComputeBufferParam(m_Shader, kernel, "SRV_MeshViewLod", m_ViewLod);
                commands.SetComputeBufferParam(m_Shader, kernel, "_EntityElementSet", m_World.gpu.entityElementSetHandle.buffer);
                commands.SetComputeBufferParam(m_Shader, kernel, "_ElementSetLevelRanges", m_World.gpu.elementSetLevelRangesHandle.buffer);
                commands.SetComputeBufferParam(m_Shader, kernel, "_ElementToCommand", m_Pass.elementToCommandBufferHandle.buffer);
                commands.SetComputeBufferParam(m_Shader, kernel, "_CommandSlotInfo", m_SlotInfo);
                commands.SetComputeBufferParam(m_Shader, kernel, "_IndirectArgs", m_Args);
                commands.SetComputeBufferParam(m_Shader, kernel, "_InstanceToEntity", m_Instances);
                if (hasFading) commands.SetComputeBufferParam(m_Shader, kernel, "_InstanceFade", m_Fades);
                commands.DispatchCompute(m_Shader, kernel, Math.Max(1, (m_World.entityHighWater + 63) / 64), 1, 1);
                Graphics.ExecuteCommandBuffer(commands);

                var args = new uint[drawCount * 5];
                var instances = new uint[m_Instances.count];
                var fades = hasFading ? new float[build.totalFading] : Array.Empty<float>();
                m_Args.GetData(args, 0, 0, args.Length);
                m_Instances.GetData(instances);
                if (hasFading) m_Fades.GetData(fades, 0, 0, fades.Length);

                var result = new List<MeshDrawnInstance>(build.instanceCount);
                for (int d = 0; d < drawCount; ++d)
                {
                    MeshDrawCall draw = build.draws[d];
                    uint actualCount = args[d * 5 + 1];
                    Assert.AreEqual((uint)draw.instanceCount, actualCount, $"Occupied draw {d} count mismatch.");
                    for (int i = 0; i < (int)actualCount; ++i)
                    {
                        int inst = draw.instanceOffset + i;
                        float factor = draw.fading && hasFading ? fades[inst - build.totalStable] : 0f;
                        result.Add(new MeshDrawnInstance((int)instances[inst], draw.command, factor));
                    }
                }
                result.Sort();
                return result;
            }
            finally
            {
                build.Dispose();
                maskNative.Dispose();
                lodNative.Dispose();
            }
        }

        private List<MeshDrawnInstance> BuildSyntheticOrRemainderList(bool dither, bool remainder, uint viewBitMask, GraphicsBuffer maskOverride)
        {
            int perRange = m_Instances.count / (m_CommandCount * 2);
            int fadeBase = m_CommandCount * perRange;
            m_SlotInfo.SetData(m_SlotInfoData);
            m_Args.SetData(m_InitialArgs);

            int kernel = m_Shader.FindKernel(remainder ? "WriteDrawListRemainder" : "WriteDrawList");
            using var commands = new CommandBuffer();
            commands.SetKeyword(m_Shader, m_FadingKeyword, dither);
            commands.SetComputeIntParam(m_Shader, "_EntityCount", m_EntityCount);
            commands.SetComputeIntParam(m_Shader, "_DitherLod", dither ? 1 : 0);
            commands.SetComputeIntParam(m_Shader, "_ViewBitMask", unchecked((int)viewBitMask));
            commands.SetComputeIntParam(m_Shader, "_RequireEntityFlags", unchecked((int)m_RequireFlags));
            commands.SetComputeIntParam(m_Shader, "_InstanceFadeBase", fadeBase);
            commands.SetComputeBufferParam(m_Shader, kernel, "SRV_MeshViewMask", maskOverride ?? m_ViewMask);
            commands.SetComputeBufferParam(m_Shader, kernel, "SRV_MeshViewLod", m_ViewLod);
            if (remainder) commands.SetComputeBufferParam(m_Shader, kernel, "SRV_MeshViewDrawn", m_Drawn);
            commands.SetComputeBufferParam(m_Shader, kernel, "_EntityElementSet", m_EntityElementSet);
            commands.SetComputeBufferParam(m_Shader, kernel, "_ElementSetLevelRanges", m_LevelRanges);
            commands.SetComputeBufferParam(m_Shader, kernel, "_ElementToCommand", m_ElementToCommand);
            commands.SetComputeBufferParam(m_Shader, kernel, "_CommandSlotInfo", m_SlotInfo);
            commands.SetComputeBufferParam(m_Shader, kernel, "_IndirectArgs", m_Args);
            commands.SetComputeBufferParam(m_Shader, kernel, "_InstanceToEntity", m_Instances);
            if (dither) commands.SetComputeBufferParam(m_Shader, kernel, "_InstanceFade", m_Fades);
            commands.DispatchCompute(m_Shader, kernel, Math.Max(1, (m_EntityCount + 63) / 64), 1, 1);
            Graphics.ExecuteCommandBuffer(commands);

            var args = new uint[m_Args.count];
            var instances = new uint[m_Instances.count];
            var fades = dither ? new float[m_Fades.count] : Array.Empty<float>();
            m_Args.GetData(args);
            m_Instances.GetData(instances);
            if (dither) m_Fades.GetData(fades);
            var result = new List<MeshDrawnInstance>();
            for (int command = 0; command < m_CommandCount; ++command)
            {
                for (int range = 0; range < 2; ++range)
                {
                    uint drawIdx = range == 0 ? m_SlotInfoData[command].x : m_SlotInfoData[command].z;
                    uint first = range == 0 ? m_SlotInfoData[command].y : m_SlotInfoData[command].w;
                    uint count = args[drawIdx * 5 + 1];
                    for (uint i = 0; i < count; ++i)
                    {
                        float factor = range == 1 && dither ? fades[first - fadeBase + i] : 0f;
                        result.Add(new MeshDrawnInstance((int)instances[first + i], command, factor));
                    }
                }
            }
            result.Sort();
            return result;
        }

        internal List<MeshDrawnInstance> BuildOccludedList(bool dither = false, bool remainder = false)
            => BuildList(dither, remainder, 1u, m_OccludedMask);

        /// <summary>Per entity slot, 1 where the packed word says visible.</summary>
        internal static uint[] Visible(uint[] visibility)
        {
            var bits = new uint[visibility.Length];
            for (int i = 0; i < visibility.Length; ++i) bits[i] = visibility[i] & 1u;
            return bits;
        }

        public void Dispose()
        {
            if (m_OwnsTables)
            {
                m_EntityElementSet.Release();
                m_LevelRanges.Release();
                m_ElementToCommand.Release();
            }
            m_SlotInfo.Release();
            m_Args.Release();
            m_Instances.Release();
            m_Fades.Release();
            m_ViewMask.Release();
            m_ViewLod.Release();
            m_OccludedMask.Release();
            m_Drawn.Release();
        }
    }

    /// <summary>A pool, a world on the real mesh compute shader, and the Unity objects a test creates, released in that order.</summary>
    internal sealed class MeshWorldFixture : IDisposable
    {
        internal readonly ComputeShader shader;
        internal readonly ResourcePool pool;
        internal readonly MeshWorld world;
        private readonly List<Object> m_Objects = new List<Object>();

        internal MeshWorldFixture()
        {
            shader = MeshTestUtility.LoadMeshDrawShader();
            pool = new ResourcePool();
            try { world = new MeshWorld(pool, shader, InfinityMeshPasses.all); }
            catch
            {
                pool.Dispose();
                throw;
            }
        }

        internal T Own<T>(T value) where T : Object
        {
            m_Objects.Add(value);
            return value;
        }

        internal Mesh Mesh(int subMeshCount) => Own(MeshTestUtility.CreateMesh(subMeshCount, "MeshWorldFixture.Mesh" + m_Objects.Count));

        internal Material Material(int route, int stage) => Own(MeshTestUtility.CreateRoutedMaterial(route, stage, "MeshWorldFixture.Material" + m_Objects.Count));

        public void Dispose()
        {
            try { world.Dispose(); }
            finally
            {
                pool.Dispose();
                foreach (Object value in m_Objects) Object.DestroyImmediate(value);
                m_Objects.Clear();
            }
        }
    }
}
