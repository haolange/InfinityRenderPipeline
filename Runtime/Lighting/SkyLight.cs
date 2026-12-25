using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Core;

namespace InfinityTech.Component
{
    public enum ESkyLightSource
    {
        Atmosphere = 0,
        Cubemap = 1
    }

    // Scene-level dynamic sky light controller resolved by (priority DESC, entityId ASC).
    // Holds no spatial volume or proxy; modulates dynamic sky IBL independently of physical sky rendering.
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("InfinityRenderer/Sky Light")]
    [HelpURL(InfinityDocumentation.BaseUrl + "lighting.md")]
    public sealed class SkyLight : EntityComponent
    {
        internal static readonly ComponentRegistry<SkyLight> s_Registry = new ComponentRegistry<SkyLight>();

        public ESkyLightSource sourceMode = ESkyLightSource.Atmosphere;
        [Tooltip("Cubemap texture (TextureDimension.Cube) used for dynamic IBL and optional sky background when Source Mode is Cubemap.")]
        public Texture cubemap;
        [Tooltip("Yaw rotation around world +Y in degrees.")]
        public float rotation;
        [Tooltip("Linear tint applied to dynamic sky IBL.")]
        public Color tint = Color.white;
        [Min(0.0f)]
        public float diffuseIntensity = 1.0f;
        [Min(0.0f)]
        public float specularIntensity = 1.0f;
        [Tooltip("Replace the physical atmosphere sky background with the rotated Cubemap while optionally keeping Aerial Perspective.")]
        public bool overrideSkyBackground;
        [Min(0.0f)]
        public float backgroundIntensity = 1.0f;
        [Tooltip("Keep physical Aerial Perspective haze over foreground geometry in Cubemap mode.")]
        public bool enableAerialPerspective = true;
        [Tooltip("Higher priority wins when multiple Sky Light components are enabled across loaded scenes.")]
        public int priority;

        private ulong m_RegisteredId;

        internal bool HasValidCubemap()
        {
            return cubemap != null && cubemap.dimension == TextureDimension.Cube && cubemap.width >= 8;
        }

        protected override void OnRegister()
        {
            m_RegisteredId = UnityEntityId.ToUInt64(this);
            s_Registry.Register(m_RegisteredId, this);
        }

        protected override void UnRegister()
        {
            s_Registry.Unregister(m_RegisteredId);
        }
    }
}
