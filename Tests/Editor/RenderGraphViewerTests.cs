using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.Editor;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class RenderGraphViewerTests
    {
        private static readonly int s_FrameDataKey = Shader.PropertyToID("ViewerUnifiedFrameData");

        private struct ViewerPassData { public RGTextureHandle textureHandle; }

        [Test]
        public void CaptureProvenance_DistinguishesPersistentImportFromMissingProducer()
        {
            var graph = new RGBuilder("CaptureProvenance");
            var texture = new RenderTexture(4, 4, 0) { name = "PersistentCaptureSource" };
            RTHandle handle = RTHandles.Alloc(texture);
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            try
            {
                graph.ImportBuffer(new BufferHandle(-1, new BufferDescriptor(1, sizeof(uint)), buffer));
                Assert.Throws<InvalidOperationException>(() => graph.GetTextureProducer(default, out _));
                Assert.Throws<InvalidOperationException>(() => graph.GetBufferProducer(default, out _));
                TextureDescriptor descriptor = Descriptor("PersistentCaptureSource", 4);
                RGTextureHandle importedHandle = graph.ImportTexture(new TextureHandle(-1, descriptor, handle));
                Assert.AreEqual(descriptor, graph.GetTextureDescriptor(importedHandle));
                StringAssert.StartsWith("Imported: ", graph.GetTextureProducer(importedHandle, out string queue));
                Assert.AreEqual("External", queue);
                RGTextureHandle unproducedHandle = graph.CreateTexture(Descriptor("Unproduced", 4));
                Assert.Throws<InvalidOperationException>(() => graph.GetTextureProducer(unproducedHandle, out _));
                {
                    RGComputePassHandle<ViewerPassData> passHandle = graph.AddComputePass<ViewerPassData>(new ProfilingSampler("CurrentProducer"));
                    passHandle.GetPassData().textureHandle = passHandle.WriteTexture(importedHandle);
                    passHandle.SetExecuteFunc((in ViewerPassData data, in RGComputeEncoder commands) => { });
                }
                Assert.AreEqual("CurrentProducer", graph.GetTextureProducer(importedHandle, out queue));
                Assert.AreEqual("Graphics", queue);
            }
            finally
            {
                graph.Dispose();
                buffer.Release();
                handle.Release();
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }
        private const string StopMessage = "Viewer contract stops before GPU submission.";

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StopBeforeSubmit() => throw new InvalidOperationException(StopMessage);

        private static TextureDescriptor Descriptor(string name, int size)
        {
            return new TextureDescriptor(size, size)
            {
                name = name, dimension = TextureDimension.Tex2D, colorFormat = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true
            };
        }

        private static TextureDescriptor DepthDescriptor(string name, int size)
        {
            return new TextureDescriptor(size, size)
            {
                name = name, dimension = TextureDimension.Tex2D, depthStencilFormat = GraphicsFormat.D32_SFloat
            };
        }

        [Test]
        public void Snapshot_ListsPassesLifetimesAndCulling()
        {
            string label = "ViewerContract-" + Guid.NewGuid().ToString("N");
            var graph = new RGBuilder("ViewerContract") { debugLabel = label };
            var resources = new ResourcePool();
            var frameCommands = new CommandBuffer();
            RGGraphSnapshot captured = null;
            bool executed = false;
            bool previousCapture = RGDebugSession.captureEnabled;
            bool previousPause = RGDebugSession.paused;
            var previousSnapshots = new List<RGGraphSnapshot>(RGDebugSession.latest.Values);
            Action onChanged = () =>
            {
                if (RGDebugSession.latest.TryGetValue(new RGGraphKey(label), out captured))
                    StopBeforeSubmit(); // The snapshot is published before any pass can queue GPU commands.
            };
            RGDebugSession.captureEnabled = true;
            RGDebugSession.paused = false;
            RGDebugSession.changed += onChanged;
            try
            {
                RGTextureHandle textureHandle = graph.CreateTexture(Descriptor("ViewerTexture", 8));
                RGTextureHandle unusedHandle = graph.CreateTexture(Descriptor("ViewerUnused", 4));
                {
                    RGComputePassHandle<ViewerPassData> passHandle = graph.AddComputePass<ViewerPassData>(new ProfilingSampler("ViewerProducer"));
                    passHandle.EnablePassCulling(false);
                    passHandle.GetPassData().textureHandle = passHandle.WriteTexture(textureHandle);
                    passHandle.SetExecuteFunc((in ViewerPassData data, in RGComputeEncoder commands) => { executed = true; });
                }
                {
                    RGComputePassHandle<ViewerPassData> passHandle = graph.AddComputePass<ViewerPassData>(new ProfilingSampler("ViewerCulled"));
                    passHandle.GetPassData().textureHandle = passHandle.WriteTexture(unusedHandle);
                    passHandle.SetExecuteFunc((in ViewerPassData data, in RGComputeEncoder commands) => { executed = true; });
                }
                {
                    RGTransferPassHandle<ViewerPassData> passHandle = graph.AddTransferPass<ViewerPassData>(new ProfilingSampler("ViewerConsumer"));
                    passHandle.EnablePassCulling(false);
                    passHandle.GetPassData().textureHandle = passHandle.ReadTexture(textureHandle);
                    passHandle.SetExecuteFunc((in ViewerPassData data, in RGTransferEncoder commands) => { executed = true; StopBeforeSubmit(); });
                }

                var stopped = Assert.Throws<InvalidOperationException>(() => graph.Execute(default, frameCommands));
                Assert.AreEqual(StopMessage, stopped.Message);
                Assert.IsFalse(executed, "The compiled-snapshot contract must stop before every pass executes.");
                Assert.IsNotNull(captured, "The snapshot is published after compilation, before any pass executes.");
                Assert.AreEqual(3, captured.passes.Count);
                Assert.AreEqual("ViewerProducer", captured.passes[0].name);
                Assert.IsFalse(captured.passes[0].culled);
                Assert.IsTrue(captured.passes[1].culled, "A cullable pass whose output nobody reads is culled.");
                Assert.IsFalse(captured.passes[2].culled);

                int written = captured.resources.FindIndex(r => r.name == "ViewerTexture");
                int dropped = captured.resources.FindIndex(r => r.name == "ViewerUnused");
                Assert.GreaterOrEqual(written, 0);
                Assert.GreaterOrEqual(dropped, 0);
                RGResourceSnapshot resource = captured.resources[written];
                CollectionAssert.Contains(captured.passes[0].writes, written);
                CollectionAssert.Contains(captured.passes[2].reads, written);
                Assert.AreEqual(0, resource.firstUse);
                Assert.AreEqual(2, resource.lastUse);
                Assert.AreEqual(0, resource.createPass);
                Assert.AreEqual(2, resource.releasePass);
                StringAssert.Contains("8x8", resource.Describe());
                Assert.AreEqual(-1, captured.resources[dropped].firstUse, "Resources of culled passes are never live.");
                Assert.AreEqual(1, captured.scopes.Count);
                Assert.AreEqual("Frame", captured.scopes[0].label);
                Assert.AreEqual(ERGSchedulingBoundary.None, captured.scopes[0].boundary);
                Assert.AreEqual(0, captured.passes[0].declarationIndex);
                Assert.AreEqual(1, captured.passes[1].declarationIndex);
                Assert.AreEqual(2, captured.passes[2].declarationIndex);
                Assert.AreEqual(0, captured.passes[0].scopeId);
                Assert.AreEqual("Frame", captured.passes[0].scopeLabel);
                CollectionAssert.AreEqual(new[] { 0, 1, 2 }, captured.recordOrder);
                Assert.IsTrue(captured.edges.Exists(e => e.fromPass == 0 && e.toPass == 2 && e.kind == ERGDependencyKind.RAW && e.resource == written));
                CollectionAssert.Contains(captured.compileMarkers, "RG.Compile.Dependencies");
                CollectionAssert.Contains(captured.compileMarkers, "RG.Compile.Schedule");
                StringAssert.Contains("ViewerConsumer", captured.ToText());
                StringAssert.Contains("RG.Compile.Dependencies", captured.ToText());
                StringAssert.Contains("RG.Compile.Schedule", captured.ToText());
            }
            finally
            {
                RGDebugSession.changed -= onChanged;
                try
                {
                    graph.FlushRetiredResources();
                    graph.Dispose(); resources.Dispose(); frameCommands.Dispose();
                }
                finally
                {
                    RGDebugSession.paused = false;
                    try
                    {
                        RGDebugSession.Clear();
                        foreach (RGGraphSnapshot snapshot in previousSnapshots) RGDebugSession.Publish(snapshot);
                    }
                    finally
                    {
                        RGDebugSession.captureEnabled = previousCapture;
                        RGDebugSession.paused = previousPause;
                    }
                }
            }
        }

        [Test]
        public void Snapshot_UnifiedFrame_CapturesScopesOrderingAndDependencies()
        {
            var firstCamera = new GameObject("MainCamera").AddComponent<Camera>();
            var secondCamera = new GameObject("MainCamera").AddComponent<Camera>();
            var graph = new RGBuilder("UnifiedViewerFrame", null, true) { debugLabel = "Frame" };
            try
            {
                RGTextureHandle frameTextureHandle = graph.scoper.CreateAndRegisterTexture(s_FrameDataKey, Descriptor("FrameData", 4));
                {
                    RGComputePassHandle<ViewerPassData> passHandle = graph.AddComputePass<ViewerPassData>(new ProfilingSampler("FrameProducer"));
                    passHandle.EnablePassCulling(false);
                    passHandle.WriteTexture(frameTextureHandle);
                    passHandle.SetExecuteFunc((in ViewerPassData data, in RGComputeEncoder commands) => { });
                }

                using (RGScopeHandle cameraAScopeHandle = graph.BeginScope(new ProfilingSampler("CameraA"), ERGSchedulingBoundary.OrderedScope))
                {
                    graph.SetScopeDebugTarget(firstCamera.GetEntityId());
                    RGTextureHandle depthHandle = graph.CreateTexture(DepthDescriptor("DepthA", 4));
                    RGTextureHandle gBufferHandle = graph.CreateTexture(Descriptor("GBufferA", 4));
                    RGTextureHandle shadowHandle = graph.CreateTexture(DepthDescriptor("ShadowA", 4));
                    RGTextureHandle ssrHandle = graph.CreateTexture(Descriptor("SSRA", 4));
                    RGTextureHandle litHandle = graph.CreateTexture(Descriptor("LitA", 4));
                    {
                        RGTransferPassHandle<ViewerPassData> passHandle = graph.AddTransferPass<ViewerPassData>(new ProfilingSampler("CameraAPreamble"));
                        passHandle.SetScopeEntryBarrier();
                        passHandle.SetExecuteFunc((in ViewerPassData data, in RGTransferEncoder commands) => { });
                    }
                    {
                        RGRasterPassHandle<ViewerPassData> passHandle = graph.AddRasterPass<ViewerPassData>(new ProfilingSampler("RasterDepth"));
                        passHandle.EnablePassCulling(false);
                        passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                        passHandle.SetExecuteFunc((in ViewerPassData data, in RGRasterEncoder commands) => { });
                    }
                    {
                        RGRasterPassHandle<ViewerPassData> passHandle = graph.AddRasterPass<ViewerPassData>(new ProfilingSampler("RasterGBuffer"));
                        passHandle.EnablePassCulling(false);
                        passHandle.SetColorAttachment(gBufferHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                        passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                        passHandle.SetExecuteFunc((in ViewerPassData data, in RGRasterEncoder commands) => { });
                    }
                    {
                        RGRasterPassHandle<ViewerPassData> passHandle = graph.AddRasterPass<ViewerPassData>(new ProfilingSampler("RasterShadow"));
                        passHandle.EnablePassCulling(false);
                        passHandle.SetDepthStencilAttachment(shadowHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                        passHandle.SetExecuteFunc((in ViewerPassData data, in RGRasterEncoder commands) => { });
                    }
                    {
                        RGComputePassHandle<ViewerPassData> passHandle = graph.AddComputePass<ViewerPassData>(new ProfilingSampler("ComputeSSR"));
                        passHandle.EnablePassCulling(false);
                        passHandle.EnableAsyncCompute(true);
                        passHandle.ReadTexture(depthHandle);
                        passHandle.ReadTexture(gBufferHandle);
                        passHandle.ReadTexture(graph.scoper.QueryTexture(s_FrameDataKey));
                        passHandle.WriteTexture(ssrHandle);
                        passHandle.SetExecuteFunc((in ViewerPassData data, in RGComputeEncoder commands) => { });
                    }
                    {
                        RGRasterPassHandle<ViewerPassData> passHandle = graph.AddRasterPass<ViewerPassData>(new ProfilingSampler("RasterDeferred"));
                        passHandle.EnablePassCulling(false);
                        passHandle.SetColorAttachment(litHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                        passHandle.ReadTexture(depthHandle);
                        passHandle.ReadTexture(gBufferHandle);
                        passHandle.ReadTexture(shadowHandle);
                        passHandle.ReadTexture(ssrHandle);
                        passHandle.SetExecuteFunc((in ViewerPassData data, in RGRasterEncoder commands) => { });
                    }
                }

                using (RGScopeHandle cameraBScopeHandle = graph.BeginScope(new ProfilingSampler("CameraB"), ERGSchedulingBoundary.OrderedScope))
                {
                    graph.SetScopeDebugTarget(secondCamera.GetEntityId());
                    RGTextureHandle outputHandle = graph.CreateTexture(Descriptor("CameraBOut", 4));
                    {
                        RGTransferPassHandle<ViewerPassData> passHandle = graph.AddTransferPass<ViewerPassData>(new ProfilingSampler("CameraBPreamble"));
                        passHandle.SetScopeEntryBarrier();
                        passHandle.SetExecuteFunc((in ViewerPassData data, in RGTransferEncoder commands) => { });
                    }
                    {
                        RGComputePassHandle<ViewerPassData> passHandle = graph.AddComputePass<ViewerPassData>(new ProfilingSampler("CameraBReadFrame"));
                        passHandle.EnablePassCulling(false);
                        passHandle.ReadTexture(graph.scoper.QueryTexture(s_FrameDataKey));
                        passHandle.WriteTexture(outputHandle);
                        passHandle.SetExecuteFunc((in ViewerPassData data, in RGComputeEncoder commands) => { });
                    }
                }

                typeof(RGBuilder).GetMethod("CompilePass", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(graph, null);
                RGGraphSnapshot snapshot = graph.CaptureDebugSnapshot();

                Assert.AreEqual("Frame", snapshot.label);
                Assert.AreEqual(3, snapshot.scopes.Count);
                Assert.AreEqual("Frame", snapshot.scopes[0].label);
                Assert.AreEqual(ERGSchedulingBoundary.None, snapshot.scopes[0].boundary);
                Assert.AreEqual("CameraA", snapshot.scopes[1].label);
                Assert.AreEqual(ERGSchedulingBoundary.OrderedScope, snapshot.scopes[1].boundary);
                Assert.AreEqual("CameraB", snapshot.scopes[2].label);
                Assert.AreEqual(ERGSchedulingBoundary.OrderedScope, snapshot.scopes[2].boundary);

                int frameProducer = snapshot.passes.FindIndex(p => p.name == "FrameProducer");
                int cameraAPreamble = snapshot.passes.FindIndex(p => p.name == "CameraAPreamble");
                int ssr = snapshot.passes.FindIndex(p => p.name == "ComputeSSR");
                int shadow = snapshot.passes.FindIndex(p => p.name == "RasterShadow");
                int deferred = snapshot.passes.FindIndex(p => p.name == "RasterDeferred");
                int cameraBPreamble = snapshot.passes.FindIndex(p => p.name == "CameraBPreamble");
                int cameraBRead = snapshot.passes.FindIndex(p => p.name == "CameraBReadFrame");

                Assert.Less(ssr, shadow, "Async compute pass should hoist ahead of Shadow raster.");
                Assert.AreEqual(5, snapshot.passes[ssr].declarationIndex);
                Assert.AreNotEqual(ssr, snapshot.passes[ssr].declarationIndex, "declarationIndex stays distinct from compiled execution index.");
                Assert.AreEqual(4, snapshot.passes[shadow].declarationIndex);
                Assert.AreEqual(1, snapshot.passes[ssr].scopeId);
                Assert.AreEqual("CameraA", snapshot.passes[ssr].scopeLabel);
                Assert.AreEqual(2, snapshot.passes[cameraBRead].scopeId);
                Assert.AreEqual("CameraB", snapshot.passes[cameraBRead].scopeLabel);
                Assert.GreaterOrEqual(snapshot.CountReordered(), 2);

                Assert.AreEqual(snapshot.passes.Count, snapshot.recordOrder.Count);
                for (int r = 1; r < snapshot.recordOrder.Count; ++r)
                {
                    Assert.Less(
                        snapshot.passes[snapshot.recordOrder[r - 1]].declarationIndex,
                        snapshot.passes[snapshot.recordOrder[r]].declarationIndex);
                }

                int frameRes = snapshot.resources.FindIndex(r => r.name == "FrameData");
                var model = new RGViewerModel(snapshot);
                Assert.AreEqual(1, snapshot.FindScope(firstCamera.GetEntityId()));
                Assert.AreEqual(2, snapshot.FindScope(secondCamera.GetEntityId()));
                Assert.AreNotEqual(new RGGraphKey("Frame", snapshot.scopes[1].target), new RGGraphKey("Frame", snapshot.scopes[2].target));
                Assert.IsTrue(model.access[frameRes].shared);
                CollectionAssert.AreEqual(new[] { ssr, cameraBRead }, model.access[frameRes].readers);
                Assert.IsTrue(model.flow.Exists(link => link.from == frameProducer && link.to == cameraBRead && link.resource == frameRes));
                int output = snapshot.resources.FindIndex(resource => resource.name == "CameraBOut");
                Assert.IsFalse(model.access[output].shared, "Identical descriptors cannot establish shared logical identity.");
                Assert.AreEqual(model.descriptions[frameRes], model.descriptions[output]);
                var copy = graph.CaptureDebugSnapshot();
                Assert.IsTrue(model.Matches(copy));
                var retained = copy.passes[ssr].reads;
                graph.CaptureDebugSnapshot(copy);
                Assert.AreSame(retained.Array, copy.passes[ssr].reads.Array);
                Assert.IsTrue(model.Matches(copy));
                foreach (ERGViewerScale scale in Enum.GetValues(typeof(ERGViewerScale)))
                {
                    var layout = new RGViewerLayout(model, 920, scale, new HashSet<int>(), -1, true);
                    for (int i = 1; i < layout.positions.Length; ++i)
                    {
                        Rect previous = layout.positions[i - 1].bounds;
                        Rect current = layout.positions[i].bounds;
                        Assert.IsTrue(previous.y < current.y || previous.y == current.y && previous.x <= current.x);
                    }
                    foreach (var wait in model.waits)
                        Assert.Less(layout.positions[wait.from].bounds.y, layout.positions[wait.to].bounds.y);
                    var folded = new RGViewerLayout(model, 920, scale, new HashSet<int> { 1 }, -1, true);
                    Assert.IsTrue(folded.positions[ssr].header);
                    Assert.IsFalse(folded.positions[cameraBRead].header);
                }
                Assert.IsTrue(snapshot.edges.Exists(e => e.fromPass == frameProducer && e.toPass == ssr && e.kind == ERGDependencyKind.RAW && e.resource == frameRes));
                Assert.IsTrue(snapshot.edges.Exists(e => e.fromPass == cameraAPreamble && e.toPass == ssr && e.kind == ERGDependencyKind.ScopeEntry));
                Assert.IsTrue(snapshot.edges.Exists(e => e.fromPass == deferred && e.toPass == cameraBPreamble && e.kind == ERGDependencyKind.OrderedScope));
                CollectionAssert.Contains(snapshot.compileMarkers, "RG.Compile.Dependencies");
                CollectionAssert.Contains(snapshot.compileMarkers, "RG.Compile.Schedule");

                string[] lines = graph.DescribeCompiledGraph().Split('\n');
                string[] header = lines[0].TrimEnd('\r').Split('|');
                Assert.AreEqual("declarationIndex", header[14]);
                Assert.AreEqual("scopeId", header[15]);
                Assert.AreEqual("scopeLabel", header[16]);
                Assert.AreEqual("deps", header[17]);

                string[] ssrRow = lines[ssr + 1].TrimEnd('\r').Split('|');
                Assert.AreEqual(ssr.ToString(), ssrRow[0]);
                Assert.AreEqual("5", ssrRow[14]);
                Assert.AreEqual("1", ssrRow[15]);
                Assert.AreEqual("CameraA", ssrRow[16]);
                StringAssert.Contains(frameProducer + ":RAW:Texture:", ssrRow[17]);

                string text = snapshot.ToText();
                StringAssert.Contains("scope 1 CameraA", text);
                StringAssert.Contains("scope 2 CameraB", text);
                StringAssert.Contains("decl=5 scope=1:CameraA", text);
                StringAssert.Contains("RG.Compile.Dependencies", text);
                StringAssert.Contains("RG.Compile.Schedule", text);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(firstCamera.gameObject);
                UnityEngine.Object.DestroyImmediate(secondCamera.gameObject);
                graph.Dispose();
            }
        }
    }
}
