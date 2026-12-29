using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Rendering;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Component
{
    /// <summary>
    /// The InfinityRP light: the authority over every physical fact of the light (shape, color, temperature, intensity
    /// and its display unit, range, spot angles, shadow parameters, cookie, caster layers) and over the InfinityRP-only
    /// facts (light layers, weights, volumetrics, distance fade, shadow filter and update mode). A Light without this
    /// component is not rendered by InfinityRP. The native Light is a mirror that engine consumers read (culling, the
    /// lightmapper, the Light Explorer); <see cref="ApplyToNative"/> is its only writer. The native Light stays the
    /// authority over its baking mode and output, its indirect multiplier and its culling mask.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Light))]
    [AddComponentMenu("InfinityRenderer/Additional Light Data")]
    [HelpURL(InfinityTech.Core.InfinityDocumentation.BaseUrl + "lights.md")]
    public sealed class InfinityAdditionalLightData : EntityComponent
    {
        // The live set of InfinityRP lights by light entity id: the authority the scene world's light table derives from.
        internal static readonly ComponentRegistry<InfinityAdditionalLightData> s_Registry = new ComponentRegistry<InfinityAdditionalLightData>();
        internal const float DefaultDiffuse = 1;
        internal const float DefaultSpecular = 1;
        internal const bool DefaultContactShadow = false;
        internal const bool DefaultVolumetric = true;
        internal const float DefaultVolumetricIntensity = 1;
        internal const float DefaultVolumetricOcclusion = 1;
        internal const float DefaultDistanceFade = 1;
        internal const string MaximumDistanceTooltip = "Lights farther than this from the camera are not rendered (meters).";
        internal const string DistanceFadeTooltip = "Distance over which the light fades out before Maximum Distance (meters).";
        internal const string ShadowDistanceTooltip = "Realtime shadow range of this local light (meters): its shadow fades out over the last 10% as the light's nearest point moves this far from the camera. 0 uses the pipeline asset's Shadow Distance; a larger value outranges it.";
        internal const string IESTooltip = "IES profile from an imported .ies file: the Cube texture applies to every local light by direction, the 2D texture to Cone, Pyramid, and Disk + Cone lights. The cookie is this light's own Cookie.";

        private Light m_UnityLight;
        private ulong m_RegisteredLightId;
        private bool m_Registered;

        public ERenderingLayer lightLayer = ERenderingLayer.LightLayerDefault;
        public float diffuse = DefaultDiffuse;
        public float specular = DefaultSpecular;
        public bool enableContactShadow = DefaultContactShadow;
        public bool enableVolumetric = DefaultVolumetric;
        public float volumetricIntensity = DefaultVolumetricIntensity;
        public float volumetricOcclusion = DefaultVolumetricOcclusion;
        [Tooltip(MaximumDistanceTooltip)]
        public float maxDrawDistance = 128;
        [Tooltip(DistanceFadeTooltip)]
        public float maxDrawDistanceFade = DefaultDistanceFade;
        [Tooltip(IESTooltip)]
        public Texture iesProfile;

        // Source shape in Infinity two-dimensional (Emitter x Distribution) form; the native type, shape radius, area size
        // and sun angle are derived from it.
        [SerializeField] private LightSourceShape m_Shape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional);
        [SerializeField] private ELightIntensityEditMode m_IntensityEditMode = ELightIntensityEditMode.PhysicallyBased;
        [SerializeField] private EShadowFilter m_ShadowFilter = EShadowFilter.PCF;
        [SerializeField] private EShadowUpdateMode m_ShadowUpdateMode = EShadowUpdateMode.EveryFrame;
        // Commit a typed distance once so one Undo restores its previous value.
        [Delayed, Tooltip(ShadowDistanceTooltip)]
        [SerializeField] private float m_ShadowDistance;

        // Physical light. Defaults equal a new native Light's, so a component added in a player (where Reset does not run)
        // and its Light describe the same light.
        [SerializeField] private Color m_Color = Color.white;
        [SerializeField] private float m_ColorTemperature = 6570.0f;
        [SerializeField] private bool m_UseColorTemperature;
        // Canonical intensity of the shape (LightIntensityUtility.GetCanonicalUnit): Lux, Candela or Nits.
        [SerializeField] private float m_Intensity = 1.0f;
        // The unit the inspector shows the intensity in; rendering reads the canonical intensity only.
        [SerializeField] private LightUnit m_LightUnit = LightUnit.Candela;
        [SerializeField] private float m_LuxAtDistance = 1.0f;
        [SerializeField] private float m_Range = 10.0f;
        [SerializeField] private float m_SpotAngle = 30.0f;
        [SerializeField] private float m_InnerSpotAngle = 21.80208f;
        [SerializeField] private bool m_CastShadows;
        [SerializeField] private float m_ShadowStrength = 1.0f;
        [SerializeField] private float m_ShadowBias = 0.05f;
        [SerializeField] private float m_ShadowNormalBias = 0.4f;
        [SerializeField] private float m_ShadowNearPlane = 0.2f;
        [SerializeField] private Texture m_Cookie;
        // Directional lights: world size of one 2D cookie tile (meters).
        [SerializeField] private Vector2 m_CookieSize = new Vector2(10.0f, 10.0f);
        // Rendering layers of the shadow casters this light accepts (the native renderingLayerMask).
        [SerializeField] private ERenderingLayer m_ShadowLayer = ERenderingLayer.LightLayerDefault;

        private int m_ShadowRequestCount;
        private int m_EnableGeneration;

        // Advances on every edit of any InfinityRP light (setter, Inspector, Undo, animation): the edit half of the version
        // LightModule derives the longest shadow distance from. Membership is the light table's revision.
        internal static int s_Revision;

        // Tells the renderer that a fact the native Light owns (bake output, indirect multiplier, culling mask) changed, so the
        // world light records are packed again. The Editor calls it when a bake completes; a script that changes those
        // native fields at run time calls it.
        public static void NotifyNativeLightsChanged() => ++s_Revision;

        // The native Light this component mirrors to; set when the component registers or is reset.
        public Light attachedLight => m_UnityLight;
        // The light's entity id while registered: the key of the light table and of per-light caches.
        internal ulong lightId => m_RegisteredLightId;

        public LightSourceShape shape => m_Shape;

        public ELightIntensityEditMode intensityEditMode
        {
            get => m_IntensityEditMode;
            set => m_IntensityEditMode = value;
        }

        public EShadowFilter shadowFilter
        {
            get => m_ShadowFilter;
            set => m_ShadowFilter = value;
        }

        public EShadowUpdateMode shadowUpdateMode
        {
            get => m_ShadowUpdateMode;
            set => m_ShadowUpdateMode = value;
        }

        // 0 follows the pipeline asset's Shadow Distance; a negative or non-finite value is stored as 0. Only local lights
        // read it. Not animatable: an animated field would bypass the culling distance below.
        public float shadowDistance
        {
            get => m_ShadowDistance;
            set
            {
                m_ShadowDistance = IsOwnShadowDistance(value) ? value : 0.0f;
                ++s_Revision;
            }
        }

        public Color color
        {
            get => m_Color;
            set { m_Color = value; MarkChanged(); }
        }

        public float colorTemperature
        {
            get => m_ColorTemperature;
            set { m_ColorTemperature = Mathf.Clamp(value, 1000.0f, 20000.0f); MarkChanged(); }
        }

        public bool useColorTemperature
        {
            get => m_UseColorTemperature;
            set { m_UseColorTemperature = value; MarkChanged(); }
        }

        // Canonical intensity of the shape; LightIntensityUtility converts display units.
        public float intensity
        {
            get => m_Intensity;
            set { m_Intensity = Mathf.Max(0.0f, value); MarkChanged(); }
        }

        public LightUnit lightUnit
        {
            get => m_LightUnit;
            set { m_LightUnit = value; MarkChanged(); }
        }

        public float luxAtDistance
        {
            get => m_LuxAtDistance;
            set { m_LuxAtDistance = Mathf.Max(0.01f, value); MarkChanged(); }
        }

        public float range
        {
            get => m_Range;
            set { m_Range = Mathf.Max(0.01f, value); MarkChanged(); }
        }

        // Outer spot angle in degrees; the inner angle follows it down.
        public float spotAngle
        {
            get => m_SpotAngle;
            set
            {
                m_SpotAngle = Mathf.Clamp(value, 1.0f, 179.0f);
                m_InnerSpotAngle = Mathf.Min(m_InnerSpotAngle, m_SpotAngle);
                MarkChanged();
            }
        }

        public float innerSpotAngle
        {
            get => m_InnerSpotAngle;
            set { m_InnerSpotAngle = Mathf.Clamp(value, 0.0f, m_SpotAngle); MarkChanged(); }
        }

        public bool castShadows
        {
            get => m_CastShadows;
            set { m_CastShadows = value; MarkChanged(); }
        }

        public float shadowStrength
        {
            get => m_ShadowStrength;
            set { m_ShadowStrength = Mathf.Clamp01(value); MarkChanged(); }
        }

        // The clamps are the native Light's own, so the mirror always equals the component.
        public float shadowBias
        {
            get => m_ShadowBias;
            set { m_ShadowBias = Mathf.Clamp(value, 0.0f, 2.0f); MarkChanged(); }
        }

        public float shadowNormalBias
        {
            get => m_ShadowNormalBias;
            set { m_ShadowNormalBias = Mathf.Clamp(value, 0.0f, 3.0f); MarkChanged(); }
        }

        public float shadowNearPlane
        {
            get => m_ShadowNearPlane;
            set { m_ShadowNearPlane = Mathf.Clamp(value, 0.1f, 10.0f); MarkChanged(); }
        }

        public Texture cookie
        {
            get => m_Cookie;
            set { m_Cookie = value; MarkChanged(); }
        }

        public Vector2 cookieSize
        {
            get => m_CookieSize;
            set { m_CookieSize = Vector2.Max(value, new Vector2(1e-4f, 1e-4f)); MarkChanged(); }
        }

        public ERenderingLayer shadowLayer
        {
            get => m_ShadowLayer;
            set { m_ShadowLayer = (ERenderingLayer)RenderingLayerUtility.Validate((uint)value); MarkChanged(); }
        }

        // A stored value is a distance of the light's own only when positive and finite; anything else (0, or a negative
        // or NaN written past the setter by serialization) follows the asset.
        private static bool IsOwnShadowDistance(float value) => value > 0.0f && !float.IsInfinity(value);

        // The shadow distance a local light uses: its own when set, otherwise the asset's.
        internal static float ResolveShadowDistance(InfinityAdditionalLightData data, float assetShadowDistance)
            => IsOwnShadowDistance(data.m_ShadowDistance) ? data.m_ShadowDistance : assetShadowDistance;

        // Linear radiance scale of the light: color x color-temperature tint x canonical intensity. The renderer's light
        // records and the lightmapper's native mirror (Light.color, colorTemperature, intensity) describe the same value.
        public Color ResolveRadiance()
        {
            Color linear = m_Color.linear;
            if (m_UseColorTemperature)
            {
                linear *= Mathf.CorrelatedColorTemperatureToRGB(m_ColorTemperature);
            }
            return new Color(linear.r * m_Intensity, linear.g * m_Intensity, linear.b * m_Intensity, 1.0f);
        }

        // Sets the shape and mirrors the derived native fields. The Editor records Undo on both objects before calling this.
        public void SetShape(in LightSourceShape value)
        {
            m_Shape = value;
            MarkChanged();
        }

        // OnDemand lights re-render their cached shadow tiles on the next frame that draws them.
        public void RequestShadowMapRendering()
        {
            m_ShadowRequestCount++;
        }

        // Version the shadow cache compares against: requests for OnDemand, enables for OnEnable.
        internal int shadowCacheVersion => m_ShadowUpdateMode == EShadowUpdateMode.OnDemand ? m_ShadowRequestCount : m_EnableGeneration;

        private void MarkChanged()
        {
            ++s_Revision;
            ApplyToNative();
        }

        /// <summary>
        /// Writes the native Light's mirrored fields from this component, each only when it differs, so an in-sync light is
        /// never written (and never dirtied). The only writer of those fields. Called by the setters, Reset, animation, the
        /// Inspector and, once registered, OnValidate; never on load.
        /// </summary>
        public void ApplyToNative()
        {
            Light light = ResolveNativeLight();
            LightShapeUtility.ApplyToUnityLight(light, m_Shape);
            if (light.color != m_Color) light.color = m_Color;
            if (light.colorTemperature != m_ColorTemperature) light.colorTemperature = m_ColorTemperature;
            if (light.useColorTemperature != m_UseColorTemperature) light.useColorTemperature = m_UseColorTemperature;
            if (light.intensity != m_Intensity) light.intensity = m_Intensity;
            if (light.lightUnit != m_LightUnit) light.lightUnit = m_LightUnit;
            if (light.luxAtDistance != m_LuxAtDistance) light.luxAtDistance = m_LuxAtDistance;
            if (light.range != m_Range) light.range = m_Range;
            if (light.spotAngle != m_SpotAngle) light.spotAngle = m_SpotAngle;
            if (light.innerSpotAngle != m_InnerSpotAngle) light.innerSpotAngle = m_InnerSpotAngle;
            // The native hard / soft choice does not exist in InfinityRP (the shadow filter does); an existing Hard stays.
            if ((light.shadows != LightShadows.None) != m_CastShadows) light.shadows = m_CastShadows ? LightShadows.Soft : LightShadows.None;
            if (light.shadowStrength != m_ShadowStrength) light.shadowStrength = m_ShadowStrength;
            if (light.shadowBias != m_ShadowBias) light.shadowBias = m_ShadowBias;
            if (light.shadowNormalBias != m_ShadowNormalBias) light.shadowNormalBias = m_ShadowNormalBias;
            if (light.shadowNearPlane != m_ShadowNearPlane) light.shadowNearPlane = m_ShadowNearPlane;
            if (light.cookie != m_Cookie) light.cookie = m_Cookie;
            if (light.cookieSize2D != m_CookieSize) light.cookieSize2D = m_CookieSize;
            int renderingLayerMask = unchecked((int)RenderingLayerUtility.Validate((uint)m_ShadowLayer));
            if (light.renderingLayerMask != renderingLayerMask) light.renderingLayerMask = renderingLayerMask;
        }

        private Light ResolveNativeLight()
        {
            if (m_UnityLight == null)
            {
                m_UnityLight = GetComponent<Light>();
            }
            return m_UnityLight;
        }

        // Adopts every mirrored value of the native Light when the component is added, so adding it never changes how the
        // light renders. The Editor calls Reset on Add Component; a player never does.
        private void Reset()
        {
            AdoptNativeLight();
            // The adopted shape may need another native carrier (a native Disc becomes a Rectangle carrier).
            ApplyToNative();
        }

        /// <summary>
        /// Makes this component describe exactly the light its native Light describes now. The one transition from native to
        /// component: Reset, and Editor tools that create the component next to a configured native Light (the IES
        /// importer). Never called on load or by rendering.
        /// </summary>
        internal void AdoptNativeLight()
        {
            Light light = ResolveNativeLight();
            m_Shape = LightShapeUtility.FromUnityLight(light);
            m_Color = light.color;
            m_ColorTemperature = light.colorTemperature;
            m_UseColorTemperature = light.useColorTemperature;
            m_Intensity = light.intensity;
            m_LightUnit = light.lightUnit;
            m_LuxAtDistance = light.luxAtDistance;
            m_Range = light.range;
            m_SpotAngle = light.spotAngle;
            m_InnerSpotAngle = light.innerSpotAngle;
            m_CastShadows = light.shadows != LightShadows.None;
            m_ShadowStrength = light.shadowStrength;
            m_ShadowBias = light.shadowBias;
            m_ShadowNormalBias = light.shadowNormalBias;
            m_ShadowNearPlane = light.shadowNearPlane;
            m_Cookie = light.cookie;
            m_CookieSize = light.cookieSize2D;
            m_ShadowLayer = (ERenderingLayer)RenderingLayerUtility.Validate(unchecked((uint)light.renderingLayerMask));
            ++s_Revision;
        }

        // Animation writes the serialized fields directly.
        private void OnDidApplyAnimationProperties()
        {
            MarkChanged();
        }

#if UNITY_EDITOR
        // Inspector and Undo edits write the serialized fields directly. OnValidate also runs on load, before OnEnable: an
        // unregistered component writes nothing, so loading never edits the native Light.
        private void OnValidate()
        {
            ++s_Revision;
            if (m_Registered)
            {
                ApplyToNative();
            }
        }
#endif

        public static InfinityAdditionalLightData GetOrCreate(Light light, bool undo)
        {
            if (light == null)
            {
                throw new System.ArgumentNullException(nameof(light));
            }

            if (light.TryGetComponent(out InfinityAdditionalLightData data))
            {
                return data;
            }

#if UNITY_EDITOR
            if (undo)
            {
                return UnityEditor.Undo.AddComponent<InfinityAdditionalLightData>(light.gameObject);
            }
#endif
            return light.gameObject.AddComponent<InfinityAdditionalLightData>();
        }

        protected override void OnRegister()
        {
            m_EnableGeneration++;
            m_UnityLight = GetComponent<Light>();
            m_RegisteredLightId = UnityEntityId.ToUInt64(m_UnityLight);
            m_Registered = true;
            s_Registry.Register(m_RegisteredLightId, this);
        }

        protected override void UnRegister()
        {
            m_Registered = false;
            s_Registry.Unregister(m_RegisteredLightId);
        }
    }
}
