using UnityEditor;

namespace InfinityTech.Component.Editor
{
    // The light is edited in the Light inspector (InfinityLightEditor); this component draws nothing of its own.
    [CanEditMultipleObjects]
    [CustomEditor(typeof(InfinityAdditionalLightData))]
    internal sealed class InfinityAdditionalLightDataEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI() { }

        // The component's serialized properties the Light inspector edits, found once per SerializedObject. Every name is
        // a serialized field of InfinityAdditionalLightData (checked by Tools/StaticCheck findproperty).
        internal sealed class Properties
        {
            public readonly SerializedProperty shape;
            public readonly SerializedProperty intensityEditMode;
            public readonly SerializedProperty shadowFilter;
            public readonly SerializedProperty shadowUpdateMode;
            public readonly SerializedProperty shadowDistance;
            public readonly SerializedProperty color;
            public readonly SerializedProperty colorTemperature;
            public readonly SerializedProperty useColorTemperature;
            public readonly SerializedProperty luxAtDistance;
            public readonly SerializedProperty range;
            public readonly SerializedProperty spotAngle;
            public readonly SerializedProperty innerSpotAngle;
            public readonly SerializedProperty castShadows;
            public readonly SerializedProperty shadowStrength;
            public readonly SerializedProperty shadowBias;
            public readonly SerializedProperty shadowNormalBias;
            public readonly SerializedProperty shadowNearPlane;
            public readonly SerializedProperty cookie;
            public readonly SerializedProperty cookieSize;
            public readonly SerializedProperty shadowLayer;
            public readonly SerializedProperty lightLayer;
            public readonly SerializedProperty diffuse;
            public readonly SerializedProperty specular;
            public readonly SerializedProperty enableContactShadow;
            public readonly SerializedProperty enableVolumetric;
            public readonly SerializedProperty volumetricIntensity;
            public readonly SerializedProperty volumetricOcclusion;
            public readonly SerializedProperty maxDrawDistance;
            public readonly SerializedProperty maxDrawDistanceFade;
            public readonly SerializedProperty iesProfile;

            public Properties(SerializedObject serializedObject)
            {
                shape = serializedObject.FindProperty("m_Shape");
                intensityEditMode = serializedObject.FindProperty("m_IntensityEditMode");
                shadowFilter = serializedObject.FindProperty("m_ShadowFilter");
                shadowUpdateMode = serializedObject.FindProperty("m_ShadowUpdateMode");
                shadowDistance = serializedObject.FindProperty("m_ShadowDistance");
                color = serializedObject.FindProperty("m_Color");
                colorTemperature = serializedObject.FindProperty("m_ColorTemperature");
                useColorTemperature = serializedObject.FindProperty("m_UseColorTemperature");
                luxAtDistance = serializedObject.FindProperty("m_LuxAtDistance");
                range = serializedObject.FindProperty("m_Range");
                spotAngle = serializedObject.FindProperty("m_SpotAngle");
                innerSpotAngle = serializedObject.FindProperty("m_InnerSpotAngle");
                castShadows = serializedObject.FindProperty("m_CastShadows");
                shadowStrength = serializedObject.FindProperty("m_ShadowStrength");
                shadowBias = serializedObject.FindProperty("m_ShadowBias");
                shadowNormalBias = serializedObject.FindProperty("m_ShadowNormalBias");
                shadowNearPlane = serializedObject.FindProperty("m_ShadowNearPlane");
                cookie = serializedObject.FindProperty("m_Cookie");
                cookieSize = serializedObject.FindProperty("m_CookieSize");
                shadowLayer = serializedObject.FindProperty("m_ShadowLayer");
                lightLayer = serializedObject.FindProperty("lightLayer");
                diffuse = serializedObject.FindProperty("diffuse");
                specular = serializedObject.FindProperty("specular");
                enableContactShadow = serializedObject.FindProperty("enableContactShadow");
                enableVolumetric = serializedObject.FindProperty("enableVolumetric");
                volumetricIntensity = serializedObject.FindProperty("volumetricIntensity");
                volumetricOcclusion = serializedObject.FindProperty("volumetricOcclusion");
                maxDrawDistance = serializedObject.FindProperty("maxDrawDistance");
                maxDrawDistanceFade = serializedObject.FindProperty("maxDrawDistanceFade");
                iesProfile = serializedObject.FindProperty("iesProfile");
            }
        }
    }
}
