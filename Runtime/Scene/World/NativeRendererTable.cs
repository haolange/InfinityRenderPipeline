using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
#if UNITY_EDITOR
using UnityEditor;
#endif
using InfinityTech.Core;

namespace InfinityTech.Rendering.SceneModules
{
    /// <summary>One native MeshRenderer of the loaded scenes, as the table last read it.</summary>
    internal struct NativeRenderer
    {
        public MeshRenderer renderer;
        public MeshFilter filter;
        public Mesh mesh;
        public ulong id;
        // Advances whenever the slot gains or loses a renderer: a reader that saw another generation saw another renderer.
        public uint generation;
        public bool live;
        // Active in its hierarchy, enabled, not forced off, with a mesh: it renders.
        public bool active;
        public Matrix4x4 localToWorld;
        public Bounds bounds;
        public bool staticShadowCaster;
        public ShadowCastingMode shadowCasting;
        public int layer;
        public uint renderingLayers;
        // The renderer's shared materials, one per submesh (the last one draws any submesh past the end).
        public Material[] materials;
        // Advance on a change of the mesh or of active (content), of the caster facts (record), of the pose and of the shared
        // material list (material).
        public int contentVersion, recordVersion, poseVersion, materialVersion;

        public bool castsShadow => shadowCasting != ShadowCastingMode.Off;
    }

    /// <summary>
    /// The loaded scenes' native MeshRenderers with a MeshFilter and a mesh with positions: one entry per renderer, read once
    /// per frame by <see cref="Sync"/>, the single scan every reader shares (the ray tracing environment's instances, global
    /// illumination's occluders). A full scan runs when the scene structure may have changed (a scene loaded or unloaded, an
    /// Editor object change, a changed root count, and every frame in play mode, where objects come and go without an event);
    /// otherwise each tracked renderer is checked in place. Entries carry versions instead of a change list, so every reader
    /// diffs at its own rate (P7).
    /// </summary>
    internal sealed class NativeRendererTable : IDisposable
    {
        private readonly List<NativeRenderer> m_Entries = new List<NativeRenderer>(128);
        private readonly Dictionary<ulong, int> m_SlotByRenderer = new Dictionary<ulong, int>(128);
        private readonly Stack<int> m_FreeSlots = new Stack<int>();
        private readonly HashSet<int> m_Seen = new HashSet<int>();
        private readonly List<GameObject> m_Roots = new List<GameObject>(64);
        private readonly List<MeshRenderer> m_Renderers = new List<MeshRenderer>(128);
        private readonly List<Material> m_Materials = new List<Material>(8);
        private GameObject m_PersistentSceneAnchor;
        private int m_SyncedSceneRootCount = -1;
        private bool m_StructureDirty = true;

        /// <summary>Advances when any entry changed at the last Sync.</summary>
        public int revision { get; private set; }

        public int slotCount => m_Entries.Count;

        public NativeRenderer this[int slot] => m_Entries[slot];

        public NativeRendererTable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
#if UNITY_EDITOR
            ObjectChangeEvents.changesPublished += OnObjectChangesPublished;
#endif
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode) => m_StructureDirty = true;
        private void OnSceneUnloaded(Scene scene) => m_StructureDirty = true;
#if UNITY_EDITOR
        private void OnObjectChangesPublished(ref ObjectChangeEventStream stream) => m_StructureDirty = true;
#endif

        public void Sync()
        {
            bool changed = false;
            int rootCount = CountLoadedSceneRoots();
            if (m_StructureDirty || Application.isPlaying || rootCount != m_SyncedSceneRootCount)
            {
                m_Seen.Clear();
                for (int i = 0; i < SceneManager.sceneCount; ++i)
                {
                    changed |= ScanScene(SceneManager.GetSceneAt(i));
                }
                if (Application.isPlaying)
                {
                    // Unity excludes its persistent scene from SceneManager.sceneCount; keep one owned handle into it.
                    if (m_PersistentSceneAnchor == null)
                    {
                        m_PersistentSceneAnchor = new GameObject("Infinity Native Renderer Scope") { hideFlags = HideFlags.HideAndDontSave };
                        UnityEngine.Object.DontDestroyOnLoad(m_PersistentSceneAnchor);
                    }
                    changed |= ScanScene(m_PersistentSceneAnchor.scene);
                }
                for (int slot = 0; slot < m_Entries.Count; ++slot)
                {
                    if (m_Entries[slot].live && !m_Seen.Contains(slot))
                    {
                        Remove(slot);
                        changed = true;
                    }
                }
                m_StructureDirty = false;
                m_SyncedSceneRootCount = rootCount;
            }
            else
            {
                for (int slot = 0; slot < m_Entries.Count; ++slot)
                {
                    NativeRenderer entry = m_Entries[slot];
                    if (!entry.live)
                    {
                        continue;
                    }
                    if (entry.renderer == null || entry.filter == null)
                    {
                        Remove(slot);
                        changed = true;
                        continue;
                    }
                    changed |= Refresh(slot, entry.renderer, entry.filter);
                }
            }
            if (changed)
            {
                ++revision;
            }
        }

