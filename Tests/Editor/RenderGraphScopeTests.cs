using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RendererUtils;
using UnityEngine.TestTools;
using InfinityTech.Rendering.GPUResource;

namespace InfinityTech.Rendering.RenderGraph.Tests
{
    public class RenderGraphScopeTests
    {
        private struct PassData { }

        private sealed class RollbackRecordingExtension : IRGGraphExtension
        {
            public readonly List<int> items = new List<int>();
            public int lastTruncateCheckpoint = -1;
            public int truncateCallCount;

            public void Contribute(RGBuilder builder) { }

            public void Clear()
            {
                items.Clear();
            }

            public int CaptureScopeCheckpoint() => items.Count;

            public void TruncateScope(int checkpoint)
            {
                truncateCallCount++;
                lastTruncateCheckpoint = checkpoint;
                if (checkpoint < items.Count)
                {
                    items.RemoveRange(checkpoint, items.Count - checkpoint);
                }
            }

            public void Dispose()
            {
                items.Clear();
            }
        }

        private static TextureDescriptor ColorDescriptor(string name, int width = 8, int height = 8, ETextureSizingDomain domain = ETextureSizingDomain.Exact)
        {
            return new TextureDescriptor(width, height, domain)
            {
                name = name,
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R8G8B8A8_UNorm,
                enableRandomWrite = true
            };
        }

