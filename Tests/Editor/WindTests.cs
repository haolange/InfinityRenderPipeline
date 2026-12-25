using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Rendering.MaterialPipeline;
using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // The scene wind (WindModule: zone selection, the previous frame's wind, the record), the Wind feature's
    // displacement bound on materials, and the deformation the shaders apply.
    public class WindTests
    {
        private static (GameObject go, WindZone zone) CreateZone(string name, WindZoneMode mode, float strength, Vector3 position)
        {
            var go = new GameObject(name);
            go.transform.position = position;
            WindZone zone = go.AddComponent<WindZone>();
            zone.mode = mode;
            zone.windMain = strength;
            zone.radius = 10.0f;
            InfinityAdditionalWindZoneData.GetOrCreate(zone, false);
            return (go, zone);
        }

        // The module reads every registered zone: zones of the open scenes would take part in the selection.
        private static void AssumeNoOtherWindZones()
        {
            Assume.That(InfinityAdditionalWindZoneData.s_Registry.count, Is.Zero, "Close the scenes that hold wind zones.");
        }

        [Test]
        public void Module_BlowsTheStrongestDirectionalZone_AndTheFourStrongestSphericalZones()
        {
            AssumeNoOtherWindZones();
            var module = new WindModule();
            var objects = new GameObject[7];
            try
            {
                objects[0] = CreateZone("Weak", WindZoneMode.Directional, 1.0f, Vector3.zero).go;
                objects[1] = CreateZone("Strong", WindZoneMode.Directional, 2.0f, Vector3.zero).go;
                objects[1].transform.rotation = Quaternion.LookRotation(Vector3.right);
                for (int i = 0; i < 5; ++i)
                {
                    objects[2 + i] = CreateZone("Sphere" + i, WindZoneMode.Spherical, 1.0f + i, new Vector3(i, 0, 0)).go;
                }
                module.Prepare();
                module.Commit();
                module.Update(1, 0.5);
                WindUniform record = module.ResolveUniform();

                Assert.That(record.directional.x, Is.EqualTo(2.0f).Within(1e-5f), "the strongest directional zone, blowing along its forward axis");
                Assert.That(record.directional.z, Is.EqualTo(0.0f).Within(1e-5f));
                Assert.AreEqual(4.0f, record.counts.x, "at most four spherical zones");
                // By strength: 5, 4, 3, 2; the weakest (1) is left out.
                Assert.AreEqual(5.0f, record.sphereParameters0.x);
                Assert.AreEqual(4.0f, record.sphereParameters1.x);
                Assert.AreEqual(3.0f, record.sphereParameters2.x);
                Assert.AreEqual(2.0f, record.sphereParameters3.x);
                Assert.AreEqual(new Vector4(4, 0, 0, 10), record.sphere0);
                Assert.That(record.sphereWaveNumbers.x, Is.EqualTo(2.0f * Mathf.PI / 20.0f).Within(1e-5f), "the default 20 m gust wavelength");
                Assert.AreEqual(0.5f, record.parameters.w, "the time");

                // A disabled zone leaves the wind.
                objects[1].SetActive(false);
                module.Prepare();
                module.Commit();
                module.Update(2, 1.0);
                Assert.That(module.ResolveUniform().directional.z, Is.EqualTo(1.0f).Within(1e-5f), "the remaining directional zone blows along +Z");
            }
            finally
            {
                foreach (GameObject go in objects)
                {
                    Object.DestroyImmediate(go);
                }
            }
        }

        [Test]
        public void Module_KeepsTheCommittedWindAsThePreviousFrame_AndWrapsTheTime()
        {
            AssumeNoOtherWindZones();
            var module = new WindModule();
            (GameObject go, WindZone zone) = CreateZone("Zone", WindZoneMode.Directional, 1.0f, Vector3.zero);
            try
            {
                module.Prepare();
                module.Commit();
                module.Update(1, 1.0);
                Assert.AreEqual(module.ResolveUniform().directional, module.ResolveUniform().previousDirectional, "the first frame has no other wind before it");
                module.CommitFrame();

                zone.windMain = 3.0f;
                module.Update(2, 2.0);
                WindUniform second = module.ResolveUniform();
                Assert.AreEqual(1.0f, second.previousParameters.w, "the committed frame's time");
                Assert.That(((Vector3)second.previousDirectional).magnitude, Is.EqualTo(1.0f).Within(1e-5f));
                Assert.That(((Vector3)second.directional).magnitude, Is.EqualTo(3.0f).Within(1e-5f));
                // Another render call of the same frame keeps the frame's wind.
                module.Update(2, 2.5);
                Assert.AreEqual(second.parameters, module.ResolveUniform().parameters);

                // A rolled-back frame commits nothing: the next frame's previous wind is still the first frame's.
                module.RollbackPending();
                module.Update(3, 3.0);
                Assert.AreEqual(1.0f, module.ResolveUniform().previousParameters.w);
                module.CommitFrame();

                module.Update(4, WindModule.TimeWrap + 1.5);
                Assert.AreEqual(1.5f, module.ResolveUniform().parameters.w, "the time wraps");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void WindMaterial_DeclaresItsDisplacement_AndAsksForMotionVectorsEveryFrame()
        {
            var material = new Material(Shader.Find("InfinityPipeline/Surface"));
            try
            {
                material.SetFloat("_WindMaxDisplacement", 2.0f);
                MaterialRouteUtility.ApplyPassState(material);
                Assert.AreEqual(0.0f, MaterialRouteUtility.ReadMeshDisplacement(material), "the Wind feature is off");
                Assert.IsFalse(MaterialRouteUtility.DisplacesVertices(material));
                Assert.AreEqual("", material.GetTag("AlwaysRenderMotionVectors", false));

                material.EnableKeyword("_WIND");
                MaterialRouteUtility.ApplyPassState(material);
                Assert.AreEqual(2.0f, MaterialRouteUtility.ReadMeshDisplacement(material));
                Assert.IsTrue(MaterialRouteUtility.DisplacesVertices(material));
                Assert.AreEqual("true", material.GetTag("AlwaysRenderMotionVectors", false));

                // A bound is meters: a negative or non-finite one is raised before anything is written.
                material.SetFloat("_WindMaxDisplacement", -1.0f);
                Assert.Throws<System.InvalidOperationException>(() => MaterialRouteUtility.ApplyPassState(material));
                material.SetFloat("_WindMaxDisplacement", float.NaN);
                Assert.Throws<System.InvalidOperationException>(() => MaterialRouteUtility.ApplyPassState(material));
                Assert.AreEqual("true", material.GetTag("AlwaysRenderMotionVectors", false), "a refused update wrote nothing");
                material.SetFloat("_WindMaxDisplacement", 2.0f);

                material.DisableKeyword("_WIND");
                MaterialRouteUtility.ApplyPassState(material);
                Assert.AreEqual(0.0f, MaterialRouteUtility.ReadMeshDisplacement(material));
                Assert.AreEqual("", material.GetTag("AlwaysRenderMotionVectors", false));
            }
            finally
            {
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void Deformation_LeansTheTrunkKeepingItsLength_AndClampsToTheMaximum()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Compute and asynchronous readback required.");
            }
            const string ShaderPath = "Packages/com.infinity.render-pipeline/Tests/Editor/Shaders/Compute_WindDeformationContract.compute";
            ComputeShader shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath);
            Assert.IsNotNull(shader, "Compute_WindDeformationContract.compute not found.");
            int kernel = shader.FindKernel("WindDeformationContract");

            // Wind of strength 1 along +X without gusts or turbulence; the previous frame had none.
            var record = new WindUniform { directional = new Vector4(1, 0, 0, 0), parameters = new Vector4(0, 0, 0, 0.25f) };
            using var wind = new UniformBinding<WindUniform>(record);
            using var results = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, 16);
            shader.SetFloat("_WindTrunkBend", 0.5f);
            shader.SetFloat("_WindTrunkHeight", 4.0f);
            shader.SetFloat("_WindBranchAmplitude", 10.0f);
            shader.SetFloat("_WindBranchFrequency", 1.0f);
            shader.SetFloat("_WindLeafAmplitude", 10.0f);
            shader.SetFloat("_WindLeafFrequency", 6.0f);
            shader.SetFloat("_WindMaxDisplacement", 0.75f);
            shader.SetBuffer(kernel, "UAV_WindResults", results);
            shader.Dispatch(kernel, 1, 1, 1);

            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(results);
            request.WaitForCompletion();
            Assert.IsFalse(request.hasError);
            NativeArray<Vector4> data = request.GetData<Vector4>();
            var pivot = new Vector3(10, 0, 5);
            Assert.That(Vector3.Distance(data[0], pivot), Is.LessThan(1e-5f), "the pivot stays");
            // Lean (0.5, 0, 0) at the trunk height: (0.5, 4) renormalized to 4 m.
            Assert.That(data[1].w, Is.EqualTo(4.0f).Within(1e-4f), "the trunk keeps its length");
            Assert.That(data[1].x - pivot.x, Is.EqualTo(0.5f * 4.0f / Mathf.Sqrt(16.25f)).Within(1e-4f), "and leans with the wind");
            Assert.That(data[1].z, Is.EqualTo(pivot.z).Within(1e-5f));
            Assert.That(data[2].w, Is.LessThanOrEqualTo(0.75f + 1e-4f), "the displacement is clamped");
            Assert.That(data[2].w, Is.GreaterThan(0.5f), "large amplitudes reach the clamp");
            Assert.That(Vector3.Distance(data[3], pivot + new Vector3(0, 4, 0)), Is.LessThan(1e-5f), "no previous wind, no previous deformation");
        }
    }
}
