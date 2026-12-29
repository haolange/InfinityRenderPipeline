using System;
using NUnit.Framework;
using UnityEngine;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class GlobalIlluminationModuleTests
    {
        [Test]
        public void Uniform_PageRecordCapacityFollowsTheResidentAllocation()
        {
            GlobalIlluminationProfile profile = GlobalIlluminationProfile.Create(EGlobalIlluminationProfile.High);
            GlobalIlluminationCapacity capacity = GlobalIlluminationCapacity.Of(profile, Array.Empty<ResidencyPage>());
            GlobalIlluminationUniform uniform = GlobalIlluminationUniform.Create(profile, capacity, true, 17);

            Assert.AreEqual(1, capacity.transportPages);
            Assert.AreEqual((uint)capacity.transportPages, uniform.frameParams.y);
            Assert.AreEqual(17u, uniform.frameParams.x);
        }

        [Test]
        public void VisibilityBackend_AutomaticFollowsTheEnvironment_ExplicitRayWithoutItIsAnError()
        {
            Assert.AreEqual(EVisibilityBackend.Ray, GlobalIlluminationModule.ResolveVisibilityBackend(EVisibilityBackend.Automatic, true));
            Assert.AreEqual(EVisibilityBackend.ShadowMap, GlobalIlluminationModule.ResolveVisibilityBackend(EVisibilityBackend.Automatic, false));
            Assert.AreEqual(EVisibilityBackend.ShadowMap, GlobalIlluminationModule.ResolveVisibilityBackend(EVisibilityBackend.ShadowMap, true));
            Assert.Throws<InvalidOperationException>(() => GlobalIlluminationModule.ResolveVisibilityBackend(EVisibilityBackend.Ray, false));
        }

        [Test]
        public void Refreshing_FollowsTheRayBudget_ZeroIsPureCook()
        {
            GlobalIlluminationSettings settings = GlobalIlluminationSettings.Defaults(EGlobalIlluminationProfile.High).Normalize();
            Assert.IsTrue(GlobalIlluminationModule.ResolveRefreshing(EVisibilityBackend.Ray, settings));
            Assert.IsTrue(GlobalIlluminationModule.ResolveRefreshing(EVisibilityBackend.ShadowMap, settings), "Both producers refresh within the budget.");
            settings.visibilitySurfelsPerFrame = 0;
            Assert.IsFalse(GlobalIlluminationModule.ResolveRefreshing(EVisibilityBackend.Ray, settings));
        }

        [Test]
        public void Settings_NormalizeClampsBudgetsAndTheMapResolution()
        {
            var settings = new GlobalIlluminationSettings { visibilitySurfelsPerFrame = -3, relightSurfelsPerFrame = -1, visibilityMapResolution = 700 };
            GlobalIlluminationSettings normalized = settings.Normalize();
            Assert.AreEqual(0, normalized.visibilitySurfelsPerFrame);
            Assert.AreEqual(64, normalized.relightSurfelsPerFrame, "The solver always relights at least one chunk.");
            Assert.AreEqual(512, normalized.visibilityMapResolution);
        }

        [Test]
        public void VolumeTable_FollowsTheRegistry_AndAVolumeWithoutAssetIsCounted()
        {
            var module = new GlobalIlluminationModule(GlobalIlluminationSettings.Defaults(EGlobalIlluminationProfile.Mobile), true, null);
            var go = new GameObject("GlobalIlluminationVolume");
            try
            {
                // The registry is the process's: an open scene may hold volumes too.
                int before = GlobalIlluminationComponent.s_Registry.count;
                var volume = go.AddComponent<GlobalIlluminationComponent>();
                module.Prepare();
                module.Commit();
                Assert.AreEqual(before + 1, module.table.count);
                GlobalIlluminationDirectory directory = GlobalIlluminationDirectory.Create(new[] { volume }, module.profile, 0);
                Assert.AreEqual(0, directory.pageCount);
                Assert.AreEqual(1, directory.componentsWithoutAsset);
                Assert.AreEqual(0, volume.ResolveCookedLights(EGlobalIlluminationProfile.Mobile).Length);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                module.Dispose();
            }
        }

        // Two volumes number the same renderer differently; resident, its surfels carry one owner, which is its instances' too.
        [Test]
        public void SurfelOwners_OfOneRendererAgreeAcrossVolumes()
        {
            var left = new GameObject("Owner test left");
            var right = new GameObject("Owner test right");
            try
            {
                MeshRenderer leftRenderer = left.AddComponent<MeshRenderer>(), rightRenderer = right.AddComponent<MeshRenderer>();
                uint[] first = GlobalIlluminationDirectory.CreateSurfelOwners(new[]
                {
                    new GlobalIlluminationComponent.CookedOwner { renderer = leftRenderer },
                    new GlobalIlluminationComponent.CookedOwner { renderer = rightRenderer, submesh = 1 },
                });
                uint[] second = GlobalIlluminationDirectory.CreateSurfelOwners(new[]
                {
                    new GlobalIlluminationComponent.CookedOwner { renderer = rightRenderer, submesh = 1 },
                    new GlobalIlluminationComponent.CookedOwner(),
                });
                Assert.AreEqual(first[1], second[0]);
                Assert.AreNotEqual(first[0], first[1]);
                Assert.AreEqual(SurfelOwner.Of(UnityEntityId.ToUInt64(rightRenderer), 1), second[0]);
                Assert.AreEqual(SurfelOwner.None, second[1], "A missing renderer has no instance.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(left);
                UnityEngine.Object.DestroyImmediate(right);
            }
        }
    }
}