        private static void Compile(RGBuilder graph)
        {
            typeof(RGBuilder).GetMethod("CompilePass", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(graph, null);
        }

        private static RGResourceFactory ResourcesOf(RGBuilder graph)
        {
            return (RGResourceFactory)typeof(RGBuilder).GetField("m_Resources", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(graph);
        }

        private static RGRendererListContext RendererListsOf(RGBuilder graph)
        {
            return (RGRendererListContext)typeof(RGBuilder).GetField("m_RendererListRecords", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(graph);
        }

        private static List<IRGPass> DeclaredPassesOf(RGBuilder graph)
        {
            return (List<IRGPass>)typeof(RGBuilder).GetField("m_DeclaredPasses", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(graph);
        }

        private static List<RGProfileScope> ProfileScopesOf(RGBuilder graph)
        {
            return (List<RGProfileScope>)typeof(RGBuilder).GetField("m_ProfileScopes", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(graph);
        }

        private static List<RGProfileScope> OpenProfileScopesOf(RGBuilder graph)
        {
            return (List<RGProfileScope>)typeof(RGBuilder).GetField("m_OpenScopes", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(graph);
        }

        private static bool HasSampler(List<ProfilingSampler> samplers, ProfilingSampler target)
        {
            if (samplers == null)
            {
                return false;
            }
            for (int i = 0; i < samplers.Count; ++i)
            {
                if (ReferenceEquals(samplers[i], target))
                {
                    return true;
                }
            }
            return false;
        }

        [Test]
        public void Scoper_MultiScopeKeyIsolation_AndNegativeKeyPacking()
        {
            var graph = new RGBuilder("ScopeIsolation");
            try
            {
                var depthKey = new RGResourceKey("_DepthTexture");
                var bufferKey = new RGResourceKey("_SharedScopeBuffer");
                const int negativeKey = -98765;

                RGTextureHandle tex1Handle;
                RGTextureHandle tex2Handle;
                RGBufferHandle buf1Handle;
                RGBufferHandle buf2Handle;
                RGTextureHandle neg1Handle;
                RGTextureHandle neg2Handle;

                using (RGScopeHandle scope1Handle = graph.BeginScope(new ProfilingSampler("CamA"), ERGSchedulingBoundary.OrderedScope))
                {
                    Assert.AreEqual(1, (int)scope1Handle.id);
                    Assert.AreEqual(scope1Handle.id, graph.currentScopeId);
                    tex1Handle = graph.scoper.CreateAndRegisterTexture(depthKey, ColorDescriptor("DepthA"));
                    buf1Handle = graph.scoper.CreateBuffer(bufferKey, new BufferDescriptor(4, sizeof(uint)) { name = "BufA" });
                    neg1Handle = graph.scoper.CreateAndRegisterTexture(negativeKey, ColorDescriptor("NegA"));

                    Assert.IsTrue(graph.scoper.TryQueryTexture(depthKey, out RGTextureHandle queriedTexHandle));
                    Assert.AreEqual(tex1Handle.handle.index, queriedTexHandle.handle.index);
                    Assert.IsTrue(graph.scoper.TryQueryBuffer(bufferKey, out RGBufferHandle queriedBufHandle));
                    Assert.AreEqual(buf1Handle.handle.index, queriedBufHandle.handle.index);
                    Assert.IsTrue(graph.scoper.TryQueryTexture(negativeKey, out RGTextureHandle queriedNegHandle));
                    Assert.AreEqual(neg1Handle.handle.index, queriedNegHandle.handle.index);

                    RGTextureHandle conflictingHandle = graph.CreateTexture(ColorDescriptor("DepthA_Conflict"));
                    Assert.Throws<InvalidOperationException>(() => graph.scoper.RegisterTexture(depthKey, conflictingHandle));
                }

                Assert.AreEqual(RGScopeId.Root, graph.currentScopeId);
                Assert.IsFalse(graph.scoper.TryQueryTexture(depthKey, out _));
                Assert.IsFalse(graph.scoper.TryQueryBuffer(bufferKey, out _));
                Assert.IsFalse(graph.scoper.TryQueryTexture(negativeKey, out _));

                using (RGScopeHandle scope2Handle = graph.BeginScope(new ProfilingSampler("CamB"), ERGSchedulingBoundary.OrderedScope))
                {
                    Assert.AreEqual(2, (int)scope2Handle.id);
                    tex2Handle = graph.scoper.CreateAndRegisterTexture(depthKey, ColorDescriptor("DepthB"));
                    buf2Handle = graph.scoper.CreateBuffer(bufferKey, new BufferDescriptor(4, sizeof(uint)) { name = "BufB" });
                    neg2Handle = graph.scoper.CreateAndRegisterTexture(negativeKey, ColorDescriptor("NegB"));

                    Assert.AreNotEqual(tex1Handle.handle.index, tex2Handle.handle.index);
                    Assert.AreNotEqual(buf1Handle.handle.index, buf2Handle.handle.index);
                    Assert.AreNotEqual(neg1Handle.handle.index, neg2Handle.handle.index);

                    Assert.IsTrue(graph.scoper.TryQueryTexture(depthKey, out RGTextureHandle queriedTexHandle));
                    Assert.AreEqual(tex2Handle.handle.index, queriedTexHandle.handle.index);
                    Assert.IsTrue(graph.scoper.TryQueryBuffer(bufferKey, out RGBufferHandle queriedBufHandle));
                    Assert.AreEqual(buf2Handle.handle.index, queriedBufHandle.handle.index);
                    Assert.IsTrue(graph.scoper.TryQueryTexture(negativeKey, out RGTextureHandle queriedNegHandle));
                    Assert.AreEqual(neg2Handle.handle.index, queriedNegHandle.handle.index);
                }
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void Scoper_RootScopeFallback_AndLocalOverride()
        {
            var graph = new RGBuilder("RootFallback");
            try
            {
                var sharedKey = new RGResourceKey("_RayTracingInstances");
                var sharedTexKey = new RGResourceKey("_FrameLUT");

                RGBufferHandle rootBufHandle = graph.scoper.CreateBuffer(sharedKey, new BufferDescriptor(4, sizeof(uint)) { name = "RootRT" });
                RGTextureHandle rootTexHandle = graph.scoper.CreateAndRegisterTexture(sharedTexKey, ColorDescriptor("RootLUT"));

                using (graph.BeginScope(new ProfilingSampler("CamA")))
                {
                    Assert.IsTrue(graph.scoper.TryQueryBuffer(sharedKey, out RGBufferHandle fallbackBufHandle));
                    Assert.AreEqual(rootBufHandle.handle.index, fallbackBufHandle.handle.index);
                    Assert.IsTrue(graph.scoper.TryQueryTexture(sharedTexKey, out RGTextureHandle fallbackTexHandle));
                    Assert.AreEqual(rootTexHandle.handle.index, fallbackTexHandle.handle.index);

                    RGTextureHandle camTexHandle = graph.scoper.CreateAndRegisterTexture(sharedTexKey, ColorDescriptor("CamLUT"));
                    Assert.IsTrue(graph.scoper.TryQueryTexture(sharedTexKey, out RGTextureHandle overrideTexHandle));
                    Assert.AreEqual(camTexHandle.handle.index, overrideTexHandle.handle.index);
                    Assert.AreNotEqual(rootTexHandle.handle.index, overrideTexHandle.handle.index);
                }

                Assert.IsTrue(graph.scoper.TryQueryTexture(sharedTexKey, out RGTextureHandle restoredRootHandle));
                Assert.AreEqual(rootTexHandle.handle.index, restoredRootHandle.handle.index);
                Assert.IsTrue(graph.scoper.TryQueryBuffer(sharedKey, out RGBufferHandle restoredBufHandle));
                Assert.AreEqual(rootBufHandle.handle.index, restoredBufHandle.handle.index);
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void TextureCapacityContext_SwitchesPerScope_AndRestoresParent()
        {
            var graph = new RGBuilder("PerScopeCapacity");
            try
            {
                var rootCap = new TextureCapacityContext(new int2(128, 128), new int2(256, 256));
                var camACap = new TextureCapacityContext(new int2(640, 480), new int2(1280, 720));
                var camAUpdatedCap = new TextureCapacityContext(new int2(704, 512), new int2(1344, 768));
                var camBCap = new TextureCapacityContext(new int2(320, 240), new int2(512, 512));

                graph.SetTextureCapacity(rootCap);
                RGTextureHandle rootTexHandle = graph.CreateTexture(ColorDescriptor("RootRel", 64, 64, ETextureSizingDomain.Internal));
                Assert.AreEqual(128, graph.GetTextureDescriptor(rootTexHandle).allocationWidth);
                Assert.AreEqual(128, graph.GetTextureDescriptor(rootTexHandle).allocationHeight);

                using (RGScopeHandle scopeAHandle = graph.BeginScope(new ProfilingSampler("CamA"), camACap, ERGSchedulingBoundary.OrderedScope))
                {
                    RGTextureHandle internalAHandle = graph.CreateTexture(ColorDescriptor("IntA", 320, 240, ETextureSizingDomain.Internal));
                    RGTextureHandle displayAHandle = graph.CreateTexture(ColorDescriptor("DispA", 320, 240, ETextureSizingDomain.Display));
                    Assert.AreEqual(640, graph.GetTextureDescriptor(internalAHandle).allocationWidth);
                    Assert.AreEqual(480, graph.GetTextureDescriptor(internalAHandle).allocationHeight);
                    Assert.AreEqual(1280, graph.GetTextureDescriptor(displayAHandle).allocationWidth);
                    Assert.AreEqual(720, graph.GetTextureDescriptor(displayAHandle).allocationHeight);

                    using (graph.BeginScope(new ProfilingSampler("Inherited")))
                    {
                        RGTextureHandle inheritedHandle = graph.CreateTexture(ColorDescriptor("Inherited", 100, 100, ETextureSizingDomain.Internal));
                        Assert.AreEqual(640, graph.GetTextureDescriptor(inheritedHandle).allocationWidth);
                    }

                    graph.SetTextureCapacity(camAUpdatedCap);
                    using (graph.BeginScope(new ProfilingSampler("CamB"), camBCap))
                    {
                        RGTextureHandle internalBHandle = graph.CreateTexture(ColorDescriptor("IntB", 160, 120, ETextureSizingDomain.Internal));
                        Assert.AreEqual(320, graph.GetTextureDescriptor(internalBHandle).allocationWidth);
                        Assert.AreEqual(240, graph.GetTextureDescriptor(internalBHandle).allocationHeight);
                    }

                    RGTextureHandle afterBHandle = graph.CreateTexture(ColorDescriptor("AfterB", 100, 100, ETextureSizingDomain.Internal));
                    Assert.AreEqual(704, graph.GetTextureDescriptor(afterBHandle).allocationWidth);
                    Assert.AreEqual(512, graph.GetTextureDescriptor(afterBHandle).allocationHeight);

                    Assert.IsTrue(scopeAHandle.id > 0);
                }

                RGTextureHandle afterAHandle = graph.CreateTexture(ColorDescriptor("AfterA", 64, 64, ETextureSizingDomain.Internal));
                Assert.AreEqual(128, graph.GetTextureDescriptor(afterAHandle).allocationWidth);
                Assert.AreEqual(128, graph.GetTextureDescriptor(afterAHandle).allocationHeight);

                using (RGScopeHandle abortHandle = graph.BeginScope(new ProfilingSampler("Aborted"), camBCap))
                {
                    graph.DiscardScope(abortHandle.id);
                }
                RGTextureHandle afterAbortHandle = graph.CreateTexture(ColorDescriptor("AfterAbort", 64, 64, ETextureSizingDomain.Internal));
                Assert.AreEqual(128, graph.GetTextureDescriptor(afterAbortHandle).allocationWidth);
                Assert.AreEqual(128, graph.GetTextureDescriptor(afterAbortHandle).allocationHeight);
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void EndScope_OutOfOrderThrows_AndStaleHandleAfterClearIsNoOp()
        {
            var graph = new RGBuilder("ScopeOrder");
            try
            {
                RGScopeHandle outerHandle = graph.BeginScope(new ProfilingSampler("Outer"));
                RGScopeHandle innerHandle = graph.BeginScope(new ProfilingSampler("Inner"));

                Assert.Throws<InvalidOperationException>(() => graph.EndScope(outerHandle.id));
                Assert.Throws<InvalidOperationException>(() => graph.EndScope(RGScopeId.Root));

                innerHandle.Dispose();
                outerHandle.Dispose();
                outerHandle.Dispose();
                Assert.AreEqual(RGScopeId.Root, graph.currentScopeId);

                RGScopeHandle staleHandle = graph.BeginScope(new ProfilingSampler("Stale"));
                graph.ClearRecordedGraph();
                RGScopeHandle nextFrameHandle = graph.BeginScope(new ProfilingSampler("NextFrame"));
                Assert.DoesNotThrow(() => staleHandle.Dispose());
                Assert.AreEqual(nextFrameHandle.id, graph.currentScopeId);
                nextFrameHandle.Dispose();
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void ImportBackbuffer_AllowsDistinctLogicalViews_SharingPhysicalIdentity()
        {
            var cameraTarget = new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);
            var otherTexture = new RenderTexture(16, 16, 0);
            RTHandle nonBackbufferHandle = RTHandles.Alloc(otherTexture);
            var graph = new RGBuilder("MultiViewBackbuffer");
            try
            {
                RGResourceFactory resources = ResourcesOf(graph);
                var descA = new TextureDescriptor(960, 1080) { name = "CamAOutput", colorFormat = GraphicsFormat.R8G8B8A8_UNorm, dimension = TextureDimension.Tex2D };
                var descADup = new TextureDescriptor(960, 1080) { name = "CamAOutputAgain", colorFormat = GraphicsFormat.R8G8B8A8_UNorm, dimension = TextureDimension.Tex2D };
                var descB = new TextureDescriptor(640, 480) { name = "CamBOutput", colorFormat = GraphicsFormat.R8G8B8A8_UNorm, dimension = TextureDimension.Tex2D };
                var descOther = new TextureDescriptor(16, 16) { name = "OtherTarget", colorFormat = otherTexture.graphicsFormat, dimension = TextureDimension.Tex2D };

                RGTextureHandle viewAHandle = graph.ImportBackbuffer(cameraTarget, descA);
                RGTextureHandle viewADupHandle = graph.ImportBackbuffer(cameraTarget, descADup);
                RGTextureHandle viewBHandle = graph.ImportBackbuffer(cameraTarget, descB);
                RGTextureHandle otherBackbufferHandle = graph.ImportBackbuffer(new RenderTargetIdentifier(otherTexture), descOther);

                Assert.AreEqual(viewAHandle.handle.index, viewADupHandle.handle.index);
                Assert.AreNotEqual(viewAHandle.handle.index, viewBHandle.handle.index);
                Assert.AreEqual(960, graph.GetTextureDescriptor(viewAHandle).width);
                Assert.AreEqual(640, graph.GetTextureDescriptor(viewBHandle).width);

                Assert.AreSame(resources.GetTexture(viewAHandle), resources.GetTexture(viewBHandle));
                Assert.AreNotSame(resources.GetTexture(viewAHandle), resources.GetTexture(otherBackbufferHandle));
                Assert.AreEqual(resources.GetPhysicalTextureIndex(viewAHandle.handle.index), resources.GetPhysicalTextureIndex(viewBHandle.handle.index));
                Assert.IsTrue(resources.TryGetPhysicalTextureIdentity(viewAHandle.handle.index, out RenderTargetIdentifier idA));
                Assert.IsTrue(resources.TryGetPhysicalTextureIdentity(viewBHandle.handle.index, out RenderTargetIdentifier idB));
                Assert.AreEqual(cameraTarget, idA);
                Assert.AreEqual(cameraTarget, idB);

                // Non-backbuffer imports still reject conflicting descriptors even via ImportBackbuffer.
                graph.ClearRecordedGraph();
                var importedDesc = new TextureDescriptor(16, 16) { name = "Imported" };
                resources.ImportTexture(nonBackbufferHandle, importedDesc);
                importedDesc.width = 12;
                Assert.Throws<InvalidOperationException>(() => graph.ImportBackbuffer(new RenderTargetIdentifier(otherTexture), importedDesc));
            }
            finally
            {
                graph.Dispose();
                nonBackbufferHandle.Release();
                UnityEngine.Object.DestroyImmediate(otherTexture);
            }
        }

        [Test]
        public void DiscardScope_RollsBackPassesResourcesListsExtensionsScoperAndRecordingLeases()
        {
            var pool = new ResourcePool();
            var graph = new RGBuilder("ScopeRollback", pool);
            var extension = new RollbackRecordingExtension();
            graph.extension = extension;
            BufferHandle pooledBufferHandle = pool.GetBuffer(new BufferDescriptor(4, sizeof(uint)) { name = "PooledImport" });
            ResourceUsage usage = pool.BufferUsage(pooledBufferHandle.buffer);
            try
            {
                var rootKey = new RGResourceKey("_RootRollbackKey");
                var cam1Key = new RGResourceKey("_Cam1RollbackKey");
                var cam2Key = new RGResourceKey("_Cam2RollbackKey");
                var rootCap = new TextureCapacityContext(new int2(128, 128), new int2(128, 128));
                var cam1Cap = new TextureCapacityContext(new int2(256, 256), new int2(256, 256));
                var cam2Cap = new TextureCapacityContext(new int2(512, 512), new int2(512, 512));
                var outerProfiler = new ProfilingSampler("OuterFeature");
                var innerProfiler = new ProfilingSampler("InnerFeature");

                graph.SetTextureCapacity(rootCap);
                graph.scoper.CreateBuffer(rootKey, new BufferDescriptor(1, sizeof(uint)) { name = "RootBuf" });
                extension.items.Add(10);
                {
                    RGComputePassHandle<PassData> rootPassHandle = graph.AddComputePass<PassData>(new ProfilingSampler("RootPass"));
                    rootPassHandle.EnablePassCulling(false);
                    rootPassHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder encoder) => { });
                }

                RGTextureHandle cam1TexHandle;
                RGRendererListHandle cam1ListHandle;
                using (RGScopeHandle cam1ScopeHandle = graph.BeginScope(new ProfilingSampler("Cam1"), cam1Cap))
                {
                    cam1TexHandle = graph.scoper.CreateAndRegisterTexture(cam1Key, ColorDescriptor("Cam1Tex"));
                    cam1ListHandle = graph.CreateRendererList(default(RendererListParams));
                    extension.items.Add(20);
                    RGComputePassHandle<PassData> cam1PassHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Cam1Pass"));
                    cam1PassHandle.EnablePassCulling(false);
                    cam1PassHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder encoder) => { });
                }

                RGResourceFactory resources = ResourcesOf(graph);
                RGRendererListContext rendererLists = RendererListsOf(graph);
                int passCountBeforeCam2 = graph.passCount;
                int declaredCountBeforeCam2 = DeclaredPassesOf(graph).Count;
                int bufferCountBeforeCam2 = resources.GetResourceCount((int)ERGResourceType.Buffer);
                int textureCountBeforeCam2 = resources.GetResourceCount((int)ERGResourceType.Texture);
                int constantUnitsBeforeCam2 = resources.constants.Length;
                int listCountBeforeCam2 = rendererLists.Count;
                int profileCountBeforeCam2 = ProfileScopesOf(graph).Count;

                Assert.IsTrue(usage.CanWriteCpu);

                RGTextureHandle abortedTexHandle;
                RGBufferHandle abortedImportHandle;
                RGRendererListHandle abortedListHandle;
                RGScopeId abortedScopeId;
                using (new RGProfilingScope(graph, outerProfiler))
                {
                    using (RGScopeHandle cam2ScopeHandle = graph.BeginScope(new ProfilingSampler("Cam2"), cam2Cap))
                    {
                        abortedScopeId = cam2ScopeHandle.id;
                        abortedTexHandle = graph.scoper.CreateAndRegisterTexture(cam2Key, ColorDescriptor("Cam2Tex"));
                        abortedImportHandle = graph.ImportBuffer(pooledBufferHandle);
                        Assert.IsFalse(usage.CanWriteCpu, "Importing a pooled buffer acquires a recording lease.");

                        abortedListHandle = graph.CreateRendererList(default(RendererListParams));
                        extension.items.Add(30);
                        extension.items.Add(31);

                        using (new RGProfilingScope(graph, innerProfiler))
                        {
                            RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Cam2Pass"));
                            passHandle.WriteConstants(new Vector4(1, 2, 3, 4));
                            passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder encoder) => { });

                            RGComputePassHandle<PassData> declaredHandle = graph.DeclareComputePass<PassData>(new ProfilingSampler("Cam2Declared"));
                            declaredHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder encoder) => { });

                            graph.DiscardScope(cam2ScopeHandle.id);
                        }
                    }
                }

                Assert.AreEqual(RGScopeId.Root, graph.currentScopeId);
                Assert.AreEqual(passCountBeforeCam2, graph.passCount);
                Assert.AreEqual(declaredCountBeforeCam2, DeclaredPassesOf(graph).Count);
                Assert.AreEqual(bufferCountBeforeCam2, resources.GetResourceCount((int)ERGResourceType.Buffer));
                Assert.AreEqual(textureCountBeforeCam2, resources.GetResourceCount((int)ERGResourceType.Texture));
                Assert.AreEqual(constantUnitsBeforeCam2, resources.constants.Length);
                Assert.AreEqual(listCountBeforeCam2, rendererLists.Count);
                Assert.AreEqual(profileCountBeforeCam2 + 1, ProfileScopesOf(graph).Count);
                Assert.AreEqual(0, OpenProfileScopesOf(graph).Count);
                Assert.AreEqual(0, ProfileScopesOf(graph)[profileCountBeforeCam2].passes.Count, "Outer profiling scope must drop passes from discarded scope.");
                Assert.AreEqual(1, extension.truncateCallCount);
                Assert.AreEqual(2, extension.lastTruncateCheckpoint);
                CollectionAssert.AreEqual(new[] { 10, 20 }, extension.items);
                Assert.IsTrue(usage.CanWriteCpu, "Discarding the scope releases the imported buffer recording lease.");
                Assert.AreEqual(ERGRendererListCompileState.Released, rendererLists.GetState(abortedListHandle));
                Assert.AreEqual(ERGRendererListCompileState.Declared, rendererLists.GetState(cam1ListHandle));
                Assert.IsTrue(graph.scoper.TryQueryBuffer(rootKey, out _));
                Assert.IsFalse(graph.scoper.TryQueryTexture(cam2Key, out _));
                RGTextureHandle rootCheckHandle = graph.CreateTexture(ColorDescriptor("RootCheck", 32, 32, ETextureSizingDomain.Internal));
                Assert.AreEqual(128, graph.GetTextureDescriptor(rootCheckHandle).allocationWidth);
                Assert.AreEqual(abortedTexHandle.handle.index, rootCheckHandle.handle.index);
                Assert.AreNotEqual(abortedTexHandle.handle.generation, rootCheckHandle.handle.generation);
                Assert.Throws<InvalidOperationException>(() => resources.RequireLive(abortedTexHandle.handle, "StaleTex"));
                Assert.Throws<InvalidOperationException>(() => resources.RequireLive(abortedImportHandle.handle, "StaleImport"));

                // Calling DiscardScope again on the same aborted scope must be a no-op and leave later scopes intact.
                using (RGScopeHandle cam3ScopeHandle = graph.BeginScope(new ProfilingSampler("Cam3"), cam1Cap))
                {
                    RGTextureHandle cam3TexHandle = graph.scoper.CreateAndRegisterTexture(cam2Key, ColorDescriptor("Cam3Tex"));
                    RGBufferHandle reimportedHandle = graph.ImportBuffer(pooledBufferHandle);
                    Assert.IsFalse(usage.CanWriteCpu);
                    Assert.IsTrue(reimportedHandle.IsValid());

                    graph.DiscardScope(abortedScopeId);
                    Assert.IsTrue(graph.scoper.TryQueryTexture(cam2Key, out RGTextureHandle stillCam3Handle));
                    Assert.AreEqual(cam3TexHandle.handle.index, stillCam3Handle.handle.index);
                }

                // DiscardScope(0) rolls back frame-scope work while keeping root scope 0 usable.
                graph.DiscardScope(RGScopeId.Root);
                Assert.AreEqual(0, graph.passCount);
                Assert.AreEqual(0, DeclaredPassesOf(graph).Count);
                Assert.AreEqual(0, resources.GetResourceCount((int)ERGResourceType.Buffer));
                Assert.AreEqual(0, resources.GetResourceCount((int)ERGResourceType.Texture));
                Assert.AreEqual(0, resources.constants.Length);
                Assert.AreEqual(0, rendererLists.Count);
                Assert.AreEqual(RGScopeId.Root, graph.currentScopeId);
                Assert.IsTrue(usage.CanWriteCpu);
                Assert.IsFalse(graph.scoper.TryQueryBuffer(rootKey, out _));
                Assert.Throws<InvalidOperationException>(() => resources.RequireLive(cam1TexHandle.handle, "StaleCam1Tex"));

                using (graph.BeginScope(new ProfilingSampler("AfterRootDiscard"), cam1Cap))
                {
                    RGTextureHandle freshHandle = graph.CreateTexture(ColorDescriptor("Fresh", 64, 64, ETextureSizingDomain.Internal));
                    Assert.AreEqual(256, graph.GetTextureDescriptor(freshHandle).allocationWidth);
                }
            }
            finally
            {
                graph.Dispose();
                pool.ReleaseBuffer(pooledBufferHandle);
                pool.Dispose();
            }
        }

        [Test]
        public void ScopeSamplers_BakeOuterRunsSplitAcrossSegments_AndRespectCallbackLifecycle()
        {
            var graph = new RGBuilder("ScopeBake", null, true);
            try
            {
                var camSampler = new ProfilingSampler("CameraScope");
                var featureSampler = new ProfilingSampler("FeatureScope");
                int callbackCount = 0;
                bool lastSucceeded = false;

                RGScopeId camScopeId;
                using (RGScopeHandle camScopeHandle = graph.BeginScope(camSampler, ERGSchedulingBoundary.OrderedScope, succeeded =>
                {
                    callbackCount++;
                    lastSucceeded = succeeded;
                }))
                {
                    camScopeId = camScopeHandle.id;
                    using (new RGProfilingScope(graph, featureSampler))
                    {
                        RGComputePassHandle<PassData> gfxPassHandle = graph.AddComputePass<PassData>(new ProfilingSampler("GraphicsPass"));
                        gfxPassHandle.EnablePassCulling(false);
                        gfxPassHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder encoder) => { });

                        RGComputePassHandle<PassData> asyncPassHandle = graph.AddComputePass<PassData>(new ProfilingSampler("AsyncPass"));
                        asyncPassHandle.EnableAsyncCompute(true);
                        asyncPassHandle.EnablePassCulling(false);
                        asyncPassHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder encoder) => { });
                    }
                    RGComputePassHandle<PassData> declaredPassHandle = graph.DeclareComputePass<PassData>(new ProfilingSampler("DeclaredPass"));
                    declaredPassHandle.EnablePassCulling(false);
                    declaredPassHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder encoder) => { });
                }

                Assert.AreEqual((int)camScopeId, graph.GetPass(0).scopeId);
                Assert.AreEqual((int)camScopeId, graph.GetPass(1).scopeId);
                Assert.AreEqual(0, graph.GetPass(0).declarationIndex);
                Assert.AreEqual(1, graph.GetPass(1).declarationIndex);
                Assert.AreEqual(2, DeclaredPassesOf(graph)[0].declarationIndex);

                Compile(graph);
                // DeclaredPass (no consumer/inputs) runs first (Priority 1); with async compute supported,
                // AsyncPass hoists ahead of independent GraphicsPass (Priority 3).
                RGPassCompileInfo declared = graph.CompiledPass(0);
                RGPassCompileInfo asyncPass = graph.CompiledPass(1);
                RGPassCompileInfo graphics = graph.CompiledPass(2);
                Assert.AreEqual("DeclaredPass", declared.pass.name);
                Assert.AreEqual("FeatureScope/AsyncPass", asyncPass.pass.name);
                Assert.AreEqual("FeatureScope/GraphicsPass", graphics.pass.name);
                Assert.AreNotEqual(declared.segment, asyncPass.segment);
                Assert.AreNotEqual(asyncPass.segment, graphics.segment);
                Assert.AreSame(camSampler, declared.beginSamples[0]);
                Assert.IsFalse(HasSampler(declared.beginSamples, featureSampler));
                Assert.AreSame(camSampler, asyncPass.beginSamples[0]);
                Assert.AreSame(featureSampler, asyncPass.beginSamples[1]);
                Assert.AreSame(camSampler, asyncPass.endSamples[0], "Outer scope sampler must end after inner feature sampler.");
                Assert.AreSame(featureSampler, asyncPass.endSamples[1]);
                Assert.AreSame(camSampler, graphics.beginSamples[0], "Outer scope sampler must reopen before inner feature sampler on next segment.");
                Assert.AreSame(featureSampler, graphics.beginSamples[1]);
                Assert.AreSame(camSampler, graphics.endSamples[0]);
                Assert.AreSame(featureSampler, graphics.endSamples[1]);

                graph.MarkScopeCompleted(camScopeId, true);
                graph.MarkScopeCompleted(camScopeId, false);
                Assert.AreEqual(1, callbackCount);
                Assert.IsTrue(lastSucceeded);
                Assert.IsTrue(graph.GetScopeRecord(camScopeId).completed);
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void Scoper_DiscardScope_AllocatesNoManagedMemory()
        {
            var graph = new RGBuilder("DiscardAlloc");
            try
            {
                var keyA = new RGResourceKey("_AllocKeyA");
                var keyB = new RGResourceKey("_AllocKeyB");

                // Warm up containers.
                graph.scoper.RegisterTexture(keyA, new RGTextureHandle(1, 1));
                graph.scoper.RegisterBuffer(keyB, new RGBufferHandle(1, 1));
                graph.scoper.DiscardScope(0);

                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 32; ++i)
                {
                    graph.scoper.RegisterTexture(keyA, new RGTextureHandle(1, 1));
                    graph.scoper.RegisterBuffer(keyB, new RGBufferHandle(1, 1));
                    graph.scoper.DiscardScope(0);
                }
                long after = GC.GetAllocatedBytesForCurrentThread();
                Assert.AreEqual(before, after);
            }
            finally
            {
                graph.Dispose();
            }
        }

