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
    public class RenderGraphCompileTests
    {
        private struct PassData { public RGTextureHandle textureHandle; public RGBufferHandle bufferHandle; }

        private static RGBuilder Graph() => new RGBuilder("CompileContract", null, true);

        private static TextureDescriptor Color(string name, int size = 4)
        {
            return new TextureDescriptor(size, size)
            {
                name = name, dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R8G8B8A8_UNorm, enableRandomWrite = true
            };
        }

        private static string[] Compile(RGBuilder graph)
        {
            typeof(RGBuilder).GetMethod("CompilePass", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .Invoke(graph, null);
            return graph.DescribeCompiledGraph().Split('\n');
        }

        [Test]
        public void Culling_PropagatesAcrossResourceTypes()
        {
            var graph = Graph();
            try
            {
                RGBufferHandle bufferHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "KeptUntilReaderDies" });
                RGTextureHandle textureHandle = graph.CreateTexture(Color("UnusedTexture"));
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("BufferWriter"));
                    passHandle.WriteBuffer(bufferHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Middle"));
                    passHandle.ReadBuffer(bufferHandle);
                    passHandle.WriteTexture(textureHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                string[] rows = Compile(graph);
                Assert.AreEqual("True", Row(rows, "BufferWriter")[4]);
                Assert.AreEqual("True", Row(rows, "Middle")[4]);
            }
            finally { graph.Dispose(); }
        }

        // ProfilingSampler.Get returns null in non-development players, which have no profiler.
        [Test]
        public void NullSampler_RecordsAnUnnamedPassAndOpensNoScope()
        {
            var graph = Graph();
            try
            {
                var outer = new ProfilingSampler("Outer");
                RGBufferHandle bufferHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "WrittenByUnnamedPass" });
                graph.BeginProfilingSampler(outer);
                graph.BeginProfilingSampler(null);
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(null);
                    passHandle.WriteBuffer(bufferHandle);
                    passHandle.EnablePassCulling(false);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                graph.EndProfilingSampler(null);
                Assert.Throws<InvalidOperationException>(() => graph.EndProfilingSampler(new ProfilingSampler("Other")),
                    "The outer scope is still open after a null scope ends.");
                graph.EndProfilingSampler(outer);
                string[] rows = Compile(graph);
                Assert.AreEqual("False", Row(rows, "")[4], "The unnamed pass is recorded and kept.");
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void StaleHandle_IsRejectedOnTheNextGraph()
        {
            var graph = Graph();
            try
            {
                RGTextureHandle staleHandle = graph.CreateTexture(Color("Stale"));
                graph.ClearRecordedGraph();
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Next"));
                    Assert.Throws<InvalidOperationException>(() => passHandle.ReadTexture(staleHandle));
                    RGTextureHandle freshHandle = graph.CreateTexture(Color("Fresh"));
                    passHandle.ReadTexture(freshHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void LoadWithoutProducer_Throws()
        {
            var graph = Graph();
            try
            {
                RGTextureHandle depthHandle = graph.CreateTexture(new TextureDescriptor(4, 4)
                {
                    name = "UnwrittenDepth", dimension = TextureDimension.Tex2D, depthStencilFormat = GraphicsFormat.D32_SFloat
                });
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("LoadDepth"));
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.Write);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => Compile(graph));
                Assert.That(error.InnerException, Is.TypeOf<InvalidOperationException>());
                StringAssert.Contains("loads", error.InnerException.Message);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void Segment_SplitsWhereACreateWouldTakeAnAllocationReleasedInTheSameSegment()
        {
            var graph = Graph();
            try
            {
                RGTextureHandle firstHandle = graph.CreateTexture(Color("ReuseA"));
                RGTextureHandle secondHandle = graph.CreateTexture(Color("ReuseB"));
                WriteThenRead(graph, "WriteA", "ReadA", firstHandle);
                WriteThenRead(graph, "WriteB", "ReadB", secondHandle);
                Compile(graph);
                RGGraphSnapshot snapshot = graph.CaptureDebugSnapshot();
                int readA = snapshot.passes.FindIndex(pass => pass.name == "ReadA");
                int writeB = snapshot.passes.FindIndex(pass => pass.name == "WriteB");
                Assert.Greater(snapshot.passes[writeB].segment, snapshot.passes[readA].segment,
                    "ReuseB has ReuseA's physical descriptor; the pool would hand it the allocation ReadA released.");
                RGResourceSnapshot a = snapshot.resources.Find(resource => resource.name == "ReuseA");
                Assert.Greater(a.estimatedBytes, 0);
                Assert.AreEqual(a.estimatedBytes, snapshot.peakLiveBytes, "The two textures are never live at the same pass.");
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void DeclaredPasses_SitBeforeTheConsumerGroup_AndDoNotSplitIt()
        {
            var graph = new RGBuilder("DeclaredPlace", null, true);
            try
            {
                RGTextureHandle colorHandle = graph.CreateTexture(Color("Shared"));
                RGBufferHandle firstHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "ProducerAOut" });
                RGBufferHandle secondHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "ProducerBOut" });
                {
                    RGComputePassHandle<PassData> passHandle = graph.DeclareComputePass<PassData>(new ProfilingSampler("ProducerA"));
                    passHandle.EnablePassCulling(false);
                    passHandle.WriteBuffer(firstHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.DeclareComputePass<PassData>(new ProfilingSampler("ProducerB"));
                    passHandle.EnablePassCulling(false);
                    passHandle.WriteBuffer(secondHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                RasterReading(graph, "DepthLike", colorHandle, firstHandle);
                RasterReading(graph, "Shade", colorHandle, secondHandle);
                Compile(graph);
                RGGraphSnapshot snapshot = graph.CaptureDebugSnapshot();
                Assert.AreEqual("ProducerA", snapshot.passes[0].name);
                Assert.AreEqual("ProducerB", snapshot.passes[1].name);
                Assert.AreEqual("DepthLike", snapshot.passes[2].name);
                Assert.AreEqual("Shade", snapshot.passes[3].name);
                Assert.AreEqual(snapshot.passes[2].mergeGroup, snapshot.passes[3].mergeGroup);
                Assert.GreaterOrEqual(snapshot.passes[2].mergeGroup, 0);
                Assert.Less(snapshot.passes[0].mergeGroup, 0);
                Assert.IsFalse(graph.CompiledPass(0).enableAsyncCompute);
                Assert.IsFalse(graph.CompiledPass(1).enableAsyncCompute);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void DeclaredPasses_AtOneInsertPoint_FollowDependenciesNotCreationOrder()
        {
            var graph = new RGBuilder("DeclaredOrder", null, true);
            try
            {
                RGBufferHandle inputHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "In" });
                RGBufferHandle outputHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "Out" });
                RGTextureHandle colorHandle = graph.CreateTexture(Color("Shared"));
                {
                    RGComputePassHandle<PassData> passHandle = graph.DeclareComputePass<PassData>(new ProfilingSampler("ConsumerProducer"));
                    passHandle.EnablePassCulling(false);
                    passHandle.ReadBuffer(inputHandle);
                    passHandle.WriteBuffer(outputHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.DeclareComputePass<PassData>(new ProfilingSampler("InputProducer"));
                    passHandle.EnablePassCulling(false);
                    passHandle.WriteBuffer(inputHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Shade"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.ReadBuffer(outputHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                Compile(graph);
                RGGraphSnapshot snapshot = graph.CaptureDebugSnapshot();
                Assert.AreEqual("InputProducer", snapshot.passes[0].name);
                Assert.AreEqual("ConsumerProducer", snapshot.passes[1].name);
                Assert.AreEqual("Shade", snapshot.passes[2].name);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void DeclaredPass_WhoseInputIsWrittenInsideTheConsumerGroup_Fails()
        {
            var graph = new RGBuilder("DeclaredConflict", null, false);
            try
            {
                RGTextureHandle colorHandle = graph.CreateTexture(Color("Shared"));
                RGBufferHandle producedHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "DeclaredOut" });
                Raster(graph, "DepthLike", colorHandle, false);
                {
                    RGComputePassHandle<PassData> passHandle = graph.DeclareComputePass<PassData>(new ProfilingSampler("LateProducer"));
                    passHandle.EnablePassCulling(false);
                    passHandle.ReadTexture(colorHandle);
                    passHandle.WriteBuffer(producedHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Shade"));
                    passHandle.EnablePassCulling(false);
                    passHandle.ReadBuffer(producedHandle);
                    passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => Compile(graph));
                StringAssert.Contains("LateProducer", error.InnerException.Message);
                StringAssert.Contains("Shared", error.InnerException.Message);
            }
            finally { graph.Dispose(); }
        }

        private static void RasterReading(RGBuilder graph, string name, RGTextureHandle colorHandle, RGBufferHandle bufferHandle)
        {
            {
                RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler(name));
                passHandle.EnablePassCulling(false);
                RenderBufferLoadAction load = name == "DepthLike" ? RenderBufferLoadAction.Clear : RenderBufferLoadAction.Load;
                passHandle.SetColorAttachment(colorHandle, 0, load, RenderBufferStoreAction.Store);
                passHandle.ReadBuffer(bufferHandle);
                passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
            }
        }

        [Test]
        public void NativePass_MergesAdjacentRasterAndSplitsOnASample()
        {
            var graph = new RGBuilder("Merge", null, false);
            try
            {
                RGTextureHandle colorHandle = graph.CreateTexture(Color("MergedColor"));
                Raster(graph, "DepthLike", colorHandle, false);
                Raster(graph, "Shade", colorHandle, false);
                Compile(graph);
                RGGraphSnapshot merged = graph.CaptureDebugSnapshot();
                Assert.AreEqual(merged.passes[0].mergeGroup, merged.passes[1].mergeGroup);
                Assert.GreaterOrEqual(merged.passes[0].mergeGroup, 0);
                Assert.AreEqual(0, merged.passes[0].subpass);
                Assert.AreEqual(1, merged.passes[1].subpass);
            }
            finally { graph.Dispose(); }

            graph = new RGBuilder("Split", null, false);
            try
            {
                RGTextureHandle colorHandle = graph.CreateTexture(Color("SampledColor"));
                Raster(graph, "Write", colorHandle, false);
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Sample"));
                    passHandle.EnablePassCulling(false);
                    passHandle.ReadTexture(colorHandle);
                    passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                Compile(graph);
                RGGraphSnapshot split = graph.CaptureDebugSnapshot();
                Assert.AreNotEqual(split.passes[0].mergeGroup, split.passes[1].mergeGroup);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void NativePass_SplitsBeforeExceedingEightAttachments()
        {
            var graph = new RGBuilder("AttachmentCap", null, false);
            try
            {
                RGTextureHandle depthHandle = graph.CreateTexture(new TextureDescriptor(4, 4)
                {
                    name = "Depth", dimension = TextureDimension.Tex2D, depthStencilFormat = GraphicsFormat.D32_SFloat
                });
                var colors = new RGTextureHandle[8];
                for (int i = 0; i < colors.Length; ++i)
                    colors[i] = graph.CreateTexture(Color("Color" + i));
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Depth"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                for (int i = 0; i < colors.Length; ++i)
                {
                    RGTextureHandle colorHandle = colors[i];
                    {
                        RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Color" + i));
                        passHandle.EnablePassCulling(false);
                        passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.Write);
                        passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                        passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                    }
                }
                Compile(graph);
                RGGraphSnapshot snapshot = graph.CaptureDebugSnapshot();
                int first = snapshot.passes[0].mergeGroup;
                Assert.GreaterOrEqual(first, 0);
                for (int i = 1; i < 8; ++i)
                    Assert.AreEqual(first, snapshot.passes[i].mergeGroup);
                Assert.AreNotEqual(first, snapshot.passes[8].mergeGroup);
                Assert.GreaterOrEqual(snapshot.passes[8].mergeGroup, 0);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void Segments_SplitOnQueueChanges()
        {
            var graph = Graph();
            try
            {
                RGBufferHandle bufferHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "QueueBuffer" });
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("GraphicsWrite"));
                    passHandle.EnablePassCulling(false);
                    passHandle.WriteBuffer(bufferHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("AsyncRead"));
                    passHandle.EnableAsyncCompute(true);
                    passHandle.EnablePassCulling(false);
                    passHandle.ReadBuffer(bufferHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                string[] rows = Compile(graph);
                Assert.AreEqual("0", Row(rows, "AsyncRead")[5]);
                Assert.AreNotEqual(Row(rows, "GraphicsWrite")[12], Row(rows, "AsyncRead")[12]);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void RecordingArrays_SurviveExecutionTemps()
        {
            var pool = new RGObjectPool();
            int[] recording = pool.GetRecordingArray<int>(2);
            recording[0] = 42;
            int[] temp = pool.GetTempArray<int>(2);
            temp[0] = 1;
            int[] later = pool.GetTempArray<int>(2);
            later[0] = 7;
            Assert.AreNotSame(recording, temp);
            Assert.AreNotSame(recording, later);
            Assert.AreEqual(42, recording[0], "A recording array stays intact while execution scratch is rented.");
            pool.Reset();
            int[] again = pool.GetRecordingArray<int>(2);
            Assert.AreSame(recording, again);
            Assert.AreEqual(0, again[0]);
        }

        private struct ArrayPassData
        {
            public RGBuilder graph;
            public int length;
        }

        private static readonly ProfilingSampler s_KeepSampler = new ProfilingSampler("Keep");
        private static readonly ProfilingSampler s_ExtraSampler = new ProfilingSampler("Extra");
        private static readonly RGComputePassExecuteAction<ArrayPassData> s_RentTemp = RentTemp;
        private static int[] s_Recording;
        private static int[] s_ExtraRecording;

        private static void RentTemp(in ArrayPassData data, in RGComputeEncoder commands)
        {
            int[] temp = data.graph.GetTempArray<int>(data.length);
            temp[0] = -1;
        }

        private static void RecordArrayGraph(RGBuilder graph, int length, bool extra)
        {
            RGComputePassHandle<ArrayPassData> keepHandle = graph.AddComputePass<ArrayPassData>(s_KeepSampler);
            keepHandle.EnablePassCulling(false);
            ref ArrayPassData data = ref keepHandle.GetPassData();
            int[] recorded = graph.GetRecordingArray<int>(length);
            recorded[0] = 42;
            recorded[length - 1] = length;
            s_Recording = recorded;
            data.graph = graph;
            data.length = length;
            keepHandle.SetExecuteFunc(s_RentTemp);
            s_ExtraRecording = null;
            if (!extra)
            {
                return;
            }
            RGComputePassHandle<ArrayPassData> moreHandle = graph.AddComputePass<ArrayPassData>(s_ExtraSampler);
            moreHandle.EnablePassCulling(false);
            int[] other = graph.GetRecordingArray<int>(4);
            other[0] = 4;
            ref ArrayPassData extraData = ref moreHandle.GetPassData();
            extraData.graph = graph;
            extraData.length = 4;
            moreHandle.SetExecuteFunc(s_RentTemp);
            s_ExtraRecording = other;
        }

        private static void RequireRecordingIntact(int length)
        {
            if (s_Recording == null || s_Recording.Length != length || s_Recording[0] != 42 || s_Recording[length - 1] != length)
            {
                throw new InvalidOperationException("The recording array changed.");
            }
            if (s_ExtraRecording != null && (s_ExtraRecording.Length != 4 || s_ExtraRecording[0] != 4))
            {
                throw new InvalidOperationException("The extra recording array changed.");
            }
        }

        [UnityTest]
        public IEnumerator RecordingArrays_TwoGraphsAndLengths_AllocateNothingAfterWarmup()
        {
            var graph = Graph();
            var commands = new CommandBuffer();
            Exception failure = null;
            bool executed = false;
            void Render(ScriptableRenderContext context, List<Camera> cameras)
            {
                if (executed)
                {
                    return;
                }
                executed = true;
                try
                {
                    for (int i = 0; i < 4; ++i)
                    {
                        int length = (i & 1) == 0 ? 3 : 7;
                        RecordArrayGraph(graph, length, (i & 1) == 0);
                        RequireRecordingIntact(length);
                        graph.Execute(context, commands);
                        RequireRecordingIntact(length);
                    }
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < 100; ++i)
                    {
                        int length = (i & 1) == 0 ? 3 : 7;
                        RecordArrayGraph(graph, length, (i & 1) == 0);
                        RequireRecordingIntact(length);
                        graph.Execute(context, commands);
                        RequireRecordingIntact(length);
                    }
                    long after = GC.GetAllocatedBytesForCurrentThread();
                    if (after != before)
                    {
                        throw new InvalidOperationException("allocated " + (after - before).ToString());
                    }
                }
                catch (Exception error)
                {
                    failure = error;
                }
            }
            Action<ScriptableRenderContext, List<Camera>> render = Render;
            RenderPipelineManager.beginContextRendering += render;
            EditorWindow gameView = null;
            UnityEngine.Object[] windows = Resources.FindObjectsOfTypeAll(typeof(EditorWindow));
            for (int i = 0; i < windows.Length; ++i)
            {
                if (windows[i].GetType().FullName == "UnityEditor.GameView")
                {
                    gameView = (EditorWindow)windows[i];
                    break;
                }
            }
            try
            {
                double deadline = EditorApplication.timeSinceStartup + 15;
                while (!executed && EditorApplication.timeSinceStartup < deadline)
                {
                    gameView?.Repaint();
                    EditorApplication.QueuePlayerLoopUpdate();
                    yield return null;
                }
                if (failure != null)
                {
                    throw failure;
                }
                Assert.IsTrue(executed, "The Game view did not render a context.");
            }
            finally
            {
                RenderPipelineManager.beginContextRendering -= render;
                commands.Dispose();
                graph.Dispose();
            }
        }

        [Test]
        public void PassLocalResource_CannotBeUsedByAnotherPass()
        {
            var graph = Graph();
            try
            {
                RGBufferHandle localHandle = default;
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Owner"));
                    localHandle = passHandle.CreatePassLocalBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "PassLocal" });
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Thief"));
                    passHandle.ReadBuffer(localHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => Compile(graph));
                StringAssert.Contains("Pass-local", error.InnerException.Message);
            }
            finally { graph.Dispose(); }
        }

        private static void WriteThenRead(RGBuilder graph, string writer, string reader, RGTextureHandle textureHandle)
        {
            {
                RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler(writer));
                passHandle.WriteTexture(textureHandle);
                passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
            }
            {
                RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler(reader));
                passHandle.ReadTexture(textureHandle);
                passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
            }
        }

        private static void Raster(RGBuilder graph, string name, RGTextureHandle colorHandle, bool sample)
        {
            {
                RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler(name));
                passHandle.EnablePassCulling(false);
                if (sample) passHandle.ReadTexture(colorHandle);
                // The first producer cannot Load a target nobody has written. Later passes Load that store.
                RenderBufferLoadAction load = name == "DepthLike" ? RenderBufferLoadAction.Clear
                    : name == "Write" ? RenderBufferLoadAction.DontCare
                    : RenderBufferLoadAction.Load;
                passHandle.SetColorAttachment(colorHandle, 0, load, RenderBufferStoreAction.Store);
                passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
            }
        }

        [Test]
        public void ReusedLabels_AreQualifiedByTheirRecordedParentsAndSurviveReplay()
        {
            var graph = Graph();
            var pass = PipelineProfiles.Get(CustomSamplerId.RasterFinalOutput);
            var feature = ProfilingSampler.Get(EFeatureProfileId.PostProcessing);
            var stage = new ProfilingSampler("Resolve");
            var timings = new InfinityDebugDisplaySettingsTimings();
            graph.profiles.passRegistered = timings.Register;
            try
            {
                graph.profiles.localLabels = true;
                using (graph.Profile(feature))
                {
                    graph.AddRasterPass<PassData>(pass);
                }
                graph.AddRasterPass<PassData>(pass);
                var grouped = graph.GetPass(0);
                var direct = graph.GetPass(1);
                Assert.AreEqual("PostProcessing/RasterFinalOutput", grouped.name);
                Assert.AreEqual("RasterFinalOutput", direct.name);
                Assert.AreSame(grouped.customSampler, direct.customSampler);
                Assert.AreNotSame(grouped.profile, direct.profile);
                graph.profiles.current = grouped.profile;
                Assert.AreSame(stage, graph.profiles.Stage(stage));
                graph.profiles.localLabels = false;
                var nested = graph.profiles.Stage(stage);
                Assert.AreEqual("PostProcessing/RasterFinalOutput/Resolve", nested.name);
                graph.profiles.current = direct.profile;
                Assert.AreEqual("RasterFinalOutput/Resolve", graph.profiles.Stage(stage).name);
                graph.profiles.current = null;
                graph.ClearRecordedGraph();
                using (graph.Profile(feature))
                {
                    graph.AddRasterPass<PassData>(pass);
                }
                Assert.AreSame(nested, graph.profiles.Resolve(graph.GetPass(0).profile, stage));
                CollectionAssert.AreEquivalent(new[] { graph.GetPass(0).profile, pass }, timings.passes);
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void NestedFeatures_KeepOuterToInnerOrderAndDropCulledWork()
        {
            var graph = Graph();
            var outer = new ProfilingSampler("Outer");
            var inner = new ProfilingSampler("Inner");
            var discarded = new ProfilingSampler("Discarded");
            try
            {
                using (graph.Profile(outer))
                using (graph.Profile(inner))
                {
                    using (graph.Profile(discarded))
                    {
                        RGComputePassHandle<PassData> unusedHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Unused"));
                        unusedHandle.WriteTexture(graph.CreateTexture(Color("UnusedOutput")));
                        unusedHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                    }
                    RGComputePassHandle<PassData> keptHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Kept"));
                    keptHandle.EnablePassCulling(false);
                    keptHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                Compile(graph);
                Assert.IsTrue(graph.CompiledPass(0).culled);
                Assert.IsEmpty(graph.CompiledPass(0).beginSamples);
                RGPassCompileInfo kept = graph.CompiledPass(1);
                CollectionAssert.AreEqual(new[] { outer, graph.profiles.Resolve(outer, inner) }, kept.beginSamples);
                CollectionAssert.AreEqual(new[] { outer, graph.profiles.Resolve(outer, inner) }, kept.endSamples);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void InterruptedFeatures_UnwindOnlyOpenRangesInReverseOrder()
        {
            var graph = Graph();
            var outer = new ProfilingSampler("Outer");
            var inner = new ProfilingSampler("Inner");
            void Record(string name)
            {
                RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler(name));
                passHandle.EnablePassCulling(false);
                passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
            }
            try
            {
                using (graph.Profile(outer))
                {
                    using (graph.Profile(new ProfilingSampler("Sibling")))
                    {
                        Record("Finished");
                    }
                    using (graph.Profile(inner))
                    {
                        using (graph.Profile(new ProfilingSampler("Local")))
                        {
                            Record("Interrupted");
                        }
                        Record("Unreached");
                    }
                }
                Compile(graph);
                CollectionAssert.AreEqual(new[] { outer }, graph.InterruptedSamples(0, 0));
                CollectionAssert.AreEqual(new[] { graph.profiles.Resolve(outer, inner), outer }, graph.InterruptedSamples(0, 1));
                CollectionAssert.IsEmpty(graph.InterruptedSamples(0, 2));
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void ProfilingScope_BeginsOnFirstRasterPassAndEndsOnLastInOneSegment()
        {
            var graph = Graph();
            var parent = new ProfilingSampler("ParentGroup");
            var first = new ProfilingSampler("RasterA");
            var second = new ProfilingSampler("RasterB");
            try
            {
                RGTextureHandle colorHandle = graph.CreateTexture(Color("ScopeColor"));
                using (graph.Profile(parent))
                {
                    {
                        RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(first);
                        passHandle.EnablePassCulling(false);
                        passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                        passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                    }
                    {
                        RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(second);
                        passHandle.EnablePassCulling(false);
                        passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                        passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                    }
                }
                Compile(graph);
                RGPassCompileInfo a = graph.CompiledPass(0);
                RGPassCompileInfo b = graph.CompiledPass(1);
                Assert.AreEqual(a.segment, b.segment);
                Assert.IsTrue(HasSampler(a.beginSamples, parent));
                Assert.IsFalse(HasSampler(a.endSamples, parent));
                Assert.IsFalse(HasSampler(b.beginSamples, parent));
                Assert.IsTrue(HasSampler(b.endSamples, parent));
                Assert.AreSame(first, a.pass.customSampler);
                Assert.AreSame(second, b.pass.customSampler);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void ProfilingScope_ClosesAndReopensWhenTheQueueSplitsTheSegment()
        {
            var graph = Graph();
            var parent = new ProfilingSampler("SplitGroup");
            var graphics = new ProfilingSampler("GraphicsPass");
            var asyncFirst = new ProfilingSampler("AsyncFirst");
            var asyncLast = new ProfilingSampler("AsyncLast");
            try
            {
                RGBufferHandle handoffHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "QueueSplitHandoff" });
                using (graph.Profile(parent))
                {
                    {
                        RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(graphics);
                        passHandle.WriteBuffer(handoffHandle);
                        passHandle.EnablePassCulling(false);
                        passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                    }
                    {
                        RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(asyncFirst);
                        passHandle.ReadBuffer(handoffHandle);
                        passHandle.EnableAsyncCompute(true);
                        passHandle.EnablePassCulling(false);
                        passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                    }
                    {
                        RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(asyncLast);
                        passHandle.ReadBuffer(handoffHandle);
                        passHandle.EnableAsyncCompute(true);
                        passHandle.EnablePassCulling(false);
                        passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                    }
                }
                Compile(graph);
                RGPassCompileInfo a = graph.CompiledPass(0);
                RGPassCompileInfo b = graph.CompiledPass(1);
                RGPassCompileInfo c = graph.CompiledPass(2);
                Assert.AreNotEqual(a.segment, b.segment);
                Assert.AreEqual(b.segment, c.segment);
                Assert.IsTrue(HasSampler(a.beginSamples, parent));
                Assert.IsTrue(HasSampler(a.endSamples, parent));
                Assert.IsTrue(HasSampler(b.beginSamples, parent));
                Assert.IsFalse(HasSampler(b.endSamples, parent));
                Assert.IsFalse(HasSampler(c.beginSamples, parent));
                Assert.IsTrue(HasSampler(c.endSamples, parent));
                Assert.AreSame(graphics, a.pass.customSampler);
                Assert.AreSame(asyncFirst, b.pass.customSampler);
                Assert.AreSame(asyncLast, c.pass.customSampler);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void NativeRenderPassGroup_HoistsSubpassCreatesAndDefersFencesAndReleasesToLastSubpass()
        {
            var graph = Graph();
            try
            {
                RGTextureHandle sharedColorHandle = graph.CreateTexture(Color("SharedTarget"));
                RGTextureHandle subpass0OnlyHandle = graph.CreateTexture(Color("Subpass0OnlyTarget"));
                RGTextureHandle depthHandle = graph.CreateTexture(new TextureDescriptor(4, 4)
                {
                    name = "Depth",
                    dimension = TextureDimension.Tex2D,
                    depthStencilFormat = GraphicsFormat.D32_SFloat
                });
                RGTextureHandle asyncInputHandle = graph.CreateTexture(Color("AsyncInput"));
                RGTextureHandle exportedHandle = graph.CreateTexture(Color("ExportedOut"));

                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("AsyncProducer"));
                    passHandle.EnableAsyncCompute(true);
                    passHandle.WriteTexture(asyncInputHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Subpass0"));
                    passHandle.SetColorAttachment(sharedColorHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetColorAttachment(subpass0OnlyHandle, 1, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                    passHandle.ReadTexture(asyncInputHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Subpass1"));
                    passHandle.SetColorAttachment(sharedColorHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                    passHandle.WriteConstants(new Vector4(1, 2, 3, 4));
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("FinalConsumer"));
                    passHandle.EnablePassCulling(false);
                    passHandle.EnableAsyncCompute(true);
                    passHandle.ReadTexture(subpass0OnlyHandle);
                    passHandle.ReadTexture(sharedColorHandle);
                    passHandle.WriteTexture(exportedHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }

                Compile(graph);
                RGPassCompileInfo subpass0 = graph.CompiledPass(1);
                RGPassCompileInfo subpass1 = graph.CompiledPass(2);
                RGPassCompileInfo finalConsumer = graph.CompiledPass(3);

                Assert.GreaterOrEqual(subpass0.mergeGroup, 0);
                Assert.AreEqual(subpass0.mergeGroup, subpass1.mergeGroup);
                Assert.AreEqual(subpass0.segment, subpass1.segment);
                Assert.IsTrue(subpass0.mergeFirst);
                Assert.IsFalse(subpass0.mergeLast);
                Assert.IsFalse(subpass1.mergeFirst);
                Assert.IsTrue(subpass1.mergeLast);

                // Subpass1's WriteConstants buffer must hoist to Subpass0 before BeginRenderPass.
                Assert.Greater(subpass0.resourceCreateList[(int)ERGResourceType.Buffer].Count, 0);
                Assert.AreEqual(0, subpass1.resourceCreateList[(int)ERGResourceType.Buffer].Count);
                Assert.AreEqual(0, subpass1.resourceCreateList[(int)ERGResourceType.Texture].Count);

                // Subpass0's fence signals, sync retargets, and pooled resource releases must defer until Subpass1 after EndRenderPass.
                Assert.IsFalse(subpass0.needGraphicsFence);
                Assert.IsFalse(subpass0.needResourceFence);
                Assert.AreEqual(-1, subpass0.syncFromPassIndex);
                Assert.AreEqual(0, subpass0.resourceReleaseList[(int)ERGResourceType.Texture].Count);
                Assert.AreEqual(0, subpass0.resourceReleaseList[(int)ERGResourceType.Buffer].Count);
                Assert.IsTrue(subpass1.needGraphicsFence);
                Assert.IsTrue(subpass1.needResourceFence);
                Assert.AreEqual(3, subpass1.syncFromPassIndex);
                Assert.AreEqual(2, finalConsumer.syncToPassIndex);
                Assert.Greater(subpass1.resourceReleaseList[(int)ERGResourceType.Texture].Count, 0);
                Assert.Greater(subpass1.resourceReleaseList[(int)ERGResourceType.Buffer].Count, 0);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void AlternatingGraphs_ReuseNativeGroupsAndProfileStorageAfterWarmup()
        {
            var graph = Graph();
            try
            {
                var compile = (Action)typeof(RGBuilder).GetMethod("CompilePass",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .CreateDelegate(typeof(Action), graph);
                var feature = new ProfilingSampler("Feature");
                var raster = new ProfilingSampler("RasterColor");
                var compute = new ProfilingSampler("ComputeWork");
                var stage = new ProfilingSampler("Resolve");

                void CompilePair()
                {
                    using (graph.Profile(feature))
                    {
                        var pass = graph.AddComputePass<PassData>(compute);
                        pass.EnablePassCulling(false);
                        pass.SetExecuteFunc((in PassData data, in RGComputeEncoder encoder) => { });
                    }
                    compile();
                    if (graph.NativeGroupCount != 0)
                        throw new InvalidOperationException("An inactive native group survived the camera graph.");
                    graph.ClearRecordedGraph();

                    using (graph.Profile(feature))
                    {
                        for (int i = 0; i < 2; ++i)
                        {
                            var pass = graph.AddRasterPass<PassData>(raster);
                            pass.SetColorAttachment(graph.CreateTexture(Color("Output", 4 << i)), 0,
                                RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                            pass.EnablePassCulling(false);
                            pass.SetExecuteFunc((in PassData data, in RGRasterEncoder encoder) => { });
                        }
                    }
                    compile();
                    if (graph.NativeGroupCount != 2)
                        throw new InvalidOperationException("Different attachment sizes require separate native groups.");
                    graph.profiles.Resolve(graph.GetPass(0).profile, stage);
                    graph.ClearRecordedGraph();
                }

                CompilePair();
                CompilePair();
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 32; ++i)
                {
                    CompilePair();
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
        public void ProfilingScope_PartialNativeGroupOverlap_MovesPartialSubpassesInsideSubpass()
        {
            var graph = Graph();
            try
            {
                var scope = new ProfilingSampler("PartialSubpassScope");
                RGTextureHandle colorHandle = graph.CreateTexture(Color("ColorTarget"));
                RGTextureHandle depthHandle = graph.CreateTexture(new TextureDescriptor(4, 4)
                {
                    name = "Depth",
                    dimension = TextureDimension.Tex2D,
                    depthStencilFormat = GraphicsFormat.D32_SFloat
                });
                RGTextureHandle exportedHandle = graph.CreateTexture(Color("ExportedOut"));

                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("PreCompute"));
                    passHandle.WriteTexture(colorHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }

                using (graph.Profile(scope))
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Subpass0"));
                    passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Subpass1"));
                    passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Sink"));
                    passHandle.EnablePassCulling(false);
                    passHandle.ReadTexture(colorHandle);
                    passHandle.WriteTexture(exportedHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }

                Compile(graph);
                RGPassCompileInfo subpass0 = graph.CompiledPass(1);
                RGPassCompileInfo subpass1 = graph.CompiledPass(2);

                Assert.GreaterOrEqual(subpass0.mergeGroup, 0);
                Assert.AreEqual(subpass0.mergeGroup, subpass1.mergeGroup);
                Assert.IsFalse(HasSampler(subpass0.beginSamples, scope));
                Assert.IsFalse(HasSampler(subpass0.endSamples, scope));
                Assert.IsTrue(HasSampler(subpass0.subpassBeginSamples, scope));
                Assert.IsTrue(HasSampler(subpass0.subpassEndSamples, scope));
                Assert.IsFalse(HasSampler(subpass1.subpassBeginSamples, scope));
                Assert.IsFalse(HasSampler(subpass1.subpassEndSamples, scope));
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void ProfilingScope_SpanningPrePassAndFirstSubpass_SplitsOutsideAndSubpass()
        {
            var graph = Graph();
            try
            {
                var scope = new ProfilingSampler("CrossGroupBoundary");
                RGTextureHandle preHandle = graph.CreateTexture(Color("PreOut"));
                RGTextureHandle colorHandle = graph.CreateTexture(Color("ColorTarget"));
                RGTextureHandle depthHandle = graph.CreateTexture(new TextureDescriptor(4, 4)
                {
                    name = "Depth",
                    dimension = TextureDimension.Tex2D,
                    depthStencilFormat = GraphicsFormat.D32_SFloat
                });
                RGTextureHandle exportedHandle = graph.CreateTexture(Color("ExportedOut"));

                using (graph.Profile(scope))
                {
                    {
                        RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("PreCompute"));
                        passHandle.WriteTexture(preHandle);
                        passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                    }
                    {
                        RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Subpass0"));
                        passHandle.ReadTexture(preHandle);
                        passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                        passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                        passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                    }
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Subpass1"));
                    passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Sink"));
                    passHandle.EnablePassCulling(false);
                    passHandle.ReadTexture(colorHandle);
                    passHandle.WriteTexture(exportedHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }

                Compile(graph);
                RGPassCompileInfo preCompute = graph.CompiledPass(0);
                RGPassCompileInfo subpass0 = graph.CompiledPass(1);
                RGPassCompileInfo subpass1 = graph.CompiledPass(2);

                Assert.GreaterOrEqual(subpass0.mergeGroup, 0);
                Assert.AreEqual(subpass0.mergeGroup, subpass1.mergeGroup);
                Assert.IsTrue(HasSampler(preCompute.beginSamples, scope));
                Assert.IsTrue(HasSampler(preCompute.endSamples, scope));
                Assert.IsFalse(HasSampler(subpass0.beginSamples, scope));
                Assert.IsFalse(HasSampler(subpass0.endSamples, scope));
                Assert.IsTrue(HasSampler(subpass0.subpassBeginSamples, scope));
                Assert.IsTrue(HasSampler(subpass0.subpassEndSamples, scope));
            }
            finally { graph.Dispose(); }
        }

        private static TextureDescriptor Depth(string name, int size = 4)
        {
            return new TextureDescriptor(size, size)
            {
                name = name, dimension = TextureDimension.Tex2D,
                depthStencilFormat = GraphicsFormat.D32_SFloat_S8_UInt
            };
        }

        private static RGBuilder GraphWithCaps(bool colorInputSupported = true)
        {
            return new RGBuilder("CompileInputAttachmentContract", null, true, colorInputSupported);
        }

        [Test]
        public void RasterCameraMotion_ReadTextureDepth_SplitsIntoStandaloneNativeGroup_WithReadOnlyDepthStencil()
        {
            RGBuilder graph = GraphWithCaps(true);
            try
            {
                RGTextureHandle motionHandle = graph.CreateTexture(new TextureDescriptor(4, 4)
                {
                    name = "MotionTexture", dimension = TextureDimension.Tex2D, colorFormat = GraphicsFormat.R16G16_SFloat
                });
                RGTextureHandle depthHandle = graph.CreateTexture(Depth("DepthTexture"));
                RGTextureHandle sinkOutHandle = graph.CreateTexture(Color("SinkOut"));

                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterDepth"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterObjectMotion"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(motionHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnlyDepth | EDepthAccess.WriteStencil);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterCameraMotion"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(motionHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                    passHandle.ReadTexture(depthHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("DownstreamDepthReader"));
                    passHandle.EnablePassCulling(false);
                    passHandle.ReadTexture(depthHandle);
                    passHandle.ReadTexture(motionHandle);
                    passHandle.WriteTexture(sinkOutHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }

                Compile(graph);
                RGPassCompileInfo depthPass = graph.CompiledPass(0);
                RGPassCompileInfo objectMotion = graph.CompiledPass(1);
                RGPassCompileInfo cameraMotion = graph.CompiledPass(2);

                Assert.GreaterOrEqual(depthPass.mergeGroup, 0);
                Assert.AreEqual(depthPass.mergeGroup, objectMotion.mergeGroup);
                Assert.GreaterOrEqual(cameraMotion.mergeGroup, 0);
                Assert.AreNotEqual(objectMotion.mergeGroup, cameraMotion.mergeGroup);
                Assert.AreEqual(0, cameraMotion.subpass);
                Assert.IsFalse(cameraMotion.useNativeInputAttachments);

                RGNativePassGroup cameraGroup = graph.NativeGroup(cameraMotion.mergeGroup);
                Assert.AreEqual(0, cameraGroup.depthAttachment);
                Assert.AreEqual(1, cameraGroup.subpasses.Count);
                Assert.AreEqual(EDepthAccess.ReadOnly, cameraGroup.subpasses[0].depthAccess);
                Assert.AreEqual(RenderBufferStoreAction.Store, graph.CompiledGroupAttachmentStore(objectMotion.mergeGroup, 0));
                Assert.AreEqual(RenderBufferStoreAction.Store, graph.CompiledGroupAttachmentStore(cameraMotion.mergeGroup, 0));
            }
            finally { graph.Dispose(); }
        }

        // DBuffer decals sample the depth they also attach read-only. Declared, the sample keeps DBuffer out of the depth
        // pass's native group (the depth is stored first); undeclared, DBuffer joins that group and samples memory the
        // group has not stored yet.
        [TestCase(true)]
        [TestCase(false)]
        public void RasterDBuffer_SampledDepth_DecidesNativeGroupMembership(bool declaresDepthSample)
        {
            RGBuilder graph = GraphWithCaps(true);
            try
            {
                RGTextureHandle depthHandle = graph.CreateTexture(Depth("DepthTexture"));
                var dBufferHandles = new[] { graph.CreateTexture(Color("DBufferA")), graph.CreateTexture(Color("DBufferB")), graph.CreateTexture(Color("DBufferC")) };

                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterDepth"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("RasterDBuffer"));
                    passHandle.EnablePassCulling(false);
                    for (int i = 0; i < dBufferHandles.Length; ++i)
                    {
                        passHandle.SetColorAttachment(dBufferHandles[i], i, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    }
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                    if (declaresDepthSample)
                    {
                        passHandle.ReadTexture(depthHandle);
                    }
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }

                Compile(graph);
                RGPassCompileInfo depthPass = graph.CompiledPass(0);
                RGPassCompileInfo dBufferPass = graph.CompiledPass(1);
                Assert.GreaterOrEqual(depthPass.mergeGroup, 0);
                Assert.GreaterOrEqual(dBufferPass.mergeGroup, 0);
                if (declaresDepthSample)
                {
                    Assert.AreNotEqual(depthPass.mergeGroup, dBufferPass.mergeGroup);
                    Assert.AreEqual(RenderBufferStoreAction.Store, graph.CompiledGroupAttachmentStore(depthPass.mergeGroup, 0));
                    RGNativePassGroup dBufferGroup = graph.NativeGroup(dBufferPass.mergeGroup);
                    Assert.AreEqual(1, dBufferGroup.subpasses.Count);
                    Assert.AreEqual(EDepthAccess.ReadOnly, dBufferGroup.subpasses[0].depthAccess);
                }
                else
                {
                    Assert.AreEqual(depthPass.mergeGroup, dBufferPass.mergeGroup);
                }
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void SubResourceColorAttachment_BindsOutsideNativeGroups_AndRejectsNegativeIndices()
        {
            RGBuilder graph = GraphWithCaps(true);
            try
            {
                RGTextureHandle targetHandle = graph.CreateTexture(Color("SubResourceTarget"));
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("WholeTarget"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(targetHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("MipAndSlice"));
                    passHandle.EnablePassCulling(false);
                    Assert.Throws<ArgumentOutOfRangeException>(() => passHandle.SetColorAttachment(targetHandle, 0, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store, -1, 0));
                    Assert.Throws<ArgumentOutOfRangeException>(() => passHandle.SetColorAttachment(targetHandle, 0, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store, 0, -2));
                    passHandle.SetColorAttachment(targetHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, 1, 2);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }

                Compile(graph);
                Assert.GreaterOrEqual(graph.CompiledPass(0).mergeGroup, 0, "mip 0, slice 0 binds as before");
                Assert.Less(graph.CompiledPass(1).mergeGroup, 0, "another mip or slice binds outside native render-pass groups");
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void InputAttachment_Color_FallsBackAndSplitsGroup_WhenCapabilityUnsupported()
        {
            RGBuilder graph = GraphWithCaps(false);
            try
            {
                RGTextureHandle tempHandle = graph.CreateTexture(Color("TempColor"));
                RGTextureHandle outputHandle = graph.CreateTexture(Color("FinalColor"));

                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("ProduceColor"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(tempHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("ConsumeColor"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(outputHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetInputAttachment(tempHandle, 0);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }

                Compile(graph);
                RGPassCompileInfo produce = graph.CompiledPass(0);
                RGPassCompileInfo consume = graph.CompiledPass(1);

                Assert.GreaterOrEqual(produce.mergeGroup, 0);
                Assert.GreaterOrEqual(consume.mergeGroup, 0);
                Assert.AreNotEqual(produce.mergeGroup, consume.mergeGroup);
                Assert.IsFalse(consume.useNativeInputAttachments);
                Assert.AreEqual(RenderBufferStoreAction.Store, graph.CompiledGroupAttachmentStore(produce.mergeGroup, 0));

                var resources = (RGResourceFactory)typeof(RGBuilder).GetField("m_Resources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(graph);
                Assert.AreEqual(RenderTextureMemoryless.None, resources.GetTextureDescriptor(tempHandle.handle).memoryless);

                string snapshotText = graph.CaptureDebugSnapshot().ToText();
                StringAssert.Contains("inputs (fallback): [0] TempColor", snapshotText);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void InputAttachment_Color_FallsBackWithoutMerge_WhenNativeRenderPassDisabled()
        {
            RGBuilder graph = GraphWithCaps(true);
            try
            {
                RGTextureHandle tempHandle = graph.CreateTexture(Color("TempColor"));
                RGTextureHandle outputHandle = graph.CreateTexture(Color("FinalColor"));

                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("ProduceColor"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(tempHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("ConsumeColor"));
                    passHandle.EnablePassCulling(false);
                    passHandle.EnableNativeRenderPass(false);
                    passHandle.SetColorAttachment(outputHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetInputAttachment(tempHandle, 0);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }

                Compile(graph);
                RGPassCompileInfo produce = graph.CompiledPass(0);
                RGPassCompileInfo consume = graph.CompiledPass(1);

                Assert.GreaterOrEqual(produce.mergeGroup, 0);
                Assert.AreEqual(-1, consume.mergeGroup);
                Assert.IsFalse(consume.useNativeInputAttachments);
                Assert.AreEqual(RenderBufferStoreAction.Store, graph.CompiledGroupAttachmentStore(produce.mergeGroup, 0));

                string snapshotText = graph.CaptureDebugSnapshot().ToText();
                StringAssert.Contains("inputs (fallback): [0] TempColor", snapshotText);
            }
            finally { graph.Dispose(); }
        }

        [Test]
        public void InputAttachment_Color_LastUseOnlyDiscardsAttachment_AndStoresWhenReadDownstream()
        {
            for (int mode = 0; mode < 2; ++mode)
            {
                bool readDownstream = mode == 1;
                RGBuilder graph = GraphWithCaps(true);
                try
                {
                    RGTextureHandle tempHandle = graph.CreateTexture(Color("TempColor"));
                    RGTextureHandle outputHandle = graph.CreateTexture(Color("FinalColor"));
                    RGTextureHandle sinkHandle = graph.CreateTexture(Color("SinkColor"));

                    {
                        RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("ProduceColor"));
                        passHandle.EnablePassCulling(false);
                        passHandle.SetColorAttachment(tempHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                        passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                    }
                    {
                        RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("ConsumeColor"));
                        passHandle.EnablePassCulling(false);
                        passHandle.SetColorAttachment(outputHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                        passHandle.SetInputAttachment(tempHandle, 0);
                        passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                    }
                    if (readDownstream)
                    {
                        RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("DownstreamReader"));
                        passHandle.EnablePassCulling(false);
                        passHandle.ReadTexture(tempHandle);
                        passHandle.WriteTexture(sinkHandle);
                        passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                    }

                    Compile(graph);
                    RGPassCompileInfo produce = graph.CompiledPass(0);
                    RGPassCompileInfo consume = graph.CompiledPass(1);
                    Assert.GreaterOrEqual(produce.mergeGroup, 0);
                    Assert.AreEqual(produce.mergeGroup, consume.mergeGroup);
                    Assert.IsTrue(consume.useNativeInputAttachments);

                    RGNativePassGroup group = graph.NativeGroup(consume.mergeGroup);
                    int tempAttachmentIndex = group.subpasses[1].Input(0);
                    Assert.AreEqual(readDownstream ? RenderBufferStoreAction.Store : RenderBufferStoreAction.DontCare,
                        graph.CompiledGroupAttachmentStore(consume.mergeGroup, tempAttachmentIndex));
                }
                finally { graph.Dispose(); }
            }
        }

        [Test]
        public void NativeGroup_DepthIntroducedInLaterSubpass_PlacesDepthAtZeroAndRemapsColors()
        {
            RGBuilder graph = GraphWithCaps(true);
            try
            {
                RGTextureHandle depthHandle = graph.CreateTexture(Depth("DepthTexture"));
                RGTextureHandle color0Handle = graph.CreateTexture(Color("Color0"));
                RGTextureHandle color1Handle = graph.CreateTexture(Color("Color1"));

                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("PreWriteDepth"));
                    passHandle.EnablePassCulling(false);
                    passHandle.EnableNativeRenderPass(false);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("ColorOnlySubpass0"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(color0Handle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("DepthSubpass1"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(color1Handle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }

                Compile(graph);
                RGPassCompileInfo sub0 = graph.CompiledPass(1);
                RGPassCompileInfo sub1 = graph.CompiledPass(2);
                Assert.GreaterOrEqual(sub0.mergeGroup, 0);
                Assert.AreEqual(sub0.mergeGroup, sub1.mergeGroup);

                RGNativePassGroup group = graph.NativeGroup(sub0.mergeGroup);
                Assert.AreEqual(0, group.depthAttachment);
                Assert.IsTrue(group.attachments[0].depth);
                Assert.AreNotEqual(0, group.subpasses[0].Color(0));
                Assert.AreNotEqual(0, group.subpasses[1].Color(0));
                Assert.AreEqual(EDepthAccess.ReadOnly, group.subpasses[1].depthAccess);
            }
            finally { graph.Dispose(); }
        }

        private static void CompileExpectingInvalid(RGBuilder graph, string expectedMessage)
        {
            var wrapped = Assert.Throws<System.Reflection.TargetInvocationException>(() => Compile(graph));
            Assert.IsInstanceOf<InvalidOperationException>(wrapped.InnerException);
            StringAssert.Contains(expectedMessage, wrapped.InnerException.Message);
        }

        [Test]
        public void InputAttachment_InvalidBindings_ThrowAtValidation()
        {
            RGBuilder holeGraph = GraphWithCaps(true);
            try
            {
                RGTextureHandle colorBHandle = holeGraph.CreateTexture(Color("ColorB"));
                RGTextureHandle outHandle = holeGraph.CreateTexture(Color("Out"));
                {
                    RGRasterPassHandle<PassData> passHandle = holeGraph.AddRasterPass<PassData>(new ProfilingSampler("WriteInputs"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(colorBHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = holeGraph.AddRasterPass<PassData>(new ProfilingSampler("HoleInput"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(outHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetInputAttachment(colorBHandle, 1);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                CompileExpectingInvalid(holeGraph, "hole in its input attachments");
            }
            finally { holeGraph.Dispose(); }

            RGBuilder mismatchGraph = GraphWithCaps(true);
            try
            {
                RGTextureHandle smallHandle = mismatchGraph.CreateTexture(Color("SmallColor", 4));
                RGTextureHandle largeHandle = mismatchGraph.CreateTexture(Color("LargeColor", 8));
                {
                    RGRasterPassHandle<PassData> passHandle = mismatchGraph.AddRasterPass<PassData>(new ProfilingSampler("WriteSmall"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(smallHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = mismatchGraph.AddRasterPass<PassData>(new ProfilingSampler("SizeMismatch"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(largeHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetInputAttachment(smallHandle, 0);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                CompileExpectingInvalid(mismatchGraph, "does not match");
            }
            finally { mismatchGraph.Dispose(); }

            RGBuilder unwrittenGraph = GraphWithCaps(true);
            try
            {
                RGTextureHandle unwrittenHandle = unwrittenGraph.CreateTexture(Color("Unwritten"));
                RGTextureHandle outHandle = unwrittenGraph.CreateTexture(Color("Out"));
                {
                    RGRasterPassHandle<PassData> passHandle = unwrittenGraph.AddRasterPass<PassData>(new ProfilingSampler("ReadUnwritten"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(outHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetInputAttachment(unwrittenHandle, 0);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                CompileExpectingInvalid(unwrittenGraph, "before any pass writes");
            }
            finally { unwrittenGraph.Dispose(); }

            RGBuilder selfColorGraph = GraphWithCaps(true);
            try
            {
                RGTextureHandle colorHandle = selfColorGraph.CreateTexture(Color("ColorTarget"));
                {
                    RGRasterPassHandle<PassData> passHandle = selfColorGraph.AddRasterPass<PassData>(new ProfilingSampler("WriteColor"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                {
                    RGRasterPassHandle<PassData> passHandle = selfColorGraph.AddRasterPass<PassData>(new ProfilingSampler("SelfColorAlias"));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(colorHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    passHandle.SetInputAttachment(colorHandle, 0);
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                CompileExpectingInvalid(selfColorGraph, "both color attachment");
            }
            finally { selfColorGraph.Dispose(); }

            foreach (GraphicsFormat depthFormat in new[] { GraphicsFormat.D32_SFloat_S8_UInt, GraphicsFormat.D32_SFloat })
            {
                RGBuilder depthInputGraph = GraphWithCaps(true);
                try
                {
                    RGTextureHandle depthHandle = depthInputGraph.CreateTexture(new TextureDescriptor(4, 4)
                    {
                        name = "DepthTarget", dimension = TextureDimension.Tex2D, depthStencilFormat = depthFormat
                    });
                    RGTextureHandle outHandle = depthInputGraph.CreateTexture(Color("Out"));
                    {
                        RGRasterPassHandle<PassData> passHandle = depthInputGraph.AddRasterPass<PassData>(new ProfilingSampler("WriteDepthFirst"));
                        passHandle.EnablePassCulling(false);
                        passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                        passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                    }
                    {
                        RGRasterPassHandle<PassData> passHandle = depthInputGraph.AddRasterPass<PassData>(new ProfilingSampler("DepthInputForbidden"));
                        passHandle.EnablePassCulling(false);
                        passHandle.SetColorAttachment(outHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                        passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                        passHandle.SetInputAttachment(depthHandle, 0);
                        passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                    }
                    CompileExpectingInvalid(depthInputGraph, "color attachments only");
                }
                finally { depthInputGraph.Dispose(); }
            }
        }

        [Test]
        public void BuildPassReuseFence_OmitsQueueFlagsWhenCompletionFenceIsAbsent()
        {
            foreach (bool asyncCompute in new[] { false, true })
            {
                var syncOnly = new RGPassCompileInfo
                {
                    enableAsyncCompute = asyncCompute,
                    needGraphicsFence = true,
                    needResourceFence = false
                };
                ResourceReuseFence syncFence = RGBuilder.BuildPassReuseFence(in syncOnly);
                Assert.IsFalse(syncFence.hasGraphics, "Sync-only pass has no CPU completion fence; hasGraphics must be false.");
                Assert.IsFalse(syncFence.hasCompute, "Sync-only pass has no CPU completion fence; hasCompute must be false.");
                Assert.IsTrue(syncFence.passed, "Querying passed on a sync-only reuse fence must not validate default(GraphicsFence).");

                var withResourceFence = new RGPassCompileInfo
                {
                    enableAsyncCompute = asyncCompute,
                    needGraphicsFence = true,
                    needResourceFence = true
                };
                ResourceReuseFence resourceFence = RGBuilder.BuildPassReuseFence(in withResourceFence);
                Assert.AreEqual(!asyncCompute, resourceFence.hasGraphics);
                Assert.AreEqual(asyncCompute, resourceFence.hasCompute);
            }
        }

        [Test]
        public void GetResourceReuseFence_ThrowsWhenLastQueueUseLacksResourceFence()
        {
            var graph = Graph();
            try
            {
                RGTextureHandle targetHandle = graph.CreateTexture(Color("MissingFence"));
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Writer"));
                    passHandle.EnablePassCulling(false);
                    passHandle.WriteTexture(targetHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                Compile(graph);

                var resourceInfos = (DynamicArray<RGResourceCompileInfo>[])typeof(RGBuilder)
                    .GetField("m_ResourcesCompileInfos", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .GetValue(graph);
                ref RGResourceCompileInfo resourceInfo = ref resourceInfos[(int)ERGResourceType.Texture][targetHandle.handle.index];
                resourceInfo.lastGraphicsUse = 0;

                Assert.Throws<InvalidOperationException>(() => graph.GetResourceReuseFence(ERGResourceType.Texture, targetHandle.handle.index));
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void ConformGroupsToSegments_SplitsAcrossNonNativePassInRange()
        {
            var graph = Graph();
            try
            {
                RGTextureHandle colorHandle = graph.CreateTexture(Color("Target"));
                for (int i = 0; i < 3; ++i)
                {
                    RGRasterPassHandle<PassData> passHandle = graph.AddRasterPass<PassData>(new ProfilingSampler("Pass" + i));
                    passHandle.EnablePassCulling(false);
                    passHandle.SetColorAttachment(colorHandle, 0, i == 0 ? RenderBufferLoadAction.Clear : RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    if (i == 1)
                    {
                        passHandle.EnableNativeRenderPass(false);
                    }
                    passHandle.SetExecuteFunc((in PassData data, in RGRasterEncoder commands) => { });
                }
                Compile(graph);

                var passInfos = (DynamicArray<RGPassCompileInfo>)typeof(RGBuilder)
                    .GetField("m_PassCompileInfos", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .GetValue(graph);
                var ranges = (System.Collections.Generic.List<(int first, int last)>)typeof(RGBuilder)
                    .GetField("m_SegmentRanges", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .GetValue(graph);

                // Rebuild directly from a single range (0, 2) containing the non-native middle pass 1,
                // verifying pass 0 and pass 2 split into separate groups and stale flags on pass 1 clear.
                passInfos[0].segment = 0;
                passInfos[1].segment = 0;
                passInfos[2].segment = 0;
                passInfos[1].mergeFirst = true;
                passInfos[1].mergeLast = true;
                passInfos[1].subpass = 2;
                ranges.Clear();
                ranges.Add((0, 2));
                typeof(RGBuilder).GetMethod("RebuildNativeGroupsFromRanges", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(graph, null);

                Assert.AreEqual(0, graph.CompiledPass(0).mergeGroup);
                Assert.AreEqual(-1, graph.CompiledPass(1).mergeGroup);
                Assert.IsFalse(graph.CompiledPass(1).mergeFirst);
                Assert.IsFalse(graph.CompiledPass(1).mergeLast);
                Assert.AreEqual(0, graph.CompiledPass(1).subpass);
                Assert.AreEqual(1, graph.CompiledPass(2).mergeGroup);
            }
            finally
            {
                graph.Dispose();
            }
        }

        [Test]
        public void UpdateResource_ShiftingOwnershipAcrossPasses_AllocatesNoManagedMemory()
        {
            var graph = Graph();
            try
            {
                const int resourceCount = 24;
                var handles = new RGTextureHandle[resourceCount];
                for (int i = 0; i < resourceCount; ++i)
                {
                    handles[i] = graph.CreateTexture(Color("Res" + i));
                }
                {
                    RGComputePassHandle<PassData> passAHandle = graph.AddComputePass<PassData>(new ProfilingSampler("PassA"));
                    passAHandle.EnablePassCulling(false);
                    for (int i = 0; i < resourceCount; ++i) passAHandle.WriteTexture(handles[i]);
                    passAHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passBHandle = graph.AddComputePass<PassData>(new ProfilingSampler("PassB"));
                    passBHandle.EnablePassCulling(false);
                    passBHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                Compile(graph);
                for (int t = 0; t < (int)ERGResourceType.Max; ++t)
                {
                    Assert.GreaterOrEqual(graph.CompiledPass(1).resourceCreateList[t].Capacity, 32);
                    Assert.GreaterOrEqual(graph.CompiledPass(1).resourceReleaseList[t].Capacity, 32);
                }

                // Shift ownership from PassA to PassB (simulating camera movement changing active writers/readers).
                graph.ClearRecordedGraph();
                for (int i = 0; i < resourceCount; ++i)
                {
                    handles[i] = graph.CreateTexture(Color("Res" + i));
                }
                {
                    RGComputePassHandle<PassData> passAHandle = graph.AddComputePass<PassData>(new ProfilingSampler("PassA"));
                    passAHandle.EnablePassCulling(false);
                    passAHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passBHandle = graph.AddComputePass<PassData>(new ProfilingSampler("PassB"));
                    passBHandle.EnablePassCulling(false);
                    for (int i = 0; i < resourceCount; ++i) passBHandle.WriteTexture(handles[i]);
                    passBHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                var runLiveness = typeof(RGBuilder).GetMethod("RunLiveness", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var updateResource = (Action)Delegate.CreateDelegate(typeof(Action), graph,
                    typeof(RGBuilder).GetMethod("UpdateResource", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance));
                runLiveness.Invoke(graph, null);
                long before = GC.GetAllocatedBytesForCurrentThread();
                updateResource();
                long after = GC.GetAllocatedBytesForCurrentThread();
                Assert.AreEqual(before, after, "UpdateResource must not grow backing lists when ownership shifts across passes.");
            }
            finally
            {
                graph.Dispose();
            }
        }

        private static bool HasSampler(System.Collections.Generic.List<ProfilingSampler> samples, ProfilingSampler sampler)
        {
            if (samples == null) return false;
            for (int i = 0; i < samples.Count; ++i)
            {
                if (ReferenceEquals(samples[i], sampler)) return true;
            }
            return false;
        }

        private static string[] Row(string[] rows, string name)
        {
            foreach (string row in rows)
            {
                if (row.StartsWith("index", StringComparison.Ordinal) || row.Length == 0) continue;
                string[] cells = row.Split('|');
                if (cells.Length > 1 && cells[1] == name) return cells;
            }
            Assert.Fail("Missing pass " + name);
            return null;
        }

        [Test]
        public void DependencyDAG_PreservesRawWarWawChains_AndReportsDeclaredCycleResources()
        {
            var graph = new RGBuilder("HazardChains", null, true);
            var physical = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            try
            {
                RGBufferHandle sharedHandle = graph.ImportBuffer(new BufferHandle(-1, new BufferDescriptor(1, sizeof(uint)) { name = "SharedState" }, physical));
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("InitialReader"));
                    passHandle.ReadBuffer(sharedHandle);
                    passHandle.EnablePassCulling(false);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("Overwrite"));
                    passHandle.WriteBuffer(sharedHandle);
                    passHandle.EnableAsyncCompute(true);
                    passHandle.EnablePassCulling(false);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("SecondReader"));
                    passHandle.ReadBuffer(sharedHandle);
                    passHandle.EnablePassCulling(false);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = graph.AddComputePass<PassData>(new ProfilingSampler("FinalOverwrite"));
                    passHandle.WriteBuffer(sharedHandle);
                    passHandle.EnableAsyncCompute(true);
                    passHandle.EnablePassCulling(false);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }

                string[] rows = Compile(graph);
                Assert.AreEqual("0", Row(rows, "InitialReader")[0]);
                Assert.AreEqual("1", Row(rows, "Overwrite")[0]);
                Assert.AreEqual("2", Row(rows, "SecondReader")[0]);
                Assert.AreEqual("3", Row(rows, "FinalOverwrite")[0]);
                Assert.AreEqual("0", Row(rows, "Overwrite")[5]);
                Assert.AreEqual("1", Row(rows, "SecondReader")[5]);
                Assert.AreEqual("2", Row(rows, "FinalOverwrite")[5]);
            }
            finally
            {
                graph.Dispose();
                physical.Release();
            }

            var cycleGraph = new RGBuilder("DeclaredCycle", null, true);
            try
            {
                RGBufferHandle bufAHandle = cycleGraph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "CycleBufA" });
                RGBufferHandle bufBHandle = cycleGraph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "CycleBufB" });
                {
                    RGComputePassHandle<PassData> passHandle = cycleGraph.DeclareComputePass<PassData>(new ProfilingSampler("DeclA"));
                    passHandle.EnablePassCulling(false);
                    passHandle.ReadBuffer(bufBHandle);
                    passHandle.WriteBuffer(bufAHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                {
                    RGComputePassHandle<PassData> passHandle = cycleGraph.DeclareComputePass<PassData>(new ProfilingSampler("DeclB"));
                    passHandle.EnablePassCulling(false);
                    passHandle.ReadBuffer(bufAHandle);
                    passHandle.WriteBuffer(bufBHandle);
                    passHandle.SetExecuteFunc((in PassData data, in RGComputeEncoder commands) => { });
                }
                var error = Assert.Throws<System.Reflection.TargetInvocationException>(() => Compile(cycleGraph));
                Assert.That(error.InnerException, Is.TypeOf<InvalidOperationException>());
                StringAssert.Contains("DeclA", error.InnerException.Message);
                StringAssert.Contains("DeclB", error.InnerException.Message);
                StringAssert.Contains("CycleBufA", error.InnerException.Message);
                StringAssert.Contains("CycleBufB", error.InnerException.Message);
            }
            finally
            {
                cycleGraph.Dispose();
            }
        }
    }
}
