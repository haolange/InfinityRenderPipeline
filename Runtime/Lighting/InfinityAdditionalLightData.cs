using UnityEngine;
using InfinityTech.Core;
using InfinityTech.Rendering;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Component
{
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Light))]
    [AddComponentMenu("InfinityRenderer/Additional Light Data")]
    [HelpURL(InfinityTech.Core.InfinityDocumentation.BaseUrl + "lights.md")]
    public sealed class InfinityAdditionalLightData : EntityComponent
    {
        // The live set of light extensions by light entity id: the authority the scene world's light table derives from.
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
        internal const string IESTooltip = "IES profile from an imported .ies file: the Cube texture applies to every local light by direction, the 2D texture to Cone, Pyramid, and Disk + Cone lights. The cookie is the Light's own Cookie.";

        private Light m_UnityLight;
        private ulong m_RegisteredLightId;

        public Light attachedLight => m_UnityLight ? m_UnityLight : (m_UnityLight = GetComponent<Light>());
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

        // Source shape in Infinity two-dimensional (Emitter x Distribution) form. Authority over the native shape
        // fields (type, shapeRadius, areaSize, shadowAngle) once authored; until then read from the native Light.
        [SerializeField] private bool m_ShapeAuthored;
        [SerializeField] private LightSourceShape m_Shape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional);
        [SerializeField] private ELightIntensityEditMode m_IntensityEditMode = ELightIntensityEditMode.PhysicallyBased;
        [SerializeField] private EShadowFilter m_ShadowFilter = EShadowFilter.PCF;
        [SerializeField] private EShadowUpdateMode m_ShadowUpdateMode = EShadowUpdateMode.EveryFrame;
        // Commit a typed distance once so one Undo restores its previous value.
        [Delayed, Tooltip(ShadowDistanceTooltip)]
        [SerializeField] private float m_ShadowDistance;
        private int m_ShadowRequestCount;
        private int m_EnableGeneration;

        public bool shapeAuthored => m_ShapeAuthored;

        // The shape the renderer uses: the authored shape, or the shape derived from the native Light.
        public LightSourceShape shape => m_ShapeAuthored ? m_Shape : LightShapeUtility.FromUnityLight(attachedLight);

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
                s_LongestShadowDistanceDirty = true;
            }
        }

        // A stored value is a distance of the light's own only when positive and finite; anything else (0, or a negative
        // or NaN written past the setter by serialization) follows the asset.
        private static bool IsOwnShadowDistance(float value) => value > 0.0f && !float.IsInfinity(value);

        // The shadow distance a local light uses: its own when set, otherwise the asset's.
        internal static float ResolveShadowDistance(InfinityAdditionalLightData data, float assetShadowDistance)
            => data != null && IsOwnShadowDistance(data.m_ShadowDistance) ? data.m_ShadowDistance : assetShadowDistance;

        private static float s_LongestShadowDistance;
        private static bool s_LongestShadowDistanceDirty = true;

        // The longest shadow distance an enabled local light sets, 0 when none sets one. Culling reaches it so a light that
        // outranges the asset's Shadow Distance keeps its casters. Rebuilt only after an enable, disable or edit (a light's
        // kind changes through a shape edit, which marks it too).
        internal static float ResolveLongestShadowDistance()
        {
            if (s_LongestShadowDistanceDirty)
            {
                float longest = 0.0f;
                foreach (InfinityAdditionalLightData data in s_Registry.components)
                {
                    if (IsOwnShadowDistance(data.m_ShadowDistance) && data.shape.kind == ELightKind.Local)
                    {
                        longest = Mathf.Max(longest, data.m_ShadowDistance);
                    }
                }
                s_LongestShadowDistance = longest;
                s_LongestShadowDistanceDirty = false;
            }
            return s_LongestShadowDistance;
        }

#if UNITY_EDITOR
        // Inspector and Undo edits write the serialized field directly.
        private void OnValidate()
        {
            s_LongestShadowDistanceDirty = true;
        }
#endif

        // OnDemand lights re-render their cached shadow tiles on the next frame that draws them.
        public void RequestShadowMapRendering()
        {
            m_ShadowRequestCount++;
        }

        // Version the shadow cache compares against: requests for OnDemand, enables for OnEnable.
        internal int shadowCacheVersion => m_ShadowUpdateMode == EShadowUpdateMode.OnDemand ? m_ShadowRequestCount : m_EnableGeneration;

        // Sets the authored shape and writes the derived native Light fields. The Editor records Undo on both
        // objects before calling this.
        public void SetShape(in LightSourceShape value)
        {
            m_Shape = value;
            m_ShapeAuthored = true;
            s_LongestShadowDistanceDirty = true;
            LightShapeUtility.ApplyToUnityLight(attachedLight, m_Shape);
        }

        // Makes the native shape the authored shape. Rendering does not change; afterwards this component is the
        // shape authority.
        public void AdoptNativeShape()
        {
            Light light = attachedLight;
            if (light == null)
            {
                return;
            }
            FreezeNativeShape();
#if UNITY_EDITOR
            UnityEditor.EditorUtility.SetDirty(this);
#endif
        }

        // Makes the shape derived from the native Light the authored shape without writing anything else, so the
        // light renders the same where the native extent fields do not exist (a player).
        internal void FreezeNativeShape()
        {
            m_Shape = LightShapeUtility.FromUnityLight(attachedLight);
            m_ShapeAuthored = true;
            s_LongestShadowDistanceDirty = true;
        }

        // Adopts the native shape when the component is added, so adding it never changes how the light renders.
        private void Reset()
        {
            AdoptNativeShape();
        }

        public ERenderingLayer shadowLayer
        {
            get => (ERenderingLayer)RenderingLayerUtility.Validate(unchecked((uint)attachedLight.renderingLayerMask));
            set => attachedLight.renderingLayerMask = checked((int)RenderingLayerUtility.Validate((uint)value));
        }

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
            s_Registry.Register(m_RegisteredLightId, this);
            s_LongestShadowDistanceDirty = true;
        }

        protected override void UnRegister()
        {
            s_Registry.Unregister(m_RegisteredLightId);
            s_LongestShadowDistanceDirty = true;
        }
    }
}
