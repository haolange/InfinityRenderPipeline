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
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;
using Object = UnityEngine.Object;

namespace InfinityTech.Rendering.Pipeline.Tests
{
    public class RenderGraphInputAttachmentGpuTests
    {
        const int Size = 16;
        const string ContractShaderPath = "Packages/com.infinity.render-pipeline/Tests/Editor/Shaders/InputAttachmentContractRaster.shader";
        const string DrawFullScreenShaderPath = "Packages/com.infinity.render-pipeline/Shaders/Utility/DrawFullScreen.shader";
        static readonly int s_ScreenParamsID = Shader.PropertyToID("_ScreenParams");
        static readonly int s_SeedResolutionID = Shader.PropertyToID("_SeedResolution");
        static readonly int s_FallbackInput0ID = Shader.PropertyToID("_UnityFBInput0");
        static readonly int s_TestDepthTexID = Shader.PropertyToID("_TestDepthTex");

        struct SeedPassData
        {
            public Material material;
            public int passIndex;
            public RenderTexture poisonDepth;
        }

        struct DrawPassData
        {
            public Material material;
            public int passIndex;
            public RenderTexture poisonDepth;
        }

        struct CopyDepthPassData
        {
            public Material material;
            public int passIndex;
            public RGTextureHandle depthHandle;
        }

        struct BarrierComputeData
        {
            public RGTextureHandle depthHandle;
            public RGBufferHandle dummyHandle;
        }

        struct MotionCaseResult
        {
            public uint[] motionBits;
            public float[] depthValues;
            public byte[] stencilMask;
        }

        static ViewUniform CreateViewUniform(bool orthographic, float jitterX, float jitterY)
        {
            var cameraObject = new GameObject("InputAttachmentTestCam");
            try
            {
                var camera = cameraObject.AddComponent<Camera>();
                camera.orthographic = orthographic;
                camera.orthographicSize = 5f;
                camera.fieldOfView = 60f;
                camera.aspect = 1f;
                camera.nearClipPlane = 0.5f;
                camera.farClipPlane = 100f;

                cameraObject.transform.SetPositionAndRotation(new Vector3(4f, 1.5f, -3f), Quaternion.Euler(12f, 25f, 0f));
                Matrix4x4 view = camera.worldToCameraMatrix;

                cameraObject.transform.SetPositionAndRotation(new Vector3(4.04f, 1.52f, -2.97f), Quaternion.Euler(12.2f, 25.3f, 0f));
                Matrix4x4 lastView = camera.worldToCameraMatrix;

                Matrix4x4 gpuProj = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true);
                Matrix4x4 flipYProj = GL.GetGPUProjectionMatrix(camera.projectionMatrix, false);
                Matrix4x4 flipYJitterProj = flipYProj;
                flipYJitterProj[0, 2] += jitterX;
                flipYJitterProj[1, 2] += jitterY;

                Matrix4x4 viewFlipYProj = flipYProj * view;
                Matrix4x4 viewFlipYJitterProj = flipYJitterProj * view;
                return new ViewUniform
                {
                    matrix_WorldToView = view,
                    matrix_ViewToWorld = view.inverse,
                    matrix_Proj = gpuProj,
                    matrix_InvProj = gpuProj.inverse,
                    matrix_FlipYProj = flipYProj,
                    matrix_FlipYJitterProj = flipYJitterProj,
                    matrix_InvFlipYJitterProj = flipYJitterProj.inverse,
                    matrix_ViewFlipYProj = viewFlipYProj,
                    matrix_InvViewFlipYProj = viewFlipYProj.inverse,
                    matrix_ViewFlipYJitterProj = viewFlipYJitterProj,
                    matrix_InvViewFlipYJitterProj = viewFlipYJitterProj.inverse,
                    matrix_LastViewFlipYProj = flipYProj * lastView,
                    matrix_LastViewFlipYJitterProj = flipYJitterProj * lastView,
                    view_DepthParameters = new Vector4(camera.nearClipPlane, camera.farClipPlane, orthographic ? 1f : 0f, SystemInfo.usesReversedZBuffer ? 1f : 0f),
                    view_JitterUV = new Vector4(jitterX * 0.5f, jitterY * 0.5f, 0f, 0f),
                    view_TemporalParameters = new Vector4(0f, 1f, 1f, 0f)
                };
            }
            finally
            {
                Object.DestroyImmediate(cameraObject);
            }
        }

