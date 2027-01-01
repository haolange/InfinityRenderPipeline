using System;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class RenderGraphFailureTests
    {
        private sealed class Observation : IRGPassQueueObserver
        {
            public int queued;
            public void OnQueued() => queued++;
            public void OnQueueFailed() { }
            public Exception error;
            public RenderTexture allocated;
            public RGResourceFactory resources;
        }
        private struct FailurePassData
        {
            public Observation observation;
            public RGTextureHandle textureHandle;
        }
        private struct ConsumerPassData { public RGTextureHandle textureHandle; }

        [TestCase(RenderBufferLoadAction.Load, true)]
        [TestCase(RenderBufferLoadAction.Clear, false)]
        [TestCase(RenderBufferLoadAction.DontCare, false)]
        public void AttachmentLoad_DeclaresPreviousContentsAsInput(RenderBufferLoadAction load, bool readsPrevious)
        {
            var pass = new RGPass<ConsumerPassData>();
            var color = new RGTextureHandle(0, 1);
            var depth = new RGTextureHandle(1, 1);
            pass.SetColorAttachment(color, 0, load, RenderBufferStoreAction.Store);
            pass.SetDepthStencilAttachment(depth, load, RenderBufferStoreAction.Store, EDepthAccess.Write);
            Assert.AreEqual(readsPrevious, pass.resourceReadLists[(int)ERGResourceType.Texture].Contains(color.handle));
            Assert.AreEqual(readsPrevious, pass.resourceReadLists[(int)ERGResourceType.Texture].Contains(depth.handle));
            CollectionAssert.AreEquivalent(new[] { color.handle, depth.handle }, pass.resourceWriteLists[(int)ERGResourceType.Texture]);
        }

        [Test]
        public void TargetMrtClear_PreservesLoadedAttachmentAndDistinctClearAlpha()
        {
            var graph = new RGBuilder("AttachmentClearContract");
            var commands = new CommandBuffer();
            var textures = new RenderTexture[3];
            var handles = new RTHandle[3];
            var pool = new RGObjectPool();
            var depth = new RenderTexture(4, 4, 32, RenderTextureFormat.Depth);
            RTHandle depthHandle = null;
            try
            {
                Color retained = new Color(0.25f, 0.5f, 0.75f, 0.625f);
                Color cleared = new Color(0.75f, 0.25f, 0.5f, 0.125f);
                var attachments = new RGTextureHandle[textures.Length];
                var factory = typeof(RGBuilder).GetField("m_Resources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(graph);
                for (int i = 0; i < textures.Length; i++)
                {
                    textures[i] = new RenderTexture(4, 4, 0, RenderTextureFormat.ARGBFloat);
                    textures[i].Create(); handles[i] = RTHandles.Alloc(textures[i]);
                    commands.SetRenderTarget(textures[i]);
                    commands.ClearRenderTarget(false, true, retained);
                    attachments[i] = graph.ImportTexture(handles[i]);
                    // Imported descriptor is the same authority used by native attachments.
                    var resource = (RGTexture)typeof(RGResourceFactory).GetMethod("GetTextureResource", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                        .Invoke(factory, new object[] { attachments[i].handle });
                    resource.descriptor = new TextureDescriptor(4, 4) { clearColor = i == 0 ? cleared : Color.clear };
                }
                depth.Create(); depthHandle = RTHandles.Alloc(depth);
                RGTextureHandle depthAttachmentHandle = graph.ImportTexture(depthHandle);
                // The target path binds a compiled pass: record it in the graph and compile, as the frame does.
                {
                    RGRasterPassHandle<ConsumerPassData> passHandle = graph.AddRasterPass<ConsumerPassData>(new ProfilingSampler("AttachmentClear"));
                    for (int i = 0; i < attachments.Length; i++)
                    {
                        passHandle.SetColorAttachment(attachments[i], i, i == 1 ? RenderBufferLoadAction.Load : RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    }
                    passHandle.SetDepthStencilAttachment(depthAttachmentHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                    passHandle.SetExecuteFunc((in ConsumerPassData data, in RGRasterEncoder encoder) => { });
                }
                typeof(RGBuilder).GetMethod("CompilePass", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(graph, null);
                var context = new RGContext { cmdBuffer = commands, objectPool = pool };
                var info = graph.CompiledPass(0);
                typeof(RGBuilder).GetMethod("SetRenderTarget", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(graph, new object[] { context, info });
                Graphics.ExecuteCommandBuffer(commands);
                for (int i = 0; i < textures.Length; i++)
                {
                    var request = AsyncGPUReadback.Request(textures[i]); request.WaitForCompletion();
                    Assert.IsFalse(request.hasError);
                    Color expected = i == 1 ? retained : i == 0 ? cleared : Color.clear;
                    foreach (Color pixel in request.GetData<Color>()) Assert.AreEqual(expected, pixel);
                }
            }
            finally
            {
                graph.Dispose(); commands.Dispose(); pool.Reset();
                foreach (var handle in handles) handle?.Release();
                depthHandle?.Release();
                foreach (var texture in textures) if (texture != null) UnityEngine.Object.DestroyImmediate(texture);
                UnityEngine.Object.DestroyImmediate(depth);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void InjectFailure(Exception error) => throw error;

        [TestCase(false)]
        [TestCase(true)]
        public void FailedPass_PreservesOriginalExceptionAndRetiresAllocatedResources(bool asyncCompute)
        {
            var graph = new RGBuilder("FailureContract");
            var resources = new ResourcePool();
            var frameCommands = new CommandBuffer();
            var observed = new Observation
            {
                error = new InvalidOperationException("Injected original graph failure"),
                resources = (RGResourceFactory)typeof(RGBuilder).GetField("m_Resources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(graph)
            };
            try
            {
                var descriptor = new TextureDescriptor(17, 13)
                {
                    name = "FailureContractTexture", dimension = TextureDimension.Tex2D,
                    colorFormat = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true
                };
                RGTextureHandle textureHandle = graph.CreateTexture(descriptor);
                using (graph.Profile(new ProfilingSampler("OuterFeature")))
                using (graph.Profile(new ProfilingSampler("NestedFeature")))
                {
                    using (graph.Profile(new ProfilingSampler("ProducerOnly")))
                    {
                        RGComputePassHandle<FailurePassData> passHandle = graph.AddComputePass<FailurePassData>(new ProfilingSampler("FailureContractProducer"));
                        passHandle.EnablePassCulling(false);
                        passHandle.SetQueueObserver(observed);
                        passHandle.EnableAsyncCompute(asyncCompute);
                        ref FailurePassData data = ref passHandle.GetPassData();
                        data.observation = observed;
                        data.textureHandle = passHandle.WriteTexture(textureHandle);
                        passHandle.SetExecuteFunc((in FailurePassData parameters, in RGComputeEncoder commands) =>
                        {
                            parameters.observation.allocated = parameters.observation.resources.ResolveTexture(parameters.textureHandle).resource.rt;
                            InjectFailure(parameters.observation.error);
                        });
                    }
                    {
                        RGTransferPassHandle<ConsumerPassData> passHandle = graph.AddTransferPass<ConsumerPassData>(new ProfilingSampler("FailureContractConsumer"));
                        passHandle.EnablePassCulling(false);
                        passHandle.GetPassData().textureHandle = passHandle.ReadTexture(textureHandle);
                        passHandle.SetExecuteFunc((in ConsumerPassData data, in RGTransferEncoder commands) => { });
                    }
                }
                Exception actual = Assert.Throws<InvalidOperationException>(() => graph.Execute(default, frameCommands));
                Assert.AreSame(observed.error, actual);
                Assert.AreEqual(0, observed.queued, "A failed recording must not publish production or capture ownership.");
                StringAssert.Contains(nameof(InjectFailure), actual.StackTrace);
                Assert.AreEqual(0, frameCommands.sizeInBytes, "Failed pass commands must not contaminate the enclosing frame buffer.");
                Assert.IsNotNull(observed.allocated);
                Assert.IsTrue(observed.allocated.IsCreated());
                Assert.AreEqual(1, graph.RetiredResourceCount);
                graph.ClearRecordedGraph();
                Assert.AreEqual(1, graph.RetiredResourceCount, "Repeated logical cleanup must not lose retirement ownership.");
                // This fixture throws before submitting any GPU commands; explicit drain is safe here.
                graph.FlushRetiredResources();
                Assert.AreEqual(0, graph.RetiredResourceCount);
            }
            finally
            {
                graph.Dispose(); resources.Dispose(); frameCommands.Dispose();
            }
        }
    }
}