        private bool ScanScene(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded)
            {
                return false;
            }
            bool changed = false;
            m_Roots.Clear();
            scene.GetRootGameObjects(m_Roots);
            for (int r = 0; r < m_Roots.Count; ++r)
            {
                m_Roots[r].GetComponentsInChildren(false, m_Renderers);
                for (int j = 0; j < m_Renderers.Count; ++j)
                {
                    MeshRenderer renderer = m_Renderers[j];
                    if (renderer == null || !renderer.TryGetComponent(out MeshFilter filter))
                    {
                        continue;
                    }
                    ulong id = UnityEntityId.ToUInt64(renderer);
                    if (!m_SlotByRenderer.TryGetValue(id, out int slot))
                    {
                        if (filter.sharedMesh == null || !filter.sharedMesh.HasVertexAttribute(VertexAttribute.Position))
                        {
                            continue;
                        }
                        slot = Add(id, renderer, filter);
                        changed = true;
                    }
                    m_Seen.Add(slot);
                    changed |= Refresh(slot, renderer, filter);
                }
            }
            return changed;
        }

        private int Add(ulong id, MeshRenderer renderer, MeshFilter filter)
        {
            int slot;
            if (m_FreeSlots.Count > 0)
            {
                slot = m_FreeSlots.Pop();
            }
            else
            {
                slot = m_Entries.Count;
                m_Entries.Add(default);
            }
            NativeRenderer entry = m_Entries[slot];
            m_Entries[slot] = new NativeRenderer
            {
                renderer = renderer,
                filter = filter,
                id = id,
                generation = entry.generation + 1,
                live = true,
                // Versions continue so a reader never mistakes the new renderer's for the old one's.
                contentVersion = entry.contentVersion + 1,
                recordVersion = entry.recordVersion + 1,
                poseVersion = entry.poseVersion + 1,
                materialVersion = entry.materialVersion + 1,
            };
            m_SlotByRenderer.Add(id, slot);
            return slot;
        }

        private void Remove(int slot)
        {
            NativeRenderer entry = m_Entries[slot];
            m_SlotByRenderer.Remove(entry.id);
            m_Entries[slot] = new NativeRenderer
            {
                generation = entry.generation + 1,
                contentVersion = entry.contentVersion + 1,
                recordVersion = entry.recordVersion + 1,
                poseVersion = entry.poseVersion + 1,
                materialVersion = entry.materialVersion + 1,
            };
            m_FreeSlots.Push(slot);
        }

        // Reads the renderer's facts once and advances the versions of what changed.
        private bool Refresh(int slot, MeshRenderer renderer, MeshFilter filter)
        {
            NativeRenderer entry = m_Entries[slot];
            Mesh mesh = filter.sharedMesh;
            bool active = renderer.gameObject.activeInHierarchy && renderer.enabled && !renderer.forceRenderingOff && mesh != null;
            bool changed = false;
            bool contentChanged = !ReferenceEquals(mesh, entry.mesh) || active != entry.active;
            if (contentChanged)
            {
                entry.mesh = mesh;
                entry.active = active;
                ++entry.contentVersion;
                changed = true;
            }
            bool staticShadowCaster = renderer.staticShadowCaster;
            ShadowCastingMode shadowCasting = renderer.shadowCastingMode;
            int layer = renderer.gameObject.layer;
            uint renderingLayers = renderer.renderingLayerMask;
            if (staticShadowCaster != entry.staticShadowCaster || shadowCasting != entry.shadowCasting || layer != entry.layer || renderingLayers != entry.renderingLayers)
            {
                entry.staticShadowCaster = staticShadowCaster;
                entry.shadowCasting = shadowCasting;
                entry.layer = layer;
                entry.renderingLayers = renderingLayers;
                ++entry.recordVersion;
                changed = true;
            }
            renderer.GetSharedMaterials(m_Materials);
            if (!SameMaterials(entry.materials, m_Materials))
            {
                entry.materials = m_Materials.ToArray();
                ++entry.materialVersion;
                changed = true;
            }
            if (active)
            {
                // The world box follows the pose and the mesh: a swapped mesh or a renderer that became active has a new one.
                Matrix4x4 localToWorld = renderer.localToWorldMatrix;
                bool moved = !localToWorld.Equals(entry.localToWorld);
                if (moved || contentChanged)
                {
                    entry.bounds = renderer.bounds;
                }
                if (moved)
                {
                    entry.localToWorld = localToWorld;
                    ++entry.poseVersion;
                    changed = true;
                }
            }
            m_Entries[slot] = entry;
            return changed;
        }

        private static bool SameMaterials(Material[] current, List<Material> next)
        {
            if (current == null || current.Length != next.Count)
            {
                return false;
            }
            for (int i = 0; i < current.Length; ++i)
            {
                if (!ReferenceEquals(current[i], next[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private static int CountLoadedSceneRoots()
        {
            int total = 0;
            for (int i = 0; i < SceneManager.sceneCount; ++i)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.IsValid() && scene.isLoaded)
                {
                    total += scene.rootCount;
                }
            }
            return total;
        }

        public void Dispose()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
#if UNITY_EDITOR
            ObjectChangeEvents.changesPublished -= OnObjectChangesPublished;
#endif
            if (m_PersistentSceneAnchor != null)
            {
                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(m_PersistentSceneAnchor);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(m_PersistentSceneAnchor);
                }
                m_PersistentSceneAnchor = null;
            }
            m_Entries.Clear();
            m_SlotByRenderer.Clear();
            m_FreeSlots.Clear();
        }
    }
}
