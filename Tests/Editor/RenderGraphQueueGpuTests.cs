using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.MeshPipeline.Tests;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class RenderGraphQueueGpuTests
    {
        private const int Count = 4096;
        private struct Data
        {
            internal ComputeShader shader;
            internal int kernel, value;
            internal RGBufferHandle inputHandle, outputHandle;
            internal List<GraphicsBuffer> physical;
            internal RGResourceFactory resources;
        }

        private static void Add(RGBuilder graph, ComputeShader shader, RGBufferHandle inputHandle, RGBufferHandle outputHandle,
            bool async, int value, List<GraphicsBuffer> physical = null)
        {
            bool copy = inputHandle.IsValid();
            {
                RGComputePassHandle<Data> passHandle = graph.AddComputePass<Data>(new ProfilingSampler(copy ? "HazardCopy" : "HazardWrite"));
                passHandle.EnableAsyncCompute(async);
                passHandle.EnablePassCulling(false);
                ref Data data = ref passHandle.GetPassData();
                data.shader = shader;
                data.kernel = shader.FindKernel(copy ? "Copy" : "Write");
                data.value = value;
                data.physical = physical;
                data.resources = (RGResourceFactory)typeof(RGBuilder).GetField("m_Resources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(graph);
                data.inputHandle = copy ? passHandle.ReadBuffer(inputHandle) : default;
                data.outputHandle = passHandle.WriteBuffer(outputHandle);
                passHandle.SetExecuteFunc((in Data d, in RGComputeEncoder commands) =>
                {
                    d.physical?.Add(d.resources.ResolveBuffer(d.outputHandle).resource);
                    commands.SetComputeIntParam(d.shader, Shader.PropertyToID("Count"), Count);
                    commands.SetComputeIntParam(d.shader, Shader.PropertyToID("Value"), d.value);
                    if (d.inputHandle.IsValid()) commands.SetComputeBufferParam(d.shader, d.kernel, Shader.PropertyToID("Input"), d.inputHandle);
                    commands.SetComputeBufferParam(d.shader, d.kernel, Shader.PropertyToID("Output"), d.outputHandle);
                    commands.DispatchCompute(d.shader, d.kernel, Count / 64, 1, 1);
                });
            }
        }

        [UnityTest]
        public IEnumerator GraphicsQueueHazardsAndPhysicalReuse_PreserveValues() => Run(false);

        [UnityTest]
        public IEnumerator CrossQueueHazardsAndPhysicalReuse_PreserveValues()
        {
            if (!SystemInfo.supportsAsyncCompute) Assert.Ignore("This GPU/API does not support async compute.");
            yield return Run(true);
        }

        private static IEnumerator Run(bool async)
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("This GPU/API cannot execute the fixture.");
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/com.infinity.render-pipeline/Tests/Editor/RenderGraphHazard.compute");
            Assert.IsNotNull(shader);
            var pool = new ResourcePool();
            var graph = new RGBuilder("QueueGpuContract", pool);
            var outputs = new GraphicsBuffer[4];
            var physical = new List<GraphicsBuffer>();
            var shared = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Count, sizeof(uint));
            var descriptor = new BufferDescriptor(Count, sizeof(uint));
            var initial = new uint[Count];
            Array.Fill(initial, 1u);
            shared.SetData(initial);
            var imported = graph.ImportBuffer(new BufferHandle(-1, descriptor, shared));
            var result = new RGBufferHandle[outputs.Length];
            for (int i = 0; i < outputs.Length; ++i)
            {
                outputs[i] = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Count, sizeof(uint));
                result[i] = graph.ImportBuffer(new BufferHandle(-1, descriptor, outputs[i]));
            }
            Add(graph, shader, imported, result[0], async, 0);
            Add(graph, shader, default, imported, false, 7); // WAR
            Add(graph, shader, imported, result[1], async, 0); // RAW
            Add(graph, shader, default, imported, false, 11); // WAR
            Add(graph, shader, imported, result[2], false, 0);
            var a = graph.CreateBuffer(descriptor);
            Add(graph, shader, default, a, async, 3, physical);
            Add(graph, shader, a, result[3], async, 0);
            var b = graph.CreateBuffer(descriptor);
            Add(graph, shader, default, b, false, 5, physical); // Same physical allocation, different logical resource.
            bool executed = false;
            Exception failure = null;
            Action<ScriptableRenderContext, List<Camera>> render = null;
            render = (context, cameras) =>
            {
                if (executed) return;
                executed = true;
                try
                {
                    using (var commands = new CommandBuffer()) graph.Execute(context, commands);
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
                catch (Exception error) { failure = error; }
            };
            RenderPipelineManager.beginContextRendering += render;
            var previousFocus = EditorWindow.focusedWindow;
            EditorWindow gameView = null;
            foreach (var window in Resources.FindObjectsOfTypeAll<EditorWindow>())
                if (window.GetType().FullName == "UnityEditor.GameView") { gameView = window; break; }
            gameView?.Focus();
            try
            {
                double deadline = EditorApplication.timeSinceStartup + 15;
                while (!executed && EditorApplication.timeSinceStartup < deadline)
                {
                    gameView?.Repaint();
                    SceneView.RepaintAll();
                    EditorApplication.QueuePlayerLoopUpdate();
                    yield return null;
                }
                Assert.IsTrue(executed, "No real rendering context was available.");
                if (failure != null) throw failure;
                Assert.AreEqual(2, physical.Count);
                Assert.AreSame(physical[0], physical[1], "Fixture must actually exercise physical pool aliasing.");
                uint[] expected = { 1, 7, 11, 3 };
                for (int i = 0; i < outputs.Length; ++i)
                {
                    var request = AsyncGPUReadback.Request(outputs[i]);
                    while (!request.done) yield return null;
                    Assert.IsFalse(request.hasError);
                    foreach (uint value in request.GetData<uint>()) Assert.AreEqual(expected[i], value, "Output " + i);
                }
            }
            finally
            {
                RenderPipelineManager.beginContextRendering -= render;
                graph.Dispose();
                pool.Dispose();
               
                shared.Release();
                foreach (var output in outputs) output.Release();
                if (previousFocus != null) previousFocus.Focus();
            }
        }

        private struct NativeRasterGroupPassData
        {
            public RGBufferHandle bufferHandle;
            public RGTextureHandle colorHandle;
            public RGTextureHandle blitTargetHandle;
            public Material blitMaterial;
            public int blitPass;
        }

        [UnityTest]
        public IEnumerator NativeRenderPassGroup_WithAsyncComputeAndSubpassConstants_ExecutesWithoutErrors()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("This GPU/API cannot execute the fixture.");
            var computeShader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/com.infinity.render-pipeline/Tests/Editor/RenderGraphHazard.compute");
            var blitShader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.infinity.render-pipeline/Shaders/Utility/DrawFullScreen.shader");
            Assert.IsNotNull(computeShader);
            Assert.IsNotNull(blitShader);

            var blitMaterial = new Material(blitShader);
            int passIndex = blitMaterial.FindPass("RasterFinalOutput");
            Assert.GreaterOrEqual(passIndex, 0);

            var pool = new ResourcePool();
            var graph = new RGBuilder("NativeGroupAsyncGpu", pool, SystemInfo.supportsAsyncCompute);
            var target = new RenderTexture(new RenderTextureDescriptor(8, 8)
            {
                graphicsFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm,
                depthStencilFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.None,
                msaaSamples = 1
            });
            target.Create();
            var sourceTex = new Texture2D(2, 2, TextureFormat.RGBAFloat, false, true);
            sourceTex.SetPixels(new[] { Color.green, Color.green, Color.green, Color.green });
            sourceTex.Apply();
            blitMaterial.SetTexture("_MainTex", sourceTex);
            blitMaterial.SetVector("_MainTex_InfinityView", Vector4.zero);
            blitMaterial.SetVector("_ScaleBais", new Vector4(1, 1, 0, 0));
            blitMaterial.SetVector("_InfinityOutputTransfer", new Vector4((int)EOutputEncodePolicy.LinearTarget, 0, 100, 0));

            bool executed = false;
            Exception failure = null;
            Action<ScriptableRenderContext, List<Camera>> render = null;
            try
            {
                RecordNativeRenderPassGroupWithAsyncComputeAndSubpassConstants(graph, computeShader, target, blitMaterial, passIndex);

                render = (context, cameras) =>
                {
                    if (executed) return;
                    executed = true;
                    try
                    {
                        using (var commands = new CommandBuffer()) graph.Execute(context, commands);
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
                    catch (Exception error) { failure = error; }
                };
                RenderPipelineManager.beginContextRendering += render;
                var previousFocus = EditorWindow.focusedWindow;
                EditorWindow gameView = null;
                foreach (var window in Resources.FindObjectsOfTypeAll<EditorWindow>())
                    if (window.GetType().FullName == "UnityEditor.GameView") { gameView = window; break; }
                gameView?.Focus();
                try
                {
                    double deadline = EditorApplication.timeSinceStartup + 15;
                    while (!executed && EditorApplication.timeSinceStartup < deadline)
                    {
                        gameView?.Repaint();
                        SceneView.RepaintAll();
                        EditorApplication.QueuePlayerLoopUpdate();
                        yield return null;
                    }
                    Assert.IsTrue(executed, "No real rendering context was available.");
                    if (failure != null) throw failure;
                    var request = AsyncGPUReadback.Request(target);
                    while (!request.done) yield return null;
                    Assert.IsFalse(request.hasError);
                    var pixels = request.GetData<Color32>();
                    Assert.AreEqual(64, pixels.Length);
                    Assert.Greater(pixels[0].g, 240);
                    Assert.Less(pixels[0].r, 15);
                }
                finally
                {
                    RenderPipelineManager.beginContextRendering -= render;
                    if (previousFocus != null) previousFocus.Focus();
                }
            }
            finally
            {
                graph.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(blitMaterial);
                UnityEngine.Object.DestroyImmediate(sourceTex);
                target.Release();
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        private static void RecordNativeRenderPassGroupWithAsyncComputeAndSubpassConstants(
            RGBuilder graph, ComputeShader computeShader, RenderTexture target, Material blitMaterial, int passIndex)
        {
            var bufferDesc = new BufferDescriptor(Count, sizeof(uint)) { name = "AsyncCrossQueueInput" };
            RGBufferHandle asyncBufferHandle = graph.CreateBuffer(bufferDesc);
            {
                RGComputePassHandle<Data> passHandle = graph.AddComputePass<Data>(new ProfilingSampler("AsyncSeed"));
                passHandle.EnableAsyncCompute(SystemInfo.supportsAsyncCompute);
                passHandle.EnablePassCulling(false);
                ref Data data = ref passHandle.GetPassData();
                data.shader = computeShader;
                data.kernel = computeShader.FindKernel("Write");
                data.value = 9;
                data.outputHandle = passHandle.WriteBuffer(asyncBufferHandle);
                passHandle.SetExecuteFunc((in Data d, in RGComputeEncoder commands) =>
                {
                    commands.SetComputeIntParam(d.shader, Shader.PropertyToID("Count"), Count);
                    commands.SetComputeIntParam(d.shader, Shader.PropertyToID("Value"), d.value);
                    commands.SetComputeBufferParam(d.shader, d.kernel, Shader.PropertyToID("Output"), d.outputHandle);
                    commands.DispatchCompute(d.shader, d.kernel, Count / 64, 1, 1);
                });
            }
            var targetDesc = new TextureDescriptor(8, 8)
            {
                name = "NativeGroupTarget",
                dimension = TextureDimension.Tex2D,
                colorFormat = target.graphicsFormat,
                clearColor = Color.red
            };
            RGTextureHandle colorHandle = graph.CreateTexture(targetDesc);
            {
                RGRasterPassHandle<NativeRasterGroupPassData> passHandle = graph.AddRasterPass<NativeRasterGroupPassData>(new ProfilingSampler("Subpass0Clear"));
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                ref NativeRasterGroupPassData data = ref passHandle.GetPassData();
                data.bufferHandle = passHandle.ReadBuffer(asyncBufferHandle);
                data.colorHandle = colorHandle;
                passHandle.SetExecuteFunc((in NativeRasterGroupPassData d, in RGRasterEncoder commands) => { });
            }
            {
                RGRasterPassHandle<NativeRasterGroupPassData> passHandle = graph.AddRasterPass<NativeRasterGroupPassData>(new ProfilingSampler("Subpass1Draw"));
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                passHandle.WriteConstants(new Vector4(1, 2, 3, 4));
                ref NativeRasterGroupPassData data = ref passHandle.GetPassData();
                data.blitMaterial = blitMaterial;
                data.blitPass = passIndex;
                passHandle.SetExecuteFunc((in NativeRasterGroupPassData d, in RGRasterEncoder commands) =>
                {
                    commands.SetViewport(new Rect(0, 0, 8, 8));
                    commands.DrawProcedural(Matrix4x4.identity, d.blitMaterial, d.blitPass, MeshTopology.Triangles, 3);
                });
            }
            RGTextureHandle importedTargetHandle = graph.ImportBackbuffer(new RenderTargetIdentifier(target), targetDesc);
            {
                RGTransferPassHandle<NativeRasterGroupPassData> passHandle = graph.AddTransferPass<NativeRasterGroupPassData>(new ProfilingSampler("CopyGroupToReadback"));
                passHandle.EnablePassCulling(false);
                ref NativeRasterGroupPassData data = ref passHandle.GetPassData();
                data.colorHandle = passHandle.ReadTexture(colorHandle);
                data.blitTargetHandle = passHandle.WriteTexture(importedTargetHandle);
                passHandle.SetExecuteFunc((in NativeRasterGroupPassData d, in RGTransferEncoder commands) =>
                {
                    commands.CopyTexture(d.colorHandle, d.blitTargetHandle);
                });
            }
        }
    }
}
