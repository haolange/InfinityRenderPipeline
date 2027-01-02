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
        private const int Size = 16;
        private const string ContractShaderPath = "Packages/com.infinity.render-pipeline/Tests/Editor/Shaders/InputAttachmentContractRaster.shader";
        private const string DrawFullScreenShaderPath = "Packages/com.infinity.render-pipeline/Shaders/Utility/DrawFullScreen.shader";
        private static readonly int s_ScreenParamsID = Shader.PropertyToID("_ScreenParams");
        private static readonly int s_SeedResolutionID = Shader.PropertyToID("_SeedResolution");
        private static readonly int s_DepthTextureID = Shader.PropertyToID("SRV_DepthTexture");
        private static readonly int s_TestDepthTexID = Shader.PropertyToID("_TestDepthTex");

        private struct DrawPassData
        {
            public Material material;
            public int passIndex;
        }

        private struct GBufferStubData
        {
            public Material material;
            public int deferredPass;
            public int skinPass;
        }

        private struct CameraMotionData
        {
            public Material material;
            public int passIndex;
            public RGTextureHandle depthHandle;
        }

        private struct CopyDepthPassData
        {
            public Material material;
            public int passIndex;
            public RGTextureHandle depthHandle;
        }

        private struct VerifyStencilData
        {
            public Material material;
            public int bit0Pass;
            public int bit1Pass;
            public int bit2Pass;
        }

        private struct MotionCaseResult
        {
            public uint[] motionBits;
            public float[] depthValues;
            public Color32[] stencilBits;
        }

        private static ViewUniform CreateViewUniform(bool orthographic, float jitterX, float jitterY)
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

        private static void Compile(RGBuilder graph)
        {
            typeof(RGBuilder).GetMethod("CompilePass", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(graph, null);
        }

        private static void RecordPoisonDirtyStencilGraph(RGBuilder graph, Material contractMaterial, int poisonPass)
        {
            var depthDesc = new TextureDescriptor(Size, Size)
            {
                name = "TestDepth",
                dimension = TextureDimension.Tex2D,
                depthStencilFormat = GraphicsFormat.D32_SFloat_S8_UInt
            };
            RGTextureHandle depthHandle = graph.CreateTexture(depthDesc);
            RGRasterPassHandle<DrawPassData> passHandle = graph.AddRasterPass<DrawPassData>(new ProfilingSampler("PoisonDirtyStencil"));
            passHandle.EnablePassCulling(false);
            passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
            ref DrawPassData data = ref passHandle.GetPassData();
            data.material = contractMaterial;
            data.passIndex = poisonPass;
            passHandle.SetExecuteFunc((in DrawPassData d, in RGRasterEncoder commands) =>
            {
                commands.DrawProcedural(Matrix4x4.identity, d.material, d.passIndex, MeshTopology.Triangles, 3);
            });
        }

        private static void RecordMotionGraph(
            RGBuilder graph,
            Material contractMaterial,
            Material blitMaterial,
            int seedPass,
            int deferredStencilPass,
            int skinStencilPass,
            int objectMotionPass,
            int cameraMotionPass,
            int copyDepthPass,
            int verifyBit0Pass,
            int verifyBit1Pass,
            int verifyBit2Pass,
            RTHandle motionRTHandle,
            RTHandle depthOutRTHandle,
            RTHandle stencilOutRTHandle)
        {
            TextureDescriptor depthDesc = new TextureDescriptor(Size, Size)
            {
                name = "TestDepth",
                dimension = TextureDimension.Tex2D,
                depthStencilFormat = GraphicsFormat.D32_SFloat_S8_UInt
            };
            TextureDescriptor gbufferDesc = new TextureDescriptor(Size, Size)
            {
                name = "TestGBufferStub",
                dimension = TextureDimension.Tex2D,
                colorFormat = GraphicsFormat.R8G8B8A8_UNorm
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
                colorFormat = GraphicsFormat.R8G8B8A8_UNorm,
                clearColor = Color.clear
            };

            RGTextureHandle depthHandle = graph.CreateTexture(depthDesc);
            RGTextureHandle gbufferHandle = graph.CreateTexture(gbufferDesc);
            RGTextureHandle motionHandle = graph.ImportTexture(new TextureHandle(-1, motionDesc, motionRTHandle));
            RGTextureHandle depthOutHandle = graph.ImportTexture(new TextureHandle(-1, depthCopyDesc, depthOutRTHandle));
            RGTextureHandle stencilOutHandle = graph.ImportTexture(new TextureHandle(-1, stencilCopyDesc, stencilOutRTHandle));

            {
                RGRasterPassHandle<DrawPassData> passHandle = graph.AddRasterPass<DrawPassData>(new ProfilingSampler("RasterDepth"));
                passHandle.EnablePassCulling(false);
                passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store, EDepthAccess.Write);
                ref DrawPassData data = ref passHandle.GetPassData();
                data.material = contractMaterial;
                data.passIndex = seedPass;
                passHandle.SetExecuteFunc((in DrawPassData d, in RGRasterEncoder commands) =>
                {
                    commands.SetGlobalVector(s_ScreenParamsID, new Vector4(Size, Size, 1f + 1f / Size, 1f + 1f / Size));
                    commands.SetGlobalVector(s_SeedResolutionID, new Vector4(Size, Size, 0f, 0f));
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.passIndex, MeshTopology.Triangles, 3);
                });
            }

            {
                RGRasterPassHandle<GBufferStubData> passHandle = graph.AddRasterPass<GBufferStubData>(new ProfilingSampler("RasterGBuffer"));
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(gbufferHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnlyDepth | EDepthAccess.WriteStencil);
                ref GBufferStubData data = ref passHandle.GetPassData();
                data.material = contractMaterial;
                data.deferredPass = deferredStencilPass;
                data.skinPass = skinStencilPass;
                passHandle.SetExecuteFunc((in GBufferStubData d, in RGRasterEncoder commands) =>
                {
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.deferredPass, MeshTopology.Triangles, 3);
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.skinPass, MeshTopology.Triangles, 3);
                });
            }

            {
                RGRasterPassHandle<DrawPassData> passHandle = graph.AddRasterPass<DrawPassData>(new ProfilingSampler("RasterObjectMotion"));
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(motionHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnlyDepth | EDepthAccess.WriteStencil);
                ref DrawPassData data = ref passHandle.GetPassData();
                data.material = contractMaterial;
                data.passIndex = objectMotionPass;
                passHandle.SetExecuteFunc((in DrawPassData d, in RGRasterEncoder commands) =>
                {
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.passIndex, MeshTopology.Triangles, 3);
                });
            }

            {
                RGRasterPassHandle<CameraMotionData> passHandle = graph.AddRasterPass<CameraMotionData>(new ProfilingSampler("RasterCameraMotion"));
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(motionHandle, 0, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                ref CameraMotionData data = ref passHandle.GetPassData();
                data.material = blitMaterial;
                data.passIndex = cameraMotionPass;
                data.depthHandle = passHandle.ReadTexture(depthHandle);
                passHandle.SetExecuteFunc((in CameraMotionData d, in RGRasterEncoder commands) =>
                {
                    commands.SetGlobalTexture(s_DepthTextureID, d.depthHandle);
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.passIndex, MeshTopology.Triangles, 3);
                });
            }

            {
                RGRasterPassHandle<CopyDepthPassData> passHandle = graph.AddRasterPass<CopyDepthPassData>(new ProfilingSampler("CopyDepthSample"));
                passHandle.EnablePassCulling(false);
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
                RGRasterPassHandle<VerifyStencilData> passHandle = graph.AddRasterPass<VerifyStencilData>(new ProfilingSampler("VerifyStencil"));
                passHandle.EnablePassCulling(false);
                passHandle.SetColorAttachment(stencilOutHandle, 0, RenderBufferLoadAction.Clear, RenderBufferStoreAction.Store);
                passHandle.SetDepthStencilAttachment(depthHandle, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store, EDepthAccess.ReadOnly);
                ref VerifyStencilData data = ref passHandle.GetPassData();
                data.material = contractMaterial;
                data.bit0Pass = verifyBit0Pass;
                data.bit1Pass = verifyBit1Pass;
                data.bit2Pass = verifyBit2Pass;
                passHandle.SetExecuteFunc((in VerifyStencilData d, in RGRasterEncoder commands) =>
                {
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.bit0Pass, MeshTopology.Triangles, 3);
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.bit1Pass, MeshTopology.Triangles, 3);
                    commands.DrawProcedural(Matrix4x4.identity, d.material, d.bit2Pass, MeshTopology.Triangles, 3);
                });
            }
        }

        private static void RecordColorInputGraph(
            RGBuilder graph,
            Material contractMaterial,
            int producePass,
            int consumePass,
            RTHandle outputRTHandle,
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
            RGTextureHandle outHandle = graph.ImportTexture(new TextureHandle(-1, outDesc, outputRTHandle));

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

        private static RenderTexture CreateRT(GraphicsFormat colorFormat, GraphicsFormat depthFormat = GraphicsFormat.None)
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

        private static RGPassSnapshot FindSnapshotPass(RGGraphSnapshot snapshot, string passName)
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

        private static IEnumerator ExecuteGraph(RGBuilder graph, ResourcePool pool)
        {
            bool executed = false;
            Exception failure = null;
            Action<ScriptableRenderContext, List<Camera>> render = null;
            render = (context, cameras) =>
            {
                if (executed) return;
                executed = true;
                bool prevAsyncCompilation = ShaderUtil.allowAsyncCompilation;
                ShaderUtil.allowAsyncCompilation = false;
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
                finally { ShaderUtil.allowAsyncCompilation = prevAsyncCompilation; }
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

        private static IEnumerator WaitReadbacks(params AsyncGPUReadbackRequest[] requests)
        {
            AsyncGPUReadback.WaitAllRequests();
            double readbackDeadline = EditorApplication.timeSinceStartup + 5;
            while (EditorApplication.timeSinceStartup < readbackDeadline)
            {
                bool allDone = true;
                for (int i = 0; i < requests.Length; ++i)
                {
                    if (!requests[i].done)
                    {
                        allDone = false;
                        break;
                    }
                }
                if (allDone)
                {
                    yield break;
                }
                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }
            Assert.Fail("AsyncGPUReadback timed out.");
        }

        private static IEnumerator RunMotionFixture(bool orthographic, MotionCaseResult[] outputSlot)
        {
            var contractShader = AssetDatabase.LoadAssetAtPath<Shader>(ContractShaderPath);
            var blitShader = AssetDatabase.LoadAssetAtPath<Shader>(DrawFullScreenShaderPath);
            Assert.IsNotNull(contractShader);
            Assert.IsNotNull(blitShader);

            var contractMaterial = new Material(contractShader);
            var blitMaterial = new Material(blitShader);
            int poisonPass = contractMaterial.FindPass("PoisonDirtyStencil");
            int seedPass = contractMaterial.FindPass("SeedDepth");
            int deferredStencilPass = contractMaterial.FindPass("MarkDeferredStencil");
            int skinStencilPass = contractMaterial.FindPass("MarkSkinStencil");
            int objectMotionPass = contractMaterial.FindPass("MarkObjectMotion");
            int copyDepthPass = contractMaterial.FindPass("CopyDepthSample");
            int verifyBit0Pass = contractMaterial.FindPass("VerifyStencilBit0");
            int verifyBit1Pass = contractMaterial.FindPass("VerifyStencilBit1");
            int verifyBit2Pass = contractMaterial.FindPass("VerifyStencilBit2");
            int cameraMotionPass = blitMaterial.FindPass("RasterCameraMotion");
            Assert.GreaterOrEqual(poisonPass, 0);
            Assert.GreaterOrEqual(seedPass, 0);
            Assert.GreaterOrEqual(deferredStencilPass, 0);
            Assert.GreaterOrEqual(skinStencilPass, 0);
            Assert.GreaterOrEqual(objectMotionPass, 0);
            Assert.GreaterOrEqual(copyDepthPass, 0);
            Assert.GreaterOrEqual(verifyBit0Pass, 0);
            Assert.GreaterOrEqual(verifyBit1Pass, 0);
            Assert.GreaterOrEqual(verifyBit2Pass, 0);
            Assert.GreaterOrEqual(cameraMotionPass, 0);
            ShaderUtil.CompilePass(contractMaterial, poisonPass);
            ShaderUtil.CompilePass(contractMaterial, seedPass);
            ShaderUtil.CompilePass(contractMaterial, deferredStencilPass);
            ShaderUtil.CompilePass(contractMaterial, skinStencilPass);
            ShaderUtil.CompilePass(contractMaterial, objectMotionPass);
            ShaderUtil.CompilePass(contractMaterial, copyDepthPass);
            ShaderUtil.CompilePass(contractMaterial, verifyBit0Pass);
            ShaderUtil.CompilePass(contractMaterial, verifyBit1Pass);
            ShaderUtil.CompilePass(contractMaterial, verifyBit2Pass);
            ShaderUtil.CompilePass(blitMaterial, cameraMotionPass);

            var pool = new ResourcePool();
            RenderTexture motionRT = CreateRT(GraphicsFormat.R16G16_SFloat);
            RenderTexture depthOutRT = CreateRT(GraphicsFormat.R32_SFloat);
            RenderTexture stencilOutRT = CreateRT(GraphicsFormat.R8G8B8A8_UNorm);
            RTHandle motionRTHandle = RTHandles.Alloc(motionRT);
            RTHandle depthOutRTHandle = RTHandles.Alloc(depthOutRT);
            RTHandle stencilOutRTHandle = RTHandles.Alloc(stencilOutRT);
            UniformBinding<ViewUniform> viewBinding = null;
            try
            {
                // Pre-poison the pooled depth-stencil RT with 0x07 stencil bits to prove BeginRenderPass clears it.
                var poisonGraph = new RGBuilder("PoisonDirtyStencilGpu", pool);
                try
                {
                    RecordPoisonDirtyStencilGraph(poisonGraph, contractMaterial, poisonPass);
                    yield return ExecuteGraph(poisonGraph, pool);
                }
                finally
                {
                    poisonGraph.Dispose();
                }

                viewBinding = new UniformBinding<ViewUniform>(CreateViewUniform(orthographic, 0.015f, -0.02f));
                bool prevCapture = RGDebugSession.captureEnabled;
                bool prevPaused = RGDebugSession.paused;
                RGDebugSession.captureEnabled = true;
                RGDebugSession.paused = false;
                var graph = new RGBuilder("MotionDepthStencilGpu", pool);
                try
                {
                    RecordMotionGraph(graph, contractMaterial, blitMaterial, seedPass, deferredStencilPass, skinStencilPass,
                        objectMotionPass, cameraMotionPass, copyDepthPass, verifyBit0Pass, verifyBit1Pass, verifyBit2Pass,
                        motionRTHandle, depthOutRTHandle, stencilOutRTHandle);
                    yield return ExecuteGraph(graph, pool);

                    RGGraphSnapshot snapshot = RGDebugSession.latest[new RGGraphKey("MotionDepthStencilGpu")];
                    RGPassSnapshot depthInfo = FindSnapshotPass(snapshot, "RasterDepth");
                    RGPassSnapshot gbufferInfo = FindSnapshotPass(snapshot, "RasterGBuffer");
                    RGPassSnapshot objectInfo = FindSnapshotPass(snapshot, "RasterObjectMotion");
                    RGPassSnapshot cameraInfo = FindSnapshotPass(snapshot, "RasterCameraMotion");

                    Assert.GreaterOrEqual(depthInfo.mergeGroup, 0);
                    Assert.AreEqual(depthInfo.mergeGroup, gbufferInfo.mergeGroup);
                    Assert.AreEqual(depthInfo.mergeGroup, objectInfo.mergeGroup);
                    Assert.GreaterOrEqual(cameraInfo.mergeGroup, 0);
                    Assert.AreNotEqual(objectInfo.mergeGroup, cameraInfo.mergeGroup);
                    Assert.AreEqual(0, cameraInfo.subpass);
                    Assert.IsFalse(cameraInfo.nativeInputAttachments);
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
                yield return WaitReadbacks(motionReq, depthReq, stencilReq);
                Assert.IsFalse(motionReq.hasError);
                Assert.IsFalse(depthReq.hasError);
                Assert.IsFalse(stencilReq.hasError);

                outputSlot[0] = new MotionCaseResult
                {
                    motionBits = motionReq.GetData<uint>().ToArray(),
                    depthValues = depthReq.GetData<float>().ToArray(),
                    stencilBits = stencilReq.GetData<Color32>().ToArray()
                };
            }
            finally
            {
                viewBinding?.Dispose();
                RTHandles.Release(stencilOutRTHandle);
                RTHandles.Release(depthOutRTHandle);
                RTHandles.Release(motionRTHandle);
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
        public IEnumerator RasterCameraMotion_ReadTextureDepth_StandaloneNativePass_PreservesStencilAndReadsDepthPlane([Values(false, true)] bool orthographic)
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("AsyncGPUReadback required.");

            var slot = new MotionCaseResult[1];
            yield return RunMotionFixture(orthographic, slot);

            uint[] bits = slot[0].motionBits;
            float[] depth = slot[0].depthValues;
            Color32[] stencil = slot[0].stencilBits;

            // Sky rows (y = 0, Size - 1): pre-dirty 0x07 stencil must be cleared to 0.
            Assert.AreEqual(new Color32(0, 0, 0, 0), stencil[5], "Sky stencil must be cleared from pre-dirty 0x07.");
            Assert.AreEqual(new Color32(0, 0, 0, 0), stencil[(Size - 1) * Size + 9], "Bottom sky row stencil must be 0.");

            // Surface strips (1 <= y <= Size - 2): verify all 3 pipeline stencil bits survive intact.
            // x < 4: ObjectMotion (bit 0) + Deferred (bit 1) = (255, 255, 0) and ObjectMotion velocity (0.25, -0.5).
            Assert.AreEqual(new Color32(255, 255, 0, 0), stencil[4 * Size + 2], "ObjectMotion + Deferred stencil bits must survive.");
            uint objMotionSample = bits[4 * Size + 2];
            Vector2 decodedObj = new Vector2(Mathf.HalfToFloat((ushort)(objMotionSample & 0xFFFFu)), Mathf.HalfToFloat((ushort)(objMotionSample >> 16)));
            Assert.That(decodedObj.x, Is.EqualTo(0.25f).Within(1e-3f));
            Assert.That(decodedObj.y, Is.EqualTo(-0.5f).Within(1e-3f));

            // 4 <= x < 8: static Deferred (bit 1 only) -> (0, 255, 0)
            Assert.AreEqual(new Color32(0, 255, 0, 0), stencil[4 * Size + 5], "Static Deferred stencil bit 1 must survive without ObjectMotion bit 0.");
            // 8 <= x < 12: static Skin (bit 2 only) -> (0, 0, 255)
            Assert.AreEqual(new Color32(0, 0, 255, 0), stencil[4 * Size + 9], "Static Skin stencil bit 2 must survive without ObjectMotion bit 0.");
            // 12 <= x < 16: static Forward (no Deferred/Skin/Object bits) -> (0, 0, 0)
            Assert.AreEqual(new Color32(0, 0, 0, 0), stencil[4 * Size + 14], "Static Forward pixel must stay 0 stencil.");

            // CameraMotion must execute across static surface regions (bit 0 == 0) using live Depth plane 0.
            Assert.AreNotEqual(0x40004000u, bits[4 * Size + 5]);
            Assert.AreNotEqual(0x40004000u, bits[4 * Size + 9]);
            Assert.AreNotEqual(0x40004000u, bits[4 * Size + 14]);
            Assert.AreNotEqual(bits[4 * Size + 5], bits[4 * Size + 14]);
            Assert.AreNotEqual(bits[4 * Size + 9], bits[10 * Size + 9]);
            Assert.AreNotEqual(depth[4 * Size + 5], depth[4 * Size + 14]);

            // Sky camera motion: 0 under orthographic parallel rays, finite non-zero under perspective camera rotation.
            if (orthographic)
            {
                Assert.AreEqual(0u, bits[5]);
            }
            else
            {
                Assert.AreNotEqual(0u, bits[5]);
                Assert.AreNotEqual(0x40004000u, bits[5]);
            }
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
            ShaderUtil.CompilePass(contractMaterial, producePass);
            ShaderUtil.CompilePass(contractMaterial, consumePass);

            var pool = new ResourcePool();
            RenderTexture outputRT = CreateRT(GraphicsFormat.R8G8B8A8_UNorm);
            RTHandle outputRTHandle = RTHandles.Alloc(outputRT);
            bool prevCapture = RGDebugSession.captureEnabled;
            bool prevPaused = RGDebugSession.paused;
            RGDebugSession.captureEnabled = true;
            RGDebugSession.paused = false;
            var inspectGraph = new RGBuilder("ColorInputAttachmentInspect", null, true, true);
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

                RGGraphSnapshot snapshot = RGDebugSession.latest[new RGGraphKey("ColorInputAttachmentGpu")];
                RGPassSnapshot produceInfo = FindSnapshotPass(snapshot, "ProduceColor");
                RGPassSnapshot consumeInfo = FindSnapshotPass(snapshot, "ConsumeColor");
                Assert.GreaterOrEqual(produceInfo.mergeGroup, 0);
                Assert.AreEqual(produceInfo.mergeGroup, consumeInfo.mergeGroup);
                Assert.IsTrue(consumeInfo.nativeInputAttachments);

                AsyncGPUReadbackRequest req = AsyncGPUReadback.Request(outputRT);
                yield return WaitReadbacks(req);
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

        [UnityTest]
        public IEnumerator ColorInputAttachment_NativeMatchesFallbackBitForBit()
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("AsyncGPUReadback required.");
            var contractShader = AssetDatabase.LoadAssetAtPath<Shader>(ContractShaderPath);
            Assert.IsNotNull(contractShader);
            var contractMaterial = new Material(contractShader);
            int producePass = contractMaterial.FindPass("ProduceColor");
            int consumePass = contractMaterial.FindPass("ConsumeColorInput");
            Assert.GreaterOrEqual(producePass, 0);
            Assert.GreaterOrEqual(consumePass, 0);
            ShaderUtil.CompilePass(contractMaterial, producePass);
            ShaderUtil.CompilePass(contractMaterial, consumePass);

            var pool = new ResourcePool();
            RenderTexture fallbackRT = CreateRT(GraphicsFormat.R8G8B8A8_UNorm);
            RenderTexture nativeRT = CreateRT(GraphicsFormat.R8G8B8A8_UNorm);
            RTHandle fallbackRTHandle = RTHandles.Alloc(fallbackRT);
            RTHandle nativeRTHandle = RTHandles.Alloc(nativeRT);
            bool prevCapture = RGDebugSession.captureEnabled;
            bool prevPaused = RGDebugSession.paused;
            RGDebugSession.captureEnabled = true;
            RGDebugSession.paused = false;
            var fallbackGraph = new RGBuilder("ColorInputFallbackGpu", pool, SystemInfo.supportsAsyncCompute, false);
            var nativeGraph = new RGBuilder("ColorInputNativeGpu", pool, SystemInfo.supportsAsyncCompute, true);
            try
            {
                RecordColorInputGraph(fallbackGraph, contractMaterial, producePass, consumePass, fallbackRTHandle, out _, out _);
                yield return ExecuteGraph(fallbackGraph, pool);
                RGGraphSnapshot fallbackSnapshot = RGDebugSession.latest[new RGGraphKey("ColorInputFallbackGpu")];
                RGPassSnapshot fbProduce = FindSnapshotPass(fallbackSnapshot, "ProduceColor");
                RGPassSnapshot fbConsume = FindSnapshotPass(fallbackSnapshot, "ConsumeColor");
                Assert.AreNotEqual(fbProduce.mergeGroup, fbConsume.mergeGroup);
                Assert.IsFalse(fbConsume.nativeInputAttachments);

                RecordColorInputGraph(nativeGraph, contractMaterial, producePass, consumePass, nativeRTHandle, out _, out _);
                yield return ExecuteGraph(nativeGraph, pool);
                RGGraphSnapshot nativeSnapshot = RGDebugSession.latest[new RGGraphKey("ColorInputNativeGpu")];
                RGPassSnapshot natProduce = FindSnapshotPass(nativeSnapshot, "ProduceColor");
                RGPassSnapshot natConsume = FindSnapshotPass(nativeSnapshot, "ConsumeColor");
                Assert.AreEqual(natProduce.mergeGroup, natConsume.mergeGroup);
                Assert.IsTrue(natConsume.nativeInputAttachments);

                AsyncGPUReadbackRequest fbReq = AsyncGPUReadback.Request(fallbackRT);
                AsyncGPUReadbackRequest natReq = AsyncGPUReadback.Request(nativeRT);
                yield return WaitReadbacks(fbReq, natReq);
                Assert.IsFalse(fbReq.hasError);
                Assert.IsFalse(natReq.hasError);

                CollectionAssert.AreEqual(fbReq.GetData<uint>().ToArray(), natReq.GetData<uint>().ToArray(),
                    "Native and fallback color input attachment outputs must match bit-for-bit.");
                var natPixels = natReq.GetData<Color32>();
                Color corner0 = natPixels[0];
                Color cornerMax = natPixels[Size * Size - 1];
                Assert.That(Mathf.Abs(corner0.r - (((0.5f / Size) * 0.5f) + 0.1f)), Is.LessThan(0.02f));
                Assert.That(Mathf.Abs(cornerMax.r - ((((Size - 0.5f) / Size) * 0.5f) + 0.1f)), Is.LessThan(0.02f));
                Assert.That(Mathf.Abs(corner0.b - (0.75f * 0.5f + 0.3f)), Is.LessThan(0.02f));
                Assert.AreNotEqual(natPixels[0].g, natPixels[(Size - 1) * Size].g);
            }
            finally
            {
                RGDebugSession.captureEnabled = prevCapture;
                RGDebugSession.paused = prevPaused;
                fallbackGraph.Dispose();
                nativeGraph.Dispose();
                RTHandles.Release(fallbackRTHandle);
                RTHandles.Release(nativeRTHandle);
                fallbackRT.Release();
                nativeRT.Release();
                Object.DestroyImmediate(fallbackRT);
                Object.DestroyImmediate(nativeRT);
                Object.DestroyImmediate(contractMaterial);
                pool.Dispose();
            }
        }
    }
}