        static void Compile(RGBuilder graph)
        {
            typeof(RGBuilder).GetMethod("CompilePass", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(graph, null);
        }

        static void RecordMotionGraph(
            RGBuilder graph,
            Material contractMaterial,
            Material blitMaterial,
            int seedPass,
            int objectMotionPass,
            int cameraMotionPass,
            int copyDepthPass,
            int verifyStencilPass,
            RTHandle motionRT,
            RTHandle depthOutRT,
            RTHandle stencilOutRT,
            RenderTexture poisonDepthRT,
            bool splitBeforeCameraMotion,
            out int cameraMotionPassIndex,
            out int objectMotionPassIndex)
        {
            TextureDescriptor depthDesc = new TextureDescriptor(Size, Size)
            {
                name = "TestDepth",
                dimension = TextureDimension.Tex2D,
                depthStencilFormat = GraphicsFormat.D32_SFloat_S8_UInt
            };
            TextureDescriptor motionDesc = new TextureDescriptor(Size, Size)
            {
                name = "TestMotion",
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R16G16_SFloat
            };
            TextureDescriptor depthCopyDesc = new TextureDescriptor(Size, Size)
            {
                name = "DepthReadback",
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R32_SFloat
            };
            TextureDescriptor stencilCopyDesc = new TextureDescriptor(Size, Size)
            {
                name = "StencilReadback",
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R8_UNorm
            };

            RGTextureHandle depthHandle = graph.CreateTexture(depthDesc);
            RGTextureHandle motionHandle = graph.ImportTexture(new TextureHandle(-1, motionDesc, motionRT));
            RGTextureHandle depthOutHandle = graph.ImportTexture(new TextureHandle(-1, depthCopyDesc, depthOutRT));
            RGTextureHandle stencilOutHandle = graph.ImportTexture(new TextureHandle(-1, stencilCopyDesc, stencilOutRT));

            {
                RGRasterPassHandle<SeedPassData> passHandle = graph.AddRasterPass<SeedPassData>(new ProfilingSampler("SeedDepth"));
                passHandle.EnablePassCulling(false);
                passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                ref SeedPassData data = ref passHandle.GetPassData();
                data.material = contractMaterial;
                data.passIndex = seedPass;
                data.poisonDepth = poisonDepthRT;
                passHandle.SetExecuteFunc((in SeedPassData d, in RGRasterEncoder commands) =>
                {
                    commands.SetGlobalVector(s_ScreenParamsID, new Vector4(Size, Size, 1f + 1f / Size, 1f + 1f / Size));
                    commands.SetGlobalVector(s_SeedResolutionID, new Vector4(Size, Size, 0f, 0f));
                    if (d.poisonDepth != null)
                    {
                        commands.SetGlobalTexture(s_FallbackInput0ID, d.poisonDepth);
                    }
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.passIndex, MeshTopology.Triangles, 3);
                });
            }

            {
                RGRasterPassHandle<DrawPassData> passHandle = graph.AddRasterPass<DrawPassData>(new ProfilingSampler("RasterObjectMotion"));
                objectMotionPassIndex = passHandle.pass.index;
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(motionHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnlyDepth | EDepthAccess.WriteStencil);
                ref DrawPassData data = ref passHandle.GetPassData();
                data.material = contractMaterial;
                data.passIndex = objectMotionPass;
                data.poisonDepth = poisonDepthRT;
                passHandle.SetExecuteFunc((in DrawPassData d, in RGRasterEncoder commands) =>
                {
                    if (d.poisonDepth != null)
                    {
                        commands.SetGlobalTexture(s_FallbackInput0ID, d.poisonDepth);
                    }
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.passIndex, MeshTopology.Triangles, 3);
                });
            }

            if (splitBeforeCameraMotion)
            {
                RGBufferHandle dummyHandle = graph.CreateBuffer(new BufferDescriptor(1, sizeof(uint)) { name = "SplitDummy" });
                RGComputePassHandle<BarrierComputeData> passHandle = graph.AddComputePass<BarrierComputeData>(new ProfilingSampler("SplitGroupBoundary"));
                passHandle.EnablePassCulling(false);
                ref BarrierComputeData data = ref passHandle.GetPassData();
                data.depthHandle = passHandle.ReadTexture(depthHandle);
                data.dummyHandle = passHandle.WriteBuffer(dummyHandle);
                passHandle.SetExecuteFunc((in BarrierComputeData d, in RGComputeEncoder commands) => { });
            }

