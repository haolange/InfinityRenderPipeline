using UnityEngine;
using InfinityTech.Core;
using InfinityTech.Rendering.GlobalIllumination;

namespace InfinityTech.Component
{
    /// <summary>
    /// A cooked global illumination volume: its bounds (centered on the transform, axis aligned), the cooked asset of each
    /// profile, the lights its visibility was cooked for (the cooked light index is the position in this list) and the
    /// transport distance it was cooked with. The pipeline reads the asset of the profile its asset selects.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("InfinityRenderer/Global Illumination Volume")]
    [HelpURL(InfinityTech.Core.InfinityDocumentation.BaseUrl + "global-illumination.md")]
    public sealed class GlobalIlluminationComponent : EntityComponent
    {
        [SerializeField] private Vector3 m_Size = new Vector3(64.0f, 32.0f, 64.0f);
        [SerializeField] private GlobalIlluminationAsset[] m_Assets = new GlobalIlluminationAsset[3];
        [SerializeField] private InfinityAdditionalLightData[] m_CookedLights = System.Array.Empty<InfinityAdditionalLightData>();
        [Min(1.0f)]
        [SerializeField] private float m_TransportDistance = 32.0f;

        internal static readonly ComponentRegistry<GlobalIlluminationComponent> s_Registry = new ComponentRegistry<GlobalIlluminationComponent>();
        // Advances when a registered volume's assets or cooked lights change (a bake, an Inspector edit): the residency
        // directory is built again, like on a membership change.
        internal static int s_ContentRevision;
        ulong m_RegistryId;

        public Vector3 size => m_Size;

        public float transportDistance => m_TransportDistance;

        // Index = cooked light index of the visibility runs; an entry may be missing (null) after the light was deleted.
        public InfinityAdditionalLightData[] cookedLights => m_CookedLights;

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

        // The baker's output: the asset of one profile and the cooked light list, written together.
        internal void AssignCook(EGlobalIlluminationProfile profile, GlobalIlluminationAsset asset, InfinityAdditionalLightData[] lights)
        {
            if (m_Assets == null || m_Assets.Length < 3)
            {
                System.Array.Resize(ref m_Assets, 3);
            }
            m_Assets[(int)profile] = asset;
            m_CookedLights = lights;
            ++s_ContentRevision;
        }

#if UNITY_EDITOR
        void OnValidate() => ++s_ContentRevision;
#endif
    }
}
