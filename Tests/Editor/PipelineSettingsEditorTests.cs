using InfinityTech.Rendering.Editor;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.Pipeline.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public sealed class PipelineSettingsEditorTests
    {
        [TestCase(2, 0, 1f)]
        [TestCase(3, 1, 1f)]
        [TestCase(4, 0, 1f)]
        [TestCase(4, 1, 0f)]
        [TestCase(4, 2, 1f)]
        public void SplitEditsPreserveVisibleNeighborsAndValidHiddenBoundaries(int count, int index, float value)
        {
            Vector3 ratios = ShadowAllocator.DefaultCascadeRatios;
            InfinityInspectorGUI.SetCascadeSplitRatio(ref ratios, index, count, value);
            Assert.That(ShadowAllocator.ValidateCascadeRatios(ratios), Is.EqualTo(ratios));
            for (int neighbor = 0; neighbor < count - 1; ++neighbor)
                if (neighbor != index) Assert.That(ratios[neighbor], Is.EqualTo(ShadowAllocator.DefaultCascadeRatios[neighbor]));
        }

        [Test]
        public void MultiAssetFrameTogglePreservesDifferentUnrelatedBits()
        {
            var first = ScriptableObject.CreateInstance<InfinityRenderPipelineAsset>();
            var second = ScriptableObject.CreateInstance<InfinityRenderPipelineAsset>();
            try
            {
                const string path = "defaultFrameSettings.m_Disabled";
                using var single = new SerializedObject(second);
                single.FindProperty(path).uintValue = 2;
                single.ApplyModifiedPropertiesWithoutUndo();
                using var selection = new SerializedObject(new Object[] { first, second });
                InfinityFrameSettingsGUI.SetBit(selection.FindProperty(path), 1, false);
                using var firstResult = new SerializedObject(first);
                single.Update();
                Assert.That(firstResult.FindProperty(path).uintValue, Is.EqualTo(1));
                Assert.That(single.FindProperty(path).uintValue, Is.EqualTo(3));
            }
            finally
            {
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
            }
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        public void SwitchingUnitsChangesOnlyTheReadoutAndShowsActiveHandles(int count)
        {
            var asset = ScriptableObject.CreateInstance<InfinityRenderPipelineAsset>();
            try
            {
                using var owner = new SerializedObject(asset);
                owner.FindProperty("cascadeCount").intValue = count;
                owner.FindProperty("shadowDistance").floatValue = 200f;
                owner.ApplyModifiedPropertiesWithoutUndo();
                var controls = new InfinityCascadeSplits(owner);
                for (int index = 0; index < 3; ++index)
                {
                    DisplayStyle expected = index < count - 1 ? DisplayStyle.Flex : DisplayStyle.None;
                    Assert.That(controls.Q("split-handle-" + index).style.display.value, Is.EqualTo(expected));
                }
                var end = controls.Q<FloatField>("split-end-0");
                float meters = end.value;
                controls.SetUnit(false);
                if (count > 1) Assert.That(end.value, Is.EqualTo(meters / 2).Within(.0001f));
                Assert.That(owner.hasModifiedProperties, Is.False);
                Assert.That(owner.FindProperty("cascadeSplitRatios").vector3Value, Is.EqualTo(ShadowAllocator.DefaultCascadeRatios));
            }
            finally
            {
                Object.DestroyImmediate(asset);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void OpeningSettingsDoesNotModifyInvalidSplitsOrPreventRepair(bool project)
        {
            var asset = ScriptableObject.CreateInstance<InfinityRenderPipelineAsset>();
            try
            {
                using var owner = new SerializedObject(asset);
                var ratios = owner.FindProperty("cascadeSplitRatios");
                ratios.vector3Value = Vector3.zero;
                owner.ApplyModifiedPropertiesWithoutUndo();
                var controls = InfinityRenderPipelineAssetEditor.CreateSettings(owner, project);
                Assert.That(controls.Q<InfinityCascadeSplits>().Q<HelpBox>().messageType, Is.EqualTo(HelpBoxMessageType.Error));
                Assert.That(owner.hasModifiedProperties, Is.False);
                Assert.That(ratios.vector3Value, Is.EqualTo(Vector3.zero));
            }
            finally
            {
                Object.DestroyImmediate(asset);
            }
        }
    }
}
