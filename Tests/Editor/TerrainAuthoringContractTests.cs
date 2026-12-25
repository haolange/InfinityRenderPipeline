using System;
using NUnit.Framework;
using UnityEngine;
using InfinityTech.Component;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class TerrainAuthoringContractTests
    {
        private static void Lifecycle(TerrainComponent component, string name) => typeof(EntityComponent).GetMethod(name,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(component, null);

        [Test]
        public void ExplicitImportUsesTerrainDataWithoutColliderAndSurvivesReenable()
        {
            var data = new TerrainData { heightmapResolution = 65, size = new Vector3(64, 10, 64) };
            var go = new GameObject("OwnedTerrainAuthoring");
            go.SetActive(false);
            try
            {
                go.AddComponent<Terrain>().terrainData = data;
                var component = go.AddComponent<TerrainComponent>();
                component.Serialize();
                Assert.IsNull(go.GetComponent<TerrainCollider>());
                Assert.AreSame(data, component.terrainData);
                var sector = component.terrainSector;
                Assert.AreEqual(1, sector.sections.Length);
                go.SetActive(true);
                // TerrainComponent runs in Play mode. Exercise its native lifecycle messages in this EditMode fixture.
                Lifecycle(component, "OnEnable");
                Assert.IsTrue(sector.m_Sections.IsCreated);
                Assert.IsTrue(TerrainComponent.s_Registry.Contains(InfinityTech.Core.UnityEntityId.ToUInt64(component)), "An enabled terrain is in the registry the scene world derives its terrain table from.");
                Lifecycle(component, "OnDisable");
                Assert.IsFalse(TerrainComponent.s_Registry.Contains(InfinityTech.Core.UnityEntityId.ToUInt64(component)));
                go.SetActive(false);
                Assert.IsFalse(sector.m_Sections.IsCreated);
                Assert.AreSame(sector, component.terrainSector, "Disabling releases runtime storage, not authored sector data.");
                go.SetActive(true);
                Lifecycle(component, "OnEnable");
                Assert.IsTrue(sector.m_Sections.IsCreated);
                Assert.AreSame(sector, component.terrainSector);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(data);
            }
        }

        [Test]
        public void InvalidImportDoesNotReplaceAuthoredSector()
        {
            var data = new TerrainData { heightmapResolution = 65, size = new Vector3(64, 10, 64) };
            var go = new GameObject("OwnedTerrainInvalidImport");
            go.SetActive(false);
            try
            {
                var native = go.AddComponent<Terrain>(); native.terrainData = data;
                var component = go.AddComponent<TerrainComponent>(); component.Serialize();
                var sector = component.terrainSector;
                native.terrainData = null;
                Assert.Throws<InvalidOperationException>(() => component.Serialize());
                Assert.AreSame(sector, component.terrainSector);
                Assert.AreSame(data, component.terrainData);
                sector.Dispose(); sector.Dispose();
            }
            finally { UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(data); }
        }
    }
}
