using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;
using InfinityTech.Component;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Component.Editor;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class LightShapeTests
    {
        [TestCase(0f, 1000f)]
        [TestCase(0.25f, 3750f)]
        [TestCase(0.5f, 6500f)]
        [TestCase(0.75f, 13250f)]
        [TestCase(1f, 20000f)]
        [Category("LightInspector")]
        public void ColorTemperatureSlider_RoundTripsItsGradientStops(float position, float kelvin)
        {
            Assert.AreEqual(kelvin, InfinityLightInspectorGUI.KelvinFromPosition(position), 0.01f);
            Assert.AreEqual(position, InfinityLightInspectorGUI.PositionFromKelvin(kelvin), 1e-5f);
        }

        private static Light NewLight(LightType type, out GameObject go)
        {
            go = new GameObject("LightShapeTest");
            Light light = go.AddComponent<Light>();
            light.type = type;
            return light;
        }

        [TestCase(ELightKind.Local, ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional, 0.0f, 0.0f, LightType.Point, true)]
        [TestCase(ELightKind.Local, ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional, 0.2f, 0.0f, LightType.Point, true)]
        [TestCase(ELightKind.Local, ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional, 0.0f, 1.5f, LightType.Tube, false)]
        [TestCase(ELightKind.Local, ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional, 0.1f, 1.5f, LightType.Tube, false)]
        [TestCase(ELightKind.Local, ELocalLightEmitter.Rectangle, ELocalLightDistribution.Hemisphere, 0.0f, 0.0f, LightType.Rectangle, true)]
        [TestCase(ELightKind.Local, ELocalLightEmitter.Disk, ELocalLightDistribution.Hemisphere, 0.5f, 0.0f, LightType.Rectangle, true)]
        [TestCase(ELightKind.Local, ELocalLightEmitter.Disk, ELocalLightDistribution.Cone, 0.5f, 0.0f, LightType.Rectangle, false)]
        [TestCase(ELightKind.Directional, ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional, 0.0f, 0.0f, LightType.Directional, true)]
        public void ShapeParameters_DeriveTheNativeType(
            ELightKind kind,
            ELocalLightEmitter emitter,
            ELocalLightDistribution distribution,
            float radius,
            float length,
            LightType expected,
            bool expectedBakeable)
        {
            LightSourceShape shape = kind == ELightKind.Directional
                ? LightSourceShape.DefaultDirectional()
                : LightSourceShape.DefaultLocal(emitter, distribution);
            shape.sourceRadius = radius;
            shape.sourceLength = length;
            Assert.AreEqual(expected, LightShapeUtility.NativeType(shape));
            Assert.AreEqual(expectedBakeable, LightShapeUtility.IsBakeable(shape));
        }

        [TestCase(ELocalLightDistribution.Cone, LightType.Spot)]
        [TestCase(ELocalLightDistribution.Pyramid, LightType.Pyramid)]
        [TestCase(ELocalLightDistribution.ParallelBox, LightType.Box)]
        public void SpotDistributions_DeriveTheNativeType(ELocalLightDistribution distribution, LightType expected)
        {
            LightSourceShape shape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, distribution);
            Assert.AreEqual(expected, LightShapeUtility.NativeType(shape));
        }

        [Test]
        public void ApplyThenRead_RoundTripsEveryShape()
        {
            Light light = NewLight(LightType.Point, out GameObject go);
            try
            {
                var shapes = new[]
                {
                    new LightSourceShape { kind = ELightKind.Local, emitter = ELocalLightEmitter.Round, distribution = ELocalLightDistribution.Omnidirectional, sourceRadius = 0.15f, sourceLength = 2.0f, sourceWidth = 1, sourceHeight = 1, pyramidAspect = 1, boxSize = Vector2.one },
                    new LightSourceShape { kind = ELightKind.Local, emitter = ELocalLightEmitter.Round, distribution = ELocalLightDistribution.Pyramid, sourceRadius = 0.05f, pyramidAspect = 2.0f, sourceWidth = 1, sourceHeight = 1, boxSize = Vector2.one },
                    new LightSourceShape { kind = ELightKind.Local, emitter = ELocalLightEmitter.Round, distribution = ELocalLightDistribution.ParallelBox, boxSize = new Vector2(3, 2), sourceWidth = 1, sourceHeight = 1, pyramidAspect = 1 },
                    new LightSourceShape { kind = ELightKind.Local, emitter = ELocalLightEmitter.Rectangle, distribution = ELocalLightDistribution.Hemisphere, sourceWidth = 2.0f, sourceHeight = 0.5f, pyramidAspect = 1, boxSize = Vector2.one },
                    new LightSourceShape { kind = ELightKind.Local, emitter = ELocalLightEmitter.Disk, distribution = ELocalLightDistribution.Hemisphere, sourceRadius = 0.75f, sourceWidth = 1, sourceHeight = 1, pyramidAspect = 1, boxSize = Vector2.one },
                    new LightSourceShape { kind = ELightKind.Directional, emitter = ELocalLightEmitter.Round, distribution = ELocalLightDistribution.Omnidirectional, sourceAngle = 0.5357f, sourceWidth = 1, sourceHeight = 1, pyramidAspect = 1, boxSize = Vector2.one },
                };
                foreach (LightSourceShape shape in shapes)
                {
                    LightShapeUtility.ApplyToUnityLight(light, shape);
                    LightSourceShape read = LightShapeUtility.FromUnityLight(light);
                    if (shape.emitter == ELocalLightEmitter.Disk)
                    {
                        // The carrier does not store Disk identity; authored shape lives on Additional data.
                        Assert.AreEqual(ELocalLightEmitter.Rectangle, read.emitter);
                        Assert.AreEqual(ELocalLightDistribution.Hemisphere, read.distribution);
                        Assert.AreEqual(Mathf.Sqrt(Mathf.PI) * shape.sourceRadius, read.sourceWidth, 1e-5f);
                        Assert.AreEqual(read.sourceWidth, read.sourceHeight, 1e-5f);
                        Assert.IsFalse(LightShapeUtility.ApplyToUnityLight(light, shape), "Second apply is a no-op.");
                        continue;
                    }
                    Assert.AreEqual(shape.kind, read.kind);
                    Assert.AreEqual(shape.emitter, read.emitter);
                    Assert.AreEqual(shape.distribution, read.distribution);
                    Assert.AreEqual(shape.sourceRadius, read.sourceRadius, 1e-5f, shape.emitter + " radius");
                    Assert.AreEqual(shape.sourceLength, read.sourceLength, 1e-5f, shape.emitter + " length");
                    if (shape.emitter == ELocalLightEmitter.Rectangle)
                    {
                        Assert.AreEqual(shape.sourceWidth, read.sourceWidth, 1e-5f);
                        Assert.AreEqual(shape.sourceHeight, read.sourceHeight, 1e-5f);
                    }
                    if (shape.distribution == ELocalLightDistribution.Pyramid) Assert.AreEqual(shape.pyramidAspect, read.pyramidAspect, 1e-5f);
                    if (shape.distribution == ELocalLightDistribution.ParallelBox) Assert.AreEqual(shape.boxSize, read.boxSize);
                    if (shape.kind == ELightKind.Directional) Assert.AreEqual(shape.sourceAngle, read.sourceAngle, 1e-5f);
                    Assert.IsFalse(LightShapeUtility.ApplyToUnityLight(light, shape), "A second apply changes nothing.");
                }
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void AddingTheComponent_AdoptsTheNativeShape()
        {
            Light light = NewLight(LightType.Rectangle, out GameObject go);
            try
            {
                light.areaSize = new Vector2(3, 1);
                var data = go.AddComponent<InfinityAdditionalLightData>();
                LightSourceShape shape = data.shape;
                Assert.AreEqual(EResolvedLightShape.Rect, LightShapeUtility.Resolve(shape));
                Assert.AreEqual(3.0f, shape.sourceWidth, 1e-5f);
                Assert.AreEqual(LightType.Rectangle, light.type, "Adding the component never changes the light.");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [TestCase(LightmapBakeType.Realtime)]
        [TestCase(LightmapBakeType.Mixed)]
        [TestCase(LightmapBakeType.Baked)]
        public void ShapeEdits_PreserveNativeBakeModeThroughUndoRedo(LightmapBakeType mode)
        {
            Light light = NewLight(LightType.Point, out GameObject go);
            try
            {
                var data = go.AddComponent<InfinityAdditionalLightData>();
                light.lightmapBakeType = mode;
                string beforeNative = EditorJsonUtility.ToJson(light);
                string beforeShape = EditorJsonUtility.ToJson(data);
                Undo.IncrementCurrentGroup();
                Undo.RecordObjects(new Object[] { light, data }, "Change light shape");
                var disk = LightSourceShape.DefaultLocal(ELocalLightEmitter.Disk, ELocalLightDistribution.Hemisphere);
                disk.sourceRadius = 0.85f;
                data.SetShape(disk);
                Undo.FlushUndoRecordObjects();
                Assert.AreEqual(LightType.Rectangle, light.type);
                Assert.AreEqual(mode, light.lightmapBakeType);
                string afterNative = EditorJsonUtility.ToJson(light);
                string afterShape = EditorJsonUtility.ToJson(data);
                Undo.PerformUndo();
                Assert.AreEqual(beforeNative, EditorJsonUtility.ToJson(light));
                Assert.AreEqual(beforeShape, EditorJsonUtility.ToJson(data));
                Assert.AreEqual(LightType.Point, light.type);
                Assert.AreEqual(mode, light.lightmapBakeType);
                Undo.PerformRedo();
                Assert.AreEqual(afterNative, EditorJsonUtility.ToJson(light));
                Assert.AreEqual(afterShape, EditorJsonUtility.ToJson(data));
                Assert.AreEqual(LightType.Rectangle, light.type);
                Assert.AreEqual(mode, light.lightmapBakeType);
                data.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Rectangle, ELocalLightDistribution.Hemisphere));
                Assert.AreEqual(mode, light.lightmapBakeType);
                Undo.ClearUndo(data);
                Undo.ClearUndo(light);
            }
            finally
            {
                Undo.FlushUndoRecordObjects();
                var data = go.GetComponent<InfinityAdditionalLightData>();
                if (data) Undo.ClearUndo(data);
                Undo.ClearUndo(light);
                Undo.ClearUndo(go);
                Object.DestroyImmediate(go);
            }
        }

        [TestCase(LightmapBakeType.Realtime)]
        [TestCase(LightmapBakeType.Mixed)]
        [TestCase(LightmapBakeType.Baked)]
        public void DiskShape_KeepsDiscBakeShapeOnNativeCarrier(LightmapBakeType mode)
        {
            Light light = NewLight(LightType.Point, out GameObject go);
            try
            {
                var data = go.AddComponent<InfinityAdditionalLightData>();
                light.lightmapBakeType = mode;
                var disk = LightSourceShape.DefaultLocal(ELocalLightEmitter.Disk, ELocalLightDistribution.Hemisphere);
                disk.sourceRadius = 0.85f;
                data.SetShape(disk);
                Assert.AreEqual(LightType.Rectangle, light.type);
                Assert.AreEqual(mode, light.lightmapBakeType);
                Assert.AreEqual(EResolvedLightShape.Disk, LightShapeUtility.Resolve(data.shape));
                using (var output = new Unity.Collections.NativeArray<UnityEngine.Experimental.GlobalIllumination.LightDataGI>(1, Unity.Collections.Allocator.Temp))
                {
                    InfinityLightmapperDelegate.Delegate(new[] { light }, output);
                    Assert.AreEqual(UnityEngine.Experimental.GlobalIllumination.LightType.Disc, output[0].type);
                    Assert.AreEqual(disk.sourceRadius, output[0].shape0, 1e-6f);
                    Assert.AreEqual(mode.ToString(), output[0].mode.ToString());
                    Assert.AreEqual(light.GetEntityId(), output[0].entityId);
                }
            }
            finally
            {
                Undo.FlushUndoRecordObjects();
                var data = go.GetComponent<InfinityAdditionalLightData>();
                if (data) Undo.ClearUndo(data);
                Undo.ClearUndo(light);
                Undo.ClearUndo(go);
                Object.DestroyImmediate(go);
            }
        }

        [Category("LightInspector")]
        [TestCase(LightmapBakeType.Realtime)]
        [TestCase(LightmapBakeType.Mixed)]
        public void NativeDisk_MirrorsToTheRectangleCarrierAndBakeModeEditIsOneUndo(LightmapBakeType mode)
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.NewLight(LightType.Disc);
                light.lightmapBakeType = LightmapBakeType.Baked;
                light.areaSize = new Vector2(0.85f, 1);
                var data = light.gameObject.AddComponent<InfinityAdditionalLightData>();
                Assert.AreEqual(EResolvedLightShape.Disk, LightShapeUtility.Resolve(data.shape));
                Assert.AreEqual(0.85f, data.shape.sourceRadius, 1e-6f);

                data.ApplyToNative();
                Assert.AreEqual(LightType.Rectangle, light.type, "The native carrier of a Disk shape is a Rectangle.");
                Assert.AreEqual(LightmapBakeType.Baked, light.lightmapBakeType, "The mirror keeps the native bake mode.");
                string native = EditorJsonUtility.ToJson(light);

                InfinityLightEditorTransactions.ApplyBakeMode(new[] { light }, new[] { data }, mode);

                Assert.AreEqual(LightType.Rectangle, light.type);
                Assert.AreEqual(mode, light.lightmapBakeType);
                Undo.PerformUndo();
                Assert.AreEqual(native, EditorJsonUtility.ToJson(light));
                Undo.PerformRedo();
                Assert.AreEqual(LightType.Rectangle, light.type);
                Assert.AreEqual(mode, light.lightmapBakeType);
                Assert.AreEqual(EResolvedLightShape.Disk, LightShapeUtility.Resolve(data.shape));
            }
        }

        [Category("LightInspector")]
        [TestCase(false)]
        [TestCase(true)]
        public void LightInspectorCreation_DoesNotModifyTargetsOrAddUndo(bool withLightData)
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.NewLight(LightType.Rectangle);
                light.areaSize = new Vector2(3, 1);
                InfinityAdditionalLightData data = null;
                if (withLightData)
                {
                    data = light.gameObject.AddComponent<InfinityAdditionalLightData>();
                    data.shadowFilter = EShadowFilter.PCSS;
                }
                string native = EditorJsonUtility.ToJson(light);
                string additional = data ? EditorJsonUtility.ToJson(data) : null;
                Light marker = fixture.NewLight(LightType.Point);
                Undo.IncrementCurrentGroup();
                Undo.RecordObject(marker.transform, "Inspector sentinel");
                marker.transform.position = Vector3.one;
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                bool sceneDirty = fixture.scene.isDirty;

                var inspector = UnityEditor.Editor.CreateEditor(light, typeof(InfinityLightEditor));
                try
                {
                    Assert.IsNotNull(inspector);
                    Assert.AreEqual(native, EditorJsonUtility.ToJson(light));
                    Assert.AreSame(data, LightDataOf(light), "Opening the inspector never adds the component.");
                    if (data)
                    {
                        Assert.AreEqual(additional, EditorJsonUtility.ToJson(data));
                        Assert.AreEqual(EShadowFilter.PCSS, data.shadowFilter);
                    }
                    Assert.AreEqual(sceneDirty, fixture.scene.isDirty);
                }
                finally
                {
                    if (inspector) Object.DestroyImmediate(inspector);
                }

                Undo.PerformUndo();
                Assert.AreEqual(Vector3.zero, marker.transform.position, "Opening the inspector must not create an Undo entry.");
                Assert.AreEqual(native, EditorJsonUtility.ToJson(light));
                Assert.AreSame(data, LightDataOf(light));
            }
        }

        [Test, Category("LightInspector")]
        public void AdditionalDataInspector_UsesTheEmptyEditorWithoutModifyingData()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.NewLight(LightType.Point);
                var data = light.gameObject.AddComponent<InfinityAdditionalLightData>();
                data.diffuse = 0.4f;
                string native = EditorJsonUtility.ToJson(light);
                string additional = EditorJsonUtility.ToJson(data);
                bool sceneDirty = fixture.scene.isDirty;
                var inspector = UnityEditor.Editor.CreateEditor(data);
                try
                {
                    Assert.IsInstanceOf<InfinityAdditionalLightDataEditor>(inspector);
                    Assert.AreEqual(additional, EditorJsonUtility.ToJson(data));
                    Assert.AreEqual(native, EditorJsonUtility.ToJson(light));
                    Assert.AreEqual(sceneDirty, fixture.scene.isDirty);
                }
                finally
                {
                    if (inspector) Object.DestroyImmediate(inspector);
                }
            }
        }

        [Test, Category("LightInspector")]
        public void AddLightData_AdoptsTheNativeLightInOneUndo()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.NewLight(LightType.Rectangle);
                light.areaSize = new Vector2(3, 1);
                light.intensity = 42f;
                light.shadows = LightShadows.Hard;
                string native = EditorJsonUtility.ToJson(light);

                InfinityLightEditorTransactions.AddLightData(new[] { light });

                InfinityAdditionalLightData data = LightDataOf(light);
                Assert.IsNotNull(data);
                Assert.AreEqual(EResolvedLightShape.Rect, LightShapeUtility.Resolve(data.shape));
                Assert.AreEqual(3.0f, data.shape.sourceWidth, 1e-5f);
                Assert.AreEqual(1.0f, data.shape.sourceHeight, 1e-5f);
                Assert.AreEqual(42f, data.intensity, 1e-6f);
                Assert.IsTrue(data.castShadows);
                Assert.AreEqual(native, EditorJsonUtility.ToJson(light), "Adding the component never changes the light.");
                Undo.PerformUndo();
                Assert.IsNull(LightDataOf(light));
                Assert.AreEqual(native, EditorJsonUtility.ToJson(light));
                Undo.PerformRedo();
                data = LightDataOf(light);
                Assert.IsNotNull(data);
                Assert.AreEqual(3.0f, data.shape.sourceWidth, 1e-5f);
                Assert.AreEqual(42f, data.intensity, 1e-6f);
                Assert.AreEqual(native, EditorJsonUtility.ToJson(light));
            }
        }

        [Test, Category("LightInspector")]
        public void UnchangedPropertyEdit_WritesNothing()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light first = fixture.NewLight(LightType.Point);
                Light second = fixture.NewLight(LightType.Spot);
                var firstData = first.gameObject.AddComponent<InfinityAdditionalLightData>();
                var secondData = second.gameObject.AddComponent<InfinityAdditionalLightData>();
                string firstNative = EditorJsonUtility.ToJson(first);
                string secondNative = EditorJsonUtility.ToJson(second);
                int group = Undo.GetCurrentGroup();

                using (var serialized = new SerializedObject(new Object[] { firstData, secondData }))
                    InfinityLightEditorTransactions.ApplyProperty(new[] { first, second }, new[] { firstData, secondData }, serialized);

                Assert.AreEqual(group, Undo.GetCurrentGroup(), "An unchanged edit opens no Undo group.");
                Assert.AreEqual(firstNative, EditorJsonUtility.ToJson(first));
                Assert.AreEqual(secondNative, EditorJsonUtility.ToJson(second));
            }
        }

        [Test, Category("LightInspector")]
        public void PropertyEdit_MirrorsIntoTheNativeLightInOneUndo()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.NewLight(LightType.Point);
                var data = light.gameObject.AddComponent<InfinityAdditionalLightData>();
                data.shadowFilter = EShadowFilter.PCSS;
                float originalRange = data.range;
                float originalDistance = data.maxDrawDistance;

                using (var serialized = new SerializedObject(data))
                {
                    serialized.FindProperty("m_Range").floatValue = originalRange + 5;
                    serialized.FindProperty("maxDrawDistance").floatValue = 42;
                    InfinityLightEditorTransactions.ApplyProperty(new[] { light }, new[] { data }, serialized);
                }

                Assert.AreEqual(originalRange + 5, data.range);
                Assert.AreEqual(originalRange + 5, light.range, "The edit is mirrored into the native Light.");
                Assert.AreEqual(42, data.maxDrawDistance);
                Assert.AreEqual(EShadowFilter.PCSS, data.shadowFilter);
                Undo.PerformUndo();
                Assert.AreEqual(originalRange, data.range);
                Assert.AreEqual(originalRange, light.range, "Undo restores the native mirror with the component.");
                Assert.AreEqual(originalDistance, data.maxDrawDistance);
                Undo.PerformRedo();
                Assert.AreEqual(originalRange + 5, data.range);
                Assert.AreEqual(originalRange + 5, light.range);
                Assert.AreEqual(42, data.maxDrawDistance);
                Assert.AreEqual(EShadowFilter.PCSS, data.shadowFilter);
            }
        }

        [Test, Category("LightInspector")]
        public void ShapeEdit_OnlyChangesAffectedTargetsAndPreservesTheirOtherValues()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light first = fixture.NewLight(LightType.Rectangle);
                Light second = fixture.NewLight(LightType.Rectangle);
                first.areaSize = new Vector2(2, 1);
                second.areaSize = new Vector2(4, 3);
                var firstData = first.gameObject.AddComponent<InfinityAdditionalLightData>();
                var secondData = second.gameObject.AddComponent<InfinityAdditionalLightData>();
                string firstNative = EditorJsonUtility.ToJson(first);
                string firstShape = EditorJsonUtility.ToJson(firstData);
                string secondNative = EditorJsonUtility.ToJson(second);

                using (var selected = new SerializedObject(new Object[] { firstData, secondData }))
                {
                    SerializedProperty width = selected.FindProperty("m_Shape.sourceWidth");
                    width.floatValue = 2;
                    Assert.IsTrue(InfinityLightEditorTransactions.ApplyShapeProperty(new[] { first, second }, new[] { firstData, secondData }, width));
                }

                Assert.AreEqual(firstNative, EditorJsonUtility.ToJson(first));
                Assert.AreEqual(firstShape, EditorJsonUtility.ToJson(firstData));
                Assert.AreEqual(2, secondData.shape.sourceWidth);
                Assert.AreEqual(3, secondData.shape.sourceHeight);
                Assert.AreEqual(new Vector2(2, 3), second.areaSize);
                Undo.PerformUndo();
                Assert.AreEqual(firstNative, EditorJsonUtility.ToJson(first));
                Assert.AreEqual(secondNative, EditorJsonUtility.ToJson(second));
                Assert.AreEqual(4, secondData.shape.sourceWidth);
                Assert.AreEqual(3, secondData.shape.sourceHeight);
                Undo.PerformRedo();
                Assert.AreEqual(2, secondData.shape.sourceWidth);
                Assert.AreEqual(3, secondData.shape.sourceHeight);
                Assert.AreEqual(new Vector2(2, 3), second.areaSize);
                Assert.AreEqual(firstNative, EditorJsonUtility.ToJson(first));
            }
        }

        [Test, Category("LightInspector")]
        public void ShapeEdit_WritesTheMultiSelectionAndKeepsEachLightsOtherFields()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light first = fixture.NewLight(LightType.Point);
                Light second = fixture.NewLight(LightType.Point);
                // Tube shapes are Realtime only; Realtime lights need no mode switch.
                first.lightmapBakeType = LightmapBakeType.Realtime;
                second.lightmapBakeType = LightmapBakeType.Realtime;
                var firstData = first.gameObject.AddComponent<InfinityAdditionalLightData>();
                var secondData = second.gameObject.AddComponent<InfinityAdditionalLightData>();
                var firstShape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional);
                firstShape.sourceRadius = 0.1f;
                firstShape.sourceLength = 0.2f;
                firstData.SetShape(firstShape);
                var secondShape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional);
                secondShape.sourceRadius = 0.3f;
                secondShape.sourceLength = 0.4f;
                secondData.SetShape(secondShape);

                using (var selected = new SerializedObject(new Object[] { firstData, secondData }))
                {
                    SerializedProperty radius = selected.FindProperty("m_Shape.sourceRadius");
                    Assert.IsTrue(radius.hasMultipleDifferentValues);
                    radius.floatValue = 0.5f;
                    Assert.IsTrue(InfinityLightEditorTransactions.ApplyShapeProperty(new[] { first, second }, new[] { firstData, secondData }, radius));
                }

                Assert.AreEqual(0.5f, firstData.shape.sourceRadius, 1e-6f);
                Assert.AreEqual(0.5f, secondData.shape.sourceRadius, 1e-6f);
                Assert.AreEqual(0.2f, firstData.shape.sourceLength, 1e-6f);
                Assert.AreEqual(0.4f, secondData.shape.sourceLength, 1e-6f);
                Assert.AreEqual(0.5f, first.shapeRadius, 1e-6f);
                Assert.AreEqual(0.5f, second.shapeRadius, 1e-6f);
                Undo.PerformUndo();
                Assert.AreEqual(0.1f, firstData.shape.sourceRadius, 1e-6f);
                Assert.AreEqual(0.3f, secondData.shape.sourceRadius, 1e-6f);
                Assert.AreEqual(0.1f, first.shapeRadius, 1e-6f);
                Assert.AreEqual(0.3f, second.shapeRadius, 1e-6f);
            }
        }

        [Test, Category("LightInspector")]
        public void ShapeEdits_KeepInterveningUndoSeparate()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.NewLight(LightType.Point);
                Light marker = fixture.NewLight(LightType.Point);
                var data = light.gameObject.AddComponent<InfinityAdditionalLightData>();
                float original = data.shape.sourceRadius;
                Assert.IsTrue(EditSourceRadius(light, data, 0.5f));

                Undo.IncrementCurrentGroup();
                Undo.RecordObject(marker.transform, "Intervening edit");
                marker.transform.position = Vector3.one;
                Undo.FlushUndoRecordObjects();

                Assert.IsTrue(EditSourceRadius(light, data, 1));

                Undo.PerformUndo();
                Assert.AreEqual(0.5f, data.shape.sourceRadius, 1e-6f);
                Assert.AreEqual(0.5f, light.shapeRadius, 1e-6f);
                Assert.AreEqual(Vector3.one, marker.transform.position);
                Undo.PerformUndo();
                Assert.AreEqual(Vector3.zero, marker.transform.position);
                Assert.AreEqual(0.5f, light.shapeRadius, 1e-6f);
                Undo.PerformUndo();
                Assert.AreEqual(original, data.shape.sourceRadius, 1e-6f);
                Assert.AreEqual(original, light.shapeRadius, 1e-6f);
                Undo.PerformRedo();
                Undo.PerformRedo();
                Undo.PerformRedo();
                Assert.AreEqual(1, data.shape.sourceRadius, 1e-6f);
                Assert.AreEqual(1, light.shapeRadius, 1e-6f);
                Assert.AreEqual(Vector3.one, marker.transform.position);
            }
        }

        [Test, Category("LightInspector")]
        public void ShapeEdit_FailureRollsBackEveryTarget()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light first = fixture.NewLight(LightType.Point);
                Light second = fixture.NewLight(LightType.Point);
                var firstData = first.gameObject.AddComponent<InfinityAdditionalLightData>();
                var secondData = second.gameObject.AddComponent<InfinityAdditionalLightData>();
                LightSourceShape sphere = secondData.shape;
                sphere.sourceRadius = 0.3f;
                secondData.SetShape(sphere);
                string firstNative = EditorJsonUtility.ToJson(first);
                string secondNative = EditorJsonUtility.ToJson(second);
                string firstShape = EditorJsonUtility.ToJson(firstData);
                string secondShape = EditorJsonUtility.ToJson(secondData);

                // The first light's edit is valid; the second resolves to an unknown kind after the first was resolved.
                Assert.Throws<System.ArgumentOutOfRangeException>(() =>
                    InfinityLightEditorTransactions.ApplyShapes(new[] { first, second }, new[] { firstData, secondData }, shape =>
                    {
                        if (shape.sourceRadius > 0.2f)
                            shape.kind = (ELightKind)999;
                        else
                            shape.sourceRadius = 0.25f;
                        return shape;
                    }));

                Assert.AreEqual(firstNative, EditorJsonUtility.ToJson(first));
                Assert.AreEqual(secondNative, EditorJsonUtility.ToJson(second));
                Assert.AreEqual(firstShape, EditorJsonUtility.ToJson(firstData));
                Assert.AreEqual(secondShape, EditorJsonUtility.ToJson(secondData));
            }
        }

        [Test, Category("LightInspector")]
        public void SceneRangeEdit_WritesTheComponentAndMirrorsInOneUndo()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.NewLight(LightType.Point);
                var data = light.gameObject.AddComponent<InfinityAdditionalLightData>();
                data.shadowFilter = EShadowFilter.PCSS;
                LightSourceShape shape = data.shape;
                float originalRange = data.range;

                Assert.IsTrue(InfinityLightEditorTransactions.ApplySceneEdit(light, data, shape, originalRange + 3, data.spotAngle));

                Assert.AreEqual(originalRange + 3, data.range);
                Assert.AreEqual(originalRange + 3, light.range, "The edit is mirrored into the native Light.");
                Assert.AreEqual(shape, data.shape);
                Undo.PerformUndo();
                Assert.AreEqual(originalRange, data.range);
                Assert.AreEqual(originalRange, light.range);
                Undo.PerformRedo();
                Assert.AreEqual(originalRange + 3, data.range);
                Assert.AreEqual(originalRange + 3, light.range);
                Assert.AreEqual(EShadowFilter.PCSS, data.shadowFilter);
            }
        }

        [Test, Category("LightInspector")]
        public void ShapeEdit_PrefabInstanceTracksBothOverridesAndUndo()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.InstantiatePrefab();
                InfinityAdditionalLightData data = LightDataOf(light);
                Assert.IsNotNull(data);
                Assert.AreEqual(0.1f, data.shape.sourceRadius, 1e-6f);
                Assert.AreEqual(0.1f, light.shapeRadius, 1e-6f);

                Assert.IsTrue(EditSourceRadius(light, data, 0.5f));

                using (var serializedData = new SerializedObject(data))
                using (var serializedLight = new SerializedObject(light))
                {
                    Assert.IsTrue(serializedData.FindProperty("m_Shape.sourceRadius").prefabOverride);
                    Assert.IsTrue(serializedLight.FindProperty("m_ShapeRadius").prefabOverride);
                }
                Assert.AreEqual(0.5f, data.shape.sourceRadius, 1e-6f);
                Assert.AreEqual(0.5f, light.shapeRadius, 1e-6f);
                Undo.PerformUndo();
                Assert.AreEqual(0.1f, data.shape.sourceRadius, 1e-6f);
                Assert.AreEqual(0.1f, light.shapeRadius, 1e-6f);
                Undo.PerformRedo();
                Assert.AreEqual(0.5f, data.shape.sourceRadius, 1e-6f);
                Assert.AreEqual(0.5f, light.shapeRadius, 1e-6f);
            }
        }

        // The light's component, or null when it has none.
        private static InfinityAdditionalLightData LightDataOf(Light light)
        {
            light.TryGetComponent(out InfinityAdditionalLightData data);
            return data;
        }

        // An Inspector edit of the Source Radius field: one serialized shape property applied through the transaction.
        private static bool EditSourceRadius(Light light, InfinityAdditionalLightData data, float radius)
        {
            using var serialized = new SerializedObject(data);
            SerializedProperty sourceRadius = serialized.FindProperty("m_Shape.sourceRadius");
            sourceRadius.floatValue = radius;
            return InfinityLightEditorTransactions.ApplyShapeProperty(new[] { light }, new[] { data }, sourceRadius);
        }

        private sealed class LightInspectorFixture : System.IDisposable
        {
            private readonly UnityEngine.SceneManagement.Scene m_OriginalScene;
            private readonly bool m_OriginalDirty;
            private readonly List<GameObject> m_GameObjects = new List<GameObject>();

            internal UnityEngine.SceneManagement.Scene scene { get; }

            internal LightInspectorFixture()
            {
                m_OriginalScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                m_OriginalDirty = m_OriginalScene.isDirty;
                scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
                var sentinel = EditorUtility.CreateGameObjectWithHideFlags("LightInspectorUndoSentinel", HideFlags.DontSave);
                m_GameObjects.Add(sentinel);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(sentinel, scene);
                Undo.IncrementCurrentGroup();
                Undo.RecordObject(sentinel.transform, "Light inspector fixture sentinel");
                sentinel.transform.position = Vector3.one;
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
            }

            internal Light NewLight(LightType type)
            {
                var go = EditorUtility.CreateGameObjectWithHideFlags("LightInspectorTest", HideFlags.DontSave, typeof(Light));
                m_GameObjects.Add(go);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
                Light light = go.GetComponent<Light>();
                light.type = type;
                return light;
            }

            internal Light InstantiatePrefab()
            {
                const string path = "Packages/com.infinity.render-pipeline/Tests/Editor/Fixtures/LightInspector.prefab";
                GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Assert.IsNotNull(prefab);
                var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                m_GameObjects.Add(go);
                return go.GetComponent<Light>();
            }

            public void Dispose()
            {
                Undo.FlushUndoRecordObjects();
                foreach (GameObject go in m_GameObjects)
                {
                    if (!go) continue;
                    var data = go.GetComponent<InfinityAdditionalLightData>();
                    if (data) Undo.ClearUndo(data);
                    var light = go.GetComponent<Light>();
                    if (light) Undo.ClearUndo(light);
                    Undo.ClearUndo(go.transform);
                    Undo.ClearUndo(go);
                    Object.DestroyImmediate(go);
                }
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
                Assert.AreEqual(m_OriginalDirty, m_OriginalScene.isDirty, "The test must not edit the framework scene.");
            }
        }

        [Test]
        public void InvalidRect_IsRejected()
        {
            LightSourceShape shape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Rectangle, ELocalLightDistribution.Hemisphere);
            shape.sourceWidth = 0;
            Assert.IsFalse(LightShapeUtility.IsValid(shape));
            Assert.IsTrue(LightShapeUtility.IsValid(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional)));
        }

        [Test]
        public void ShapeCombinations_CapabilitiesAndNormalization_AreConsistent()
        {
            Assert.IsFalse(LightShapeUtility.IsValidCombination(ELightKind.Local, ELocalLightEmitter.Round, ELocalLightDistribution.Hemisphere));
            Assert.IsFalse(LightShapeUtility.IsValidCombination(ELightKind.Local, ELocalLightEmitter.Rectangle, ELocalLightDistribution.Cone));
            Assert.IsFalse(LightShapeUtility.IsValidCombination(ELightKind.Local, ELocalLightEmitter.Disk, ELocalLightDistribution.Pyramid));
            Assert.IsTrue(LightShapeUtility.IsValidCombination(ELightKind.Local, ELocalLightEmitter.Disk, ELocalLightDistribution.Cone));

            var invalidShape = new LightSourceShape
            {
                kind = ELightKind.Local,
                emitter = ELocalLightEmitter.Rectangle,
                distribution = ELocalLightDistribution.Omnidirectional,
                sourceWidth = 1f,
                sourceHeight = 1f,
            };
            Assert.IsFalse(LightShapeUtility.IsValid(invalidShape));
            Assert.IsFalse(LightShapeUtility.GetCapabilities(invalidShape).validCombination);

            var diskCone = LightSourceShape.DefaultLocal(ELocalLightEmitter.Disk, ELocalLightDistribution.Cone);
            LightCapabilities diskConeCaps = LightShapeUtility.GetCapabilities(diskCone);
            Assert.IsTrue(diskConeCaps.validCombination);
            Assert.IsTrue(diskConeCaps.realtimeShading);
            Assert.IsTrue(diskConeCaps.realtimeShadow);
            Assert.IsFalse(diskConeCaps.baking);
            Assert.IsFalse(string.IsNullOrEmpty(diskConeCaps.bakeDisabledReason));
            Assert.IsTrue(diskConeCaps.supportsPlanarCookie);
            Assert.IsTrue(diskConeCaps.supports2DIes);

            var tube = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional);
            tube.sourceLength = 1.5f;
            LightCapabilities tubeCaps = LightShapeUtility.GetCapabilities(tube);
            Assert.IsFalse(tubeCaps.baking);
            Assert.IsFalse(string.IsNullOrEmpty(tubeCaps.bakeDisabledReason));

            Assert.AreEqual((ELocalLightEmitter.Rectangle, ELocalLightDistribution.Hemisphere),
                LightShapeUtility.NormalizeCombination(ELocalLightEmitter.Rectangle, ELocalLightDistribution.Cone, keepEmitter: true));
            Assert.AreEqual((ELocalLightEmitter.Disk, ELocalLightDistribution.Cone),
                LightShapeUtility.NormalizeCombination(ELocalLightEmitter.Disk, ELocalLightDistribution.Cone, keepEmitter: false));
        }

        [Test]
        public void DiskCone_PacksShiftedApexAndSetsNoBakeWithWarning()
        {
            var root = new GameObject("Rig");
            var child = new GameObject("DiskConeSpot");
            child.transform.SetParent(root.transform, false);
            Light light = child.AddComponent<Light>();
            try
            {
                light.lightmapBakeType = LightmapBakeType.Mixed;
                var data = child.AddComponent<InfinityAdditionalLightData>();
                var diskCone = LightSourceShape.DefaultLocal(ELocalLightEmitter.Disk, ELocalLightDistribution.Cone);
                diskCone.sourceRadius = 0.75f;
                data.SetShape(diskCone);
                data.spotAngle = 90f;
                data.innerSpotAngle = 30f;
                data.range = 12f;

                Assert.AreEqual(LightType.Rectangle, light.type);
                Assert.IsTrue(VisibleLightTestUtility.Pack(VisibleLightTestUtility.FromLight(light), data, 0, Vector3.zero, out LightRecord record));
                Assert.AreEqual(LightRecordFlags.Planar | LightRecordFlags.SpotCone, record.flags & (LightRecordFlags.Planar | LightRecordFlags.SpotCone));
                Assert.AreEqual(0.75f, record.shape.y, 1e-4f, "90-degree cone from a 0.75m disk has apex 0.75m behind the disk.");
                Assert.AreEqual(Mathf.Cos(45f * Mathf.Deg2Rad), record.forward.w, 1e-5f);

                UnityEngine.TestTools.LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(@"Rig/DiskConeSpot.*NoBake"));
                var spotGo = new GameObject("BakeableSpot");
                try
                {
                    Light spotLight = spotGo.AddComponent<Light>();
                    spotLight.lightmapBakeType = LightmapBakeType.Baked;
                    var spotData = spotGo.AddComponent<InfinityAdditionalLightData>();
                    spotData.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Cone));
                    spotData.color = Color.red;
                    spotData.intensity = 42f;
                    using var output = new Unity.Collections.NativeArray<UnityEngine.Experimental.GlobalIllumination.LightDataGI>(2, Unity.Collections.Allocator.Temp);
                    InfinityLightmapperDelegate.Delegate(new[] { spotLight, light }, output);
                    Assert.AreEqual(UnityEngine.Experimental.GlobalIllumination.LightMode.Baked, output[0].mode);
                    Assert.AreEqual(UnityEngine.Experimental.GlobalIllumination.LightMode.Unknown, output[1].mode);
                    Assert.AreEqual(0f, output[1].range, "InitNoBake slot must not leak preceding light fields.");
                }
                finally
                {
                    Object.DestroyImmediate(spotGo);
                }
            }
            finally
            {
                Undo.FlushUndoRecordObjects();
                Undo.ClearAll();
                Object.DestroyImmediate(root);
            }
        }

        [Test, Category("LightInspector")]
        public void ShapeEdit_MixedOrBakedToRealtimeOnly_PromptsAndAppliesAtomically()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.NewLight(LightType.Point);
                light.lightmapBakeType = LightmapBakeType.Mixed;
                var data = light.gameObject.AddComponent<InfinityAdditionalLightData>();
                Light[] lights = { light };
                InfinityAdditionalLightData[] lightData = { data };

                using (var serialized = new SerializedObject(data))
                {
                    SerializedProperty length = serialized.FindProperty("m_Shape.sourceLength");
                    length.floatValue = 1.5f;
                    bool declined = InfinityLightEditorTransactions.ApplyShapeProperty(lights, lightData, length, _ => false);
                    Assert.IsFalse(declined);
                    Assert.AreEqual(0.0f, data.shape.sourceLength, "A declined edit rolls the component back.");
                    Assert.AreEqual(LightmapBakeType.Mixed, light.lightmapBakeType);
                    Assert.AreEqual(LightType.Point, light.type);

                    length = serialized.FindProperty("m_Shape.sourceLength");
                    length.floatValue = 1.5f;
                    bool accepted = InfinityLightEditorTransactions.ApplyShapeProperty(lights, lightData, length, _ => true);
                    Assert.IsTrue(accepted);
                }
                Assert.AreEqual(LightmapBakeType.Realtime, light.lightmapBakeType);
                Assert.AreEqual(LightType.Tube, light.type);
                Assert.AreEqual(1.5f, data.shape.sourceLength, 1e-5f);

                Undo.PerformUndo();
                Assert.AreEqual(0.0f, data.shape.sourceLength);
                Assert.AreEqual(LightmapBakeType.Mixed, light.lightmapBakeType);
                Assert.AreEqual(LightType.Point, light.type);
            }
        }

        [Test]
        public void PyramidTangents_SpotAngleSpansTheLongerSide()
        {
            Vector2 wide = LightShapeUtility.PyramidTangents(90, 2);
            Assert.AreEqual(1.0f, wide.x, 1e-4f);
            Assert.AreEqual(0.5f, wide.y, 1e-4f);
            Vector2 tall = LightShapeUtility.PyramidTangents(90, 0.5f);
            Assert.AreEqual(0.5f, tall.x, 1e-4f);
            Assert.AreEqual(1.0f, tall.y, 1e-4f);
        }

        [Test, Category("LightInspector")]
        public void DisplayUnitSwitch_PreservesCanonicalIntensityAndSupportsUndo()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light sphere = fixture.NewLight(LightType.Point);
                var sphereData = sphere.gameObject.AddComponent<InfinityAdditionalLightData>();
                var sphereShape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional);
                sphereShape.sourceRadius = 0.5f;
                sphereData.SetShape(sphereShape);
                sphereData.intensity = 120f;
                sphereData.lightUnit = LightUnit.Candela;

                Light rect = fixture.NewLight(LightType.Rectangle);
                var rectData = rect.gameObject.AddComponent<InfinityAdditionalLightData>();
                var rectShape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Rectangle, ELocalLightDistribution.Hemisphere);
                rectShape.sourceWidth = 2f;
                rectShape.sourceHeight = 1f;
                rectData.SetShape(rectShape);
                rectData.intensity = 50f;
                rectData.lightUnit = LightUnit.Nits;

                InfinityLightEditorTransactions.ApplyDisplayUnit(
                    new[] { sphere, rect },
                    new[] { sphereData, rectData },
                    LightUnit.Lumen);

                Assert.AreEqual(LightUnit.Lumen, sphereData.lightUnit);
                Assert.AreEqual(LightUnit.Lumen, rectData.lightUnit);
                Assert.AreEqual(LightUnit.Lumen, sphere.lightUnit, "The unit is mirrored into the native Light.");
                Assert.AreEqual(LightUnit.Lumen, rect.lightUnit, "The unit is mirrored into the native Light.");
                Assert.AreEqual(120f, sphereData.intensity, 1e-6f);
                Assert.AreEqual(50f, rectData.intensity, 1e-6f);
                Assert.AreEqual(120f, sphere.intensity, 1e-6f);
                Assert.AreEqual(50f, rect.intensity, 1e-6f);

                Undo.PerformUndo();
                Assert.AreEqual(LightUnit.Candela, sphereData.lightUnit);
                Assert.AreEqual(LightUnit.Nits, rectData.lightUnit);
                Assert.AreEqual(LightUnit.Candela, sphere.lightUnit);
                Assert.AreEqual(LightUnit.Nits, rect.lightUnit);
                Assert.AreEqual(120f, sphereData.intensity, 1e-6f);
                Assert.AreEqual(50f, rectData.intensity, 1e-6f);

                Undo.PerformRedo();
                Assert.AreEqual(LightUnit.Lumen, sphereData.lightUnit);
                Assert.AreEqual(LightUnit.Lumen, rectData.lightUnit);
                Assert.AreEqual(LightUnit.Lumen, sphere.lightUnit);
                Assert.AreEqual(LightUnit.Lumen, rect.lightUnit);
            }
        }

        [Test, Category("LightInspector")]
        public void DisplayIntensityEdit_ConvertsPhotometricallyAcrossUnitsAndSupportsUndo()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light rect = fixture.NewLight(LightType.Rectangle);
                var rectData = rect.gameObject.AddComponent<InfinityAdditionalLightData>();
                var rectShape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Rectangle, ELocalLightDistribution.Hemisphere);
                rectShape.sourceWidth = 2f;
                rectShape.sourceHeight = 1.5f;
                rectData.SetShape(rectShape);
                rectData.intensity = 10f;
                rectData.lightUnit = LightUnit.Lumen;

                Light sphere = fixture.NewLight(LightType.Point);
                var sphereData = sphere.gameObject.AddComponent<InfinityAdditionalLightData>();
                var sphereShape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional);
                sphereShape.sourceRadius = 0.4f;
                sphereData.SetShape(sphereShape);
                sphereData.intensity = 10f;
                sphereData.lightUnit = LightUnit.Lumen;

                InfinityLightEditorTransactions.ApplyDisplayIntensity(
                    new[] { rect, sphere },
                    new[] { rectData, sphereData },
                    100f * Mathf.PI,
                    LightUnit.Lumen);

                float expectedRectNits = (100f * Mathf.PI) / (3f * Mathf.PI);
                float expectedSphereCandela = (100f * Mathf.PI) / (4f * Mathf.PI);
                Assert.AreEqual(expectedRectNits, rectData.intensity, 1e-3f);
                Assert.AreEqual(expectedSphereCandela, sphereData.intensity, 1e-3f);
                Assert.AreEqual(rectData.intensity, rect.intensity, "The canonical intensity is mirrored into the native Light.");
                Assert.AreEqual(sphereData.intensity, sphere.intensity, "The canonical intensity is mirrored into the native Light.");

                Undo.PerformUndo();
                Assert.AreEqual(10f, rectData.intensity, 1e-6f);
                Assert.AreEqual(10f, sphereData.intensity, 1e-6f);
                Assert.AreEqual(10f, rect.intensity, 1e-6f);
                Assert.AreEqual(10f, sphere.intensity, 1e-6f);

                Undo.PerformRedo();
                Assert.AreEqual(expectedRectNits, rectData.intensity, 1e-3f);
                Assert.AreEqual(expectedSphereCandela, sphereData.intensity, 1e-3f);
                Assert.AreEqual(rectData.intensity, rect.intensity);
                Assert.AreEqual(sphereData.intensity, sphere.intensity);
            }
        }

        [Test, Category("LightInspector")]
        public void ShapeAndSpotAngleEdits_RespectIntensityEditModeAndUndo()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light cone = fixture.NewLight(LightType.Spot);
                var coneData = cone.gameObject.AddComponent<InfinityAdditionalLightData>();
                coneData.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Cone));
                coneData.intensityEditMode = ELightIntensityEditMode.PreserveFlux;
                coneData.intensity = 100f;
                coneData.spotAngle = 60f;
                coneData.innerSpotAngle = 20f;
                float initialFlux = LightIntensityUtility.ToDisplayIntensity(coneData, coneData.shape, LightUnit.Lumen);

                InfinityLightEditorTransactions.ApplySpotAngles(new[] { cone }, new[] { coneData }, 90f, 30f);

                float editedFlux = LightIntensityUtility.ToDisplayIntensity(coneData, coneData.shape, LightUnit.Lumen);
                Assert.AreEqual(90f, coneData.spotAngle, 1e-5f);
                Assert.AreEqual(30f, coneData.innerSpotAngle, 1e-5f);
                Assert.AreEqual(90f, cone.spotAngle, 1e-5f, "The angles are mirrored into the native Light.");
                Assert.AreEqual(30f, cone.innerSpotAngle, 1e-5f, "The angles are mirrored into the native Light.");
                Assert.AreEqual(initialFlux, editedFlux, initialFlux * 1e-4f);

                Undo.PerformUndo();
                Assert.AreEqual(60f, coneData.spotAngle, 1e-5f);
                Assert.AreEqual(20f, coneData.innerSpotAngle, 1e-5f);
                Assert.AreEqual(100f, coneData.intensity, 1e-4f);
                Assert.AreEqual(60f, cone.spotAngle, 1e-5f);
                Assert.AreEqual(100f, cone.intensity, 1e-4f);

                // Scene edit radius change in PhysicallyBased keeps surface luminance: the candela intensity scales with
                // the projected area and reverts cleanly.
                Light sphere = fixture.NewLight(LightType.Point);
                var sphereData = sphere.gameObject.AddComponent<InfinityAdditionalLightData>();
                var smallSphere = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional);
                smallSphere.sourceRadius = 0.2f;
                sphereData.SetShape(smallSphere);
                sphereData.intensityEditMode = ELightIntensityEditMode.PhysicallyBased;
                sphereData.intensity = 40f;
                var largeSphere = smallSphere;
                largeSphere.sourceRadius = 0.4f;

                Assert.IsTrue(InfinityLightEditorTransactions.ApplySceneEdit(sphere, sphereData, largeSphere, sphereData.range, sphereData.spotAngle));
                Assert.AreEqual(160f, sphereData.intensity, 1e-3f);
                Assert.AreEqual(160f, sphere.intensity, 1e-3f);

                Undo.PerformUndo();
                Assert.AreEqual(0.2f, sphereData.shape.sourceRadius, 1e-5f);
                Assert.AreEqual(40f, sphereData.intensity, 1e-4f);
                Assert.AreEqual(40f, sphere.intensity, 1e-4f);
            }
        }

        [Test, Category("LightInspector")]
        public void SceneEdit_MixedToRealtimeOnly_PromptsAndSwitchesAtomically()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.NewLight(LightType.Point);
                light.lightmapBakeType = LightmapBakeType.Baked;
                var data = light.gameObject.AddComponent<InfinityAdditionalLightData>();
                LightSourceShape previous = data.shape;
                LightSourceShape next = previous;
                next.sourceLength = 2.0f;
                float originalRange = data.range;

                bool declined = InfinityLightEditorTransactions.ApplySceneEdit(light, data, next, originalRange, data.spotAngle, _ => false);
                Assert.IsFalse(declined);
                Assert.AreEqual(previous, data.shape);
                Assert.AreEqual(LightmapBakeType.Baked, light.lightmapBakeType);
                Assert.AreEqual(LightType.Point, light.type);

                bool accepted = InfinityLightEditorTransactions.ApplySceneEdit(light, data, next, originalRange + 2f, data.spotAngle, _ => true);
                Assert.IsTrue(accepted);
                Assert.AreEqual(LightmapBakeType.Realtime, light.lightmapBakeType);
                Assert.AreEqual(LightType.Tube, light.type);
                Assert.AreEqual(2.0f, data.shape.sourceLength, 1e-5f);
                Assert.AreEqual(originalRange + 2f, data.range);
                Assert.AreEqual(originalRange + 2f, light.range);

                Undo.PerformUndo();
                Assert.AreEqual(previous, data.shape);
                Assert.AreEqual(originalRange, data.range);
                Assert.AreEqual(LightmapBakeType.Baked, light.lightmapBakeType);
                Assert.AreEqual(LightType.Point, light.type);
            }
        }

        [Test, Category("LightInspector")]
        public void AdditionalLightDataEditor_LeavesExpandedBodyEmpty()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.NewLight(LightType.Point);
                InfinityAdditionalLightData data = light.gameObject.AddComponent<InfinityAdditionalLightData>();
                var editor = UnityEditor.Editor.CreateEditor(data);
                try
                {
                    Assert.AreEqual("InfinityAdditionalLightDataEditor", editor.GetType().Name);
                    Assert.DoesNotThrow(() => editor.OnInspectorGUI());
                }
                finally
                {
                    Object.DestroyImmediate(editor);
                }
            }
        }

        [Test, Category("LightInspector")]
        public void InfinityLightEditor_RendersAllShapesAndMultiSelectionWithoutLazyCreation()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light plainSpot = fixture.NewLight(LightType.Spot);
                Light diskCone = fixture.NewLight(LightType.Rectangle);
                var diskConeData = diskCone.gameObject.AddComponent<InfinityAdditionalLightData>();
                var diskConeShape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Disk, ELocalLightDistribution.Cone);
                diskConeShape.sourceRadius = 0.4f;
                diskConeData.SetShape(diskConeShape);

                Light boxLight = fixture.NewLight(LightType.Box);
                var boxData = boxLight.gameObject.AddComponent<InfinityAdditionalLightData>();
                var boxShape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.ParallelBox);
                boxShape.boxSize = new Vector2(1.5f, 0.8f);
                boxData.SetShape(boxShape);

                Light tubeLight = fixture.NewLight(LightType.Tube);
                var tubeData = tubeLight.gameObject.AddComponent<InfinityAdditionalLightData>();
                var tubeShape = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional);
                tubeShape.sourceRadius = 0.1f;
                tubeShape.sourceLength = 1.2f;
                tubeData.SetShape(tubeShape);

                Light directional = fixture.NewLight(LightType.Directional);
                var directionalData = directional.gameObject.AddComponent<InfinityAdditionalLightData>();
                directionalData.SetShape(LightSourceShape.DefaultDirectional());

                Object[] selections = { plainSpot, diskCone, boxLight, tubeLight, directional };
                foreach (Object single in selections)
                    DrawEditorHostPass(new[] { single }, 420f);
                foreach (Object single in selections)
                    DrawEditorHostPass(new[] { single }, 260f);

                // A selection with a Light without the component shows the Add Infinity Light Data warning.
                DrawEditorHostPass(new Object[] { plainSpot, diskCone }, 420f);
                DrawEditorHostPass(new Object[] { tubeLight, boxLight }, 260f);

                // Zero-size PCSS and mixed Cast Shadows multi-selection render without exceptions.
                boxData.castShadows = true;
                boxData.shadowFilter = EShadowFilter.PCSS;
                directionalData.castShadows = false;
                DrawEditorHostPass(new Object[] { boxLight }, 360f);
                DrawEditorHostPass(new Object[] { boxLight, directional }, 360f);

                Assert.IsNull(LightDataOf(plainSpot),
                    "Inspecting a plain Unity Light must never lazily add InfinityAdditionalLightData.");
            }
        }

        [Test, Category("LightInspector")]
        public void DragCoalescing_MergesSameControlAndSplitsAfterReleaseOrInterveningEdit()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.NewLight(LightType.Spot);
                var data = light.gameObject.AddComponent<InfinityAdditionalLightData>();
                data.SetShape(LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Cone));
                data.intensity = 100f;
                data.spotAngle = 40f;
                data.innerSpotAngle = 20f;
                Light[] lights = { light };
                InfinityAdditionalLightData[] lightData = { data };

                int previousHotControl = GUIUtility.hotControl;
                try
                {
                    Undo.IncrementCurrentGroup();
                    // First drag on control 4242: two consecutive steps must coalesce into one Undo group.
                    GUIUtility.hotControl = 4242;
                    InfinityLightEditorTransactions.SyncDragState();
                    InfinityLightEditorTransactions.ApplyDisplayIntensity(lights, lightData, 150f, LightUnit.Candela, mergeDrag: true);
                    int dragGroup = Undo.GetCurrentGroup();
                    InfinityLightEditorTransactions.ApplyDisplayIntensity(lights, lightData, 220f, LightUnit.Candela, mergeDrag: true);
                    Assert.AreEqual(dragGroup, Undo.GetCurrentGroup(), "Consecutive drag steps on the same hotControl must share one Undo group.");
                    Assert.AreEqual(220f, data.intensity, 1e-4f);
                    Assert.AreEqual(220f, light.intensity, 1e-4f);

                    // Releasing the mouse clears hotControl; next drag on the exact same control ID must get a new group.
                    GUIUtility.hotControl = 0;
                    InfinityLightEditorTransactions.SyncDragState();
                    GUIUtility.hotControl = 4242;
                    InfinityLightEditorTransactions.ApplyDisplayIntensity(lights, lightData, 310f, LightUnit.Candela, mergeDrag: true);
                    int secondDragGroup = Undo.GetCurrentGroup();
                    Assert.Greater(secondDragGroup, dragGroup, "A second drag on the same control ID after release must start a new Undo group.");

                    // An intervening Undo group (e.g., native Inspector edit) also splits subsequent drag updates.
                    Undo.IncrementCurrentGroup();
                    InfinityLightEditorTransactions.ApplyDisplayIntensity(lights, lightData, 450f, LightUnit.Candela, mergeDrag: true);
                    Assert.Greater(Undo.GetCurrentGroup(), secondDragGroup, "An intervening Undo group must split drag coalescing.");

                    // End the active drag (hotControl == 0) before invoking Unity's Undo stack.
                    GUIUtility.hotControl = 0;
                    InfinityLightEditorTransactions.SyncDragState();
                    Undo.PerformUndo();
                    Assert.AreEqual(310f, data.intensity, 1e-4f);
                    Undo.PerformUndo();
                    Assert.AreEqual(220f, data.intensity, 1e-4f);
                    Undo.PerformUndo();
                    Assert.AreEqual(100f, data.intensity, 1e-4f);
                    Assert.AreEqual(100f, light.intensity, 1e-4f);
                }
                finally
                {
                    GUIUtility.hotControl = previousHotControl;
                    InfinityLightEditorTransactions.SyncDragState();
                }
            }
        }

        [Test]
        public void HasPCSSSize_MatchesEmitterGeometryAcrossAllShapes()
        {
            var sun = LightSourceShape.DefaultDirectional();
            Assert.IsTrue(LightShapeUtility.HasPCSSSize(sun));
            sun.sourceAngle = 0f;
            Assert.IsFalse(LightShapeUtility.HasPCSSSize(sun));

            var point = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Omnidirectional);
            Assert.IsFalse(LightShapeUtility.HasPCSSSize(point));
            var sphere = point;
            sphere.sourceRadius = 0.2f;
            Assert.IsTrue(LightShapeUtility.HasPCSSSize(sphere));
            var line = point;
            line.sourceLength = 1.0f;
            Assert.IsTrue(LightShapeUtility.HasPCSSSize(line));
            var tube = point;
            tube.sourceRadius = 0.1f;
            tube.sourceLength = 1.0f;
            Assert.IsTrue(LightShapeUtility.HasPCSSSize(tube));

            var cone = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Cone);
            Assert.IsFalse(LightShapeUtility.HasPCSSSize(cone));
            cone.sourceRadius = 0.15f;
            Assert.IsTrue(LightShapeUtility.HasPCSSSize(cone));

            var pyramid = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.Pyramid);
            Assert.IsFalse(LightShapeUtility.HasPCSSSize(pyramid));
            pyramid.sourceRadius = 0.15f;
            Assert.IsTrue(LightShapeUtility.HasPCSSSize(pyramid));

            var box = LightSourceShape.DefaultLocal(ELocalLightEmitter.Round, ELocalLightDistribution.ParallelBox);
            Assert.IsFalse(LightShapeUtility.HasPCSSSize(box));

            var rect = LightSourceShape.DefaultLocal(ELocalLightEmitter.Rectangle, ELocalLightDistribution.Hemisphere);
            Assert.IsTrue(LightShapeUtility.HasPCSSSize(rect));

            var disk = LightSourceShape.DefaultLocal(ELocalLightEmitter.Disk, ELocalLightDistribution.Hemisphere);
            Assert.IsTrue(LightShapeUtility.HasPCSSSize(disk));

            var diskCone = LightSourceShape.DefaultLocal(ELocalLightEmitter.Disk, ELocalLightDistribution.Cone);
            Assert.IsTrue(LightShapeUtility.HasPCSSSize(diskCone));
        }

        [Test, Category("LightInspector")]
        public void ShadowFilter_RemainsIndependentOfCastShadows()
        {
            using (var fixture = new LightInspectorFixture())
            {
                Light light = fixture.NewLight(LightType.Spot);
                var data = light.gameObject.AddComponent<InfinityAdditionalLightData>();
                data.shadowFilter = EShadowFilter.EVSM;

                foreach (bool castShadows in new[] { false, true, false })
                {
                    data.castShadows = castShadows;
                    var visible = VisibleLightTestUtility.FromLight(light);
                    Assert.IsTrue(VisibleLightTestUtility.Pack(visible, data, 0, Vector3.zero, out LightRecord record));
                    Assert.AreEqual((int)EShadowFilter.EVSM, record.shadowFilter);
                    Assert.AreEqual(EShadowFilter.EVSM, data.shadowFilter);
                }
            }
        }

        private static void DrawEditorHostPass(Object[] targets, float width)
        {
            var host = ScriptableObject.CreateInstance<InspectorLayoutTestWindow>();
            var editor = UnityEditor.Editor.CreateEditor(targets);
            try
            {
                Assert.IsInstanceOf<InfinityLightEditor>(editor);
                host.editor = editor;
                host.minSize = new Vector2(width, 400f);
                host.maxSize = new Vector2(width, 400f);
                host.position = new Rect(120f, 120f, width, 400f);
                host.ShowUtility();
                host.SendEvent(new Event { type = EventType.Layout });
                host.SendEvent(new Event { type = EventType.Repaint });
                Assert.Greater(host.drawCount, 0, $"Inspector OnGUI did not execute at width {width}");
                Assert.IsNull(host.caughtException, $"Inspector GUI threw at width {width}: {host.caughtException}");
            }
            finally
            {
                if (editor) Object.DestroyImmediate(editor);
                if (host) host.Close();
            }
        }

        private sealed class InspectorLayoutTestWindow : EditorWindow
        {
            [System.NonSerialized] public UnityEditor.Editor editor;
            [System.NonSerialized] public System.Exception caughtException;
            [System.NonSerialized] public int drawCount;

            private void OnGUI()
            {
                drawCount++;
                try
                {
                    editor?.OnInspectorGUI();
                }
                catch (System.Exception ex)
                {
                    if (!(ex is ExitGUIException))
                        caughtException = ex;
                }
            }
        }
    }
}
