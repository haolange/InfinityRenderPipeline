using NUnit.Framework;
using UnityEngine;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class FrameSettingsTests
    {
        [Test]
        public void Default_IsAllEnabled_ReflectionAndPreviewDefaultsMatchPolicies()
        {
            foreach (EFrameSetting setting in FrameSettingsUtility.All)
                Assert.IsTrue(FrameSettings.AllEnabled.IsEnabled(setting), setting.ToString());
            FrameSettings reflection = FrameSettings.ReflectionDefaults;
            Assert.IsFalse(reflection.IsEnabled(EFrameSetting.ScreenSpaceReflection));
            Assert.IsFalse(reflection.IsEnabled(EFrameSetting.ContactShadows));
            Assert.IsFalse(reflection.IsEnabled(EFrameSetting.HalfResolutionTransparency));
            Assert.IsTrue(reflection.IsEnabled(EFrameSetting.ReflectionProbes));
            Assert.IsTrue(reflection.IsEnabled(EFrameSetting.VolumetricFog));

            FrameSettings preview = FrameSettings.PreviewDefaults;
            foreach (EFrameSetting setting in FrameSettingsUtility.All)
                Assert.IsFalse(preview.IsEnabled(setting), setting.ToString());
        }

        [Test]
        public void Resolve_PicksBaselineByCameraClass_AndAppliesOnlyOverriddenSettings()
        {
            FrameSettings defaults = FrameSettings.AllEnabled;
            defaults.SetEnabled(EFrameSetting.VolumetricClouds, false);
            FrameSettings reflection = FrameSettings.ReflectionDefaults;

            var cameraOverride = new FrameSettingsOverride();
            cameraOverride.SetOverride(EFrameSetting.ScreenSpaceReflection, true, false);
            cameraOverride.SetOverride(EFrameSetting.VolumetricClouds, true, true);

            ResolvedFrameSettings game = FrameSettingsUtility.Resolve(defaults, reflection, ECameraRenderClass.Full, true, cameraOverride);
            Assert.IsFalse(game.IsEnabled(EFrameSetting.ScreenSpaceReflection));
            Assert.IsTrue(game.IsEnabled(EFrameSetting.VolumetricClouds), "The override re-enables what the asset disabled.");
            Assert.IsTrue(game.IsEnabled(EFrameSetting.Decals));
            Assert.AreEqual(EFrameSettingSource.CameraOverride, game.SourceOf(EFrameSetting.ScreenSpaceReflection));
            Assert.AreEqual(EFrameSettingSource.AssetDefault, game.SourceOf(EFrameSetting.Decals));

            ResolvedFrameSettings withoutOverride = FrameSettingsUtility.Resolve(defaults, reflection, ECameraRenderClass.Full, false, cameraOverride);
            Assert.IsFalse(withoutOverride.IsEnabled(EFrameSetting.VolumetricClouds), "Custom Frame Settings off ignores the stored overrides.");

            ResolvedFrameSettings probe = FrameSettingsUtility.Resolve(defaults, reflection, ECameraRenderClass.Capture, false, default);
            Assert.IsFalse(probe.IsEnabled(EFrameSetting.ContactShadows));
            Assert.AreEqual(EFrameSettingSource.ReflectionDefault, probe.SourceOf(EFrameSetting.ContactShadows));

            ResolvedFrameSettings preview = FrameSettingsUtility.Resolve(defaults, reflection, ECameraRenderClass.Preview, false, default);
            Assert.IsFalse(preview.IsEnabled(EFrameSetting.Decals));
            Assert.IsFalse(preview.IsEnabled(EFrameSetting.ReflectionProbes));
            Assert.AreEqual(EFrameSettingSource.PreviewDefault, preview.SourceOf(EFrameSetting.Decals));
        }

        [Test]
        public void CameraRenderPolicy_DerivesMinimalCapabilitiesForPreviewAndCapture()
        {
            CameraRenderPolicy game = CameraRenderPolicy.For(CameraType.Game);
            Assert.IsTrue(game.temporal);
            Assert.IsTrue(game.postProcessing);
            Assert.IsTrue(game.fullPostProcessing);
            Assert.IsTrue(game.shadows);
            Assert.IsTrue(game.editorOverlays);

            CameraRenderPolicy preview = CameraRenderPolicy.For(CameraType.Preview);
            Assert.AreEqual(ECameraRenderClass.Preview, preview.renderClass);
            Assert.IsFalse(preview.temporal);
            Assert.IsTrue(preview.postProcessing);
            Assert.IsFalse(preview.fullPostProcessing);
            Assert.IsFalse(preview.shadows);
            Assert.IsFalse(preview.editorOverlays);

            CameraRenderPolicy reflection = CameraRenderPolicy.For(CameraType.Reflection);
            Assert.AreEqual(ECameraRenderClass.Capture, reflection.renderClass);
            Assert.IsFalse(reflection.temporal);
            Assert.IsFalse(reflection.postProcessing);
            Assert.IsFalse(reflection.fullPostProcessing);
            Assert.IsTrue(reflection.shadows);
            Assert.IsFalse(reflection.editorOverlays);
        }
    }
}