        private static void AddHookTransferPass(RGBuilder graph, string name, List<string> events, string beforeTag, string executeTag)
        {
            RGTransferPassHandle<HookPassData> passHandle = graph.AddTransferPass<HookPassData>(new ProfilingSampler(name));
            passHandle.EnablePassCulling(false);
            ref HookPassData data = ref passHandle.GetPassData();
            data.events = events;
            data.tag = executeTag;
            if (beforeTag != null)
            {
                data.beforeTag = beforeTag;
                passHandle.SetBeforeGraphicsExecuteFunc((in HookPassData d, ScriptableRenderContext ctx) => d.events.Add(d.beforeTag));
            }
            passHandle.SetExecuteFunc((in HookPassData d, in RGTransferEncoder encoder) => d.events.Add(d.tag));
        }

        private static void AddHookComputePass(RGBuilder graph, string name, List<string> events, string executeTag, Exception error = null)
        {
            RGComputePassHandle<HookPassData> passHandle = graph.AddComputePass<HookPassData>(new ProfilingSampler(name));
            passHandle.EnablePassCulling(false);
            ref HookPassData data = ref passHandle.GetPassData();
            data.events = events;
            data.tag = executeTag;
            data.shouldThrow = error != null;
            data.error = error;
            passHandle.SetExecuteFunc((in HookPassData d, in RGComputeEncoder encoder) =>
            {
                if (d.shouldThrow) throw d.error;
                d.events?.Add(d.tag);
            });
        }

