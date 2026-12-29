using NUnit.Framework;
using UnityEngine;
using InfinityTech.Component;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // The world light set: one record per committed light with a valid shape, packed again on an edit, posed every frame,
    // and the world sun.
    public class WorldLightSetTests
    {
        private static void Publish(LightModule module)
        {
            module.Prepare();
            module.Commit();
            module.UpdateWorld();
        }

        [Test]
        public void CommittedLights_FormTheSet_EditsRepack_MovesRepose()
        {
            var pool = new ResourcePool();
            var module = new LightModule(pool, default);
            var bare = new GameObject("BareLight");
            var point = new GameObject("WorldPoint");
            var rect = new GameObject("InvalidRect");
            try
            {
                bare.AddComponent<Light>();
                InfinityAdditionalLightData pointData = InfinityAdditionalLightData.GetOrCreate(point.AddComponent<Light>(), false);
                pointData.SetShape(LightSourceShape.DefaultLocal());
                pointData.intensity = 3.0f;
                InfinityAdditionalLightData rectData = InfinityAdditionalLightData.GetOrCreate(rect.AddComponent<Light>(), false);
                LightSourceShape zeroArea = LightSourceShape.DefaultLocal(ELocalLightEmitter.Rectangle, ELocalLightDistribution.Hemisphere);
                zeroArea.sourceWidth = 0.0f;
                rectData.SetShape(zeroArea);
                Publish(module);

                int pointIndex = module.ResolveWorldIndex(pointData.lightId);
                Assert.GreaterOrEqual(pointIndex, 0);
                Assert.AreEqual(-1, module.ResolveWorldIndex(rectData.lightId), "An invalid shape is not in the set.");
                Assert.AreSame(pointData, module.worldLights[pointIndex]);
                Assert.AreEqual(pointData.ResolveRadiance().r, module.worldRecords[pointIndex].radiance.x, 1e-5f);

                pointData.intensity = 6.0f;
                module.UpdateWorld();
                Assert.AreEqual(pointData.ResolveRadiance().r, module.worldRecords[pointIndex].radiance.x, 1e-5f, "An edit repacks the record.");

                point.transform.position = new Vector3(4, 5, 6);
                module.UpdateWorld();
                Vector4 position = module.worldRecords[pointIndex].positionRange;
                Assert.AreEqual(new Vector3(4, 5, 6), new Vector3(position.x, position.y, position.z), "The pose follows the transform every frame.");
                Assert.AreEqual(pointData.range, position.w);
            }
            finally
            {
                Object.DestroyImmediate(bare);
                Object.DestroyImmediate(point);
                Object.DestroyImmediate(rect);
                module.Prepare();
                module.Commit();
                module.Dispose();
                pool.Dispose();
            }
        }

        [Test]
        public void WorldSun_IsRenderSettingsSunWhenInTheSet_ElseTheFirstDirectional()
        {
            var pool = new ResourcePool();
            var module = new LightModule(pool, default);
            Light previousSun = RenderSettings.sun;
            var first = new GameObject("FirstSun");
            var second = new GameObject("SecondSun");
            try
            {
                InfinityAdditionalLightData firstData = InfinityAdditionalLightData.GetOrCreate(first.AddComponent<Light>(), false);
                firstData.SetShape(LightSourceShape.DefaultDirectional());
                Light secondLight = second.AddComponent<Light>();
                InfinityAdditionalLightData secondData = InfinityAdditionalLightData.GetOrCreate(secondLight, false);
                secondData.SetShape(LightSourceShape.DefaultDirectional());
                RenderSettings.sun = secondLight;
                Publish(module);
                Assert.AreEqual(module.ResolveWorldIndex(secondData.lightId), module.worldSunIndex);

                RenderSettings.sun = null;
                second.SetActive(false);
                Publish(module);
                Assert.AreEqual(module.ResolveWorldIndex(firstData.lightId), module.worldSunIndex);
            }
            finally
            {
                RenderSettings.sun = previousSun;
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
                module.Prepare();
                module.Commit();
                module.Dispose();
                pool.Dispose();
            }
        }
    }
}
