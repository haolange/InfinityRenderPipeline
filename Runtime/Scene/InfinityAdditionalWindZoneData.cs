using UnityEngine;
using InfinityTech.Core;

namespace InfinityTech.Component
{
    /// <summary>
    /// Registers a Unity WindZone with the pipeline's wind (the scene world's WindModule) and adds what the WindZone lacks:
    /// the distance between the gust fronts that travel along the wind. Mode, radius, main strength, turbulence and the
    /// pulse magnitude and frequency stay on the WindZone. The Editor adds this component with a WindZone.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(WindZone))]
    [AddComponentMenu("InfinityRenderer/Additional Wind Zone Data")]
    [HelpURL(InfinityTech.Core.InfinityDocumentation.BaseUrl + "wind.md")]
    public sealed class InfinityAdditionalWindZoneData : EntityComponent
    {
        [Min(0.5f), Tooltip("Meters between the gust fronts that travel along the wind.")]
        public float gustWavelength = 20.0f;

        // The live set of wind zones by WindZone entity id: the authority the scene world's wind table derives from.
        internal static readonly ComponentRegistry<InfinityAdditionalWindZoneData> s_Registry = new ComponentRegistry<InfinityAdditionalWindZoneData>();
        private ulong m_RegisteredId;
        private WindZone m_WindZone;

        // The WindZone this data extends (a required component).
        internal WindZone Zone => m_WindZone;

        public static InfinityAdditionalWindZoneData GetOrCreate(WindZone windZone, bool undo)
        {
            if (windZone == null)
            {
                throw new System.ArgumentNullException(nameof(windZone));
            }
            if (windZone.TryGetComponent(out InfinityAdditionalWindZoneData data))
            {
                return data;
            }
#if UNITY_EDITOR
            if (undo)
            {
                return UnityEditor.Undo.AddComponent<InfinityAdditionalWindZoneData>(windZone.gameObject);
            }
#endif
            return windZone.gameObject.AddComponent<InfinityAdditionalWindZoneData>();
        }

        protected override void OnRegister()
        {
            m_WindZone = GetComponent<WindZone>();
            m_RegisteredId = UnityEntityId.ToUInt64(m_WindZone);
            s_Registry.Register(m_RegisteredId, this);
        }

        protected override void UnRegister()
        {
            s_Registry.Unregister(m_RegisteredId);
        }
    }
}
