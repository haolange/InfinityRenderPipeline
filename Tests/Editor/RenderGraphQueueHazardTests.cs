using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class RenderGraphQueueHazardTests
    {
        private struct PassData { }

        private static void Add(RGBuilder graph, string name, RGBufferHandle resourceHandle, bool async, bool write, bool live = true)
        {
            {
                RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler(name));
                passHandle.EnableAsyncCompute(async);
                if (live) passHandle.EnablePassCulling(false);
                if (write) passHandle.WriteBuffer(resourceHandle); else passHandle.ReadBuffer(resourceHandle);
                if (!live) passHandle.WriteBuffer(graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint))));
                passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
            }
        }

        private static string[] Compile(RGBuilder graph)
        {
            typeof(RGBuilder).GetMethod("CompilePass", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(graph, null);
            return graph.DescribeCompiledGraph().Split('\n').Skip(1).Where(line => line.Length > 0).ToArray();
        }

        [TestCase(false, false, true)] // WAR
        [TestCase(false, true, false)] // RAW
        [TestCase(false, true, true)] // WAW
        [TestCase(true, false, true)]
        [TestCase(true, true, false)]
        [TestCase(true, true, true)]
        public void OppositeQueue_WaitsForPriorHazard(bool firstAsync, bool firstWrite, bool secondWrite)
        {
            var physical = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            var graph = new RGBuilder("QueueHazard", null, true);
            try
            {
                var descriptor = new BufferDescriptor(1, sizeof(uint)) { name = "Hazard" };
                // A created buffer cannot be read before a graph write. WAR reads external memory.
                var resource = firstWrite
                    ? graph.CreateBuffer(descriptor)
                    : graph.ImportBuffer(new BufferHandle(-1, descriptor, physical));
                Add(graph, "First", resource, firstAsync, firstWrite);
                Add(graph, "Second", resource, !firstAsync, secondWrite);
                string[] rows = Compile(graph);
                Assert.AreEqual("0", rows[1].Split('|')[5]);
                Assert.AreEqual("True", rows[0].Split('|')[11]);
            }
            finally
            {
                graph.Dispose();
                physical.Release();
            }
        }

        [Test]
        public void Writer_WaitsForLatestOppositeReader_AcrossResources()
        {
            var physicalA = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            var physicalB = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            var graph = new RGBuilder("LatestReader", null, true);
            try
            {
                var a = graph.ImportBuffer(new BufferHandle(-1, new BufferDescriptor(1, sizeof(uint)) { name = "A" }, physicalA));
                var b = graph.ImportBuffer(new BufferHandle(-1, new BufferDescriptor(1, sizeof(uint)) { name = "B" }, physicalB));
                Add(graph, "ReadA", a, true, false);
                Add(graph, "ReadB", b, true, false);
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("WriteBoth"));
                    passHandle.EnablePassCulling(false);
                    passHandle.WriteBuffer(b);
                    passHandle.WriteBuffer(a); // Resource enumeration must not replace a later fence with an earlier one.
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                Assert.AreEqual("1", Compile(graph)[2].Split('|')[5]);
            }
            finally
            {
                graph.Dispose();
                physicalA.Release();
                physicalB.Release();
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SameQueue_DoesNotIntroduceCrossQueueFence(bool async)
        {
            var physical = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            var graph = new RGBuilder("SameQueue", null, true);
            try
            {
                var resource = graph.ImportBuffer(new BufferHandle(-1, new BufferDescriptor(1, sizeof(uint)) { name = "Hazard" }, physical));
                Add(graph, "Read", resource, async, false);
                Add(graph, "Write", resource, async, true);
                Assert.AreEqual("-1", Compile(graph)[1].Split('|')[5]);
            }
            finally
            {
                graph.Dispose();
                physical.Release();
            }
        }

        [Test]
        public void ConcurrentReaders_KeepBothQueueCompletionFencesForPhysicalReuse()
        {
            var graph = new RGBuilder("ConcurrentReaders", null, true);
            try
            {
                var resource = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)));
                Add(graph, "Produce", resource, false, true);
                Add(graph, "AsyncRead", resource, true, false);
                Add(graph, "GraphicsRead", resource, false, false);
                string[] rows = Compile(graph);
                Assert.AreEqual("-1", rows[2].Split('|')[5], "Read/read must remain concurrent.");
                Assert.AreEqual("True", rows[1].Split('|')[11]);
                Assert.AreEqual("True", rows[2].Split('|')[11]);
                StringAssert.Contains("Buffer:0", rows[2].Split('|')[10]);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void UnsupportedAsync_UsesGraphicsAndReportsActualQueue()
        {
            var graph = new RGBuilder("NoAsyncCapability", null, false);
            try
            {
                var resource = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)));
                Add(graph, "RequestedAsync", resource, true, true);
                Add(graph, "Consumer", resource, false, false);
                string[] rows = Compile(graph);
                Assert.AreEqual("Graphics", rows[0].Split('|')[3]);
                Assert.AreEqual("-1", rows[1].Split('|')[5]);
                Assert.AreEqual("False", rows[0].Split('|')[11]);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void CulledReader_DoesNotHoldWriter()
        {
            var graph = new RGBuilder("CulledReader", null, true);
            try
            {
                var resource = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)));
                Add(graph, "UnusedRead", resource, true, false, false);
                Add(graph, "Write", resource, false, true);
                string[] rows = Compile(graph);
                Assert.AreEqual("True", rows[0].Split('|')[4]);
                Assert.AreEqual("-1", rows[1].Split('|')[5]);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void RepeatedBufferImport_UsesOneHazardIdentity()
        {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            try
            {
                var graph = new RGBuilder("BufferAliases", null, true);
                try
                {
                    var descriptor = new BufferDescriptor(1, sizeof(uint));
                    var a = graph.ImportBuffer(new BufferHandle(-1, descriptor, buffer));
                    var b = graph.ImportBuffer(new BufferHandle(-1, descriptor, buffer));
                    Assert.AreEqual(a.handle.index, b.handle.index);
                    Add(graph, "ReadAlias", a, true, false);
                    Add(graph, "OverwriteAlias", b, false, true);
                    Assert.AreEqual("0", Compile(graph)[1].Split('|')[5]);
                }
                finally { graph.Dispose(); }
            }
            finally { buffer.Release(); }
        }

        [Test]
        public void RepeatedTextureImport_PreservesBindingsAndRejectsConflictingView()
        {
            var texture = new RenderTexture(8, 8, 0);
            RTHandle first = RTHandles.Alloc(texture);
            RTHandle second = RTHandles.Alloc(texture);
            var factory = new RGResourceFactory();
            try
            {
                var descriptor = new TextureDescriptor(8, 8);
                var a = factory.ImportTexture(first, descriptor);
                var b = factory.ImportTexture(second, descriptor);
                Assert.AreEqual(a.handle.index, b.handle.index);
                Assert.AreEqual(a.handle.generation, b.handle.generation);
                descriptor.width = 7;
                Assert.Throws<InvalidOperationException>(() => factory.ImportTexture(second, descriptor));
                Assert.Throws<InvalidOperationException>(() => factory.ImportBackbuffer(new RenderTargetIdentifier(texture), descriptor));
                factory.Clear();
                descriptor.width = 8;
                Assert.DoesNotThrow(() => factory.ImportTexture(first, descriptor));
            }
            finally
            {
                factory.Dispose();
                first.Release();
                second.Release();
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        [TestCase(ERGSchedulingMode.Default)]
        [TestCase(ERGSchedulingMode.ReverseReady)]
        [TestCase(ERGSchedulingMode.DeterministicShuffle)]
        public void BackbufferLogicalViews_SharingPhysicalIdentity_RemainSerializedAcrossScopes(ERGSchedulingMode mode)
        {
            var cameraTarget = new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);
            var graph = new RGBuilder("BackbufferAliasHazard", null, true)
            {
                schedulingMode = mode,
                schedulingSeed = 1337u
            };
            try
            {
                var descA = new TextureDescriptor(960, 1080) { name = "CamABackbuffer", dimension = TextureDimension.Tex2D, colorFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm };
                var descB = new TextureDescriptor(640, 480) { name = "CamBBackbuffer", dimension = TextureDimension.Tex2D, colorFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm };

                using (graph.BeginScope(new ProfilingSampler("CamA"), ERGSchedulingBoundary.None))
                {
                    RGTextureHandle viewAHandle = graph.ImportBackbuffer(cameraTarget, descA);
                    RGComputePassHandle<PassData> writeAPassHandle = graph.AddComputePass<PassData>(new ProfilingSampler("WriteCamABackbuffer"));
                    writeAPassHandle.EnablePassCulling(false);
                    writeAPassHandle.WriteTexture(viewAHandle);
                    writeAPassHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                using (graph.BeginScope(new ProfilingSampler("CamB"), ERGSchedulingBoundary.None))
                {
                    RGTextureHandle viewBHandle = graph.ImportBackbuffer(cameraTarget, descB);
                    RGComputePassHandle<PassData> writeBPassHandle = graph.AddComputePass<PassData>(new ProfilingSampler("WriteCamBBackbuffer"));
                    writeBPassHandle.EnablePassCulling(false);
                    writeBPassHandle.WriteTexture(viewBHandle);
                    writeBPassHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }

                string[] rows = Compile(graph);
                int indexA = Array.FindIndex(rows, row => row.Split('|')[1] == "WriteCamABackbuffer");
                int indexB = Array.FindIndex(rows, row => row.Split('|')[1] == "WriteCamBBackbuffer");
                Assert.GreaterOrEqual(indexA, 0);
                Assert.GreaterOrEqual(indexB, 0);
                Assert.Less(indexA, indexB, "Distinct logical backbuffer views sharing one physical target must keep WAW order even without OrderedScope.");
            }
            finally
            {
                graph.Dispose();
            }
        }
    }
}
