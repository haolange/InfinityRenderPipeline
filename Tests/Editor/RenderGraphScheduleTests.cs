using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using InfinityTech.Core;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class RenderGraphScheduleTests
    {
        private struct PassData { }

        private struct ComputeJobData
        {
            public ComputeShader shader;
            public int kernel;
            public int value;
            public RGBufferHandle inputHandle;
            public RGBufferHandle outputHandle;
        }

        private static TextureDescriptor ColorDesc(string name, int size = 4)
        {
            return new TextureDescriptor(size, size)
            {
                name = name,
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R8G8B8A8_UNorm,
                enableRandomWrite = true
            };
        }

        private static TextureDescriptor DepthDesc(string name, int size = 4)
        {
            return new TextureDescriptor(size, size)
            {
                name = name,
                dimension = TextureDimension.Tex2D,
                depthStencilFormat = GraphicsFormat.D32_SFloat
            };
        }

        private static void Compile(RGBuilder graph)
        {
            typeof(RGBuilder).GetMethod("CompilePass", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(graph, null);
        }

        private static int IndexOf(RGBuilder graph, string name)
        {
            for (int i = 0; i < graph.CompiledPassCount; ++i)
            {
                if (graph.CompiledPass(i).pass.name == name)
                {
                    return i;
                }
            }
            Assert.Fail("Missing pass: " + name);
            return -1;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AsyncComputeHoisting_OverlapsShadowWhenSupported_AndPreservesOrderWhenUnsupported(bool asyncSupported)
        {
            var graph = new RGBuilder("AsyncHoist", null, asyncSupported);
            try
            {
                RGTextureHandle depthHandle = graph.CreateTexture(DepthDesc("Depth"));
                RGTextureHandle gBufferHandle = graph.CreateTexture(ColorDesc("GBuffer"));
                RGTextureHandle shadowHandle = graph.CreateTexture(DepthDesc("ShadowMap"));
                RGTextureHandle ssrHandle = graph.CreateTexture(ColorDesc("SSR"));
                RGTextureHandle ssgiHandle = graph.CreateTexture(ColorDesc("SSGI"));
                RGTextureHandle litHandle = graph.CreateTexture(ColorDesc("Lit"));

                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterDepth"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterGBuffer"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(gBufferHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterShadow"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetDepthStencilAttachment(shadowHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("ComputeSSR"));
                    passHandle.EnablePassCulling(false);
                    passHandle.EnableAsyncCompute(true);
                    passHandle.ReadTexture(depthHandle);
                    passHandle.ReadTexture(gBufferHandle);
                    passHandle.WriteTexture(ssrHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("ComputeSSGI"));
                    passHandle.EnablePassCulling(false);
                    passHandle.EnableAsyncCompute(true);
                    passHandle.ReadTexture(depthHandle);
                    passHandle.ReadTexture(gBufferHandle);
                    passHandle.WriteTexture(ssgiHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterDeferred"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(litHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.ReadTexture(depthHandle);
                    passHandle.ReadTexture(gBufferHandle);
                    passHandle.ReadTexture(shadowHandle);
                    passHandle.ReadTexture(ssrHandle);
                    passHandle.ReadTexture(ssgiHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }

                Compile(graph);
                int depth = IndexOf(graph, "RasterDepth");
                int gbuffer = IndexOf(graph, "RasterGBuffer");
                int shadow = IndexOf(graph, "RasterShadow");
                int ssr = IndexOf(graph, "ComputeSSR");
                int ssgi = IndexOf(graph, "ComputeSSGI");
                int deferred = IndexOf(graph, "RasterDeferred");

                Assert.Less(depth, gbuffer);
                Assert.Less(gbuffer, ssr);
                Assert.Less(gbuffer, ssgi);
                Assert.Less(shadow, deferred);
                Assert.Less(ssr, deferred);
                Assert.Less(ssgi, deferred);

                if (asyncSupported)
                {
                    Assert.Less(ssr, shadow, "SSR should hoist ahead of Shadow raster when async compute is supported.");
                    Assert.Less(ssgi, shadow, "SSGI should hoist ahead of Shadow raster when async compute is supported.");
                    Assert.IsTrue(graph.CompiledPass(ssr).enableAsyncCompute);
                    Assert.IsTrue(graph.CompiledPass(ssgi).enableAsyncCompute);
                    Assert.AreEqual(Math.Max(ssr, ssgi), graph.CompiledPass(deferred).syncToPassIndex);
                }
                else
                {
                    Assert.Less(shadow, ssr, "SSR must stay after Shadow raster when async compute is unsupported.");
                    Assert.Less(shadow, ssgi, "SSGI must stay after Shadow raster when async compute is unsupported.");
                    Assert.IsFalse(graph.CompiledPass(ssr).enableAsyncCompute);
                    Assert.IsFalse(graph.CompiledPass(ssgi).enableAsyncCompute);
                }

                // Declaration index remains preserved separately from execution index.
                Assert.AreEqual(3, graph.CompiledPass(ssr).pass.declarationIndex);
                Assert.AreEqual(4, graph.CompiledPass(ssgi).pass.declarationIndex);
                Assert.AreEqual(ssr, graph.CompiledPass(ssr).pass.index);
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void NativeRenderPassContinuation_DoesNotSplitOpenGroupForReadyAsyncPass()
        {
            var graph = new RGBuilder("NativeGroupAffinity", null, true);
            try
            {
                RGTextureHandle depthHandle = graph.CreateTexture(DepthDesc("Depth"));
                RGTextureHandle colorHandle = graph.CreateTexture(ColorDesc("Color"));
                RGTextureHandle tempInputHandle = graph.CreateTexture(ColorDesc("TempInput"));
                RGTextureHandle lutHandle = graph.CreateTexture(ColorDesc("AsyncLut"));
                RGTextureHandle preHandle = graph.CreateTexture(ColorDesc("PreOut"));

                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("PreGraphics"));
                    passHandle.EnablePassCulling(false);
                    passHandle.WriteTexture(preHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Subpass0"));
                    passHandle.EnablePassCulling(false);
                    passHandle.ReadTexture(preHandle);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                    passHandle.SetColorAttachment(tempInputHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("AsyncFromSubpass0"));
                    passHandle.EnablePassCulling(false);
                    passHandle.EnableAsyncCompute(true);
                    passHandle.ReadTexture(depthHandle);
                    passHandle.WriteTexture(lutHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Subpass1"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                    passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetInputAttachment(tempInputHandle, 0);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }

                Compile(graph);
                int sub0 = IndexOf(graph, "Subpass0");
                int sub1 = IndexOf(graph, "Subpass1");
                int asyncAfter = IndexOf(graph, "AsyncFromSubpass0");

                Assert.AreEqual(sub0 + 1, sub1, "Subpass0 and Subpass1 must remain adjacent even when an async pass becomes ready after Subpass0.");
                Assert.GreaterOrEqual(graph.CompiledPass(sub0).mergeGroup, 0);
                Assert.AreEqual(graph.CompiledPass(sub0).mergeGroup, graph.CompiledPass(sub1).mergeGroup);
                Assert.IsTrue(graph.CompiledPass(sub1).useNativeInputAttachments);
                Assert.Greater(asyncAfter, sub1, "Ready async work must not split an open native render pass group.");

                var resources = (RGResourceFactory)typeof(RGBuilder).GetField("m_Resources", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(graph);
                if (GraphicsConventions.SupportsMemorylessRenderTargets)
                {
                    Assert.AreNotEqual(RenderTextureMemoryless.None, resources.GetTextureDescriptor(tempInputHandle.handle).memoryless);
                }
            }
            finally
            {
                graph.Dispose();
            }
        }

        [TestCase(ERGSchedulingBoundary.None, true, false)]
        [TestCase(ERGSchedulingBoundary.None, true, true)]
        [TestCase(ERGSchedulingBoundary.OrderedScope, true, false)]
        [TestCase(ERGSchedulingBoundary.OrderedScope, false, false)]
        public void LateSubpassInput_PreparesExternalChainBeforeOpeningGroup(ERGSchedulingBoundary boundary, bool asyncSupported, bool asyncInput)
        {
            var graph = new RGBuilder("ExternalInput", null, asyncSupported);
            try
            {
                RGTextureHandle sourceHandle = graph.CreateTexture(ColorDesc("Source"));
                RGTextureHandle lookupHandle = graph.CreateTexture(ColorDesc("Lookup"));
                RGTextureHandle colorHandle = graph.CreateTexture(ColorDesc("Color"));
                RGTextureHandle resultHandle = graph.CreateTexture(ColorDesc("Result"));

                RGComputePassHandle<PassData> uploadPassHandle = graph.AddComputePass<PassData>(new ProfilingSampler("PrepareSource"));
                uploadPassHandle.WriteTexture(sourceHandle);
                uploadPassHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                RGComputePassHandle<PassData> lookupPassHandle = graph.AddComputePass<PassData>(new ProfilingSampler("BuildLookup"));
                lookupPassHandle.EnableAsyncCompute(asyncInput);
                lookupPassHandle.ReadTexture(sourceHandle);
                lookupPassHandle.WriteTexture(lookupHandle);
                lookupPassHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });

                using (graph.BeginScope(new ProfilingSampler("View"), boundary))
                {
                    RGTransferPassHandle<PassData> entryPassHandle = graph.AddTransferPass<PassData>(new ProfilingSampler("EnterView"));
                    entryPassHandle.SetScopeEntryBarrier();
                    entryPassHandle.EnablePassCulling(false);
                    entryPassHandle.SetExecuteFunc((in PassData data, in RGTransferEncoder commands) => { });

                    RGRasterPassHandle<PassData> firstPassHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterBase"));
                    firstPassHandle.EnablePassCulling(false);
                    firstPassHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    firstPassHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });

                    RGRasterPassHandle<PassData> secondPassHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterLayer"));
                    secondPassHandle.ReadTexture(lookupHandle);
                    secondPassHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    secondPassHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });

                    RGComputePassHandle<PassData> resolvePassHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Resolve"));
                    resolvePassHandle.EnablePassCulling(false);
                    resolvePassHandle.EnableAsyncCompute(true);
                    resolvePassHandle.ReadTexture(colorHandle);
                    resolvePassHandle.WriteTexture(resultHandle);
                    resolvePassHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }

                Compile(graph);
                int firstIndex = IndexOf(graph, "RasterBase");
                int secondIndex = IndexOf(graph, "RasterLayer");
                int lookupIndex = IndexOf(graph, "BuildLookup");
                Assert.Less(IndexOf(graph, "PrepareSource"), lookupIndex);
                Assert.Less(lookupIndex, firstIndex);
                if (boundary == ERGSchedulingBoundary.OrderedScope)
                {
                    Assert.Less(lookupIndex, IndexOf(graph, "EnterView"));
                }
                Assert.AreEqual(firstIndex + 1, secondIndex);
                Assert.GreaterOrEqual(graph.CompiledPass(firstIndex).mergeGroup, 0);
                Assert.AreEqual(graph.CompiledPass(firstIndex).mergeGroup, graph.CompiledPass(secondIndex).mergeGroup);
                if (asyncInput)
                {
                    Assert.AreEqual(lookupIndex, graph.CompiledPass(firstIndex).syncToPassIndex);
                    Assert.AreEqual(firstIndex, graph.CompiledPass(lookupIndex).syncFromPassIndex);
                    Assert.AreEqual(-1, graph.CompiledPass(secondIndex).syncToPassIndex);
                }
                int resolveIndex = IndexOf(graph, "Resolve");
                Assert.Greater(resolveIndex, secondIndex);
                Assert.AreEqual(asyncSupported, graph.CompiledPass(resolveIndex).enableAsyncCompute);
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void OrderedScope_SerializesCameras_WhileLeavingFrameScopeDataDependent()
        {
            var graph = new RGBuilder("ScopeBoundaries", null, true);
            try
            {
                RGTextureHandle frameResultHandle = graph.CreateTexture(ColorDesc("FrameGI"));
                RGTextureHandle camAResultHandle = graph.CreateTexture(ColorDesc("CamAColor"));
                RGTextureHandle camBResultHandle = graph.CreateTexture(ColorDesc("CamBColor"));

                {
                    RGTransferPassHandle<PassData> preambleHandle = graph.AddTransferPass<PassData>(new ProfilingSampler("FramePreamble"));
                    preambleHandle.SetScopeEntryBarrier();
                    preambleHandle.SetExecuteFunc((in PassData data, in RGTransferEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> frameWorkHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("FrameGIWork"));
                    frameWorkHandle.EnablePassCulling(false);
                    frameWorkHandle.SetColorAttachment(frameResultHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    frameWorkHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }

                using (graph.BeginScope(new ProfilingSampler("Camera0"), ERGSchedulingBoundary.OrderedScope))
                {
                    RGTransferPassHandle<PassData> camAPreambleHandle = graph.AddTransferPass<PassData>(new ProfilingSampler("Cam0Preamble"));
                    camAPreambleHandle.SetScopeEntryBarrier();
                    camAPreambleHandle.SetExecuteFunc((in PassData data, in RGTransferEncoder commands) => { });

                    RGComputePassHandle<PassData> camAAsyncHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Cam0Async"));
                    camAAsyncHandle.EnablePassCulling(false);
                    camAAsyncHandle.EnableAsyncCompute(true);
                    camAAsyncHandle.WriteTexture(camAResultHandle);
                    camAAsyncHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }

                using (graph.BeginScope(new ProfilingSampler("Camera1"), ERGSchedulingBoundary.OrderedScope))
                {
                    RGTransferPassHandle<PassData> camBPreambleHandle = graph.AddTransferPass<PassData>(new ProfilingSampler("Cam1Preamble"));
                    camBPreambleHandle.SetScopeEntryBarrier();
                    camBPreambleHandle.SetExecuteFunc((in PassData data, in RGTransferEncoder commands) => { });

                    RGComputePassHandle<PassData> camBWorkHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Cam1Async"));
                    camBWorkHandle.EnablePassCulling(false);
                    camBWorkHandle.EnableAsyncCompute(true);
                    camBWorkHandle.WriteTexture(camBResultHandle);
                    camBWorkHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }

                Compile(graph);
                int framePreamble = IndexOf(graph, "FramePreamble");
                int frameGI = IndexOf(graph, "FrameGIWork");
                int cam0Preamble = IndexOf(graph, "Cam0Preamble");
                int cam0Async = IndexOf(graph, "Cam0Async");
                int cam1Preamble = IndexOf(graph, "Cam1Preamble");
                int cam1Async = IndexOf(graph, "Cam1Async");

                Assert.Less(framePreamble, frameGI);
                Assert.Less(framePreamble, cam0Preamble);
                Assert.Less(cam0Preamble, cam0Async);
                Assert.Less(cam0Async, cam1Preamble, "OrderedScope must finish Camera0 before Camera1 starts.");
                Assert.Less(cam1Preamble, cam1Async);
                Assert.Less(cam0Async, frameGI, "Camera0 async work without a data dependency may overlap FrameScope.");
            }
            finally
            {
                graph.Dispose();
            }
        }

        [TestCase(ERGSchedulingMode.Default)]
        [TestCase(ERGSchedulingMode.DeclarationOrder)]
        [TestCase(ERGSchedulingMode.ReverseReady)]
        [TestCase(ERGSchedulingMode.DeterministicShuffle)]
        public void StateBarriers_HoldStrictOrderUnderAllPerturbationModes(ERGSchedulingMode mode)
        {
            var graph = new RGBuilder("StateBarrierOrder", null, true)
            {
                schedulingMode = mode,
                schedulingSeed = 42u
            };
            try
            {
                using (graph.BeginScope(new ProfilingSampler("Camera0"), ERGSchedulingBoundary.OrderedScope))
                {
                    AddPlainCompute(graph, "PreA");
                    AddPlainCompute(graph, "PreB");
                    AddStateBarrier(graph, "RasterEditorDisplayDepth");
                    AddPlainCompute(graph, "MidPass");
                    AddStateBarrier(graph, "RasterGizmos");
                    AddStateBarrier(graph, "RasterUIOverlay");
                    AddStateBarrier(graph, "RasterFinalOutput");
                    AddPlainCompute(graph, "PostCapture");
                }

                Compile(graph);
                int preA = IndexOf(graph, "PreA");
                int preB = IndexOf(graph, "PreB");
                int depthOverlay = IndexOf(graph, "RasterEditorDisplayDepth");
                int mid = IndexOf(graph, "MidPass");
                int gizmos = IndexOf(graph, "RasterGizmos");
                int ui = IndexOf(graph, "RasterUIOverlay");
                int finalOut = IndexOf(graph, "RasterFinalOutput");
                int post = IndexOf(graph, "PostCapture");

                Assert.Less(preA, depthOverlay);
                Assert.Less(preB, depthOverlay);
                Assert.Less(depthOverlay, mid);
                Assert.Less(mid, gizmos);
                Assert.Less(gizmos, ui);
                Assert.Less(ui, finalOut);
                Assert.Less(finalOut, post);
            }
            finally
            {
                graph.Dispose();
            }
        }

        private static void AddPlainCompute(RGBuilder graph, string name)
        {
            RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler(name));
            passHandle.EnablePassCulling(false);
            passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
        }

        private static void AddStateBarrier(RGBuilder graph, string name)
        {
            RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler(name));
            passHandle.SetStateBarrier();
            passHandle.EnableNativeRenderPass(false);
            passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
        }

        [Test]
        public void DependencyGraphAndScheduler_AllocateNoManagedMemoryAfterWarmup()
        {
            var graph = new RGBuilder("SchedulerZeroAlloc", null, true);
            try
            {
                var compile = (Action)typeof(RGBuilder).GetMethod("CompilePass", BindingFlags.NonPublic | BindingFlags.Instance)
                    .CreateDelegate(typeof(Action), graph);

                void RecordAndCompile()
                {
                    using (graph.BeginScope(new ProfilingSampler("Camera0"), ERGSchedulingBoundary.OrderedScope))
                    {
                        RGTextureHandle depthHandle = graph.CreateTexture(DepthDesc("Depth"));
                        RGTextureHandle colorHandle = graph.CreateTexture(ColorDesc("Color"));
                        RGTextureHandle asyncHandle = graph.CreateTexture(ColorDesc("AsyncOut"));
                        RGTextureHandle finalHandle = graph.CreateTexture(ColorDesc("Final"));

                        RGTransferPassHandle<PassData> preambleHandle = graph.AddTransferPass<PassData>(new ProfilingSampler("Preamble"));
                        preambleHandle.SetScopeEntryBarrier();
                        preambleHandle.SetExecuteFunc((in PassData data, in RGTransferEncoder commands) => { });

                        RGRasterPassHandle<PassData> depthPassHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Depth"));
                        depthPassHandle.EnablePassCulling(false);
                        depthPassHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                        depthPassHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });

                        RGComputePassHandle<PassData> asyncPassHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Async"));
                        asyncPassHandle.EnablePassCulling(false);
                        asyncPassHandle.EnableAsyncCompute(true);
                        asyncPassHandle.ReadTexture(depthHandle);
                        asyncPassHandle.WriteTexture(asyncHandle);
                        asyncPassHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });

                        RGRasterPassHandle<PassData> colorPassHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Color"));
                        colorPassHandle.EnablePassCulling(false);
                        colorPassHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                        colorPassHandle.ReadTexture(asyncHandle);
                        colorPassHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });

                        RGRasterPassHandle<PassData> outputPassHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Final"));
                        outputPassHandle.SetStateBarrier();
                        outputPassHandle.SetColorAttachment(finalHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                        outputPassHandle.ReadTexture(colorHandle);
                        outputPassHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                    }
                    compile();
                    graph.ClearRecordedGraph();
                }

                RecordAndCompile();
                RecordAndCompile();
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 32; ++i)
                {
                    RecordAndCompile();
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.AreEqual(0L, allocated);
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void AtlasUploadQueue_IsolatesMultipleTakesWithinOneFrame()
        {
            var pool = new ResourcePool();
            var atlas = new LightCookieAtlas(pool);
            var texA = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            var texB = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                atlas.Configure(256, 128);
                var keyA = new CookieKey(101, ECookieLayout.Projected);
                var keyB = new CookieKey(202, ECookieLayout.Projected);

                atlas.BeginFrame();
                Assert.IsTrue(atlas.Acquire(texA, ECookieLayout.Projected, ECookieChannels.RGB, 101, 1, 64, 64, 1, out _));
                Assert.IsTrue(atlas.TakeUploads(out CookieUpload[] camAUploads, out int camACount, out int batchA));

                Assert.IsTrue(atlas.Acquire(texB, ECookieLayout.Projected, ECookieChannels.RGB, 202, 1, 64, 64, 1, out _));
                Assert.IsTrue(atlas.TakeUploads(out CookieUpload[] camBUploads, out int camBCount, out int batchB));

                Assert.AreNotEqual(batchA, batchB);
                Assert.AreNotSame(camAUploads, camBUploads);
                Assert.AreEqual(1, camACount);
                Assert.AreEqual(1, camBCount);
                Assert.AreEqual(keyA, camAUploads[0].key);
                Assert.AreEqual(keyB, camBUploads[0].key);

                atlas.MarkBatchProduced(batchA);
                atlas.CommitFrame();
                Assert.IsTrue(atlas.IsValid(keyA), "Batch A must be marked produced even after Camera B took batch B.");
                Assert.IsFalse(atlas.IsValid(keyB), "Unmarked Batch B must not be committed.");
            }
            finally
            {
                atlas.Dispose();
                pool.Dispose();
                UnityEngine.Object.DestroyImmediate(texA);
                UnityEngine.Object.DestroyImmediate(texB);
            }
        }

        [UnityTest]
        public IEnumerator DependencyCompleteness_PerturbationModes_ProduceIdenticalGpuOutputs()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
            {
                Assert.Ignore("This GPU/API cannot execute the perturbation fixture.");
            }
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/com.infinity.render-pipeline/Tests/Editor/RenderGraphHazard.compute");
            Assert.IsNotNull(shader);

            var modes = new (ERGSchedulingMode mode, uint seed)[]
            {
                (ERGSchedulingMode.Default, 0u),
                (ERGSchedulingMode.DeclarationOrder, 0u),
                (ERGSchedulingMode.ReverseReady, 0u),
                (ERGSchedulingMode.DeterministicShuffle, 17u),
                (ERGSchedulingMode.DeterministicShuffle, 991u)
            };

            uint[] expected = { 11u, 23u, 37u };
            for (int m = 0; m < modes.Length; ++m)
            {
                uint[] output = null;
                yield return RunPerturbationCase(shader, modes[m].mode, modes[m].seed, data => output = data);
                Assert.IsNotNull(output);
                CollectionAssert.AreEqual(expected, output, $"Output diverged under {modes[m].mode} (seed {modes[m].seed}).");
            }
        }

        private static IEnumerator RunPerturbationCase(ComputeShader shader, ERGSchedulingMode mode, uint seed, Action<uint[]> onResult)
        {
            const int count = 1024;
            var pool = new ResourcePool();
            var graph = new RGBuilder("PerturbationGpu", pool, SystemInfo.supportsAsyncCompute)
            {
                schedulingMode = mode,
                schedulingSeed = seed
            };
            var desc = new BufferDescriptor(count, sizeof(uint));
            var outA = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, sizeof(uint));
            var outB = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, sizeof(uint));
            var outC = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, sizeof(uint));

            RGBufferHandle tmpAHandle = graph.CreateBuffer(desc);
            RGBufferHandle tmpBHandle = graph.CreateBuffer(desc);
            RGBufferHandle dstAHandle = graph.ImportBuffer(new BufferHandle(-1, desc, outA));
            RGBufferHandle dstBHandle = graph.ImportBuffer(new BufferHandle(-1, desc, outB));
            RGBufferHandle dstCHandle = graph.ImportBuffer(new BufferHandle(-1, desc, outC));

            AddComputeJob(graph, shader, "SeedA", default, tmpAHandle, 11, false);
            AddComputeJob(graph, shader, "SeedB", default, tmpBHandle, 23, SystemInfo.supportsAsyncCompute);
            AddComputeJob(graph, shader, "CopyA", tmpAHandle, dstAHandle, 0, SystemInfo.supportsAsyncCompute);
            AddComputeJob(graph, shader, "CopyB", tmpBHandle, dstBHandle, 0, false);
            AddComputeJob(graph, shader, "OverwriteTmpA", default, tmpAHandle, 37, false);
            AddComputeJob(graph, shader, "CopyTmpA2", tmpAHandle, dstCHandle, 0, SystemInfo.supportsAsyncCompute);

            bool executed = false;
            Exception failure = null;
            Action<ScriptableRenderContext, List<Camera>> render = (context, cameras) =>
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
            EditorWindow gameView = null;
            foreach (var window in Resources.FindObjectsOfTypeAll<EditorWindow>())
            {
                if (window.GetType().FullName == "UnityEditor.GameView") { gameView = window; break; }
            }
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

                var reqA = AsyncGPUReadback.Request(outA);
                var reqB = AsyncGPUReadback.Request(outB);
                var reqC = AsyncGPUReadback.Request(outC);
                while (!reqA.done || !reqB.done || !reqC.done) yield return null;
                Assert.IsFalse(reqA.hasError || reqB.hasError || reqC.hasError);
                var dataA = reqA.GetData<uint>();
                var dataB = reqB.GetData<uint>();
                var dataC = reqC.GetData<uint>();
                onResult(new[] { dataA[0], dataB[0], dataC[0] });
            }
            finally
            {
                RenderPipelineManager.beginContextRendering -= render;
                graph.Dispose();
                pool.Dispose();
                outA.Release();
                outB.Release();
                outC.Release();
            }
        }

        [Test]
        public void SchedulePasses_VaryingPassCounts_NeverAliasesCompileInfoLists()
        {
            var graph = new RGBuilder("CompileInfoAliasing", null, true);
            try
            {
                void RunFrame(int count, bool hoistLast)
                {
                    for (int i = 0; i < count; ++i)
                    {
                        RGTextureHandle targetHandle = graph.CreateTexture(ColorDesc("Target" + i));
                        RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Pass" + i));
                        passHandle.EnablePassCulling(false);
                        if (hoistLast && i == count - 1)
                        {
                            passHandle.EnableAsyncCompute(true);
                        }
                        passHandle.WriteTexture(targetHandle);
                        passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                    }
                    Compile(graph);
                    var seenCreateLists = new HashSet<List<int>[]>();
                    var seenReleaseLists = new HashSet<List<int>[]>();
                    for (int i = 0; i < graph.CompiledPassCount; ++i)
                    {
                        RGPassCompileInfo info = graph.CompiledPass(i);
                        Assert.IsTrue(seenCreateLists.Add(info.resourceCreateList), $"Pass {i} aliases resourceCreateList.");
                        Assert.IsTrue(seenReleaseLists.Add(info.resourceReleaseList), $"Pass {i} aliases resourceReleaseList.");
                    }
                    graph.ClearRecordedGraph();
                }

                // Grow -> reorder -> shrink -> reorder -> regrow previously aliased stale tail slots when swapping DynamicArrays.
                RunFrame(6, true);
                RunFrame(4, true);
                RunFrame(6, false);
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void DeclaredProducers_SitImmediatelyBeforeTheirOwnConsumerGroup()
        {
            var graph = new RGBuilder("ProducerNearConsumer", null, true);
            try
            {
                RGTextureHandle geoTargetHandle = graph.CreateTexture(ColorDesc("GeoTarget", 4));
                RGTextureHandle shadowTargetHandle = graph.CreateTexture(ColorDesc("ShadowTarget", 2));
                RGBufferHandle geoBatchHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "GeoBatch" });
                RGBufferHandle shadowBatchHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "ShadowBatch" });
                RGBufferHandle depthArgsHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "DepthArgs" });
                RGBufferHandle gbufferArgsHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "GBufferArgs" });
                RGBufferHandle cascadeArgsHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "CascadeArgs" });
                RGBufferHandle localArgsHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "LocalArgs" });

                void AddDeclaredTransfer(string name, RGBufferHandle outputHandle)
                {
                    RGTransferPassHandle<PassData> passHandle = graph.DeclareTransferPass<PassData>(new ProfilingSampler(name));
                    passHandle.WriteBuffer(outputHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGTransferEncoder commands) => { });
                }

                void AddDeclaredProducer(string name, RGBufferHandle inputHandle, RGBufferHandle outputHandle)
                {
                    RGComputePassHandle<PassData> passHandle = graph.DeclareComputePass<PassData>(new ProfilingSampler(name));
                    passHandle.ReadBuffer(inputHandle);
                    passHandle.WriteBuffer(outputHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }

                void AddRasterConsumer(string name, RGTextureHandle targetHandle, RGBufferHandle argsHandle, RenderBufferLoadAction load)
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler(name));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(targetHandle, 0, load, RenderBufferStoreAction.Store);
                    passHandle.ReadBuffer(argsHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }

                AddDeclaredTransfer("UploadGeoBatch", geoBatchHandle);
                AddDeclaredProducer("ProduceDepth", geoBatchHandle, depthArgsHandle);
                AddDeclaredProducer("ProduceGBuffer", geoBatchHandle, gbufferArgsHandle);
                AddDeclaredTransfer("UploadShadowBatch", shadowBatchHandle);
                AddDeclaredProducer("ProduceCascade", shadowBatchHandle, cascadeArgsHandle);
                AddDeclaredProducer("ProduceLocal", shadowBatchHandle, localArgsHandle);
                AddRasterConsumer("RasterDepth", geoTargetHandle, depthArgsHandle, RenderBufferLoadAction.Clear);
                AddRasterConsumer("RasterGBuffer", geoTargetHandle, gbufferArgsHandle, RenderBufferLoadAction.Load);
                AddRasterConsumer("RasterCascade", shadowTargetHandle, cascadeArgsHandle, RenderBufferLoadAction.Clear);
                AddRasterConsumer("RasterLocal", shadowTargetHandle, localArgsHandle, RenderBufferLoadAction.Load);

                Compile(graph);
                int depth = IndexOf(graph, "RasterDepth");
                int gbuffer = IndexOf(graph, "RasterGBuffer");
                int cascade = IndexOf(graph, "RasterCascade");
                int prodDepth = IndexOf(graph, "ProduceDepth");
                int prodGBuffer = IndexOf(graph, "ProduceGBuffer");
                int prodCascade = IndexOf(graph, "ProduceCascade");
                int prodLocal = IndexOf(graph, "ProduceLocal");

                Assert.Less(prodDepth, depth);
                Assert.Less(prodGBuffer, depth);
                Assert.Greater(prodCascade, gbuffer);
                Assert.Less(prodCascade, cascade);
                Assert.Greater(prodLocal, gbuffer);
                Assert.Less(prodLocal, cascade);
                Assert.AreEqual(graph.CompiledPass(depth).mergeGroup, graph.CompiledPass(gbuffer).mergeGroup);
                Assert.AreNotEqual(graph.CompiledPass(depth).mergeGroup, graph.CompiledPass(cascade).mergeGroup);
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void AsyncComputeOverride_False_DisablesHoisting_AndCannotForceUnsupportedAsync()
        {
            void AssertOrder(bool hardwareSupported, bool? overrideValue, bool expectAsync)
            {
                var graph = new RGBuilder("AsyncOverride", null, hardwareSupported)
                {
                    asyncComputeOverride = overrideValue
                };
                try
                {
                    RGTextureHandle depthHandle = graph.CreateTexture(DepthDesc("Depth"));
                    RGTextureHandle shadowHandle = graph.CreateTexture(DepthDesc("ShadowMap"));
                    RGTextureHandle ssrHandle = graph.CreateTexture(ColorDesc("SSR"));
                    {
                        RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterDepth"));
                        passHandle.EnablePassCulling(false);
                        passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                        passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                    }
                    {
                        RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterShadow"));
                        passHandle.EnablePassCulling(false);
                        passHandle.SetDepthStencilAttachment(shadowHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                        passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                    }
                    {
                        RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("ComputeSSR"));
                        passHandle.EnablePassCulling(false);
                        passHandle.EnableAsyncCompute(true);
                        passHandle.ReadTexture(depthHandle);
                        passHandle.WriteTexture(ssrHandle);
                        passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                    }

                    graph.GetTextureProducer(ssrHandle, out string queue);
                    Assert.AreEqual(expectAsync ? "AsyncCompute" : "Graphics", queue);

                    Compile(graph);
                    int shadow = IndexOf(graph, "RasterShadow");
                    int ssr = IndexOf(graph, "ComputeSSR");
                    Assert.AreEqual(expectAsync, graph.CompiledPass(ssr).enableAsyncCompute);
                    if (expectAsync)
                    {
                        Assert.Less(ssr, shadow);
                    }
                    else
                    {
                        Assert.Less(shadow, ssr);
                    }
                }
                finally
                {
                    graph.Dispose();
                }
            }

            AssertOrder(hardwareSupported: true, overrideValue: null, expectAsync: true);
            AssertOrder(hardwareSupported: true, overrideValue: false, expectAsync: false);
            AssertOrder(hardwareSupported: false, overrideValue: true, expectAsync: false);
        }

        [Test]
        public void LightLoopInputs_IncludeCookiesFalse_OmitsCookieReadEdges()
        {
            var graph = new RGBuilder("LightLoopCookieGate", null, true);
            try
            {
                RGBufferHandle zBinsHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "ZBins" });
                RGBufferHandle tileMasksHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "TileMasks" });
                RGBufferHandle cookiesHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "LightCookies" });
                RGTextureHandle cookieAtlasHandle = graph.CreateTexture(ColorDesc("LightCookieAtlas"));

                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("ProduceZBins"));
                    passHandle.EnablePassCulling(false);
                    passHandle.WriteBuffer(zBinsHandle);
                    passHandle.WriteBuffer(tileMasksHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("ComputeLightCookies"));
                    passHandle.EnablePassCulling(false);
                    passHandle.WriteBuffer(cookiesHandle);
                    passHandle.WriteTexture(cookieAtlasHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("ComputeContactShadow"));
                    passHandle.EnablePassCulling(false);
                    passHandle.EnableAsyncCompute(true);
                    var lightLoopNoCookies = new LightLoopInputs
                    {
                        zBinsHandle = zBinsHandle,
                        tileMasksHandle = tileMasksHandle,
                        cookiesHandle = cookiesHandle,
                        cookieAtlasHandle = cookieAtlasHandle,
                        hasCookies = false,
                        hasCookieAtlas = false
                    };
                    lightLoopNoCookies.Read(passHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("ComputeVolumetricFog"));
                    passHandle.EnablePassCulling(false);
                    passHandle.EnableAsyncCompute(true);
                    var lightLoopWithCookies = new LightLoopInputs
                    {
                        zBinsHandle = zBinsHandle,
                        tileMasksHandle = tileMasksHandle,
                        cookiesHandle = cookiesHandle,
                        cookieAtlasHandle = cookieAtlasHandle,
                        hasCookies = true,
                        hasCookieAtlas = true
                    };
                    lightLoopWithCookies.Read(passHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }

                Compile(graph);
                int contact = IndexOf(graph, "ComputeContactShadow");
                int fog = IndexOf(graph, "ComputeVolumetricFog");
                IRGPass contactPass = graph.CompiledPass(contact).pass;
                IRGPass fogPass = graph.CompiledPass(fog).pass;

                Assert.AreEqual(2, contactPass.resourceReadLists[(int)ERGResourceType.Buffer].Count, "ContactShadow reads only ZBins and TileMasks.");
                Assert.AreEqual(0, contactPass.resourceReadLists[(int)ERGResourceType.Texture].Count, "ContactShadow must not declare a LightCookieAtlas read.");
                Assert.AreEqual(3, fogPass.resourceReadLists[(int)ERGResourceType.Buffer].Count, "VolumetricFog keeps ZBins, TileMasks, and LightCookies reads.");
                Assert.AreEqual(1, fogPass.resourceReadLists[(int)ERGResourceType.Texture].Count, "VolumetricFog keeps its LightCookieAtlas read.");
            }
            finally
            {
                graph.Dispose();
            }
        }

        private static void AddComputeJob(RGBuilder graph, ComputeShader shader, string name,
            RGBufferHandle inputHandle, RGBufferHandle outputHandle, int value, bool async)
        {
            bool copy = inputHandle.IsValid();
            RGComputePassHandle<ComputeJobData> passHandle = graph.AddComputePass<ComputeJobData>(new ProfilingSampler(name));
            passHandle.EnableAsyncCompute(async);
            passHandle.EnablePassCulling(false);
            ref ComputeJobData data = ref passHandle.GetPassData();
            data.shader = shader;
            data.kernel = shader.FindKernel(copy ? "Copy" : "Write");
            data.value = value;
            data.inputHandle = copy ? passHandle.ReadBuffer(inputHandle) : default;
            data.outputHandle = passHandle.WriteBuffer(outputHandle);
            passHandle.SetExecuteFunc((in ComputeJobData d, in RGComputeEncoder commands) =>
            {
                commands.SetComputeIntParam(d.shader, Shader.PropertyToID("Count"), 1024);
                commands.SetComputeIntParam(d.shader, Shader.PropertyToID("Value"), d.value);
                if (d.inputHandle.IsValid())
                {
                    commands.SetComputeBufferParam(d.shader, d.kernel, Shader.PropertyToID("Input"), d.inputHandle);
                }
                commands.SetComputeBufferParam(d.shader, d.kernel, Shader.PropertyToID("Output"), d.outputHandle);
                commands.DispatchCompute(d.shader, d.kernel, 16, 1, 1);
            });
        }
    }
}