        private struct HookPassData
        {
            public List<string> events;
            public string beforeTag;
            public string tag;
            public bool shouldThrow;
            public Exception error;
        }

        [Test]
        public void Compile_SplitsSegmentsAtBeforeGraphicsExecuteHook_AndValidatesNoAsync()
        {
            var graph = new RGBuilder("BeforeGraphicsSegments", null, asyncComputeSupported: true);
            var events = new List<string>();
            try
            {
                AddHookTransferPass(graph, "FramePass", events, null, "Frame");
                using (graph.BeginScope(new ProfilingSampler("CameraA"), ERGSchedulingBoundary.OrderedScope))
                {
                    AddHookTransferPass(graph, "CamAPreamble", events, "CamA.Before", "CamA.Preamble");
                    AddHookComputePass(graph, "CamAWork", events, "CamA.Work");
                }
                using (graph.BeginScope(new ProfilingSampler("CameraB"), ERGSchedulingBoundary.OrderedScope))
                {
                    AddHookTransferPass(graph, "CamBPreamble", events, "CamB.Before", "CamB.Preamble");
                }

                graph.Compile();
                Assert.AreEqual(4, graph.CompiledPassCount);
                Assert.AreEqual(0, graph.CompiledPass(0).segment);
                Assert.AreEqual(1, graph.CompiledPass(1).segment);
                Assert.AreEqual(1, graph.CompiledPass(2).segment);
                Assert.AreEqual(2, graph.CompiledPass(3).segment);
                graph.ClearRecordedGraph();
                Assert.AreEqual(0, graph.passCount);

                AddHookTransferPass(graph, "InvalidAsyncHook", events, "Invalid.Before", "Invalid.Run");
                graph.GetPass(0).EnableAsyncCompute(true);
                Assert.Throws<InvalidOperationException>(() => graph.Compile());
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void RecordTimeScopeDiscard_CompilesSurvivingFrameAndCameraScopes()
        {
            var graph = new RGBuilder("DiscardKeepsSurvivors");
            try
            {
                {
                    RGTransferPassHandle<PassData> framePassHandle = graph.AddTransferPass<PassData>(new ProfilingSampler("FramePass"));
                    framePassHandle.EnablePassCulling(false);
                    framePassHandle.SetExecuteFunc((in PassData data, in RGTransferEncoder encoder) => { });
                }
                int abortedId;
                using (RGScopeHandle aborted = graph.BeginScope(new ProfilingSampler("AbortedCamera"), ERGSchedulingBoundary.OrderedScope))
                {
                    abortedId = aborted.id;
                    RGTransferPassHandle<PassData> camAPassHandle = graph.AddTransferPass<PassData>(new ProfilingSampler("AbortedPass"));
                    camAPassHandle.EnablePassCulling(false);
                    camAPassHandle.SetExecuteFunc((in PassData data, in RGTransferEncoder encoder) => { });
                }
                graph.DiscardScope(abortedId);

                using (graph.BeginScope(new ProfilingSampler("SurvivingCamera"), ERGSchedulingBoundary.OrderedScope))
                {
                    RGTransferPassHandle<PassData> preambleHandle = graph.AddTransferPass<PassData>(new ProfilingSampler("SurvivingPreamble"));
                    preambleHandle.EnablePassCulling(false);
                    preambleHandle.SetBeforeGraphicsExecuteFunc((in PassData data, ScriptableRenderContext ctx) => { });
                    preambleHandle.SetExecuteFunc((in PassData data, in RGTransferEncoder encoder) => { });
                }

                graph.Compile();
                Assert.AreEqual(2, graph.CompiledPassCount);
                Assert.AreEqual("FramePass", graph.CompiledPass(0).pass.name);
                Assert.AreEqual("SurvivingPreamble", graph.CompiledPass(1).pass.name);
                Assert.AreEqual(0, graph.CompiledPass(0).segment);
                Assert.AreEqual(1, graph.CompiledPass(1).segment);
                graph.ClearRecordedGraph();
                Assert.AreEqual(0, graph.passCount);
            }
            finally
            {
                graph.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator UnifiedCompileAndExecute_SplitsBeforeGraphicsExecuteHookAndCompletesScopesInOrder()
        {
            var graph = new RGBuilder("UnifiedOrder", null, asyncComputeSupported: false);
            var events = new List<string>();
            int camAId = -1;
            int camBId = -1;
            graph.onScopeCompleted = (scopeId, succeeded) =>
            {
                if (scopeId == camAId) events.Add("CamA.Completed:" + succeeded);
                else if (scopeId == camBId) events.Add("CamB.Completed:" + succeeded);
            };
            AddHookTransferPass(graph, "FramePass", events, null, "Frame");
            using (RGScopeHandle camA = graph.BeginScope(new ProfilingSampler("CameraA"), ERGSchedulingBoundary.OrderedScope))
            {
                camAId = camA.id;
                AddHookTransferPass(graph, "CamAPreamble", events, "CamA.BeforeGraphics", "CamA.Preamble");
                AddHookComputePass(graph, "CamAConsumer", events, "CamA.Consumer");
            }
            using (RGScopeHandle camB = graph.BeginScope(new ProfilingSampler("CameraB"), ERGSchedulingBoundary.OrderedScope))
            {
                camBId = camB.id;
                AddHookTransferPass(graph, "CamBPreamble", events, "CamB.BeforeGraphics", "CamB.Preamble");
                AddHookComputePass(graph, "CamBConsumer", events, "CamB.Consumer");
            }

            bool executed = false;
            Exception failure = null;
            Action<ScriptableRenderContext, List<Camera>> render = (context, cameras) =>
            {
                if (executed) return;
                executed = true;
                try
                {
                    using (var commands = new CommandBuffer())
                    {
                        graph.Compile();
                        graph.ExecuteCompiled(context, commands);
                        context.Submit();
                    }
                }
                catch (Exception error) { failure = error; }
                finally { graph.ClearRecordedGraph(); }
            };
            RenderPipelineManager.beginContextRendering += render;
            EditorWindow gameView = null;
            foreach (var window in Resources.FindObjectsOfTypeAll<EditorWindow>())
                if (window.GetType().FullName == "UnityEditor.GameView") { gameView = window; break; }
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
                CollectionAssert.AreEqual(new[]
                {
                    "Frame",
                    "CamA.BeforeGraphics",
                    "CamA.Preamble",
                    "CamA.Consumer",
                    "CamA.Completed:True",
                    "CamB.BeforeGraphics",
                    "CamB.Preamble",
                    "CamB.Consumer",
                    "CamB.Completed:True"
                }, events);
                Assert.AreEqual(0, graph.passCount);
            }
            finally
            {
                RenderPipelineManager.beginContextRendering -= render;
                graph.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator UnifiedExecute_PartialScopeFailure_PreservesCompletedEarlierScope()
        {
            var graph = new RGBuilder("PartialScopeFailure", null, asyncComputeSupported: false);
            var completedScopes = new List<int>();
            var events = new List<string>();
            var injected = new InvalidOperationException("Injected CameraB failure");
            int camAId = -1;
            int camBId = -1;
            bool camACompleted = false;
            bool camBCompleted = false;
            graph.onScopeCompleted = (scopeId, succeeded) =>
            {
                if (succeeded) completedScopes.Add(scopeId);
            };
            using (RGScopeHandle camA = graph.BeginScope(new ProfilingSampler("CameraA"), ERGSchedulingBoundary.OrderedScope, ok => camACompleted = ok))
            {
                camAId = camA.id;
                AddHookTransferPass(graph, "CamAPreamble", events, "CamA.Before", "CamA.Preamble");
            }
            using (RGScopeHandle camB = graph.BeginScope(new ProfilingSampler("CameraB"), ERGSchedulingBoundary.OrderedScope, ok => camBCompleted = ok))
            {
                camBId = camB.id;
                AddHookTransferPass(graph, "CamBPreamble", events, "CamB.Before", "CamB.Preamble");
                AddHookComputePass(graph, "CamBFail", events, "CamB.Fail", injected);
            }

            bool executed = false;
            Exception caught = null;
            bool camARecordCompleted = false;
            bool camBRecordCompleted = false;
            Action<ScriptableRenderContext, List<Camera>> render = (context, cameras) =>
            {
                if (executed) return;
                executed = true;
                try
                {
                    using (var commands = new CommandBuffer())
                    {
                        graph.Compile();
                        graph.ExecuteCompiled(context, commands);
                    }
                }
                catch (Exception error)
                {
                    caught = error;
                    camARecordCompleted = graph.GetScopeRecord(camAId).completed;
                    camBRecordCompleted = graph.GetScopeRecord(camBId).completed;
                }
                finally { graph.ClearRecordedGraph(); }
            };
            RenderPipelineManager.beginContextRendering += render;
            EditorWindow gameView = null;
            foreach (var window in Resources.FindObjectsOfTypeAll<EditorWindow>())
                if (window.GetType().FullName == "UnityEditor.GameView") { gameView = window; break; }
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
                Assert.AreSame(injected, caught);
                Assert.IsTrue(camACompleted, "Earlier completed camera scope must report success.");
                Assert.IsTrue(camARecordCompleted);
                Assert.IsFalse(camBCompleted, "Failing camera scope must not report completion.");
                Assert.IsFalse(camBRecordCompleted);
                CollectionAssert.AreEqual(new[] { camAId }, completedScopes);
            }
            finally
            {
                RenderPipelineManager.beginContextRendering -= render;
                graph.Dispose();
            }
        }

        private sealed class DiscardTrackingObserver : IRGPassQueueObserver, IRGPassDiscardObserver
        {
            public int discarded;
            public void OnQueued() { }
            public void OnQueueFailed() { }
            public void OnDiscarded() => discarded++;
        }

        [Test]
        public void DiscardScope_KeepsTruncatedRendererListHandlesStale_AndNotifiesDiscardObserver()
        {
            var graph = new RGBuilder("DiscardObserverAndRendererList");
            var survivingObserver = new DiscardTrackingObserver();
            var discardedObserver = new DiscardTrackingObserver();
            try
            {
                using (graph.BeginScope(new ProfilingSampler("Surviving")))
                {
                    RGTransferPassHandle<PassData> survivingPassHandle = graph.AddTransferPass<PassData>(new ProfilingSampler("SurvivingPass"));
                    survivingPassHandle.SetQueueObserver(survivingObserver);
                    survivingPassHandle.SetExecuteFunc((in PassData d, in RGTransferEncoder encoder) => { });
                    graph.CreateRendererList(default(RendererListParams));
                }

                int discardedScopeId;
                RGRendererListHandle discardedListHandle;
                using (RGScopeHandle discardedScope = graph.BeginScope(new ProfilingSampler("Discarded")))
                {
                    discardedScopeId = discardedScope.id;
                    RGTransferPassHandle<PassData> discardedPassHandle = graph.AddTransferPass<PassData>(new ProfilingSampler("DiscardedPass"));
                    discardedPassHandle.SetQueueObserver(discardedObserver);
                    discardedPassHandle.SetExecuteFunc((in PassData d, in RGTransferEncoder encoder) => { });
                    discardedListHandle = graph.CreateRendererList(default(RendererListParams));
                }

                graph.DiscardScope(discardedScopeId);
                Assert.AreEqual(0, survivingObserver.discarded);
                Assert.AreEqual(1, discardedObserver.discarded);

                RGRendererListHandle replacementListHandle = graph.CreateRendererList(default(RendererListParams));
                Assert.AreEqual(discardedListHandle.index, replacementListHandle.index, "Replacement renderer list reuses the truncated slot.");
                Assert.AreNotEqual(discardedListHandle.generation, replacementListHandle.generation, "Discarded handle must not match replacement record generation.");
                var records = (RGRendererListContext)typeof(RGBuilder).GetField("m_RendererListRecords", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(graph);
                Assert.IsFalse(records.IsLive(discardedListHandle), "Discarded renderer list handle must remain stale after slot reuse.");
                Assert.IsTrue(records.IsLive(replacementListHandle));
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void CompilePrepareMarker_IsRegisteredUnderCompileNamespace()
        {
            bool found = false;
            for (int i = 0; i < RGCpuMarkers.Names.Count; ++i)
            {
                if (RGCpuMarkers.Names[i] == "RG.Compile.Prepare")
                {
                    found = true;
                    break;
                }
            }
            Assert.IsTrue(found, "RGBuilder.Compile() must emit RG.Compile.Prepare rather than RG.Execute.Prepare.");
        }
    }
}