            {
                RGRasterPassHandle<DrawPassData> passHandle = graph.AddRasterPass<DrawPassData>(new ProfilingSampler("RasterCameraMotion"));
                cameraMotionPassIndex = passHandle.pass.index;
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(motionHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                passHandle.SetInputAttachment(depthHandle, 0);
                ref DrawPassData data = ref passHandle.GetPassData();
                data.material = blitMaterial;
                data.passIndex = cameraMotionPass;
                passHandle.SetExecuteFunc((in DrawPassData d, in RGRasterEncoder commands) =>
                {
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.passIndex, MeshTopology.Triangles, 3);
                });
            }

            {
                RGRasterPassHandle<CopyDepthPassData> passHandle = graph.AddRasterPass<CopyDepthPassData>(new ProfilingSampler("CopyDepthSample"));
                passHandle.EnablePassCulling(false);
                passHandle.EnableNativeRenderPass(false);
                passHandle.SetColorAttachment(depthOutHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                ref CopyDepthPassData data = ref passHandle.GetPassData();
                data.material = contractMaterial;
                data.passIndex = copyDepthPass;
                data.depthHandle = passHandle.ReadTexture(depthHandle);
                passHandle.SetExecuteFunc((in CopyDepthPassData d, in RGRasterEncoder commands) =>
                {
                    commands.SetGlobalTexture(s_TestDepthTexID, d.depthHandle);
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.passIndex, MeshTopology.Triangles, 3);
                });
            }

