using System;
using NUnit.Framework;
using UnityEngine;
using InfinityTech.Component;
using InfinityTech.Rendering.GlobalIllumination;
using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class GlobalIlluminationModuleTests
    {
        [Test]
        public void VisibilityBackend_AutomaticFollowsTheEnvironment_ExplicitRayWithoutItIsAnError()
        {
            Assert.AreEqual(EVisibilityBackend.Ray, GlobalIlluminationModule.ResolveVisibilityBackend(EVisibilityBackend.Automatic, true));
            Assert.AreEqual(EVisibilityBackend.ShadowMap, GlobalIlluminationModule.ResolveVisibilityBackend(EVisibilityBackend.Automatic, false));
            Assert.AreEqual(EVisibilityBackend.ShadowMap, GlobalIlluminationModule.ResolveVisibilityBackend(EVisibilityBackend.ShadowMap, true));
            Assert.Throws<InvalidOperationException>(() => GlobalIlluminationModule.ResolveVisibilityBackend(EVisibilityBackend.Ray, false));
        }

        [Test]
        public void Refreshing_FollowsTheBackendBudget_ZeroIsPureCook()
        {
            GlobalIlluminationSettings settings = GlobalIlluminationSettings.Defaults(EGlobalIlluminationProfile.Mobile).Normalize();
            Assert.IsTrue(GlobalIlluminationModule.ResolveRefreshing(EVisibilityBackend.ShadowMap, settings));
            Assert.IsFalse(GlobalIlluminationModule.ResolveRefreshing(EVisibilityBackend.Ray, settings), "Mobile has no ray budget.");
            settings.visibilityMapFacesPerFrame = 0;
            Assert.IsFalse(GlobalIlluminationModule.ResolveRefreshing(EVisibilityBackend.ShadowMap, settings));
        }

        [Test]
        public void Settings_NormalizeKeepsAPointLightInOneFrame()
        {
            var settings = new GlobalIlluminationSettings { visibilityMapFacesPerFrame = 2, visibilityMapResolution = 700 };
            GlobalIlluminationSettings normalized = settings.Normalize();
            Assert.AreEqual(6, normalized.visibilityMapFacesPerFrame);
            Assert.AreEqual(512, normalized.visibilityMapResolution);
        }

        [Test]
        public void VolumeTable_FollowsTheRegistry_AndAVolumeWithoutAssetIsCounted()
        {
            var module = new GlobalIlluminationModule(GlobalIlluminationSettings.Defaults(EGlobalIlluminationProfile.Mobile), true);
            var go = new GameObject("GlobalIlluminationVolume");
            try
            {
                go.AddComponent<GlobalIlluminationComponent>();
                module.Prepare();
                module.Commit();
                Assert.AreEqual(1, module.table.count);
                GlobalIlluminationDirectory directory = GlobalIlluminationDirectory.Create(module.table.components, module.profile);
                Assert.AreEqual(0, directory.pageCount);
                Assert.AreEqual(1, directory.componentsWithoutAsset);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                module.Dispose();
            }
        }
    }
}
