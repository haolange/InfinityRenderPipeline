using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Pipeline
{
    /// <summary>
    /// The object-space triangles of every (mesh, submesh) the ray tracing environment's instances use, so a kernel resolves a
    /// hit's triangle from its instance record and primitive index without the backend's own geometry. Owned by
    /// <see cref="InfinityRayTracingEnvironment"/>. One section entry per distinct (mesh, submesh), reference counted by the
    /// instances that use it, holds the submesh's triangle list in the index pool (indexBase, three indices per triangle in
    /// primitive index order, each relative to the entry's vertexBase); the sections of one mesh share one range of all the
    /// mesh's positions in the position pool (vertexBase). Both pools are persistent GPU buffers, positions as object-space
    /// float3 (stride 12) and indices as uint, filled on the GPU by a compute copy from the mesh's own vertex and index buffers.
    /// A copy is queued when its entry is created and recorded by the frame-scope ray tracing scene pass; it is done once a
    /// frame that queued it is accepted and stays pending otherwise. A pool grows by doubling: the replaced pool retires after
    /// the reuse fence and every live entry is copied into the new one. A released entry's ranges return after the reuse fence
    /// of the frame that released it. Positions must be Float32 x3 or Float16 x4, indices 16 or 32 bits, the topology
    /// triangles; a section that is not has no geometry (reported once in Editor and checks builds), and neither has an empty
    /// one. A mesh changed in place after its entry was created keeps the copied geometry, as the acceleration structure keeps
    /// its BLAS; the environment releases every instance after an Editor mesh import.
    /// </summary>
    internal sealed class RayTracingGeometryTable : IDisposable, IRGPassQueueObserver
    {
        internal enum ECopyKind
        {
            PositionsFloat32,
            PositionsFloat16,
            Indices16,
            Indices32
        }

        /// <summary>One copy recorded for this frame: count items from a mesh buffer into a pool from destination on.</summary>
        internal struct Copy
        {
            public ECopyKind kind;
            public GraphicsBuffer source;
            // Positions: the byte offset of vertex 0's position and the vertex stride of its stream. Indices: the submesh's first
            // index in the index buffer and its base vertex, added to every index.
            public int sourceOffset;
            public int sourceStride;
            public int baseVertex;
            public int count;
            public int destination;
            // The copied entry and its generation: a copy of an entry released since is not marked done.
            public int entry;
            public uint generation;
        }

        private struct MeshVertices
        {
            public Mesh mesh;
            public ulong meshId;
            public uint generation;
            public int refCount;
            public int vertexBase;
            public int vertexCount;
            public int stream;
            public int offset;
            public int stride;
            public bool halfPositions;
            public bool copyPending;
        }

        private struct SectionIndices
        {
            public SectionKey key;
            public Mesh mesh;
            public uint generation;
            public int refCount;
            public int vertices;
            public int indexBase;
            public int indexCount;
            public int indexStart;
            public int baseVertex;
            public bool shortIndices;
            public bool copyPending;
        }

        private const int PositionStride = 12;
        private const int IndexStride = 4;
        private const int MinimumPositionCapacity = 4096;
        private const int MinimumIndexCapacity = 16384;

        private readonly ResourcePool m_ResourcePool;
        private readonly List<MeshVertices> m_Vertices = new List<MeshVertices>(64);
        private readonly List<int> m_FreeVertices = new List<int>(16);
        private readonly Dictionary<ulong, int> m_VerticesByMesh = new Dictionary<ulong, int>(64);
        private readonly List<SectionIndices> m_Sections = new List<SectionIndices>(128);
        private readonly List<int> m_FreeSections = new List<int>(16);
        private readonly Dictionary<SectionKey, int> m_SectionByKey = new Dictionary<SectionKey, int>(128);
        private ElementSpanAllocator m_PositionAllocator;
        private ElementSpanAllocator m_IndexAllocator;
        // Ranges (first, count) of released entries, returned at the reuse fence of the frame that released them.
        private readonly List<int2> m_RetiredPositionRanges = new List<int2>(16);
        private readonly List<int2> m_RetiredIndexRanges = new List<int2>(16);
        private BufferHandle m_PositionBufferHandle;
        private BufferHandle m_IndexBufferHandle;
        private readonly List<BufferHandle> m_RetiredBufferHandles = new List<BufferHandle>(2);
        // Live entries (mesh position ranges and sections) whose copy is not done.
        private int m_PendingCount;
        // This frame's copies and the mesh buffers they read, released at CompleteFrame, after the frame was submitted.
        private readonly List<Copy> m_RecordedCopies = new List<Copy>(64);
        private bool m_CopiesQueued;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        private readonly HashSet<SectionKey> m_ReportedSections = new HashSet<SectionKey>();
#endif
        private bool m_Disposed;

        internal RayTracingGeometryTable(ResourcePool resourcePool)
        {
            m_ResourcePool = resourcePool;
            m_PositionAllocator.Init();
            m_IndexAllocator.Init();
        }

        /// <summary>Live entries whose copy is not done.</summary>
        internal int pendingCount => m_PendingCount;

        /// <summary>
        /// The entry of a section, created with its copies queued when no instance used it yet; -1 when the section has no
        /// geometry. Each acquired entry is released once by <see cref="Release"/>.
        /// </summary>
        internal int Acquire(Mesh mesh, int submesh)
        {
            ulong meshId = UnityEntityId.ToUInt64(mesh);
            var key = new SectionKey(meshId, submesh);
            if (m_SectionByKey.TryGetValue(key, out int existing))
            {
                SectionIndices shared = m_Sections[existing];
                shared.refCount++;
                m_Sections[existing] = shared;
                return existing;
            }

            SubMeshDescriptor descriptor = mesh.GetSubMesh(submesh);
            if (descriptor.indexCount == 0 || mesh.vertexCount == 0)
            {
                // No triangle to hit.
                return -1;
            }
            string unsupported = UnsupportedReason(mesh, descriptor);
            if (unsupported != null)
            {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                if (m_ReportedSections.Add(key))
                {
                    Debug.LogError($"InfinityRP: ray tracing reads no geometry of submesh {submesh} of mesh '{mesh.name}': {unsupported}.", mesh);
                }
#endif
                return -1;
            }

            int vertices = AcquireVertices(mesh, meshId);
            var entry = new SectionIndices
            {
                key = key,
                mesh = mesh,
                refCount = 1,
                vertices = vertices,
                indexBase = m_IndexAllocator.Allocate(descriptor.indexCount),
                indexCount = descriptor.indexCount,
                indexStart = descriptor.indexStart,
                baseVertex = descriptor.baseVertex,
                shortIndices = mesh.indexFormat == IndexFormat.UInt16,
                copyPending = true,
            };
            int section;
            if (m_FreeSections.Count > 0)
            {
                section = m_FreeSections[m_FreeSections.Count - 1];
                m_FreeSections.RemoveAt(m_FreeSections.Count - 1);
                entry.generation = m_Sections[section].generation + 1;
                m_Sections[section] = entry;
            }
            else
            {
                section = m_Sections.Count;
                entry.generation = 1;
                m_Sections.Add(entry);
            }
            m_SectionByKey.Add(key, section);
            ++m_PendingCount;
            return section;
        }

        private static string UnsupportedReason(Mesh mesh, in SubMeshDescriptor descriptor)
        {
            if (descriptor.topology != MeshTopology.Triangles)
            {
                return "its topology is not triangles";
            }
            VertexAttributeFormat format = mesh.GetVertexAttributeFormat(VertexAttribute.Position);
            int dimension = mesh.GetVertexAttributeDimension(VertexAttribute.Position);
            bool supported = (format == VertexAttributeFormat.Float32 && dimension == 3) || (format == VertexAttributeFormat.Float16 && dimension == 4);
            return supported ? null : "its positions are neither Float32 x3 nor Float16 x4";
        }

        private int AcquireVertices(Mesh mesh, ulong meshId)
        {
            if (m_VerticesByMesh.TryGetValue(meshId, out int existing))
            {
                MeshVertices shared = m_Vertices[existing];
                shared.refCount++;
                m_Vertices[existing] = shared;
                return existing;
            }

            // The copy reads the mesh's buffers as raw buffers. Both targets change before any buffer is taken: a target change
            // replaces the mesh's buffers.
            if ((mesh.vertexBufferTarget & GraphicsBuffer.Target.Raw) == 0)
            {
                mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            }
            if ((mesh.indexBufferTarget & GraphicsBuffer.Target.Raw) == 0)
            {
                mesh.indexBufferTarget |= GraphicsBuffer.Target.Raw;
            }
            int stream = mesh.GetVertexAttributeStream(VertexAttribute.Position);
            int vertexCount = mesh.vertexCount;
            var entry = new MeshVertices
            {
                mesh = mesh,
                meshId = meshId,
                refCount = 1,
                vertexBase = m_PositionAllocator.Allocate(vertexCount),
                vertexCount = vertexCount,
                stream = stream,
                offset = mesh.GetVertexAttributeOffset(VertexAttribute.Position),
                stride = mesh.GetVertexBufferStride(stream),
                halfPositions = mesh.GetVertexAttributeFormat(VertexAttribute.Position) == VertexAttributeFormat.Float16,
                copyPending = true,
            };
            int index;
            if (m_FreeVertices.Count > 0)
            {
                index = m_FreeVertices[m_FreeVertices.Count - 1];
                m_FreeVertices.RemoveAt(m_FreeVertices.Count - 1);
                entry.generation = m_Vertices[index].generation + 1;
                m_Vertices[index] = entry;
            }
            else
            {
                index = m_Vertices.Count;
                entry.generation = 1;
                m_Vertices.Add(entry);
            }
            m_VerticesByMesh.Add(meshId, index);
            ++m_PendingCount;
            return index;
        }

        /// <summary>Releases one use of an entry from <see cref="Acquire"/> (-1 is no entry); its last release retires its ranges.</summary>
        internal void Release(int section)
        {
            if (section < 0)
            {
                return;
            }
            SectionIndices entry = m_Sections[section];
            entry.refCount--;
            if (entry.refCount > 0)
            {
                m_Sections[section] = entry;
                return;
            }
            if (entry.copyPending)
            {
                --m_PendingCount;
            }
            m_SectionByKey.Remove(entry.key);
            m_RetiredIndexRanges.Add(new int2(entry.indexBase, entry.indexCount));
            m_Sections[section] = new SectionIndices { generation = entry.generation };
            m_FreeSections.Add(section);

            MeshVertices vertices = m_Vertices[entry.vertices];
            vertices.refCount--;
            if (vertices.refCount > 0)
            {
                m_Vertices[entry.vertices] = vertices;
                return;
            }
            if (vertices.copyPending)
            {
                --m_PendingCount;
            }
            m_VerticesByMesh.Remove(vertices.meshId);
            m_RetiredPositionRanges.Add(new int2(vertices.vertexBase, vertices.vertexCount));
            m_Vertices[entry.vertices] = new MeshVertices { generation = vertices.generation };
            m_FreeVertices.Add(entry.vertices);
        }

        /// <summary>The ranges an instance record carries for an entry; NoGeometry for -1.</summary>
        internal void GetBases(int section, out uint vertexBase, out uint indexBase)
        {
            if (section < 0)
            {
                vertexBase = RayTracingInstanceRecord.NoGeometry;
                indexBase = RayTracingInstanceRecord.NoGeometry;
                return;
            }
            SectionIndices entry = m_Sections[section];
            vertexBase = (uint)m_Vertices[entry.vertices].vertexBase;
            indexBase = (uint)entry.indexBase;
        }

        /// <summary>The position pool, grown to hold every live range; a new pool has every live mesh's copy pending.</summary>
        internal BufferHandle PreparePositionPool()
        {
            if (GrowPool(ref m_PositionBufferHandle, m_PositionAllocator.HighWater, PositionStride, MinimumPositionCapacity, "RayTracingPositions"))
            {
                for (int i = 0; i < m_Vertices.Count; ++i)
                {
                    MeshVertices entry = m_Vertices[i];
                    if (entry.refCount > 0 && !entry.copyPending)
                    {
                        entry.copyPending = true;
                        m_Vertices[i] = entry;
                        ++m_PendingCount;
                    }
                }
            }
            return m_PositionBufferHandle;
        }

        /// <summary>The index pool, grown to hold every live range; a new pool has every live section's copy pending.</summary>
        internal BufferHandle PrepareIndexPool()
        {
            if (GrowPool(ref m_IndexBufferHandle, m_IndexAllocator.HighWater, IndexStride, MinimumIndexCapacity, "RayTracingIndices"))
            {
                for (int i = 0; i < m_Sections.Count; ++i)
                {
                    SectionIndices entry = m_Sections[i];
                    if (entry.refCount > 0 && !entry.copyPending)
                    {
                        entry.copyPending = true;
                        m_Sections[i] = entry;
                        ++m_PendingCount;
                    }
                }
            }
            return m_IndexBufferHandle;
        }

        private bool GrowPool(ref BufferHandle bufferHandle, int required, int stride, int minimum, string name)
        {
            if (m_ResourcePool == null)
            {
                throw new InvalidOperationException("The ray tracing geometry table needs the render context's resource pool.");
            }
            if (bufferHandle.buffer != null && bufferHandle.buffer.count >= required)
            {
                return false;
            }
            if (bufferHandle.buffer != null)
            {
                m_RetiredBufferHandles.Add(bufferHandle);
            }
            var descriptor = new BufferDescriptor(Mathf.NextPowerOfTwo(Mathf.Max(minimum, required)), stride, GraphicsBuffer.Target.Structured) { name = name };
            bufferHandle = m_ResourcePool.GetBuffer(descriptor);
            return true;
        }

        /// <summary>
        /// The copies of every pending entry for this frame's copy pass, after both pools are prepared. The mesh buffers they
        /// read are taken here and released at <see cref="CompleteFrame"/>.
        /// </summary>
        internal List<Copy> RecordCopies()
        {
            ReleaseRecordedCopies();
            if (m_PendingCount == 0)
            {
                return m_RecordedCopies;
            }
            for (int i = 0; i < m_Vertices.Count; ++i)
            {
                MeshVertices entry = m_Vertices[i];
                if (entry.refCount == 0 || !entry.copyPending)
                {
                    continue;
                }
                m_RecordedCopies.Add(new Copy
                {
                    kind = entry.halfPositions ? ECopyKind.PositionsFloat16 : ECopyKind.PositionsFloat32,
                    source = entry.mesh.GetVertexBuffer(entry.stream),
                    sourceOffset = entry.offset,
                    sourceStride = entry.stride,
                    count = entry.vertexCount,
                    destination = entry.vertexBase,
                    entry = i,
                    generation = entry.generation,
                });
            }
            for (int i = 0; i < m_Sections.Count; ++i)
            {
                SectionIndices entry = m_Sections[i];
                if (entry.refCount == 0 || !entry.copyPending)
                {
                    continue;
                }
                m_RecordedCopies.Add(new Copy
                {
                    kind = entry.shortIndices ? ECopyKind.Indices16 : ECopyKind.Indices32,
                    source = entry.mesh.GetIndexBuffer(),
                    sourceOffset = entry.indexStart,
                    baseVertex = entry.baseVertex,
                    count = entry.indexCount,
                    destination = entry.indexBase,
                    entry = i,
                    generation = entry.generation,
                });
            }
            return m_RecordedCopies;
        }

        void IRGPassQueueObserver.OnQueued() => m_CopiesQueued = true;

        void IRGPassQueueObserver.OnQueueFailed() => m_CopiesQueued = false;

        /// <summary>
        /// The frame's outcome: an accepted frame that queued the copy pass completes its copies, any other leaves them
        /// pending. The mesh buffers the copies read are released either way; their last reader was this frame's submission.
        /// </summary>
        internal void CompleteFrame(bool accepted)
        {
            if (m_CopiesQueued && accepted)
            {
                for (int i = 0; i < m_RecordedCopies.Count; ++i)
                {
                    Copy copy = m_RecordedCopies[i];
                    if (copy.kind == ECopyKind.PositionsFloat32 || copy.kind == ECopyKind.PositionsFloat16)
                    {
                        MeshVertices entry = m_Vertices[copy.entry];
                        if (entry.generation == copy.generation && entry.refCount > 0 && entry.copyPending)
                        {
                            entry.copyPending = false;
                            m_Vertices[copy.entry] = entry;
                            --m_PendingCount;
                        }
                    }
                    else
                    {
                        SectionIndices entry = m_Sections[copy.entry];
                        if (entry.generation == copy.generation && entry.refCount > 0 && entry.copyPending)
                        {
                            entry.copyPending = false;
                            m_Sections[copy.entry] = entry;
                            --m_PendingCount;
                        }
                    }
                }
            }
            ReleaseRecordedCopies();
        }

        private void ReleaseRecordedCopies()
        {
            for (int i = 0; i < m_RecordedCopies.Count; ++i)
            {
                m_RecordedCopies[i].source.Dispose();
            }
            m_RecordedCopies.Clear();
            m_CopiesQueued = false;
        }

        /// <summary>Returns the ranges and pools retired before this frame's reuse fence.</summary>
        internal void FlushRetired(ResourceReuseFence reuseFence)
        {
            for (int i = 0; i < m_RetiredPositionRanges.Count; ++i)
            {
                m_PositionAllocator.Free(m_RetiredPositionRanges[i].x, m_RetiredPositionRanges[i].y);
            }
            m_RetiredPositionRanges.Clear();
            for (int i = 0; i < m_RetiredIndexRanges.Count; ++i)
            {
                m_IndexAllocator.Free(m_RetiredIndexRanges[i].x, m_RetiredIndexRanges[i].y);
            }
            m_RetiredIndexRanges.Clear();
            if (m_ResourcePool == null)
            {
                return;
            }
            for (int i = 0; i < m_RetiredBufferHandles.Count; ++i)
            {
                m_ResourcePool.ReleaseBuffer(m_RetiredBufferHandles[i], reuseFence);
            }
            m_RetiredBufferHandles.Clear();
        }

        public void Dispose()
        {
            if (m_Disposed)
            {
                return;
            }
            m_Disposed = true;
            ReleaseRecordedCopies();
            FlushRetired(default);
            if (m_ResourcePool != null)
            {
                if (m_PositionBufferHandle.buffer != null)
                {
                    m_ResourcePool.ReleaseBuffer(m_PositionBufferHandle, default);
                }
                if (m_IndexBufferHandle.buffer != null)
                {
                    m_ResourcePool.ReleaseBuffer(m_IndexBufferHandle, default);
                }
            }
            m_PositionBufferHandle = default;
            m_IndexBufferHandle = default;
            m_Vertices.Clear();
            m_FreeVertices.Clear();
            m_VerticesByMesh.Clear();
            m_Sections.Clear();
            m_FreeSections.Clear();
            m_SectionByKey.Clear();
            m_PendingCount = 0;
            m_PositionAllocator.Dispose();
            m_IndexAllocator.Dispose();
        }
    }
}
