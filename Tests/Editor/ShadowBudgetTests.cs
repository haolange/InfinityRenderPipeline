using NUnit.Framework;
using UnityEngine;
using Unity.Collections;
using InfinityTech.Component;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.LightPipeline;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class ShadowBudgetTests
    {
        [TestCase(8192, 4096, 224.0)]
        [TestCase(4096, 8192, 256.0)]
        [TestCase(4096, 0, 160.0)]
        public void InspectorMemory_UsesTheEntireCascadeAndRectangularAtlases(int width, int height, double expectedMiB)
        {
            Assert.AreEqual(expectedMiB, Editor.InfinityRenderPipelineAssetEditor.EstimateShadowAtlasMiB(2048, width, height, 2048));
        }

        static int Select(float[] scores, int[] records, int[] faces, int maxLights, int tileBudget, out int[] accepted, out int tiles, out int dropped)
        {
            using var scoreArray = new NativeArray<float>(scores, Allocator.Temp);
            using var recordArray = new NativeArray<int>(records, Allocator.Temp);
            using var faceArray = new NativeArray<int>(faces, Allocator.Temp);
            using var buffer = new NativeArray<int>(System.Math.Max(1, System.Math.Min(maxLights, scores.Length)), Allocator.Temp);
            int count = ShadowAllocator.SelectWithinBudget(scoreArray, recordArray, faceArray, maxLights, tileBudget, buffer, scores.Length, out tiles, out dropped);
            accepted = new int[count];
            NativeArray<int>.Copy(buffer, accepted, count);
            return count;
        }

        [Test]
        public void HighestScoresWin_WithinTheLightCount()
        {
            Select(new[] { 0.5f, 2.0f, 1.0f }, new[] { 10, 11, 12 }, new[] { 1, 1, 1 }, 2, 16, out int[] accepted, out int tiles, out int dropped);
            CollectionAssert.AreEqual(new[] { 11, 12 }, accepted);
            Assert.AreEqual(2, tiles);
            Assert.AreEqual(1, dropped);
        }

        [Test]
        public void SixFaceLightThatDoesNotFit_IsSkipped_SmallerOnesStillFit()
        {
            // Budget 16 tiles: two point lights (6 faces each) fit, the third does not, the spot (1 tile) still does.
            Select(new[] { 3.0f, 2.0f, 1.0f, 0.5f }, new[] { 0, 1, 2, 3 }, new[] { 6, 6, 6, 1 }, 8, 16, out int[] accepted, out int tiles, out int dropped);
            CollectionAssert.AreEqual(new[] { 0, 1, 3 }, accepted);
            Assert.AreEqual(13, tiles);
            Assert.AreEqual(1, dropped);
        }

        [Test]
        public void EqualScores_KeepRecordOrder()
        {
            Select(new[] { 1.0f, 1.0f, 1.0f }, new[] { 7, 3, 5 }, new[] { 1, 1, 1 }, 2, 16, out int[] accepted, out _, out int dropped);
            CollectionAssert.AreEqual(new[] { 3, 5 }, accepted);
            Assert.AreEqual(1, dropped);
        }

        static int SelectVariable(float[] scores, int[] faces, int[] desired, int maxLights, long totalTexels, int minTile,
            out int[] records, out int[] resolutions, out long texelsUsed, out int downgraded, out int dropped)
        {
            var recordValues = new int[scores.Length];
            for (int i = 0; i < recordValues.Length; ++i)
                recordValues[i] = i;
            using var scoreArray = new NativeArray<float>(scores, Allocator.Temp);
            using var recordArray = new NativeArray<int>(recordValues, Allocator.Temp);
            using var faceArray = new NativeArray<int>(faces, Allocator.Temp);
            using var desiredArray = new NativeArray<int>(desired, Allocator.Temp);
            using var acceptedRecords = new NativeArray<int>(16, Allocator.Temp);
            using var acceptedResolutions = new NativeArray<int>(16, Allocator.Temp);
            int count = ShadowAllocator.SelectWithinVariableBudget(scoreArray, recordArray, faceArray, desiredArray, maxLights, totalTexels, minTile,
                acceptedRecords, acceptedResolutions, scores.Length, out texelsUsed, out downgraded, out dropped);
            records = new int[count];
            resolutions = new int[count];
            NativeArray<int>.Copy(acceptedRecords, records, count);
            NativeArray<int>.Copy(acceptedResolutions, resolutions, count);
            return count;
        }

        [Test]
        public void VariableBudget_AdmitsEveryLightAtTheMinimumTileBeforeAnyUpgrade()
        {
            // 1024x1024 atlas, min tile 128 (16,384 texels). Admission: 1+1+1+6+1+6+1 = 17 minimum tiles = 278,528 texels,
            // so all seven lights are admitted and 770,048 texels remain for upgrades, in score order:
            //   0, 1, 2 (1 face, 512): +245,760 each -> remaining 32,768
            //   3 (6 faces, 512): 256 needs +294,912 -> stays 128, downgraded
            //   4 (1 face, 512): 256 needs +49,152 -> stays 128, downgraded
            //   5 (6 faces, 256): stays 128, downgraded
            //   6 (1 face, 128): already at its tier
            int count = SelectVariable(new[] { 10f, 9f, 8f, 7f, 6f, 5f, 4f }, new[] { 1, 1, 1, 6, 1, 6, 1 }, new[] { 512, 512, 512, 512, 512, 256, 128 },
                16, 1024L * 1024L, 128, out int[] records, out int[] resolutions, out long texelsUsed, out int downgraded, out int dropped);

            Assert.AreEqual(7, count);
            Assert.AreEqual(0, dropped, "The lowest-priority light keeps a minimum tile instead of being dropped by greedy upgrades.");
            Assert.AreEqual(3, downgraded);
            Assert.AreEqual(1015808L, texelsUsed);
            CollectionAssert.AreEqual(new[] { 512, 512, 512, 128, 128, 128, 128 }, resolutions);
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 5, 6 }, records);
        }

        [Test]
        public void VariableBudget_AnUpgradeThatDoesNotFitDoesNotBlockLaterOnes()
        {
            // 512x512 atlas, min tile 64 (4,096 texels). Admission: 6+1+1 minimum tiles = 32,768 -> 229,376 remain.
            //   0 (6 faces, 512): 256 needs +368,640, 128 needs +73,728 -> 128, downgraded, remaining 155,648
            //   1 (1 face, 512): 512 needs +258,048, 256 needs +61,440 -> 256, downgraded, remaining 94,208
            //   2 (1 face, 256): +61,440 -> 256, remaining 32,768
            int count = SelectVariable(new[] { 3f, 2f, 1f }, new[] { 6, 1, 1 }, new[] { 512, 512, 256 },
                8, 512L * 512L, 64, out int[] records, out int[] resolutions, out long texelsUsed, out int downgraded, out int dropped);

            Assert.AreEqual(3, count);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, records);
            CollectionAssert.AreEqual(new[] { 128, 256, 256 }, resolutions);
            Assert.AreEqual(2, downgraded);
            Assert.AreEqual(0, dropped);
            Assert.AreEqual(229376L, texelsUsed);
        }

        [Test]
        public void VariableBudget_DropsOnlyWhenTheMinimumTileDoesNotFit()
        {
            // 256x256 atlas, min tile 64: room for 16 minimum tiles. Two point lights take 12, the third (6 faces) does not
            // fit, the spot still does and then upgrades into the space left.
            int count = SelectVariable(new[] { 4f, 3f, 2f, 1f }, new[] { 6, 6, 6, 1 }, new[] { 64, 64, 64, 128 },
                8, 256L * 256L, 64, out int[] records, out int[] resolutions, out long texelsUsed, out int downgraded, out int dropped);

            Assert.AreEqual(3, count);
            CollectionAssert.AreEqual(new[] { 0, 1, 3 }, records);
            CollectionAssert.AreEqual(new[] { 64, 64, 128 }, resolutions);
            Assert.AreEqual(1, dropped);
            Assert.AreEqual(0, downgraded);
            Assert.AreEqual(12L * 4096L + 16384L, texelsUsed);
        }

        [Test]
        public void Downgraded_UsesDesiredTierBeforeTheUpgradeCooldownCap()
        {
            const ulong camera = 1;
            const ulong light = 7;
            var history = new ShadowResolutionHistory();
            ShadowResolutionHistory.Allocation allocation = history.BeginAllocation(camera, 1);
            int desired = history.Resolve(light, camera, 2000f, 1, 128, 1024, 2048, 0.0, 1);
            Assert.AreEqual(1024, desired);
            history.CommitAssigned(light, camera, allocation, 256, 0.0, 1);

            allocation = history.BeginAllocation(camera, 2);
            desired = history.Resolve(light, camera, 2000f, 1, 128, 1024, 2048, 0.1, 2);
            int allowed = history.CapUpgrade(light, camera, allocation, desired, 0.1, out bool incumbent);
            Assert.IsTrue(incumbent);
            Assert.AreEqual(256, allowed);
            int count = SelectVariable(new[] { 1f }, new[] { 1 }, new[] { allowed }, 1, 1024L * 1024L, 128,
                out _, out int[] packed, out _, out _, out int dropped);

            Assert.AreEqual(1, count);
            Assert.AreEqual(0, dropped);
            Assert.IsTrue(ShadowAllocator.IsPackedBelowDesiredTier(packed[0], desired), "The held tile is below the light's wanted tier.");
            Assert.IsFalse(ShadowAllocator.IsPackedBelowDesiredTier(0, desired), "An unpacked light belongs only in dropped.");
        }

        [TestCase(2048, 0, 2048, 2048)]
        [TestCase(8192, 4096, 8192, 4096)]
        [TestCase(4096, 8192, 4096, 8192)]
        [TestCase(3000, 1500, 2048, 1024)]
        [TestCase(16, 0, 64, 64)]
        public void LocalAtlasSize_SnapsEachDimensionAndAZeroHeightIsSquare(int width, int height, int expectedWidth, int expectedHeight)
        {
            ShadowAllocator.ResolveLocalAtlasSize(width, height, out int resolvedWidth, out int resolvedHeight);
            Assert.AreEqual(expectedWidth, resolvedWidth);
            Assert.AreEqual(expectedHeight, resolvedHeight);
        }

        [Test]
        public void RectangularAtlas_KeepsTheTiersOfItsShorterSideAndDoublesItsCapacity()
        {
            ShadowAllocator.ResolveLocalTileBounds(4096, 4096, out int squareMin, out int squareMax);
            ShadowAllocator.ResolveLocalTileBounds(8192, 4096, out int wideMin, out int wideMax);
            ShadowAllocator.ResolveLocalTileBounds(4096, 8192, out int tallMin, out int tallMax);
            Assert.AreEqual(squareMin, wideMin);
            Assert.AreEqual(squareMax, wideMax);
            Assert.AreEqual(squareMin, tallMin);
            Assert.AreEqual(squareMax, tallMax);

            var square = new ShadowAtlasLayout();
            var wide = new ShadowAtlasLayout();
            square.Configure(4096, 4096, squareMin, squareMax);
            wide.Configure(8192, 4096, wideMin, wideMax);
            Assert.AreEqual(2 * square.TotalTexels, wide.TotalTexels);
            Assert.AreEqual(2 * square.MaxMinTileCapacity, wide.MaxMinTileCapacity);

            int squareTiles = 0;
            while (square.TryAllocate(squareMax, out _, out _)) squareTiles++;
            int wideTiles = 0;
            while (wide.TryAllocate(wideMax, out _, out Vector4 rect))
            {
                Assert.LessOrEqual(rect.x + rect.z, 8192);
                Assert.LessOrEqual(rect.y + rect.w, 4096);
                wideTiles++;
            }
            Assert.AreEqual(2 * squareTiles, wideTiles);
        }

        [Test]
        public void ShadowDistanceFade_FallsOverTheLastTenthOfTheDistance()
        {
            // Light 5 m in range; the camera is at the origin and the shadow distance is 100 m.
            static float Fade(float lightDistance) => ShadowAllocator.ShadowDistanceFade(
                new LightRecord { positionRange = new UnityEngine.Vector4(0, 0, lightDistance, 5) }, UnityEngine.Vector3.zero, 100);

            Assert.AreEqual(1.0f, Fade(2.0f), 1e-5f, "A camera inside the light's range sees its full shadow.");
            Assert.AreEqual(1.0f, Fade(95.0f), 1e-5f, "Nearest point at 90 m.");
            Assert.AreEqual(0.5f, Fade(100.0f), 1e-5f, "Nearest point at 95 m.");
            Assert.AreEqual(0.0f, Fade(105.0f), 1e-5f, "Nearest point at the shadow distance.");
            Assert.AreEqual(0.0f, Fade(150.0f), 1e-5f);
            Assert.AreEqual(1.0f, ShadowAllocator.ShadowDistanceFade(
                new LightRecord { positionRange = new UnityEngine.Vector4(0, 0, 150, 5) }, UnityEngine.Vector3.zero, 0), "No shadow distance, no distance fade.");
        }

        static LightRecord ConeSpot(float range, float halfAngleDegrees) => new LightRecord
        {
            flags = LightRecordFlags.SpotCone,
            positionRange = new UnityEngine.Vector4(0, 0, 0, range),
            forward = new UnityEngine.Vector4(0, 0, 1, UnityEngine.Mathf.Cos(halfAngleDegrees * UnityEngine.Mathf.Deg2Rad)),
        };

        [Test]
        public void ProjectedExtent_SpotUpToNinetyDegreesIsTheConeEndCapRadius()
        {
            foreach (float halfAngle in new[] { 15f, 30f, 45f })
            {
                float expected = 10f * UnityEngine.Mathf.Sin(halfAngle * UnityEngine.Mathf.Deg2Rad);
                Assert.AreEqual(expected, ShadowAllocator.ProjectedExtent(ConeSpot(10f, halfAngle)), 1e-3f, $"half angle {halfAngle}");
            }
        }

        [Test]
        public void ProjectedExtent_WiderSpotsGrowWithTheProjectionTangent()
        {
            float ninety = ShadowAllocator.ProjectedExtent(ConeSpot(10f, 45f));
            float hundredTwenty = ShadowAllocator.ProjectedExtent(ConeSpot(10f, 60f));
            Assert.AreEqual(UnityEngine.Mathf.Tan(60f * UnityEngine.Mathf.Deg2Rad), hundredTwenty / ninety, 1e-3f,
                "Over a receiver at a fixed distance a 120° tile spans tan(60°)/tan(45°) the width of a 90° tile.");
            Assert.AreEqual(ShadowAllocator.ProjectedExtent(ConeSpot(10f, 44.9f)), ShadowAllocator.ProjectedExtent(ConeSpot(10f, 45.1f)), 0.05f,
                "The extent is continuous where the reference plane stops moving.");
            Assert.IsFalse(float.IsInfinity(ShadowAllocator.ProjectedExtent(ConeSpot(10f, 90f))), "A hemispherical cone stays finite.");
        }

        [Test]
        public void ProjectedExtent_PyramidMatchesTheConeOfTheSameHalfAngle()
        {
            foreach (float halfAngle in new[] { 30f, 60f })
            {
                var pyramid = new LightRecord
                {
                    flags = LightRecordFlags.SpotPyramid,
                    positionRange = new UnityEngine.Vector4(0, 0, 0, 10f),
                    area = new UnityEngine.Vector4(UnityEngine.Mathf.Tan(halfAngle * UnityEngine.Mathf.Deg2Rad), 0.1f, 0, 0),
                };
                Assert.AreEqual(ShadowAllocator.ProjectedExtent(ConeSpot(10f, halfAngle)), ShadowAllocator.ProjectedExtent(pyramid), 1e-3f, $"half angle {halfAngle}");
            }
        }

        [Test]
        public void LightShadowDistance_OverridesTheAssetOnlyWhenSet()
        {
            var go = new UnityEngine.GameObject("ShadowDistanceLight", typeof(UnityEngine.Light));
            try
            {
                var data = go.AddComponent<InfinityAdditionalLightData>();
                Assert.AreEqual(30f, InfinityAdditionalLightData.ResolveShadowDistance(null, 30f), "A bare light uses the asset's distance.");
                Assert.AreEqual(30f, InfinityAdditionalLightData.ResolveShadowDistance(data, 30f), "0 follows the asset.");
                data.shadowDistance = 50f;
                Assert.AreEqual(50f, InfinityAdditionalLightData.ResolveShadowDistance(data, 30f), "A light may outrange the asset.");
                data.shadowDistance = 10f;
                Assert.AreEqual(10f, InfinityAdditionalLightData.ResolveShadowDistance(data, 30f));
                data.shadowDistance = -5f;
                Assert.AreEqual(0f, data.shadowDistance);
                Assert.AreEqual(30f, InfinityAdditionalLightData.ResolveShadowDistance(data, 30f));
                data.shadowDistance = float.NaN;
                Assert.AreEqual(0f, data.shadowDistance, "NaN is stored as 0.");
                data.shadowDistance = float.PositiveInfinity;
                Assert.AreEqual(0f, data.shadowDistance, "Infinity is stored as 0.");
                using (var serialized = new UnityEditor.SerializedObject(data))
                {
                    serialized.FindProperty("m_ShadowDistance").floatValue = float.NaN;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                Assert.AreEqual(30f, InfinityAdditionalLightData.ResolveShadowDistance(data, 30f), "A NaN written past the setter follows the asset.");
                data.shadowDistance = 0f;

                // The light's own distance moves its fade: nearest point at 45 m is inside 50 m but past 30 m.
                var record = new LightRecord { positionRange = new UnityEngine.Vector4(0, 0, 50, 5) };
                data.shadowDistance = 50f;
                Assert.AreEqual(1f, ShadowAllocator.ShadowDistanceFade(record, UnityEngine.Vector3.zero,
                    InfinityAdditionalLightData.ResolveShadowDistance(data, 30f)), 1e-5f);
                data.shadowDistance = 0f;
                Assert.AreEqual(0f, ShadowAllocator.ShadowDistanceFade(record, UnityEngine.Vector3.zero,
                    InfinityAdditionalLightData.ResolveShadowDistance(data, 30f)), 1e-5f);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        // The scene transaction that publishes the light table, then the value culling reads.
        static float PublishAndResolve(LightModule module)
        {
            module.Prepare();
            module.Commit();
            return module.ResolveLongestShadowDistance();
        }

        [Test]
        public void LongestShadowDistance_FollowsEditsEnablesAndDisables()
        {
            var pool = new ResourcePool();
            var module = new LightModule(pool, default);
            var go = new UnityEngine.GameObject("LongestShadowDistanceLight", typeof(UnityEngine.Light));
            var sun = new UnityEngine.GameObject("LongestShadowDistanceSun", typeof(UnityEngine.Light));
            try
            {
                float before = PublishAndResolve(module);
                float longer = before + 1000f;
                sun.GetComponent<UnityEngine.Light>().type = UnityEngine.LightType.Directional;
                var sunData = sun.AddComponent<InfinityAdditionalLightData>();
                sunData.shadowDistance = longer * 10f;
                Assert.AreEqual(before, PublishAndResolve(module), "A directional light's value is not read.");

                var data = go.AddComponent<InfinityAdditionalLightData>();
                data.shadowDistance = longer;
                Assert.AreEqual(before, module.ResolveLongestShadowDistance(), "An unpublished light is not read.");
                Assert.AreEqual(longer, PublishAndResolve(module), "A published light is read.");
                data.shadowDistance = 0f;
                Assert.AreEqual(before, module.ResolveLongestShadowDistance(), "0 adds no distance.");
                data.shadowDistance = longer;
                Assert.AreEqual(longer, module.ResolveLongestShadowDistance(), "An edit is seen.");
                data.enabled = false;
                Assert.AreEqual(longer, module.ResolveLongestShadowDistance(), "A disable is seen when the table publishes.");
                Assert.AreEqual(before, PublishAndResolve(module), "A disabled light stops counting.");
                data.enabled = true;
                Assert.AreEqual(longer, PublishAndResolve(module), "A re-enabled light counts again.");
                using (var serialized = new UnityEditor.SerializedObject(data))
                {
                    serialized.FindProperty("m_ShadowDistance").floatValue = longer + 1f;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                Assert.AreEqual(longer + 1f, module.ResolveLongestShadowDistance(), "An inspector edit is seen.");

                UnityEngine.Object.DestroyImmediate(go);
                Assert.AreEqual(before, PublishAndResolve(module), "A destroyed light stops counting.");
            }
            finally
            {
                if (go != null)
                {
                    UnityEngine.Object.DestroyImmediate(go);
                }
                UnityEngine.Object.DestroyImmediate(sun);
                module.Dispose();
                pool.Dispose();
            }
        }
    }
}
