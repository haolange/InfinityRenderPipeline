#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine;
using Unity.Mathematics;
using InfinityTech.Core;
using InfinityTech.Rendering.TerrainPipeline;

namespace InfinityTech.Component
{
#if UNITY_EDITOR
    [CanEditMultipleObjects]
#endif
    [AddComponentMenu("InfinityRenderer/Terrain Component")]
    public class TerrainComponent : EntityComponent
    {
        public float lod0ScreenSize = 0.5f;
        public float lod0Distribution = 1.25f;
        public float lodXDistribution = 2.8f;

        public int numSection
        {
            get
            {
                return sectorSize / 64;
            }
        }
        public int sectorSize
        {
            get
            {
                return terrainData.heightmapResolution - 1;
            }
        }
        public int sectionSize
        {
            get
            {
                return (sectorSize) / numSection;
            }
        }
        public float terrainScaleY
        {
            get
            {
                return terrainData.size.y;
            }
        }

        [HideInInspector]
        public Terrain terrain;
        [HideInInspector]
        public TerrainData terrainData;
        [HideInInspector]
        public TerrainSector terrainSector;

        // The live set of terrains by entity id: the authority the scene world's terrain table derives from.
        internal static readonly ComponentRegistry<TerrainComponent> s_Registry = new ComponentRegistry<TerrainComponent>();
        private ulong m_RegistryId;

        protected override void OnRegister()
        {
            terrainSector?.Initialize();
            terrainSector?.BuildLODData(lod0ScreenSize, lod0Distribution, lodXDistribution);
            m_RegistryId = UnityEntityId.ToUInt64(this);
            s_Registry.Register(m_RegistryId, this);
        }

        protected override void UnRegister()
        {
            terrainSector?.Dispose();
            s_Registry.Unregister(m_RegistryId);
        }

        public void ProcessLOD(in float3 viewOrigin, in float4x4 projectionMatrix)
        {
            terrainSector.ProcessLOD(sectionSize, viewOrigin, projectionMatrix);
        }

#if UNITY_EDITOR
        public void Serialize()
        {
            Terrain source = GetComponent<Terrain>();
            TerrainData data = source != null ? source.terrainData : null;
            if (data == null)
            {
                throw new System.InvalidOperationException("Sector authoring requires a Unity Terrain with TerrainData.");
            }
            int quads = data.heightmapResolution - 1;
            if (quads < 64)
            {
                throw new System.InvalidOperationException("Infinity terrain sectors require a heightmap resolution of at least 65.");
            }
            var height = new TerrainTexture(quads);
            try
            {
                height.TerrainDataToHeightmap(data);
                int count = quads / 64;
                var replacement = new TerrainSector(quads, count, quads / count, transform.position, data.bounds);
                replacement.BuildBounds(quads, quads / count, data.size.y, transform.position, height.heightMap);
                terrainSector?.Dispose();
                terrain = source;
                terrainData = data;
                terrainSector = replacement;
            }
            finally
            {
                height.Release();
            }
        }

        public void DrawBounds(in bool useLODColor = false)
        {
            terrainSector.DrawBound(useLODColor);
        }

        private void OnDrawGizmosSelected()
        {

        }
#endif
    }
}
