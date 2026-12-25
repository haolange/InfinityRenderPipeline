using UnityEngine;
using InfinityTech.Core;

namespace InfinityTech.Component
{
    public enum EReflectionVolumeShape
    {
        Box = 0,
        Sphere = 1,
    }

    /// <summary>
    /// A reflection drawn by its own mesh in <c>RasterReflectionPass</c>, before deferred lighting: its cube is filtered
    /// into the reflection probe atlas like a probe's, and the volume's material (InfinityPipeline/RasterReflection or a
    /// shader built on it) projects and fades it over the surfaces inside the volume. The transform is the volume: the
    /// unit cube mesh scaled by it is the box influence, and a sphere influence is the largest sphere inside that box.
    /// ProbeModule owns the atlas slot and writes the volume's record into the renderer's property block.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MeshFilter))]
    [RequireComponent(typeof(MeshRenderer))]
    [AddComponentMenu("InfinityRenderer/Raster Reflection Volume")]
    [HelpURL(InfinityTech.Core.InfinityDocumentation.BaseUrl + "reflection-probes.md")]
    public sealed class InfinityRasterReflectionVolume : MonoBehaviour
    {
        [Tooltip("Order among raster reflection volumes: a higher order draws over a lower one.")]
        public int drawOrder;

        [Tooltip("The cube this volume reflects: a cubemap asset or a cube render texture (refiltered every frame).")]
        public Texture cubemap;
        [Min(0), Tooltip("Multiplier of the cube's radiance.")]
        public float intensity = 1.0f;

        public EReflectionVolumeShape shape = EReflectionVolumeShape.Box;
        [Min(0), Tooltip("Fade band in meters inside the volume's border (at most half its smallest side).")]
        public float blendDistance = 0.25f;

        public EReflectionProjectionProxy projectionProxy = EReflectionProjectionProxy.Auto;
        [Tooltip("Projection proxy half extents in meters along the volume's axes (Projection Proxy Box).")]
        public Vector3 projectionBoxExtents = Vector3.one;
        [Min(0), Tooltip("Projection proxy sphere radius in meters (Projection Proxy Sphere; 0 uses the influence radius).")]
        public float projectionSphereRadius;
        public bool useCustomCaptureOrigin;
        [Tooltip("Capture origin relative to the volume center, in meters along the volume's axes.")]
        public Vector3 captureOriginOffset;

        internal static readonly ComponentRegistry<InfinityRasterReflectionVolume> s_Registry = new ComponentRegistry<InfinityRasterReflectionVolume>();

        private ulong m_RegistryId;
        private bool m_Registered;

        private void OnEnable()
        {
            EnsureUnitCube();
            ApplyDrawOrder();
            if (!m_Registered)
            {
                m_Registered = true;
                m_RegistryId = UnityEntityId.ToUInt64(this);
                s_Registry.Register(m_RegistryId, this);
            }
        }

        private void OnDisable()
        {
            if (m_Registered)
            {
                m_Registered = false;
                s_Registry.Unregister(m_RegistryId);
            }
        }

        private void OnValidate()
        {
            EnsureUnitCube();
            ApplyDrawOrder();
        }

        // The volume's half extents in meters: the unit cube scaled by the transform.
        internal Vector3 HalfExtents()
        {
            Vector3 scale = transform.lossyScale;
            return new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)) * 0.5f;
        }

        private void ApplyDrawOrder()
        {
            MeshRenderer meshRenderer = GetComponent<MeshRenderer>();
            if (meshRenderer != null && meshRenderer.rendererPriority != drawOrder)
            {
                meshRenderer.rendererPriority = drawOrder;
            }
        }

        private void EnsureUnitCube()
        {
            MeshFilter meshFilter = GetComponent<MeshFilter>();
            if (meshFilter == null || meshFilter.sharedMesh != null)
            {
                return;
            }
            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            meshFilter.sharedMesh = cube != null ? cube : Resources.GetBuiltinResource<Mesh>("Cube");
        }
    }
}
