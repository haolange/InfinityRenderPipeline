using System;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    // Texture binding through the graph encoders. The factory imports an external render target identifier, so no
    // GPU resource is created and nothing is executed: the checks cover what the core resolves and what it rejects.
    public class RenderGraphBindingTests
    {
        private static readonly int s_ViewProperty = Shader.PropertyToID("SRV_DepthTexture");
        private static readonly int s_ViewCompanion = Shader.PropertyToID("SRV_DepthTexture_InfinityView");
        private static readonly int s_PlainProperty = Shader.PropertyToID("RenderGraphBindingTests_PlainTexture");
        private static readonly RenderTargetIdentifier s_External = new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);

        [Test]
        public void Backbuffers_KeepDistinctTargetsUntilClearAndReuseWrappersAcrossViews()
        {
            var factory = new RGResourceFactory();
            var other = new RenderTargetIdentifier(Shader.PropertyToID("OtherOutput"));
            var descriptor = new TextureDescriptor(16, 16) { name = "Output" };
            try
            {
                RTHandle first = factory.GetTexture(factory.ImportBackbuffer(s_External, descriptor));
                RTHandle second = factory.GetTexture(factory.ImportBackbuffer(other, descriptor));
                Assert.AreNotSame(first, second);
                Assert.AreSame(first, factory.GetTexture(factory.ImportBackbuffer(s_External, descriptor)));
                Assert.AreEqual(s_External, first.nameID);
                Assert.AreEqual(other, second.nameID);
                factory.Clear();

                RTHandle rebound = factory.GetTexture(factory.ImportBackbuffer(other, descriptor));
                Assert.AreSame(first, rebound);
                Assert.AreEqual(other, rebound.nameID);
                factory.Clear();

                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 64; ++i)
                {
                    factory.ImportBackbuffer((i & 1) == 0 ? s_External : other, descriptor);
                    factory.Clear();
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.AreEqual(0L, allocated);
            }
            finally
            {
                factory.Dispose();
            }
        }

        [Test]
        public void GraphTexture_BindsItsLogicalAndCapacityViewToAViewProperty()
        {
            var factory = new RGResourceFactory();
            using (var commands = new CommandBuffer())
            {
                try
                {
                    var descriptor = new TextureDescriptor(100, 60) { name = "PaddedDepth", allocationWidth = 128, allocationHeight = 64 };
                    RGTextureHandle textureHandle = factory.ImportBackbuffer(s_External, descriptor);
                    var core = new RGCommandCore(commands, factory);

                    Assert.IsTrue(core.ResolveTexture(s_ViewProperty, textureHandle, 0, out _, out int viewID, out Vector4 view));
                    Assert.AreEqual(s_ViewCompanion, viewID);
                    Assert.AreEqual(new Vector4(100, 60, 128, 64), view);

                    Assert.IsTrue(core.ResolveTexture(s_ViewProperty, textureHandle, 1, out _, out _, out Vector4 mipView));
                    Assert.AreEqual(new Vector4(50, 30, 64, 32), mipView, "A mip halves logical size and capacity together.");

                    Assert.IsFalse(core.ResolveTexture(s_PlainProperty, textureHandle, 0, out _, out _, out _), "A property without a view companion publishes no view.");

                    var encoder = new RGRasterEncoder(commands, factory);
                    encoder.SetGlobalTexture(s_ViewProperty, textureHandle);
                    Assert.Greater(commands.sizeInBytes, 0);
                }
                finally { factory.Dispose(); }
            }
        }

        [Test]
        public void GraphTexture_WithoutLogicalSize_CannotBindToAViewProperty()
        {
            var factory = new RGResourceFactory();
            using (var commands = new CommandBuffer())
            {
                try
                {
                    RGTextureHandle textureHandle = factory.ImportBackbuffer(s_External, new TextureDescriptor { name = "Unsized" });
                    var encoder = new RGRasterEncoder(commands, factory);
                    var error = Assert.Throws<InvalidOperationException>(() => encoder.SetGlobalTexture(s_ViewProperty, textureHandle));
                    StringAssert.Contains("Unsized", error.Message);
                    Assert.AreEqual(0, commands.sizeInBytes, "A rejected binding records nothing.");
                    encoder.SetGlobalTexture(s_PlainProperty, textureHandle);
                }
                finally { factory.Dispose(); }
            }
        }

        [Test]
        public void NonGraphTexture_CannotBindToAViewProperty()
        {
            var factory = new RGResourceFactory();
            using (var commands = new CommandBuffer())
            {
                try
                {
                    var raster = new RGRasterEncoder(commands, factory);
                    var compute = new RGComputeEncoder(commands, factory);
                    var error = Assert.Throws<InvalidOperationException>(() => raster.SetGlobalTexture(s_ViewProperty, s_External));
                    StringAssert.Contains("texture-view property", error.Message);
                    Assert.Throws<InvalidOperationException>(() => compute.SetComputeTextureParam(null, 0, s_ViewProperty, s_External));
                    Assert.Throws<InvalidOperationException>(() => compute.SetComputeTextureParam(null, 0, s_ViewProperty, s_External, 1));
                    Assert.AreEqual(0, commands.sizeInBytes, "A rejected binding records nothing.");

                    raster.SetGlobalTexture(s_PlainProperty, s_External);
                    raster.SetGlobalTexture(s_ViewProperty, s_External, new TextureView(new int2(4, 4), new int2(4, 4)));
                    Assert.Greater(commands.sizeInBytes, 0, "A caller-stated view is the only way to bind a non-graph texture to a view property.");
                }
                finally { factory.Dispose(); }
            }
        }

        private struct DeclarationPassData { }

        // While a pass executes, a texture binds only when the pass declared it sampled. A read-only depth attachment is
        // not that declaration: it is the DBuffer defect, where the decal sampled depth its native group had not stored.
        [Test]
        public void ExecutingPass_BindsOnlyDeclaredTextures()
        {
            var factory = new RGResourceFactory();
            using (var commands = new CommandBuffer())
            {
                try
                {
                    RGTextureHandle depthHandle = factory.ImportBackbuffer(s_External, new TextureDescriptor(4, 4) { name = "DeclarationDepth" });
                    var pass = new RGPass<DeclarationPassData> { name = "DeclarationDecal" };
                    pass.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                    var encoder = new RGRasterEncoder(commands, factory);
                    factory.executingPass = pass;

                    var error = Assert.Throws<InvalidOperationException>(() => encoder.SetGlobalTexture(s_PlainProperty, depthHandle, RenderTextureSubElement.Depth));
                    StringAssert.Contains("'DeclarationDecal'", error.Message);
                    StringAssert.Contains("'DeclarationDepth'", error.Message);
                    StringAssert.Contains("ReadTexture", error.Message);
                    Assert.AreEqual(0, commands.sizeInBytes, "A rejected binding records nothing.");

                    RGPassDeclaration.ReadTexture(pass, factory, depthHandle);
                    encoder.SetGlobalTexture(s_PlainProperty, depthHandle, RenderTextureSubElement.Depth);
                    Assert.Greater(commands.sizeInBytes, 0);

                    factory.executingPass = null;
                    Assert.DoesNotThrow(() => encoder.SetGlobalTexture(s_PlainProperty, depthHandle), "Outside pass execution nothing is checked.");
                }
                finally
                {
                    factory.executingPass = null;
                    factory.Dispose();
                }
            }
        }

        // Buffers and constants bind only when read, written or pass-local. The declaration is checked before the
        // resource is resolved, so an undeclared buffer reports the missing declaration, not its lifetime.
        [Test]
        public void ExecutingPass_BindsOnlyDeclaredBuffers()
        {
            var factory = new RGResourceFactory();
            using (var commands = new CommandBuffer())
            {
                try
                {
                    RGBufferHandle bufferHandle = factory.CreateBuffer(new BufferDescriptor(4, sizeof(uint)) { name = "DeclarationBuffer" });
                    var pass = new RGPass<DeclarationPassData> { name = "DeclarationReader" };
                    var encoder = new RGComputeEncoder(commands, factory);
                    factory.executingPass = pass;

                    var undeclared = Assert.Throws<InvalidOperationException>(() => encoder.SetGlobalBuffer(s_PlainProperty, bufferHandle));
                    StringAssert.Contains("'DeclarationReader'", undeclared.Message);
                    StringAssert.Contains("'DeclarationBuffer'", undeclared.Message);

                    RGPassDeclaration.ReadBuffer(pass, factory, bufferHandle);
                    var unallocated = Assert.Throws<InvalidOperationException>(() => encoder.SetGlobalBuffer(s_PlainProperty, bufferHandle));
                    StringAssert.DoesNotContain("without declaring", unallocated.Message, "A declared buffer passes the declaration check and reaches the lifetime check.");
                }
                finally
                {
                    factory.executingPass = null;
                    factory.Dispose();
                }
            }
        }

        [Test]
        public void GraphTexture_FromAClearedGraph_IsRejectedWhereItIsBound()
        {
            var factory = new RGResourceFactory();
            using (var commands = new CommandBuffer())
            {
                try
                {
                    RGTextureHandle textureHandle = factory.ImportBackbuffer(s_External, new TextureDescriptor(4, 4) { name = "Stale" });
                    var encoder = new RGRasterEncoder(commands, factory);
                    factory.Clear();
                    Assert.Throws<InvalidOperationException>(() => encoder.SetGlobalTexture(s_ViewProperty, textureHandle));
                    Assert.Throws<InvalidOperationException>(() => encoder.SetGlobalTexture(s_PlainProperty, textureHandle));
                    Assert.AreEqual(0, commands.sizeInBytes);
                }
                finally { factory.Dispose(); }
            }
        }
    }
}
