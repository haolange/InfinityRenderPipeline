using UnityEngine;
using InfinityTech.Core;
using InfinityTech.Rendering.GlobalIllumination;

namespace InfinityTech.Component
{
    /// <summary>
    /// A cooked global illumination volume: its bounds (centered on the transform, axis aligned), and per profile the cooked
    /// asset, the lights its visibility was cooked for (a cooked light index is the position in that profile's list) and the
    /// owners its surfels were sampled from (owner o is entry o - 1: a renderer and submesh, whose material the capture
    /// evaluates). Each bake writes the three together, so baking one profile never remaps another's. The pipeline reads the
    /// profile its asset selects. A cooked light or owner in another scene cannot be referenced and is missing (null).
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("InfinityRenderer/Global Illumination Volume")]
    [HelpURL(InfinityTech.Core.InfinityDocumentation.BaseUrl + "global-illumination.md")]
    public sealed class GlobalIlluminationComponent : EntityComponent
    {
        [SerializeField] private Vector3 m_Size = new Vector3(64.0f, 32.0f, 64.0f);
        [SerializeField] private GlobalIlluminationAsset[] m_Assets = new GlobalIlluminationAsset[3];
        [SerializeField] private CookedLightList[] m_CookedLights = new CookedLightList[3];
        [SerializeField] private CookedOwnerList[] m_CookedOwners = new CookedOwnerList[3];
        [Min(1.0f)]
        [SerializeField] private float m_TransportDistance = 32.0f;

        internal static readonly ComponentRegistry<GlobalIlluminationComponent> s_Registry = new ComponentRegistry<GlobalIlluminationComponent>();
        // Advances when a registered volume's assets or cooked lights change (a bake, an Inspector edit): the residency
        // directory is built again, like on a membership change.
        internal static int s_ContentRevision;
        // Materials changed since the global illumination module last read them.
        internal static readonly System.Collections.Generic.HashSet<Material> s_ChangedMaterials = new System.Collections.Generic.HashSet<Material>();

        /// <summary>
        /// A material's properties changed after the volumes were baked: the surfels of the owners it draws capture it again
        /// (its shader's RasterSurfelCapturePass). The Editor calls it for material asset edits; a script that changes a
        /// material at run time calls it the same way.
        /// </summary>
        public static void NotifyMaterialChanged(Material material)
        {
            if (material != null)
            {
                s_ChangedMaterials.Add(material);
            }
        }
        ulong m_RegistryId;

        public Vector3 size => m_Size;

        public float transportDistance => m_TransportDistance;

        [System.Serializable]
        struct CookedLightList
        {
            public InfinityAdditionalLightData[] lights;
        }

        /// <summary>One surfel owner: a MeshComponent or MeshRenderer and the submesh whose material it carries.</summary>
        [System.Serializable]
        public struct CookedOwner
        {
            public UnityEngine.Component renderer;
            public int submesh;

            /// <summary>The material that draws the owner now (the finest level's slot of a MeshComponent), null when none.</summary>
            public Material ResolveMaterial()
            {
                switch (renderer)
                {
                    case MeshRenderer meshRenderer:
                    {
                        Material[] materials = meshRenderer.sharedMaterials;
                        return materials.Length > 0 ? materials[System.Math.Min(submesh, materials.Length - 1)] : null;
                    }
                    case MeshComponent component when component.MeshAsset != null:
                    {
                        InfinityTech.Rendering.MeshPipeline.MeshAsset asset = component.MeshAsset;
                        int slot = asset.GetMaterialSlot(0, submesh);
                        return slot >= 0 && slot < asset.Materials.Length ? asset.Materials[slot] : null;
                    }
                    default:
                        return null;
                }
            }
        }

        [System.Serializable]
        struct CookedOwnerList
        {
            public CookedOwner[] owners;
        }

        // The owners the profile's asset was sampled from: entry o - 1 is surfel owner o.
        public CookedOwner[] ResolveCookedOwners(EGlobalIlluminationProfile profile)
        {
            int index = (int)profile;
            CookedOwner[] owners = m_CookedOwners != null && index < m_CookedOwners.Length ? m_CookedOwners[index].owners : null;
            return owners ?? System.Array.Empty<CookedOwner>();
        }

        // The lights the profile's asset was cooked for: index = cooked light index of its visibility runs; an entry may be
        // missing (null) after the light was deleted.
        public InfinityAdditionalLightData[] ResolveCookedLights(EGlobalIlluminationProfile profile)
        {
            int index = (int)profile;
            InfinityAdditionalLightData[] lights = m_CookedLights != null && index < m_CookedLights.Length ? m_CookedLights[index].lights : null;
            return lights ?? System.Array.Empty<InfinityAdditionalLightData>();
        }

        public Bounds ResolveBounds() => new Bounds(transform.position, m_Size);

        public GlobalIlluminationAsset ResolveAsset(EGlobalIlluminationProfile profile)
        {
            int index = (int)profile;
            return m_Assets != null && index < m_Assets.Length ? m_Assets[index] : null;
        }

        internal ulong registryId => m_RegistryId;

        protected override void OnRegister()
        {
            m_RegistryId = UnityEntityId.ToUInt64(this);
            s_Registry.Register(m_RegistryId, this);
        }

        protected override void UnRegister()
        {
            s_Registry.Unregister(m_RegistryId);
        }

        // The baker's output: the asset of one profile with its cooked light and owner lists, written together.
        internal void AssignCook(EGlobalIlluminationProfile profile, GlobalIlluminationAsset asset, InfinityAdditionalLightData[] lights, CookedOwner[] owners)
        {
            if (m_Assets == null || m_Assets.Length < 3)
            {
                System.Array.Resize(ref m_Assets, 3);
            }
            if (m_CookedLights == null || m_CookedLights.Length < 3)
            {
                System.Array.Resize(ref m_CookedLights, 3);
            }
            if (m_CookedOwners == null || m_CookedOwners.Length < 3)
            {
                System.Array.Resize(ref m_CookedOwners, 3);
            }
            m_Assets[(int)profile] = asset;
            m_CookedLights[(int)profile].lights = lights;
            m_CookedOwners[(int)profile].owners = owners;
            ++s_ContentRevision;
        }

#if UNITY_EDITOR
        void OnValidate() => ++s_ContentRevision;
#endif
    }
}
