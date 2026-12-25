using System;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Component;
using InfinityTech.Core;
using InfinityTech.Rendering;
using InfinityTech.Rendering.Decal;
using InfinityTech.Rendering.Reflection;
using InfinityTech.Rendering.Spatial;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class ReflectionAndDecalTests
    {
        [Test]
        public void ReflectionExtension_OrientedBoxAndIndependentProxySettings_PreserveValues()
        {
            var go = new GameObject("ProbeExt");
            var probe = go.AddComponent<ReflectionProbe>();
            var ext = go.AddComponent<InfinityAdditionalReflectionProbeData>();
            var rasterGo = new GameObject("RasterReflection");
            var rasterVol = rasterGo.AddComponent<InfinityRasterReflectionVolume>();
            try
            {
                ext.influence = EReflectionProbeInfluence.OrientedBox;
                ext.projectionProxy = EReflectionProjectionProxy.Sphere;
                ext.projectionSphereRadius = 7.5f;
                ext.useCustomCaptureOrigin = true;
                ext.captureOriginOffset = new Vector3(1.0f, 2.0f, -0.5f);
                Assert.AreEqual(EReflectionProbeInfluence.OrientedBox, ext.influence);
                Assert.AreEqual(EReflectionProjectionProxy.Sphere, ext.projectionProxy);
                Assert.AreEqual(7.5f, ext.projectionSphereRadius, 1e-4f);
                Assert.IsTrue(ext.useCustomCaptureOrigin);

                rasterVol.drawOrder = 3;
                rasterVol.blendDistance = 0.4f;
                Assert.AreEqual(3, rasterVol.drawOrder);
                Assert.IsNotNull(probe);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(rasterGo);
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void DecalContext_SplitsModes_AndBuildsZeroGcClusters()
        {
            var table = new SceneTable<DecalComponent>();
            var registry = new ComponentRegistry<DecalComponent>();

            var goA = new GameObject("Decal_DBuffer");
            var decalA = goA.AddComponent<DecalComponent>();
            decalA.executionMode = EDecalExecutionMode.Drawn;
            goA.GetComponent<MeshRenderer>().sharedMaterial = DecalMaterial(0);

            var goB = new GameObject("Decal_Direct");
            var decalB = goB.AddComponent<DecalComponent>();
            decalB.executionMode = EDecalExecutionMode.Drawn;
            goB.GetComponent<MeshRenderer>().sharedMaterial = DecalMaterial(1);

            // Both clustered decals share one material, whose look is read once per camera.
            Material clusteredMaterial = DecalMaterial(0);
            var goC1 = new GameObject("Decal_Cluster_LowOrder");
            goC1.transform.position = new Vector3(0, 0, 10);
            goC1.transform.localScale = new Vector3(4, 4, 4);
            var decalC1 = goC1.AddComponent<DecalComponent>();
            decalC1.executionMode = EDecalExecutionMode.Clustered;
            decalC1.drawOrder = 5;
            goC1.GetComponent<MeshRenderer>().sharedMaterial = clusteredMaterial;

            var goC2 = new GameObject("Decal_Cluster_HighOrder");
            goC2.transform.position = new Vector3(0, 0, 12);
            goC2.transform.localScale = new Vector3(4, 4, 4);
            var decalC2 = goC2.AddComponent<DecalComponent>();
            decalC2.executionMode = EDecalExecutionMode.Clustered;
            decalC2.drawOrder = 20;
            goC2.GetComponent<MeshRenderer>().sharedMaterial = clusteredMaterial;
            var pool = new ResourcePool();
            var textures = new DecalTextureArray(pool);

            var camGo = new GameObject("TestCam");
            camGo.transform.position = Vector3.zero;
            camGo.transform.rotation = Quaternion.identity;
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100.0f;
            cam.fieldOfView = 60.0f;

            try
            {
                registry.Register(1, decalA);
                registry.Register(2, decalB);
                registry.Register(3, decalC2); // Deliberately register high order first to verify drawOrder sorting.
                registry.Register(4, decalC1);
                table.Prepare(registry);
                table.Commit();

                using var ctx = new DecalContext();
                var screen = new int2(128, 128);
                textures.Configure(64, 4);
                ctx.Build(table, textures, cam, screen, 1);
                Assert.AreEqual(1, ctx.DBufferDecalCount);
                Assert.AreEqual(1, ctx.DirectDecalCount);
                Assert.AreEqual(2, ctx.ClusteredDecalCount);
                Assert.AreEqual(4, ctx.TotalDecalCount);

                // Warmup + verify zero GC allocations in steady state.
                ctx.Build(table, textures, cam, screen, 2);
                long before = GC.GetAllocatedBytesForCurrentThread();
                ctx.Build(table, textures, cam, screen, 3);
                long after = GC.GetAllocatedBytesForCurrentThread();
                Assert.AreEqual(0L, after - before, "Steady-state DecalContext.Build should not allocate managed memory.");
            }
            finally
            {
                textures.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(clusteredMaterial);
                Material materialA = goA.GetComponent<MeshRenderer>().sharedMaterial;
                Material materialB = goB.GetComponent<MeshRenderer>().sharedMaterial;
                UnityEngine.Object.DestroyImmediate(camGo);
                UnityEngine.Object.DestroyImmediate(goA);
                UnityEngine.Object.DestroyImmediate(goB);
                UnityEngine.Object.DestroyImmediate(materialA);
                UnityEngine.Object.DestroyImmediate(materialB);
                UnityEngine.Object.DestroyImmediate(goC1);
                UnityEngine.Object.DestroyImmediate(goC2);
            }
        }

        [Test]
        public void DecalTarget_EnablesOnlyTheMatchingPass()
        {
            Material material = DecalMaterial(0);
            try
            {
                Assert.IsTrue(material.GetShaderPassEnabled(DecalTargetUtility.DBufferPass));
                Assert.IsFalse(material.GetShaderPassEnabled(DecalTargetUtility.GBufferPass));
                material.SetFloat("_DecalTarget", 1);
                material.SetFloat("_DecalReplaceNormal", 1);
                DecalTargetUtility.ApplyPassState(material);
                Assert.IsFalse(material.GetShaderPassEnabled(DecalTargetUtility.DBufferPass));
                Assert.IsTrue(material.GetShaderPassEnabled(DecalTargetUtility.GBufferPass));
                Assert.IsTrue(material.GetShaderPassEnabled(DecalTargetUtility.ReplaceAPass));
                Assert.IsTrue(material.GetShaderPassEnabled(DecalTargetUtility.ReplaceBPass));
                Assert.AreEqual(15.0f, material.GetFloat("_DecalReplaceMaskA"), "every choice on: the whole sample");
                Assert.AreEqual(15.0f, material.GetFloat("_DecalReplaceMaskB"));

                // The replace writes only the channels the decal affects: A = base color RGB + roughness A,
                // B = normal RG + metallic B + specular level A.
                material.SetFloat("_AffectBaseColor", 0);
                DecalTargetUtility.ApplyPassState(material);
                Assert.AreEqual((float)ColorWriteMask.Alpha, material.GetFloat("_DecalReplaceMaskA"));
                material.SetFloat("_AffectMaterial", 0);
                DecalTargetUtility.ApplyPassState(material);
                Assert.AreEqual(0.0f, material.GetFloat("_DecalReplaceMaskA"));
                Assert.AreEqual((float)(ColorWriteMask.Red | ColorWriteMask.Green), material.GetFloat("_DecalReplaceMaskB"));
                Assert.IsFalse(material.GetShaderPassEnabled(DecalTargetUtility.ReplaceAPass), "no GBuffer A channel affected");
                Assert.IsTrue(material.GetShaderPassEnabled(DecalTargetUtility.ReplaceBPass), "normal still affected on GBuffer B");
                material.SetFloat("_AffectNormal", 0);
                DecalTargetUtility.ApplyPassState(material);
                Assert.IsFalse(material.GetShaderPassEnabled(DecalTargetUtility.ReplaceAPass), "nothing affected, nothing replaced");
                Assert.IsFalse(material.GetShaderPassEnabled(DecalTargetUtility.ReplaceBPass), "nothing affected, nothing replaced");
                Assert.IsFalse(DecalTargetUtility.ClipReplaces(material));
            }
            finally { UnityEngine.Object.DestroyImmediate(material); }
        }

        private static Material DecalMaterial(int target)
        {
            Shader shader = Shader.Find("InfinityPipeline/Decal");
            Assert.NotNull(shader);
            var material = new Material(shader);
            material.SetFloat("_DecalTarget", target);
            DecalTargetUtility.ApplyPassState(material);
            return material;
        }

        [Test]
        public void ClusteredDecalsGpuContract_RespectsDrawOrderAndRenderingLayerMask()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Compute and asynchronous readback required.");

            const string ShaderPath = "Packages/com.infinity.render-pipeline/Tests/Editor/Shaders/Compute_DecalClusterContract.compute";
            ComputeShader shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath);
            Assert.IsNotNull(shader, "Compute_DecalClusterContract.compute not found.");
            int kernel = shader.FindKernel("ClusteredDecalContract");

            var table = new SceneTable<DecalComponent>();
            var registry = new ComponentRegistry<DecalComponent>();

            var goBottom = new GameObject("Decal_Bottom");
            goBottom.transform.position = new Vector3(0, 0, 10);
            goBottom.transform.localScale = new Vector3(6, 6, 6);
            var dBottom = goBottom.AddComponent<DecalComponent>();
            dBottom.executionMode = EDecalExecutionMode.Clustered;
            dBottom.drawOrder = 1;
            dBottom.renderingLayerMask = ERenderingLayer.LightLayerDefault;
            Material bottomMaterial = ClusteredMaterial(Color.red, 0.1f, 0.2f); // linear (1, 0, 0, 1)

            var goTopMaskedOut = new GameObject("Decal_MaskedOut");
            goTopMaskedOut.transform.position = new Vector3(0, 0, 10);
            goTopMaskedOut.transform.localScale = new Vector3(6, 6, 6);
            var dMaskedOut = goTopMaskedOut.AddComponent<DecalComponent>();
            dMaskedOut.executionMode = EDecalExecutionMode.Clustered;
            dMaskedOut.drawOrder = 5;
            dMaskedOut.renderingLayerMask = ERenderingLayer.LightLayer1; // Does NOT match bit 0 -> must be skipped!
            Material maskedOutMaterial = ClusteredMaterial(Color.blue, 0.5f, 0.5f);

            var goTopWinner = new GameObject("Decal_TopWinner");
            goTopWinner.transform.position = new Vector3(0, 0, 10);
            goTopWinner.transform.localScale = new Vector3(6, 6, 6);
            var dWinner = goTopWinner.AddComponent<DecalComponent>();
            dWinner.executionMode = EDecalExecutionMode.Clustered;
            dWinner.drawOrder = 10;
            dWinner.renderingLayerMask = ERenderingLayer.LightLayerDefault;
            Material winnerMaterial = ClusteredMaterial(new Color(0, 1, 0, 0.5f), 0.9f, 0.8f); // 50% green over red => ~ (0.5, 0.5, 0)

            var pool = new ResourcePool();
            var textures = new DecalTextureArray(pool);
            // Unsampled (no record has a map) but bound: a compute dispatch needs every texture it declares.
            var emptyArray = new Texture2DArray(1, 1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };

            var camGo = new GameObject("TestCam");
            camGo.transform.position = Vector3.zero;
            camGo.transform.rotation = Quaternion.identity;
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100.0f;
            cam.fieldOfView = 60.0f;

            try
            {
                goBottom.GetComponent<MeshRenderer>().sharedMaterial = bottomMaterial;
                goTopMaskedOut.GetComponent<MeshRenderer>().sharedMaterial = maskedOutMaterial;
                goTopWinner.GetComponent<MeshRenderer>().sharedMaterial = winnerMaterial;
                registry.Register(10, dWinner);
                registry.Register(11, dMaskedOut);
                registry.Register(12, dBottom);
                table.Prepare(registry);
                table.Commit();

                textures.Configure(64, 4);
                using var ctx = new DecalContext();
                ctx.Build(table, textures, cam, new int2(128, 128), 1);
                Assert.AreEqual(3, ctx.ClusteredDecalCount);

                // The records come from the real builder (material look + component projector); the cluster index is
                // written by hand for one pixel, so the shader sees all three in draw order.
                DecalUniform uniform = ctx.ResolveUniform(true);
                using var decalUniform = new UniformBinding<DecalUniform>(uniform);
                using var records = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, System.Runtime.InteropServices.Marshal.SizeOf<DecalRecord>());
                using var headers = new GraphicsBuffer(GraphicsBuffer.Target.Structured, ctx.ClusterHeaderBuffer.count, 8);
                using var indices = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, sizeof(uint));
                using var results = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, 16);

                var recArr = new[]
                {
                    DecalContext.BuildRecord(dBottom, DecalContext.ReadLook(bottomMaterial, textures, 1)),
                    DecalContext.BuildRecord(dMaskedOut, DecalContext.ReadLook(maskedOutMaterial, textures, 1)),
                    DecalContext.BuildRecord(dWinner, DecalContext.ReadLook(winnerMaterial, textures, 1)),
                };
                Assert.AreEqual(new Vector4(-1, -1, -1, 0), recArr[0].mapSlices, "no maps, no slices");
                Assert.AreEqual(7.0f, recArr[0].layerAndAffect.y, "base color, normal and material by default");
                records.SetData(recArr);

                var headerArr = new uint2[ctx.ClusterHeaderBuffer.count];
                int slice = SpatialProjection.DepthToZBin(10.0f, uniform.zSliceParams);
                int cluster = (slice * (int)uniform.clusterParams.w + 0) * (int)uniform.clusterParams.z + 0;
                headerArr[cluster] = new uint2(0, 3);
                headers.SetData(headerArr);
                indices.SetData(new uint[] { 0, 1, 2 });

                shader.SetBuffer(kernel, "SRV_DecalRecords", records);
                shader.SetBuffer(kernel, "SRV_DecalClusterHeaders", headers);
                shader.SetBuffer(kernel, "SRV_DecalClusterIndices", indices);
                shader.SetBuffer(kernel, "UAV_DecalResults", results);
                shader.SetTexture(kernel, "SRV_DecalBaseColorArray", emptyArray);
                shader.SetTexture(kernel, "SRV_DecalNormalArray", emptyArray);
                shader.SetTexture(kernel, "SRV_DecalMaskArray", emptyArray);
                shader.Dispatch(kernel, 1, 1, 1);

                AsyncGPUReadbackRequest req = AsyncGPUReadback.Request(results);
                req.WaitForCompletion();
                Assert.IsFalse(req.hasError);
                NativeArray<Vector4> outData = req.GetData<Vector4>();
                // Expected: 0.5 * red + 0.5 * green -> (0.5, 0.5, 0), roughness lerp(0.1, 0.9, 0.5) = 0.5, specular lerp(0.2, 0.8, 0.5) = 0.5
                Assert.AreEqual(0.5f, outData[0].x, 1e-3f);
                Assert.AreEqual(0.5f, outData[0].y, 1e-3f);
                Assert.AreEqual(0.0f, outData[0].z, 1e-3f);
                Assert.AreEqual(0.5f, outData[0].w, 1e-3f);
                Assert.AreEqual(0.5f, outData[1].w, 1e-3f);
                // A flat decal normal along the projector's up axis (+Y) leaves the +Y surface normal.
                Assert.AreEqual(1.0f, outData[1].y, 1e-3f);
            }
            finally
            {
                textures.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(emptyArray);
                UnityEngine.Object.DestroyImmediate(camGo);
                UnityEngine.Object.DestroyImmediate(goBottom);
                UnityEngine.Object.DestroyImmediate(goTopMaskedOut);
                UnityEngine.Object.DestroyImmediate(goTopWinner);
                UnityEngine.Object.DestroyImmediate(bottomMaterial);
                UnityEngine.Object.DestroyImmediate(maskedOutMaterial);
                UnityEngine.Object.DestroyImmediate(winnerMaterial);
            }
        }

        private static Material ClusteredMaterial(Color baseColor, float roughness, float specularLevel)
        {
            Material material = DecalMaterial(0);
            material.SetColor("_BaseColor", baseColor);
            material.SetFloat("_Roughness", roughness);
            material.SetFloat("_SpecularLevel", specularLevel);
            return material;
        }

        [Test]
        public void ClusteredLook_TakesMapSlices_AndRejectsAMaterialWithoutTheDecalLook()
        {
            var pool = new ResourcePool();
            var textures = new DecalTextureArray(pool);
            Material decal = DecalMaterial(0);
            var surface = new Material(Shader.Find("InfinityPipeline/Surface"));
            var baseMap = new Texture2D(8, 8, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            var normalMap = new Texture2D(8, 8, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                decal.SetTexture("_BaseMap", baseMap);
                decal.SetTexture("_NormalMap", normalMap);
                decal.SetColor("_BaseColor", new Color(1, 1, 1, 0.25f));
                decal.SetFloat("_NormalScale", 0.5f);
                decal.SetFloat("_AffectNormal", 0);

                textures.Configure(64, 4);
                textures.BeginFrame();
                ClusteredDecalLook look = DecalContext.ReadLook(decal, textures, 1);
                Assert.IsTrue(look.admitted);
                Assert.GreaterOrEqual(look.mapSlices.x, 0.0f, "the base map has a slice");
                Assert.GreaterOrEqual(look.mapSlices.y, 0.0f, "the normal map has a slice");
                Assert.AreEqual(-1.0f, look.mapSlices.z, "no mask map");
                Assert.AreEqual(0.25f, look.baseColor.w, 1e-6f);
                Assert.AreEqual(0.5f, look.materialParams.w, "normal scale");
                Assert.AreEqual(5.0f, look.affectMask, "base color and material");
                Assert.IsTrue(textures.TakeUploads(out DecalTextureUpload[] uploads, out int uploadCount));
                Assert.AreEqual(2, uploadCount, "each new map is copied once");
                Assert.AreEqual(EDecalTextureChannel.BaseColor, uploads[0].key.channel);
                Assert.AreEqual(EDecalTextureChannel.Normal, uploads[1].key.channel);

                // Disabled arrays admit no map: the decal draws nothing rather than a box of its base color.
                textures.Configure(0, 4);
                Assert.IsFalse(DecalContext.ReadLook(decal, textures, 2).admitted);

                Assert.IsNotNull(DecalContext.MissingLookProperty(surface));
                Assert.Throws<InvalidOperationException>(() => DecalContext.ReadLook(surface, textures, 2));
            }
            finally
            {
                textures.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(decal);
                UnityEngine.Object.DestroyImmediate(surface);
                UnityEngine.Object.DestroyImmediate(baseMap);
                UnityEngine.Object.DestroyImmediate(normalMap);
            }
        }
    }
}