            {
                RGRasterPassHandle<DrawPassData> passHandle = graph.AddRasterPass<DrawPassData>(new ProfilingSampler("VerifyStencil"));
                passHandle.EnablePassCulling(false);
                passHandle.EnableNativeRenderPass(false);
                passHandle.SetColorAttachment(stencilOutHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                ref DrawPassData data = ref passHandle.GetPassData();
                data.material = contractMaterial;
                data.passIndex = verifyStencilPass;
                passHandle.SetExecuteFunc((in DrawPassData d, in RGRasterEncoder commands) =>
                {
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.passIndex, MeshTopology.Triangles, 3);
                });
            }
        }

        static void RecordColorInputGraph(
            RGBuilder graph,
            Material contractMaterial,
            int producePass,
            int consumePass,
            RTHandle outputRT,
            out int produceIndex,
            out int consumeIndex)
        {
            TextureDescriptor tempDesc = new TextureDescriptor(Size, Size)
            {
                name = "TransientColor",
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R8G8B8A8_UNorm
            };
            TextureDescriptor outDesc = new TextureDescriptor(Size, Size)
            {
                name = "FinalColor",
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R8G8B8A8_UNorm
            };
            RGTextureHandle tempHandle = graph.CreateTexture(tempDesc);
            RGTextureHandle outHandle = graph.ImportTexture(new TextureHandle(-1, outDesc, outputRT));

            {
                RGRasterPassHandle<DrawPassData> passHandle = graph.AddRasterPass<DrawPassData>(new ProfilingSampler("ProduceColor"));
                produceIndex = passHandle.pass.index;
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(tempHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                ref DrawPassData data = ref passHandle.GetPassData();
                data.material = contractMaterial;
                data.passIndex = producePass;
                passHandle.SetExecuteFunc((in DrawPassData d, in RGRasterEncoder commands) =>
                {
                    commands.SetGlobalVector(s_SeedResolutionID, new Vector4(Size, Size, 0f, 0f));
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.passIndex, MeshTopology.Triangles, 3);
                });
            }
            {
                RGRasterPassHandle<DrawPassData> passHandle = graph.AddRasterPass<DrawPassData>(new ProfilingSampler("ConsumeColor"));
                consumeIndex = passHandle.pass.index;
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(outHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                passHandle.SetInputAttachment(tempHandle, 0);
                ref DrawPassData data = ref passHandle.GetPassData();
                data.material = contractMaterial;
                data.passIndex = consumePass;
                passHandle.SetExecuteFunc((in DrawPassData d, in RGRasterEncoder commands) =>
                {
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.passIndex, MeshTopology.Triangles, 3);
                });
            }
        }

        static void RecordPoisonDepthGraph(RGBuilder graph, Material contractMaterial, int seedPass, RTHandle poisonDepthRT)
        {
            TextureDescriptor depthDesc = new TextureDescriptor(Size, Size)
            {
                name = "PoisonDepth",
                dimension = TextureDimension.Tex2D,
                depthStencilFormat = GraphicsFormat.D32_SFloat_S8_UInt
            };
            RGTextureHandle poisonHandle = graph.ImportTexture(new TextureHandle(-1, depthDesc, poisonDepthRT));
            RGRasterPassHandle<DrawPassData> passHandle = graph.AddRasterPass<DrawPassData>(new ProfilingSampler("InitPoisonDepth"));
            passHandle.EnablePassCulling(false);
            passHandle.EnableNativeRenderPass(false);
            passHandle.SetDepthStencilAttachment(poisonHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
            ref DrawPassData data = ref passHandle.GetPassData();
            data.material = contractMaterial;
            data.passIndex = seedPass;
            passHandle.SetExecuteFunc((in DrawPassData d, in RGRasterEncoder commands) =>
            {
                commands.SetGlobalVector(s_SeedResolutionID, new Vector4(1, 1, 0f, 0f));
                commands.DrawProcedural(Matrix4x4.identity, d.material, d.passIndex, MeshTopology.Triangles, 3);
            });
        }

        static RenderTexture CreateRT(GraphicsFormat colorFormat, GraphicsFormat depthFormat = GraphicsFormat.None)
        {
            var rt = new RenderTexture(new RenderTextureDescriptor(Size, Size)
            {
                graphicsFormat = colorFormat,
                depthStencilFormat = depthFormat,
                msaaSamples = 1
            });
            rt.Create();
            return rt;
        }

        static RGPassSnapshot FindSnapshotPass(RGGraphSnapshot snapshot, string passName)
        {
            Assert.IsNotNull(snapshot, "Expected RGDebugSession snapshot.");
            for (int i = 0; i < snapshot.passes.Count; ++i)
            {
                if (snapshot.passes[i].name == passName)
                {
                    return snapshot.passes[i];
                }
            }
            Assert.Fail("Missing pass in snapshot: " + passName);
            return default;
        }

        static IEnumerator ExecuteGraph(RGBuilder graph, ResourcePool pool)
        {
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
            }
            finally
            {
                RenderPipelineManager.beginContextRendering -= render;
                if (previousFocus != null) previousFocus.Focus();
            }
        }

        static IEnumerator RunMotionFixture(bool depthInputSupported, bool orthographic, bool splitBeforeCameraMotion, MotionCaseResult[] outputSlot)
        {
            var contractShader = AssetDatabase.LoadAssetAtPath<Shader>(ContractShaderPath);
            var blitShader = AssetDatabase.LoadAssetAtPath<Shader>(DrawFullScreenShaderPath);
            Assert.IsNotNull(contractShader);
            Assert.IsNotNull(blitShader);

            var contractMaterial = new Material(contractShader);
            var blitMaterial = new Material(blitShader);
            int seedPass = contractMaterial.FindPass("SeedDepth");
            int objectMotionPass = contractMaterial.FindPass("MarkObjectMotion");
            int copyDepthPass = contractMaterial.FindPass("CopyDepthSample");
            int verifyStencilPass = contractMaterial.FindPass("VerifyStencil");
            int cameraMotionPass = blitMaterial.FindPass("RasterCameraMotion");
            Assert.GreaterOrEqual(seedPass, 0);
            Assert.GreaterOrEqual(objectMotionPass, 0);
            Assert.GreaterOrEqual(copyDepthPass, 0);
            Assert.GreaterOrEqual(verifyStencilPass, 0);
            Assert.GreaterOrEqual(cameraMotionPass, 0);

            var pool = new ResourcePool();
            RenderTexture motionRT = CreateRT(GraphicsFormat.R16G16_SFloat);
            RenderTexture depthOutRT = CreateRT(GraphicsFormat.R32_SFloat);
            RenderTexture stencilOutRT = CreateRT(GraphicsFormat.R8_UNorm);
            RenderTexture poisonDepthRT = depthInputSupported ? CreateRT(GraphicsFormat.None, GraphicsFormat.D32_SFloat_S8_UInt) : null;
            RTHandle motionRTHandle = RTHandles.Alloc(motionRT);
            RTHandle depthOutRTHandle = RTHandles.Alloc(depthOutRT);
            RTHandle stencilOutRTHandle = RTHandles.Alloc(stencilOutRT);
            RTHandle poisonDepthRTHandle = poisonDepthRT != null ? RTHandles.Alloc(poisonDepthRT) : null;
            UniformBinding<ViewUniform> viewBinding = null;
            try
            {
                if (poisonDepthRTHandle != null)
                {
                    var poisonGraph = new RGBuilder("SeedPoisonDepth", pool);
                    try
                    {
                        RecordPoisonDepthGraph(poisonGraph, contractMaterial, seedPass, poisonDepthRTHandle);
                        yield return ExecuteGraph(poisonGraph, pool);
                    }
                    finally
                    {
                        poisonGraph.Dispose();
                    }
                }

                viewBinding = new UniformBinding<ViewUniform>(CreateViewUniform(orthographic, 0.015f, -0.02f));
                bool prevCapture = RGDebugSession.captureEnabled;
                bool prevPaused = RGDebugSession.paused;
                RGDebugSession.captureEnabled = true;
                RGDebugSession.paused = false;
                var graph = new RGBuilder("InputAttachmentMotionGpu", pool, SystemInfo.supportsAsyncCompute, depthInputSupported, true);
                try
                {
                    RecordMotionGraph(graph, contractMaterial, blitMaterial, seedPass, objectMotionPass, cameraMotionPass,
                        copyDepthPass, verifyStencilPass, motionRTHandle, depthOutRTHandle, stencilOutRTHandle, poisonDepthRT,
                        splitBeforeCameraMotion, out _, out _);
                    yield return ExecuteGraph(graph, pool);

                    RGGraphSnapshot snapshot = RGDebugSession.latest["InputAttachmentMotionGpu"];
                    RGPassSnapshot objectInfo = FindSnapshotPass(snapshot, "RasterObjectMotion");
                    RGPassSnapshot cameraInfo = FindSnapshotPass(snapshot, "RasterCameraMotion");
                    Assert.AreEqual(depthInputSupported, cameraInfo.nativeInputAttachments);
                    if (depthInputSupported && !splitBeforeCameraMotion)
                    {
                        Assert.GreaterOrEqual(objectInfo.mergeGroup, 0);
                        Assert.AreEqual(objectInfo.mergeGroup, cameraInfo.mergeGroup);
                        Assert.AreEqual(2, cameraInfo.subpass);
                    }
                    else if (depthInputSupported)
                    {
                        Assert.GreaterOrEqual(cameraInfo.mergeGroup, 0);
                        Assert.AreEqual(0, cameraInfo.subpass);
                        RGPassSnapshot nextInfo = FindSnapshotPass(snapshot, "CopyDepthSample");
                        Assert.AreNotEqual(cameraInfo.mergeGroup, nextInfo.mergeGroup);
                    }
                    else
                    {
                        Assert.AreNotEqual(objectInfo.mergeGroup, cameraInfo.mergeGroup);
                    }
                }
                finally
                {
                    RGDebugSession.captureEnabled = prevCapture;
                    RGDebugSession.paused = prevPaused;
                    graph.Dispose();
                }

                AsyncGPUReadbackRequest motionReq = AsyncGPUReadback.Request(motionRT);
                AsyncGPUReadbackRequest depthReq = AsyncGPUReadback.Request(depthOutRT);
                AsyncGPUReadbackRequest stencilReq = AsyncGPUReadback.Request(stencilOutRT);
                AsyncGPUReadback.WaitAllRequests();
                double readbackDeadline = EditorApplication.timeSinceStartup + 5;
                while ((!motionReq.done || !depthReq.done || !stencilReq.done) && EditorApplication.timeSinceStartup < readbackDeadline)
                {
                    EditorApplication.QueuePlayerLoopUpdate();
                    yield return null;
                }
                Assert.IsTrue(motionReq.done && depthReq.done && stencilReq.done, "AsyncGPUReadback timed out.");
                Assert.IsFalse(motionReq.hasError);
                Assert.IsFalse(depthReq.hasError);
                Assert.IsFalse(stencilReq.hasError);

                outputSlot[0] = new MotionCaseResult
                {
                    motionBits = motionReq.GetData<uint>().ToArray(),
                    depthValues = depthReq.GetData<float>().ToArray(),
                    stencilMask = stencilReq.GetData<byte>().ToArray()
                };
            }
            finally
            {
                viewBinding?.Dispose();
                if (poisonDepthRTHandle != null) RTHandles.Release(poisonDepthRTHandle);
                RTHandles.Release(stencilOutRTHandle);
                RTHandles.Release(depthOutRTHandle);
                RTHandles.Release(motionRTHandle);
                if (poisonDepthRT != null) { poisonDepthRT.Release(); Object.DestroyImmediate(poisonDepthRT); }
                stencilOutRT.Release();
                depthOutRT.Release();
                motionRT.Release();
                Object.DestroyImmediate(stencilOutRT);
                Object.DestroyImmediate(depthOutRT);
                Object.DestroyImmediate(motionRT);
                Object.DestroyImmediate(blitMaterial);
                Object.DestroyImmediate(contractMaterial);
                pool.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator RasterCameraMotion_NativeInputAttachment_MatchesFallbackBitForBit_AndPreservesDepthStencil([Values(false, true)] bool orthographic)
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("AsyncGPUReadback required.");
            if (!SystemInfo.supportsDepthAttachmentAsInputAttachment) Assert.Ignore("Device does not support depth attachment as input attachment.");

            var fallbackSlot = new MotionCaseResult[1];
            var nativeSlot = new MotionCaseResult[1];
            yield return RunMotionFixture(false, orthographic, false, fallbackSlot);
            yield return RunMotionFixture(true, orthographic, false, nativeSlot);

            CollectionAssert.AreEqual(fallbackSlot[0].motionBits, nativeSlot[0].motionBits, "Native and fallback CameraMotion outputs must match bit-for-bit.");
            CollectionAssert.AreEqual(fallbackSlot[0].depthValues, nativeSlot[0].depthValues, "Depth buffer must remain invariant in ReadOnlyDepth native subpass.");
            CollectionAssert.AreEqual(fallbackSlot[0].stencilMask, nativeSlot[0].stencilMask, "Stencil bit 0 must remain invariant.");

            // Check object-motion region (x < 8) keeps exact (0.25, -0.5) and stencil == 255 while camera region varies.
            uint[] bits = nativeSlot[0].motionBits;
            byte[] stencil = nativeSlot[0].stencilMask;
            float[] depth = nativeSlot[0].depthValues;
            uint objMotionSample = bits[4 * Size + 2];
            Vector2 decodedObj = new Vector2(Mathf.HalfToFloat((ushort)(objMotionSample & 0xFFFFu)), Mathf.HalfToFloat((ushort)(objMotionSample >> 16)));
            Assert.That(decodedObj.x, Is.EqualTo(0.25f).Within(1e-3f));
            Assert.That(decodedObj.y, Is.EqualTo(-0.5f).Within(1e-3f));
            Assert.AreEqual(255, stencil[4 * Size + 2]);
            Assert.AreEqual(0, stencil[4 * Size + 12]);

            // Camera region must show valid spatial variation across pixels/depth (proving _UnityFBInput0 read live depth).
            Assert.AreNotEqual(0x40004000u, bits[4 * Size + 9]);
            Assert.AreNotEqual(bits[4 * Size + 9], bits[4 * Size + 14]);
            Assert.AreNotEqual(depth[4 * Size + 9], depth[4 * Size + 14]);
        }

        [UnityTest]
        public IEnumerator RasterCameraMotion_SingleSubpassAfterSegmentSplit_MatchesFallbackBitForBit()
        {
            if (!SystemInfo.supportsAsyncGPUReadback || !SystemInfo.supportsComputeShaders) Assert.Ignore("Compute and AsyncGPUReadback required.");
            if (!SystemInfo.supportsDepthAttachmentAsInputAttachment) Assert.Ignore("Device does not support depth attachment as input attachment.");

            var fallbackSlot = new MotionCaseResult[1];
            var splitNativeSlot = new MotionCaseResult[1];
            yield return RunMotionFixture(false, false, false, fallbackSlot);
            yield return RunMotionFixture(true, false, true, splitNativeSlot);

            CollectionAssert.AreEqual(fallbackSlot[0].motionBits, splitNativeSlot[0].motionBits, "Single-subpass native CameraMotion must match fallback bit-for-bit.");
            CollectionAssert.AreEqual(fallbackSlot[0].depthValues, splitNativeSlot[0].depthValues);
        }

        [UnityTest]
        public IEnumerator ColorInputAttachment_LastUseInputOnly_DiscardsAndProducesExactResult()
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("AsyncGPUReadback required.");
            var contractShader = AssetDatabase.LoadAssetAtPath<Shader>(ContractShaderPath);
            Assert.IsNotNull(contractShader);
            var contractMaterial = new Material(contractShader);
            int producePass = contractMaterial.FindPass("ProduceColor");
            int consumePass = contractMaterial.FindPass("ConsumeColorInput");
            Assert.GreaterOrEqual(producePass, 0);
            Assert.GreaterOrEqual(consumePass, 0);

            var pool = new ResourcePool();
            RenderTexture outputRT = CreateRT(GraphicsFormat.R8G8B8A8_UNorm);
            RTHandle outputRTHandle = RTHandles.Alloc(outputRT);
            bool prevCapture = RGDebugSession.captureEnabled;
            bool prevPaused = RGDebugSession.paused;
            RGDebugSession.captureEnabled = true;
            RGDebugSession.paused = false;
            var inspectGraph = new RGBuilder("ColorInputAttachmentInspect", null, true, true, true);
            var graph = new RGBuilder("ColorInputAttachmentGpu", pool);
            try
            {
                RecordColorInputGraph(inspectGraph, contractMaterial, producePass, consumePass, outputRTHandle, out _, out int inspectConsumeIdx);
                Compile(inspectGraph);
                RGPassCompileInfo inspectConsume = inspectGraph.CompiledPass(inspectConsumeIdx);
                RGNativePassGroup group = inspectGraph.NativeGroup(inspectConsume.mergeGroup);
                int tempAttIndex = group.subpasses[inspectConsume.subpass].Input(0);
                Assert.AreEqual(RenderBufferStoreAction.DontCare, inspectGraph.CompiledGroupAttachmentStore(inspectConsume.mergeGroup, tempAttIndex));

                RecordColorInputGraph(graph, contractMaterial, producePass, consumePass, outputRTHandle, out _, out _);
                yield return ExecuteGraph(graph, pool);

                RGGraphSnapshot snapshot = RGDebugSession.latest["ColorInputAttachmentGpu"];
                RGPassSnapshot produceInfo = FindSnapshotPass(snapshot, "ProduceColor");
                RGPassSnapshot consumeInfo = FindSnapshotPass(snapshot, "ConsumeColor");
                Assert.GreaterOrEqual(produceInfo.mergeGroup, 0);
                Assert.AreEqual(produceInfo.mergeGroup, consumeInfo.mergeGroup);
                Assert.IsTrue(consumeInfo.nativeInputAttachments);

                AsyncGPUReadbackRequest req = AsyncGPUReadback.Request(outputRT);
                AsyncGPUReadback.WaitAllRequests();
                double readbackDeadline = EditorApplication.timeSinceStartup + 5;
                while (!req.done && EditorApplication.timeSinceStartup < readbackDeadline)
                {
                    EditorApplication.QueuePlayerLoopUpdate();
                    yield return null;
                }
                Assert.IsTrue(req.done, "AsyncGPUReadback timed out.");
                Assert.IsFalse(req.hasError);
                var pixels = req.GetData<Color32>();
                Assert.AreEqual(Size * Size, pixels.Length);

                for (int y = 0; y < Size; ++y)
                {
                    for (int x = 0; x < Size; ++x)
                    {
                        float u = (x + 0.5f) / Size;
                        Color actual = pixels[y * Size + x];
                        Assert.That(Mathf.Abs(actual.r - (u * 0.5f + 0.1f)), Is.LessThan(0.02f), $"({x},{y}) R");
                        Assert.That(Mathf.Abs(actual.b - (0.75f * 0.5f + 0.3f)), Is.LessThan(0.02f), $"({x},{y}) B");
                        Assert.GreaterOrEqual(actual.g, 0.2f);
                        Assert.LessOrEqual(actual.g, 0.7f);
                    }
                }
                Assert.AreNotEqual(pixels[0].g, pixels[(Size - 1) * Size].g);
            }
            finally
            {
                RGDebugSession.captureEnabled = prevCapture;
                RGDebugSession.paused = prevPaused;
                inspectGraph.Dispose();
                graph.Dispose();
                RTHandles.Release(outputRTHandle);
                outputRT.Release();
                Object.DestroyImmediate(outputRT);
                Object.DestroyImmediate(contractMaterial);
                pool.Dispose();
            }
        }
    }
}
