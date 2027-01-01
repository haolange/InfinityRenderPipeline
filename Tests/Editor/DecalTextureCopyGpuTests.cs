using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // The clustered decal map copy (Shaders/Utility/DecalTextureCopy.shader) through a render-graph pass bound to one mip
    // and one array slice: the whole picture lands in that mip, at that mip's size, and the other slice is untouched.
    public class DecalTextureCopyGpuTests
    {
        private struct CopyPassData
        {
            public Material material;
            public int shaderPass;
            public Texture source;
        }

        private static readonly int s_SourceID = Shader.PropertyToID("SRV_DecalCopySource");
        private static readonly int s_ParametersID = Shader.PropertyToID("_DecalCopyParameters");

        [UnityTest]
        public IEnumerator CopyIntoMipOneOfSliceOne_KeepsTheWholePicture()
        {
            if (!SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("Asynchronous readback required.");
            }
            var shader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.infinity.render-pipeline/Shaders/Utility/DecalTextureCopy.shader");
            Assert.IsNotNull(shader);
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            int maskPass = material.FindPass("RasterDecalCopyMask");
            Assert.GreaterOrEqual(maskPass, 0);

            // Four quadrants of distinct colors (linear, copied as is by the mask pass).
            var source = new Texture2D(4, 4, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
            var pixels = new Color32[16];
            for (int y = 0; y < 4; ++y)
            {
                for (int x = 0; x < 4; ++x)
                {
                    pixels[y * 4 + x] = y < 2 ? (x < 2 ? new Color32(255, 0, 0, 255) : new Color32(0, 255, 0, 255))
                        : (x < 2 ? new Color32(0, 0, 255, 255) : new Color32(255, 255, 255, 255));
                }
            }
            source.SetPixels32(pixels);
            source.Apply();

            var target = new RenderTexture(new RenderTextureDescriptor(4, 4)
            {
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = 2,
                graphicsFormat = GraphicsFormat.R8G8B8A8_UNorm,
                depthStencilFormat = GraphicsFormat.None,
                useMipMap = true,
                autoGenerateMips = false,
                msaaSamples = 1
            }) { hideFlags = HideFlags.HideAndDontSave };
            target.Create();
            // Slice 0 keeps a marker color: the pass must not touch it.
            var marker = new Color(0.5f, 0.5f, 0.5f, 1.0f);
            using (var clear = new CommandBuffer())
            {
                for (int slice = 0; slice < 2; ++slice)
                {
                    for (int mip = 0; mip < 3; ++mip)
                    {
                        clear.SetRenderTarget(new RenderTargetIdentifier(target, mip, CubemapFace.Unknown, slice));
                        clear.ClearRenderTarget(false, true, marker);
                    }
                }
                Graphics.ExecuteCommandBuffer(clear);
            }

            var pool = new ResourcePool();
            var graph = new RGBuilder("DecalTextureCopyGpu", pool);
            var targetDescriptor = new TextureDescriptor(4, 4, 2)
            {
                name = "DecalTextureCopyTarget",
                dimension = TextureDimension.Tex2DArray,
                colorFormat = GraphicsFormat.R8G8B8A8_UNorm,
                useMipMap = true,
                autoGenerateMips = false
            };
            bool executed = false;
            Exception failure = null;
            Action<ScriptableRenderContext, List<Camera>> render = null;
            try
            {
                RecordCopy(graph, target, targetDescriptor, material, maskPass, source);

                render = (context, cameras) =>
                {
                    if (executed)
                    {
                        return;
                    }
                    executed = true;
                    try
                    {
                        using (var commands = new CommandBuffer())
                        {
                            graph.Execute(context, commands);
                        }
                        using (var completionCommands = new CommandBuffer())
                        {
                            var tail = new ResourceReuseFence { hasGraphics = true };
                            tail.graphics = completionCommands.CreateAsyncGraphicsFence();
                            var completion = completionCommands.CreateGraphicsFence(GraphicsFenceType.CPUSynchronisation, SynchronisationStageFlags.AllGPUOperations);
                            context.ExecuteCommandBuffer(completionCommands);
                            context.Submit();
                            pool.AfterSubmit(completion, tail);
                        }
                    }
                    catch (Exception error)
                    {
                        failure = error;
                    }
                };
                RenderPipelineManager.beginContextRendering += render;
                EditorWindow previousFocus = EditorWindow.focusedWindow;
                SceneView sceneView = SceneView.lastActiveSceneView;
                try
                {
                    sceneView?.Focus();
                    double deadline = EditorApplication.timeSinceStartup + 15;
                    while (!executed && EditorApplication.timeSinceStartup < deadline)
                    {
                        SceneView.RepaintAll();
                        EditorApplication.QueuePlayerLoopUpdate();
                        yield return null;
                    }
                    Assert.IsTrue(executed, "No real rendering context was available.");
                    if (failure != null)
                    {
                        throw failure;
                    }

                    var copied = AsyncGPUReadback.Request(target, 1, 0, 2, 0, 2, 1, 1);
                    var untouched = AsyncGPUReadback.Request(target, 1, 0, 2, 0, 2, 0, 1);
                    while (!copied.done || !untouched.done)
                    {
                        yield return null;
                    }
                    Assert.IsFalse(copied.hasError);
                    Assert.IsFalse(untouched.hasError);
                    var mip = copied.GetData<Color32>();
                    Assert.AreEqual(4, mip.Length);
                    // Each 2x2 texel holds one whole quadrant, left to right in each row: red then green in one row, blue
                    // then white in the other, whatever the API's vertical order.
                    int redRow = mip[0].r > 200 && mip[0].g < 50 && mip[0].b < 50 ? 0 : 1;
                    int otherRow = 1 - redRow;
                    AssertColor(mip[redRow * 2 + 0], 255, 0, 0, "red quadrant");
                    AssertColor(mip[redRow * 2 + 1], 0, 255, 0, "green quadrant");
                    AssertColor(mip[otherRow * 2 + 0], 0, 0, 255, "blue quadrant");
                    AssertColor(mip[otherRow * 2 + 1], 255, 255, 255, "white quadrant");
                    foreach (Color32 texel in untouched.GetData<Color32>())
                    {
                        AssertColor(texel, 128, 128, 128, "slice 0 keeps its marker");
                    }
                }
                finally
                {
                    RenderPipelineManager.beginContextRendering -= render;
                    if (previousFocus != null)
                    {
                        previousFocus.Focus();
                    }
                }
            }
            finally
            {
                graph.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(material);
                UnityEngine.Object.DestroyImmediate(source);
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        // One raster pass bound to mip 1 of slice 1 (outside the iterator: it holds a ref local).
        private static void RecordCopy(RGBuilder graph, RenderTexture target, TextureDescriptor targetDescriptor, Material material, int maskPass, Texture source)
        {
            RGTextureHandle targetHandle = graph.ImportBackbuffer(new RenderTargetIdentifier(target), targetDescriptor);
            RGRasterPassHandle<CopyPassData> passHandle = graph.AddRasterPass<CopyPassData>(PipelineProfiles.Get(CustomSamplerId.RasterDecalTextureCopy));
            passHandle.EnablePassCulling(false);
            passHandle.EnableNativeRenderPass(false);
            passHandle.SetColorAttachment(targetHandle, 0, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store, 1, 1);
            ref CopyPassData data = ref passHandle.GetPassData();
            data.material = material;
            data.shaderPass = maskPass;
            data.source = source;
            passHandle.SetExecuteFunc((in CopyPassData d, in RGRasterEncoder commands) =>
            {
                // Mip 1 is 2 px: the source level 1 footprint and a quarter of its texel.
                commands.SetGlobalTexture(s_SourceID, d.source, TextureView.Whole(d.source));
                commands.SetGlobalVector(s_ParametersID, new Vector4(1.0f, 0.125f, 0.0f, 0.0f));
                commands.DrawProcedural(Matrix4x4.identity, d.material, d.shaderPass, MeshTopology.Triangles, 3);
            });
        }

        private static void AssertColor(Color32 texel, int r, int g, int b, string message)
        {
            Assert.That(texel.r, Is.EqualTo(r).Within(3), message);
            Assert.That(texel.g, Is.EqualTo(g).Within(3), message);
            Assert.That(texel.b, Is.EqualTo(b).Within(3), message);
        }
    }
}
