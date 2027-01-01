using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using InfinityTech.Core;

namespace InfinityTech.Rendering.RenderGraph
{
    public partial class RGBuilder
    {
        private static readonly GlobalKeyword s_InputAttachmentFetchKeyword = GlobalKeyword.Create("INFINITY_INPUT_ATTACHMENT_FETCH");
        // Unity reserves _UnityFBInput* for render-pass fallback; these are ordinary graph-owned sampled textures.
        private static readonly int[] s_FallbackInputTextureIDs =
        {
            Shader.PropertyToID("SRV_InputAttachment0"),
            Shader.PropertyToID("SRV_InputAttachment1"),
            Shader.PropertyToID("SRV_InputAttachment2"),
            Shader.PropertyToID("SRV_InputAttachment3"),
            Shader.PropertyToID("SRV_InputAttachment4"),
            Shader.PropertyToID("SRV_InputAttachment5"),
            Shader.PropertyToID("SRV_InputAttachment6"),
            Shader.PropertyToID("SRV_InputAttachment7"),
        };

        private void QueueGraphics(ScriptableRenderContext context, CommandBuffer commands)
        {
            try
            {
                context.ExecuteCommandBuffer(commands);
            }
            catch
            {
                m_QueueSubmissionFailed = true;
                throw;
            }
        }

        private void QueueAsync(ScriptableRenderContext context, CommandBuffer commands)
        {
            try
            {
                context.ExecuteCommandBufferAsync(commands, ComputeQueueType.Background);
            }
            catch
            {
                m_QueueSubmissionFailed = true;
                throw;
            }
        }

        internal void RecoverUnjoinedAsync(ScriptableRenderContext context, bool forceDrain = false)
        {
            if (!m_UnrecoverableAsyncSubmission && !forceDrain)
            {
                return;
            }
            if (!m_AsyncComputeSupported)
            {
                m_UnrecoverableAsyncSubmission = false;
                return;
            }
            var asyncCommands = CommandBufferPool.Get();
            var graphicsCommands = CommandBufferPool.Get();
            try
            {
                asyncCommands.SetExecutionFlags(CommandBufferExecutionFlags.AsyncCompute);
                graphicsCommands.SetExecutionFlags(CommandBufferExecutionFlags.None);
                GraphicsFence fence = asyncCommands.CreateAsyncGraphicsFence();
                QueueAsync(context, asyncCommands);
                graphicsCommands.WaitOnAsyncGraphicsFence(fence);
                QueueGraphics(context, graphicsCommands);
                m_UnrecoverableAsyncSubmission = false;
            }
            finally
            {
                asyncCommands.Clear();
                graphicsCommands.Clear();
                CommandBufferPool.Release(asyncCommands);
                CommandBufferPool.Release(graphicsCommands);
            }
        }

        // A raster pass outside a native render-pass group binds its targets with SetRenderTarget. A clear becomes an
        // explicit ClearRenderTarget followed by a load, and stores follow the compiled store decision of this graph.
        private static RenderBufferLoadAction TargetColorLoad(RenderBufferLoadAction action)
            => action == RenderBufferLoadAction.Clear ? RenderBufferLoadAction.Load : action;

        private RenderBufferStoreAction TargetColorStore(in RGPassCompileInfo info, int colorIndex) => CompiledColorStore(info.pass.index, colorIndex);

        private RenderBufferStoreAction TargetDepthStore(in RGPassCompileInfo info) => CompiledDepthStore(info.pass.index);

        private void ClearTargetColors(CommandBuffer commands, IRGPass pass)
        {
            for (int i = 0; i <= pass.colorBufferMaxIndex; ++i)
            {
                if (!pass.colorBuffersHandle[i].IsValid() || pass.colorBufferActions[i].loadAction != RenderBufferLoadAction.Clear)
                    continue;
                commands.SetRenderTarget(ColorTarget(pass, i), RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                commands.ClearRenderTarget(false, true, GetTextureDescriptor(pass.colorBuffersHandle[i]).clearColor);
            }
        }

        // A color attachment, or the mip and slice of it the pass declared (RGPass.colorBufferMipLevels, colorBufferDepthSlices).
        private RenderTargetIdentifier ColorTarget(IRGPass pass, int index)
        {
            RenderTargetIdentifier target = m_Resources.GetTexture(pass.colorBuffersHandle[index]);
            int mipLevel = pass.colorBufferMipLevels[index];
            int depthSlice = pass.colorBufferDepthSlices[index];
            return mipLevel == 0 && depthSlice == 0 ? target : new RenderTargetIdentifier(target, mipLevel, CubemapFace.Unknown, depthSlice);
        }

        private void SetRenderTarget(ref RGContext graphContext, in RGPassCompileInfo passCompileInfo)
        {
            IRGPass pass = passCompileInfo.pass;
            ClearTargetColors(graphContext.cmdBuffer, pass);
            var depthLoad = pass.depthBufferAction.loadAction == RenderBufferLoadAction.Clear
                ? RenderBufferLoadAction.DontCare : pass.depthBufferAction.loadAction;
            RenderBufferStoreAction depthStore = TargetDepthStore(passCompileInfo);
            if (!pass.depthBufferHandle.IsValid() && pass.colorBufferMaxIndex == -1)
            {
                return;
            }
            bool hasStencil = true;
            if (pass.depthBufferHandle.IsValid())
            {
                RTHandle depthRTHandle = m_Resources.GetTexture(pass.depthBufferHandle);
                RenderTexture depthTexture = depthRTHandle != null ? depthRTHandle.rt : null;
                GraphicsFormat depthFormat = depthTexture != null ? depthTexture.depthStencilFormat : GetTextureDescriptor(pass.depthBufferHandle).depthStencilFormat;
                if (depthFormat != GraphicsFormat.None)
                {
                    hasStencil = GraphicsFormatUtility.IsStencilFormat(depthFormat);
                }
            }

            if (pass.colorBufferMaxIndex > 0)
            {
                if (!pass.depthBufferHandle.IsValid())
                    throw new InvalidOperationException("Setting MRTs without a depth buffer is not supported.");
                RenderTargetIdentifier[] colors = graphContext.objectPool.GetTempArray<RenderTargetIdentifier>(pass.colorBufferMaxIndex + 1);
                RenderBufferLoadAction[] loads = graphContext.objectPool.GetTempArray<RenderBufferLoadAction>(pass.colorBufferMaxIndex + 1);
                RenderBufferStoreAction[] stores = graphContext.objectPool.GetTempArray<RenderBufferStoreAction>(pass.colorBufferMaxIndex + 1);
                for (int i = 0; i <= pass.colorBufferMaxIndex; ++i)
                {
                    if (!pass.colorBuffersHandle[i].IsValid())
                        throw new InvalidOperationException("MRT setup is invalid. Some indices are not used.");
                    colors[i] = ColorTarget(pass, i);
                    loads[i] = TargetColorLoad(pass.colorBufferActions[i].loadAction);
                    stores[i] = TargetColorStore(passCompileInfo, i);
                }
                var binding = new RenderTargetBinding(colors, loads, stores, m_Resources.GetTexture(pass.depthBufferHandle), depthLoad, depthStore)
                {
                    flags = TargetDepthFlags(pass.depthBufferAccess, hasStencil)
                };
                graphContext.cmdBuffer.SetRenderTarget(binding);
            }
            else if (pass.depthBufferHandle.IsValid())
            {
                var colors = graphContext.objectPool.GetTempArray<RenderTargetIdentifier>(1);
                var loads = graphContext.objectPool.GetTempArray<RenderBufferLoadAction>(1);
                var stores = graphContext.objectPool.GetTempArray<RenderBufferStoreAction>(1);
                if (pass.colorBufferMaxIndex > -1)
                {
                    colors[0] = ColorTarget(pass, 0);
                    loads[0] = TargetColorLoad(pass.colorBufferActions[0].loadAction);
                    stores[0] = TargetColorStore(passCompileInfo, 0);
                    var binding = new RenderTargetBinding(colors, loads, stores, m_Resources.GetTexture(pass.depthBufferHandle), depthLoad, depthStore)
                    {
                        flags = TargetDepthFlags(pass.depthBufferAccess, hasStencil)
                    };
                    graphContext.cmdBuffer.SetRenderTarget(binding);
                }
                else
                {
                    colors[0] = m_Resources.GetTexture(pass.depthBufferHandle);
                    loads[0] = depthLoad;
                    stores[0] = depthStore;
                    var binding = new RenderTargetBinding(colors, loads, stores, m_Resources.GetTexture(pass.depthBufferHandle), depthLoad, depthStore)
                    {
                        flags = TargetDepthFlags(pass.depthBufferAccess, hasStencil)
                    };
                    graphContext.cmdBuffer.SetRenderTarget(binding);
                }
            }
            else
            {
                graphContext.cmdBuffer.SetRenderTarget(
                    ColorTarget(pass, 0),
                    TargetColorLoad(pass.colorBufferActions[0].loadAction),
                    TargetColorStore(passCompileInfo, 0));
            }

            if (pass.depthBufferHandle.IsValid() && pass.depthBufferAction.loadAction == RenderBufferLoadAction.Clear)
                graphContext.cmdBuffer.ClearRenderTarget(true, false, Color.clear, GraphicsConventions.ClearDepthFar);
        }

        internal static RenderTargetFlags TargetDepthFlags(EDepthAccess access, bool hasStencil = true)
        {
            RenderTargetFlags flags = RenderTargetFlags.None;
            if ((access & EDepthAccess.ReadOnlyDepth) != 0 && (access & EDepthAccess.WriteDepth) == 0)
            {
                flags |= RenderTargetFlags.ReadOnlyDepth;
            }
            if (hasStencil && (access & EDepthAccess.ReadOnlyStencil) != 0 && (access & EDepthAccess.WriteStencil) == 0)
            {
                flags |= RenderTargetFlags.ReadOnlyStencil;
            }
            return flags;
        }

        internal static SubPassFlags SubPassDepthFlags(EDepthAccess access, bool hasStencil = true)
        {
            SubPassFlags flags = SubPassFlags.None;
            if ((access & EDepthAccess.ReadOnlyDepth) != 0 && (access & EDepthAccess.WriteDepth) == 0)
            {
                flags |= SubPassFlags.ReadOnlyDepth;
            }
            if (hasStencil && (access & EDepthAccess.ReadOnlyStencil) != 0 && (access & EDepthAccess.WriteStencil) == 0)
            {
                flags |= SubPassFlags.ReadOnlyStencil;
            }
            return flags;
        }

        private void BeginNativeGroup(ref RGContext graphContext, RGNativePassGroup group)
        {
            var attachments = new NativeArray<AttachmentDescriptor>(group.attachments.Count, Allocator.Temp);
            var subpasses = new NativeArray<SubPassDescriptor>(group.subpasses.Count, Allocator.Temp);
            try
            {
                RenderTexture sizeSource = null;
                GraphicsFormat depthFormat = GraphicsFormat.None;
                for (int i = 0; i < group.attachments.Count; ++i)
                {
                    RGGroupAttachment attachment = group.attachments[i];
                    RenderTexture texture = m_Resources.GetTexture(attachment.textureHandle);
                    if (sizeSource == null)
                    {
                        sizeSource = texture;
                    }
                    if (attachment.depth)
                    {
                        depthFormat = texture.depthStencilFormat;
                    }
                    // The whole texture as load and store target: Unity's D3D12 render pass then keeps depth and stencil access.
                    var descriptor = new AttachmentDescriptor(attachment.depth ? texture.depthStencilFormat : texture.graphicsFormat)
                    {
                        loadAction = attachment.load,
                        storeAction = StoreOfGroupAttachment(group, i),
                        loadStoreTarget = new RenderTargetIdentifier(texture)
                    };
                    ApplyAttachmentClearValues(ref descriptor, attachment.depth ? Color.clear : GetTextureDescriptor(attachment.textureHandle).clearColor);
                    attachments[i] = descriptor;
                }
                bool groupHasStencil = depthFormat != GraphicsFormat.None && GraphicsFormatUtility.IsStencilFormat(depthFormat);
                for (int s = 0; s < group.subpasses.Count; ++s)
                {
                    RGGroupSubpass subpass = group.subpasses[s];
                    var descriptor = new SubPassDescriptor
                    {
                        inputs = subpass.inputCount == 0 ? AttachmentIndexArray.Emtpy : new AttachmentIndexArray(subpass.inputCount),
                        colorOutputs = subpass.colorCount == 0 ? AttachmentIndexArray.Emtpy : new AttachmentIndexArray(subpass.colorCount)
                    };
                    for (int i = 0; i < subpass.inputCount; ++i)
                    {
                        descriptor.inputs[i] = subpass.Input(i);
                    }
                    for (int c = 0; c < subpass.colorCount; ++c)
                    {
                        descriptor.colorOutputs[c] = subpass.Color(c);
                    }
                    descriptor.flags = SubPassDepthFlags(subpass.depthAccess, groupHasStencil);
                    subpasses[s] = descriptor;
                }
                graphContext.cmdBuffer.BeginRenderPass(sizeSource.width, sizeSource.height, group.samples, attachments, group.depthAttachment, subpasses);
            }
            finally
            {
                attachments.Dispose();
                subpasses.Dispose();
            }
        }

        private RenderBufferStoreAction StoreOfGroupAttachment(RGNativePassGroup group, int attachmentIndex)
        {
            RGGroupAttachment attachment = group.attachments[attachmentIndex];
            int lastOutputPass = -1;
            int lastOutputColorSlot = 0;
            int lastUsePass = -1;
            bool depth = attachment.depth;
            for (int s = 0; s < group.subpasses.Count; ++s)
            {
                RGGroupSubpass subpass = group.subpasses[s];
                IRGPass pass = m_PassCompileInfos[subpass.passIndex].pass;
                if (depth && pass.depthBufferHandle.IsValid() && SameResource(pass.depthBufferHandle, attachment.textureHandle))
                {
                    lastOutputPass = subpass.passIndex;
                    lastUsePass = subpass.passIndex;
                }
                for (int c = 0; c < subpass.colorCount; ++c)
                {
                    if (subpass.Color(c) != attachmentIndex)
                    {
                        continue;
                    }
                    lastOutputPass = subpass.passIndex;
                    lastOutputColorSlot = c;
                    lastUsePass = subpass.passIndex;
                }
                for (int i = 0; i < subpass.inputCount; ++i)
                {
                    if (subpass.Input(i) == attachmentIndex)
                    {
                        lastUsePass = subpass.passIndex;
                    }
                }
            }
            if (lastUsePass < 0)
            {
                return attachment.store;
            }
            RenderBufferStoreAction declared = lastOutputPass >= 0
                ? (depth ? m_PassCompileInfos[lastOutputPass].pass.depthBufferAction.storeAction : m_PassCompileInfos[lastOutputPass].pass.colorBufferActions[lastOutputColorSlot].storeAction)
                : attachment.store;
            return EffectiveStore(attachment.textureHandle, declared, lastUsePass);
        }

        private static void ApplyAttachmentClearValues(ref AttachmentDescriptor attachment, Color clearColor)
        {
            attachment.clearColor = clearColor;
            attachment.clearDepth = GraphicsConventions.ClearDepthFar;
            attachment.clearStencil = 0;
        }

        private void BindRasterTarget(ref RGContext graphContext, in RGPassCompileInfo info, ref bool inNativeRenderPass)
        {
            IRGPass pass = info.pass;
            if (pass.enableNativeRenderPass && info.mergeGroup >= 0)
            {
                if (info.mergeFirst)
                {
                    BeginNativeGroup(ref graphContext, m_NativeGroups[info.mergeGroup]);
                    inNativeRenderPass = true;
                }
                else
                {
                    graphContext.cmdBuffer.NextSubPass();
                }
            }
            else if (pass.depthBufferHandle.IsValid() || pass.colorBufferMaxIndex != -1)
                SetRenderTarget(ref graphContext, info);

            graphContext.cmdBuffer.DisableScissorRect();
            RGTextureHandle viewportTargetHandle = pass.colorBufferMaxIndex >= 0
                ? pass.colorBuffersHandle[0]
                : pass.depthBufferHandle.IsValid()
                    ? pass.depthBufferHandle
                    : pass.inputAttachmentMaxIndex >= 0
                        ? pass.inputAttachmentsHandle[0]
                        : default;
            if (!viewportTargetHandle.IsValid())
            {
                return;
            }
            // The viewport covers the bound mip of the first color attachment (RGPass.colorBufferMipLevels).
            var descriptor = GetTextureDescriptor(viewportTargetHandle);
            int mipLevel = pass.colorBufferMaxIndex >= 0 ? pass.colorBufferMipLevels[0] : 0;
            graphContext.cmdBuffer.SetViewport(new Rect(0, 0, Mathf.Max(1, descriptor.width >> mipLevel), Mathf.Max(1, descriptor.height >> mipLevel)));
        }

        private void BindInputAttachments(ref RGContext graphContext, in RGPassCompileInfo info)
        {
            IRGPass pass = info.pass;
            if (pass.inputAttachmentMaxIndex < 0)
            {
                return;
            }
            graphContext.cmdBuffer.SetKeyword(s_InputAttachmentFetchKeyword, info.useNativeInputAttachments);
            if (info.useNativeInputAttachments)
            {
                return;
            }
            for (int i = 0; i <= pass.inputAttachmentMaxIndex; ++i)
            {
                graphContext.cmdBuffer.SetGlobalTexture(s_FallbackInputTextureIDs[i], m_Resources.ResolveTexture(pass.inputAttachmentsHandle[i]).resource);
            }
        }

        private void UploadPassConstants(CommandBuffer commands, IRGPass pass)
        {
            foreach (RGConstantsHandle constantsHandle in pass.constants)
            {
                m_Resources.constants.Upload(commands, m_Resources.ResolveBuffer(constantsHandle.bufferHandle).resource, constantsHandle);
            }
        }

        private void PrePassExecute(ref RGContext graphContext, in RGPassCompileInfo passCompileInfo, ref bool inNativeRenderPass)
        {
            if (passCompileInfo.syncToPassIndex != -1)
            {
                ref RGPassCompileInfo producer = ref m_PassCompileInfos[passCompileInfo.syncToPassIndex];
                if (producer.needGraphicsFence)
                    graphContext.cmdBuffer.WaitOnAsyncGraphicsFence(producer.fence);
            }

            using (RGCpuMarkers.s_ExecuteCreate.Auto())
            {
                foreach (int buffer in passCompileInfo.resourceCreateList[(int)ERGResourceType.Buffer])
                {
                    m_Resources.CreateBufferResource(ref graphContext, buffer, passCompileInfo.enableAsyncCompute);
                }
                foreach (int texture in passCompileInfo.resourceCreateList[(int)ERGResourceType.Texture])
                {
                    m_Resources.CreateTextureResource(ref graphContext, texture, passCompileInfo.enableAsyncCompute);
                }
            }
            bool groupedNative = passCompileInfo.pass.passType == EPassType.Raster && passCompileInfo.pass.enableNativeRenderPass && passCompileInfo.mergeGroup >= 0;
            if (groupedNative)
            {
                if (passCompileInfo.mergeFirst)
                {
                    RGNativePassGroup group = m_NativeGroups[passCompileInfo.mergeGroup];
                    for (int s = 0; s < group.subpasses.Count; ++s)
                    {
                        UploadPassConstants(graphContext.cmdBuffer, m_PassCompileInfos[group.subpasses[s].passIndex].pass);
                    }
                }
            }
            else
            {
                UploadPassConstants(graphContext.cmdBuffer, passCompileInfo.pass);
            }

            if (passCompileInfo.pass.passType == EPassType.Raster)
            {
                // Raster passes start filled. Engine wireframe state (Unity's Scene view Wireframe mode) does not reach
                // graph draws; a pass that draws lines enables them in its own execute.
                if (!inNativeRenderPass)
                {
                    graphContext.cmdBuffer.SetWireframe(false);
                }
                BindRasterTarget(ref graphContext, passCompileInfo, ref inNativeRenderPass);
                BindInputAttachments(ref graphContext, passCompileInfo);
            }
        }

        private void PostPassExecute(ref RGContext graphContext, ref RGPassCompileInfo passCompileInfo, ref bool inNativeRenderPass)
        {
            if (passCompileInfo.useNativeInputAttachments)
            {
                graphContext.cmdBuffer.SetKeyword(s_InputAttachmentFetchKeyword, false);
            }
            if (passCompileInfo.pass.passType == EPassType.Raster && passCompileInfo.pass.enableNativeRenderPass && passCompileInfo.mergeLast)
            {
                graphContext.cmdBuffer.EndRenderPass();
                inNativeRenderPass = false;
            }
            if (passCompileInfo.needGraphicsFence)
                passCompileInfo.fence = graphContext.cmdBuffer.CreateAsyncGraphicsFence();
            if (passCompileInfo.needResourceFence)
                passCompileInfo.completionFence = graphContext.cmdBuffer.CreateGraphicsFence(GraphicsFenceType.CPUSynchronisation, SynchronisationStageFlags.AllGPUOperations);
        }

        // A ResourceReuseFence promises both the cross-queue sync fence and the CPU completion fence.
        // Sync-only passes (needGraphicsFence without needResourceFence) construct only fence, never completionFence.
        internal static InfinityTech.Rendering.GPUResource.ResourceReuseFence BuildPassReuseFence(in RGPassCompileInfo info)
        {
            bool hasResourceFence = info.needGraphicsFence && info.needResourceFence;
            return new InfinityTech.Rendering.GPUResource.ResourceReuseFence
            {
                hasGraphics = !info.enableAsyncCompute && hasResourceFence,
                hasCompute = info.enableAsyncCompute && hasResourceFence,
                graphics = hasResourceFence ? info.fence : default,
                compute = hasResourceFence ? info.fence : default,
                graphicsCompletion = hasResourceFence ? info.completionFence : default,
                computeCompletion = hasResourceFence ? info.completionFence : default
            };
        }

        private void ReleasePassResources(ref RGPassCompileInfo passCompileInfo)
        {
            foreach (int buffer in passCompileInfo.resourceReleaseList[(int)ERGResourceType.Buffer])
                m_Resources.ReleaseBufferResource(buffer, GetResourceReuseFence(ERGResourceType.Buffer, buffer));
            foreach (int texture in passCompileInfo.resourceReleaseList[(int)ERGResourceType.Texture])
                m_Resources.ReleaseTextureResource(texture, GetResourceReuseFence(ERGResourceType.Texture, texture));
        }

        private static void BeginSamples(List<ProfilingSampler> samplers, CommandBuffer commands)
        {
            if (samplers == null)
            {
                return;
            }
            for (int i = 0; i < samplers.Count; ++i)
            {
                samplers[i].Begin(commands);
            }
        }

        private static void EndSamples(List<ProfilingSampler> samplers, CommandBuffer commands)
        {
            if (samplers == null)
            {
                return;
            }
            for (int i = samplers.Count - 1; i >= 0; --i)
            {
                samplers[i].End(commands);
            }
        }

        // Reconstruct the open ranges only on failure. A segment starts with no open ranges.
        // Subpass-local markers have already closed inside the native render pass.
        internal IEnumerable<ProfilingSampler> InterruptedSamples(int first, int failed)
        {
            int closed = 0;
            for (int index = failed; index >= first; --index)
            {
                RGPassCompileInfo info = m_PassCompileInfos[index];
                if (info.culled)
                {
                    continue;
                }
                closed += info.endSamples.Count;
                for (int marker = info.beginSamples.Count - 1; marker >= 0; --marker)
                {
                    if (closed > 0)
                    {
                        --closed;
                        continue;
                    }
                    yield return info.beginSamples[marker];
                }
            }
        }

        private void ExecutePass(ref RGContext graphContext)
        {
            CommandBuffer graphicsCommands = graphContext.cmdBuffer;
            bool hasQueuedAsync = false;
            bool needsAsyncEntryFence = true;
            GraphicsFence lastAsyncFence = default;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo failure = null;
            try
            {
                int passIndex = 0;
                while (passIndex < m_PassCompileInfos.size)
                {
                    while (passIndex < m_PassCompileInfos.size && m_PassCompileInfos[passIndex].culled)
                    {
                        passIndex++;
                    }
                    if (passIndex >= m_PassCompileInfos.size)
                    {
                        break;
                    }
                    int segment = m_PassCompileInfos[passIndex].segment;
                    int segmentEnd = passIndex;
                    while (segmentEnd < m_PassCompileInfos.size)
                    {
                        if (!m_PassCompileInfos[segmentEnd].culled && m_PassCompileInfos[segmentEnd].segment != segment)
                        {
                            break;
                        }
                        segmentEnd++;
                    }
                    ExecuteSegment(ref graphContext, graphicsCommands, passIndex, segmentEnd, ref hasQueuedAsync, ref needsAsyncEntryFence, ref lastAsyncFence);
                    passIndex = segmentEnd;
                }
                for (int scopeIndex = 0; scopeIndex < m_ScopeRecords.Count; ++scopeIndex)
                {
                    if (!m_ScopeRecords[scopeIndex].discarded && !m_ScopeRecords[scopeIndex].completed
                        && scopeIndex < m_ScopeRemainingPasses.Length && m_ScopeRemainingPasses[scopeIndex] == 0)
                    {
                        MarkScopeCompleted(scopeIndex, true);
                    }
                }
            }
            catch (Exception error)
            {
                m_Resources.SubmissionUncertain();
                failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);
            }
            finally
            {
                graphicsCommands.Clear();
                if (hasQueuedAsync)
                {
                    try
                    {
                        graphicsCommands.WaitOnAsyncGraphicsFence(lastAsyncFence);
                        QueueGraphics(graphContext.scriptableRenderContext, graphicsCommands);
                    }
                    catch (Exception joinError)
                    {
                        m_UnrecoverableAsyncSubmission = true;
                        if (failure == null)
                        {
                            failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(joinError);
                        }
                        else
                        {
                            Debug.LogException(joinError);
                        }
                    }
                    finally
                    {
                        graphicsCommands.Clear();
                    }
                }
            }
            failure?.Throw();
        }

        private void ExecuteSegment(ref RGContext graphContext, CommandBuffer graphicsCommands, int first, int end, ref bool hasQueuedAsync, ref bool needsAsyncEntryFence, ref GraphicsFence lastAsyncFence)
        {
            ref RGPassCompileInfo firstInfo = ref m_PassCompileInfos[first];
            bool async = firstInfo.enableAsyncCompute;
            CommandBuffer asyncCommands = null;
            CommandBuffer commands = graphicsCommands;
            m_SegmentPasses.Clear();
            try
            {
                if (async)
                {
                    asyncCommands = CommandBufferPool.Get();
                    asyncCommands.SetExecutionFlags(CommandBufferExecutionFlags.AsyncCompute);
                    commands = asyncCommands;
                    graphContext.cmdBuffer = asyncCommands;
                    if (needsAsyncEntryFence)
                    {
                        GraphicsFence entryFence = graphicsCommands.CreateAsyncGraphicsFence();
                        asyncCommands.WaitOnAsyncGraphicsFence(entryFence);
                    }
                }
                else
                {
                    graphContext.cmdBuffer = graphicsCommands;
                }

                bool inNativeRenderPass = false;
                for (int passIndex = first; passIndex < end; ++passIndex)
                {
                    ref RGPassCompileInfo info = ref m_PassCompileInfos[passIndex];
                    if (info.culled)
                    {
                        continue;
                    }
                    if (!async && info.pass.hasBeforeGraphicsExecute)
                    {
                        if (m_SegmentPasses.Count > 0)
                        {
                            QueueAcceptedPasses(ref graphContext, graphicsCommands, asyncCommands, false, m_SegmentPasses, ref hasQueuedAsync, ref needsAsyncEntryFence, ref lastAsyncFence);
                            m_SegmentPasses.Clear();
                        }
                        else if (graphicsCommands.sizeInBytes != 0)
                        {
                            QueueGraphics(graphContext.scriptableRenderContext, graphicsCommands);
                            graphicsCommands.Clear();
                        }
                        info.pass.ExecuteBeforeGraphics(graphContext.scriptableRenderContext);
                        // Subsequent async passes in this scope may read global uniforms uploaded by the preamble.
                        needsAsyncEntryFence = true;
                    }
                    bool nativeGrouped = info.pass.passType == EPassType.Raster && info.pass.enableNativeRenderPass && info.mergeGroup >= 0;
                    BeginSamples(info.beginSamples, graphContext.cmdBuffer);
                    ProfilingSampler passSampler = profiles.localLabels ? info.pass.customSampler : info.pass.profile;
                    bool passScoped = passSampler != null;
                    ProfilingScope passScope = default;
                    bool passScopeOpen = false;
                    bool subpassSamplesOpen = false;
                    if (!nativeGrouped && passScoped)
                    {
                        passScope = new ProfilingScope(graphContext.cmdBuffer, passSampler);
                        passScopeOpen = true;
                    }
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo passFailure = null;
                    try
                    {
                        PrePassExecute(ref graphContext, info, ref inNativeRenderPass);
                        if (nativeGrouped)
                        {
                            BeginSamples(info.subpassBeginSamples, graphContext.cmdBuffer);
                            subpassSamplesOpen = true;
                            if (passScoped)
                            {
                                passScope = new ProfilingScope(graphContext.cmdBuffer, passSampler);
                                passScopeOpen = true;
                            }
                        }
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                        m_Resources.executingPass = info.pass;
#endif
                        profiles.current = info.pass.profile;
                        info.pass.Execute(ref graphContext);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                        m_Resources.executingPass = null;
#endif
                        if (nativeGrouped)
                        {
                            if (passScopeOpen)
                            {
                                passScope.Dispose();
                                passScopeOpen = false;
                            }
                            EndSamples(info.subpassEndSamples, graphContext.cmdBuffer);
                            subpassSamplesOpen = false;
                        }
                        PostPassExecute(ref graphContext, ref info, ref inNativeRenderPass);
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                        executionObserver?.PassRecorded(info.pass);
#endif
                    }
                    catch (Exception error)
                    {
                        passFailure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);
                    }
                    finally
                    {
                        profiles.current = null;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
                        m_Resources.executingPass = null;
#endif
                        if (passScopeOpen)
                        {
                            passScope.Dispose();
                        }
                        if (subpassSamplesOpen)
                        {
                            EndSamples(info.subpassEndSamples, graphContext.cmdBuffer);
                        }
                        if (passFailure != null && inNativeRenderPass)
                        {
                            graphContext.cmdBuffer.EndRenderPass();
                            inNativeRenderPass = false;
                        }
                        EndSamples(info.endSamples, graphContext.cmdBuffer);
                    }
                    if (passFailure != null)
                    {
                        foreach (ProfilingSampler interrupted in InterruptedSamples(first, passIndex))
                        {
                            interrupted.End(graphContext.cmdBuffer);
                        }
                        // Passes that already finished stay queued. The failing pass has not been accepted.
                        try
                        {
                            QueueAcceptedPasses(ref graphContext, graphicsCommands, asyncCommands, async, m_SegmentPasses, ref hasQueuedAsync, ref needsAsyncEntryFence, ref lastAsyncFence);
                        }
                        catch (Exception queueError)
                        {
                            m_QueueSubmissionFailed = true;
                            FailSegment(m_SegmentPasses);
                            Debug.LogException(queueError);
                        }
                        passFailure.Throw();
                    }
                    m_SegmentPasses.Add(passIndex);
                    bool groupedNative = info.pass.passType == EPassType.Raster && info.pass.enableNativeRenderPass && info.mergeGroup >= 0;
                    if (!groupedNative || info.mergeLast)
                    {
                        var useFence = BuildPassReuseFence(in info);
                        if (groupedNative)
                        {
                            RGNativePassGroup group = m_NativeGroups[info.mergeGroup];
                            for (int s = 0; s < group.subpasses.Count; ++s)
                            {
                                IRGPass subpass = m_PassCompileInfos[group.subpasses[s].passIndex].pass;
                                m_Resources.QueueAttempt(subpass, info.enableAsyncCompute, useFence);
                            }
                        }
                        else
                        {
                            m_Resources.QueueAttempt(info.pass, info.enableAsyncCompute, useFence);
                        }
                    }
                }

                QueueAcceptedPasses(ref graphContext, graphicsCommands, asyncCommands, async, m_SegmentPasses, ref hasQueuedAsync, ref needsAsyncEntryFence, ref lastAsyncFence);
            }
            finally
            {
                if (asyncCommands != null)
                {
                    asyncCommands.Clear();
                    CommandBufferPool.Release(asyncCommands);
                }
                graphContext.cmdBuffer = graphicsCommands;
            }
        }

        private void QueueAcceptedPasses(ref RGContext graphContext, CommandBuffer graphicsCommands, CommandBuffer asyncCommands, bool async, List<int> passes, ref bool hasQueuedAsync, ref bool needsAsyncEntryFence, ref GraphicsFence lastAsyncFence)
        {
            if (passes.Count == 0)
            {
                graphicsCommands.Clear();
                if (asyncCommands != null)
                {
                    asyncCommands.Clear();
                }
                return;
            }
            if (async)
            {
                GraphicsFence completion = default;
                bool haveCompletion = false;
                for (int i = 0; i < passes.Count; ++i)
                {
                    if (!m_PassCompileInfos[passes[i]].needGraphicsFence)
                    {
                        continue;
                    }
                    completion = m_PassCompileInfos[passes[i]].fence;
                    haveCompletion = true;
                }
                if (!haveCompletion)
                {
                    completion = asyncCommands.CreateAsyncGraphicsFence();
                }
                if (needsAsyncEntryFence)
                {
                    QueueGraphics(graphContext.scriptableRenderContext, graphicsCommands);
                    graphicsCommands.Clear();
                    needsAsyncEntryFence = false;
                }
                try
                {
                    QueueAsync(graphContext.scriptableRenderContext, asyncCommands);
                    lastAsyncFence = completion;
                    hasQueuedAsync = true;
                }
                catch
                {
                    FailSegment(passes);
                    DrainAsync(graphContext.scriptableRenderContext, ref lastAsyncFence, ref hasQueuedAsync);
                    throw;
                }
            }
            else
            {
                try
                {
                    QueueGraphics(graphContext.scriptableRenderContext, graphicsCommands);
                }
                catch
                {
                    m_QueueSubmissionFailed = true;
                    FailSegment(passes);
                    throw;
                }
                graphicsCommands.Clear();
            }

#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            if (executionObserver != null)
            {
                for (int i = 0; i < passes.Count; ++i)
                {
                    executionObserver.PassQueued(m_PassCompileInfos[passes[i]].pass);
                }
            }
#endif
            for (int i = 0; i < passes.Count; ++i)
            {
                m_PassCompileInfos[passes[i]].pass.queueObserver?.OnQueued();
                using (RGCpuMarkers.s_ExecuteRelease.Auto())
                {
                    ReleasePassResources(ref m_PassCompileInfos[passes[i]]);
                }
            }
            CompleteQueuedScopes(passes);
        }

        private void CompleteQueuedScopes(List<int> passes)
        {
            if (m_ScopeRemainingPasses.Length < m_ScopeRecords.Count)
            {
                return;
            }
            for (int i = 0; i < passes.Count; ++i)
            {
                int cursor = m_PassCompileInfos[passes[i]].pass.scopeId;
                while (cursor >= 0 && cursor < m_ScopeRecords.Count)
                {
                    if (m_ScopeRemainingPasses[cursor] > 0 && --m_ScopeRemainingPasses[cursor] == 0)
                    {
                        MarkScopeCompleted(cursor, true);
                    }
                    if (cursor == 0)
                    {
                        break;
                    }
                    cursor = m_ScopeRecords[cursor].parentScopeId.value;
                }
            }
        }

        private void FailSegment(List<int> passes)
        {
            for (int i = 0; i < passes.Count; ++i)
                m_PassCompileInfos[passes[i]].pass.queueObserver?.OnQueueFailed();
        }

        private void DrainAsync(ScriptableRenderContext context, ref GraphicsFence lastAsyncFence, ref bool hasQueuedAsync)
        {
            var drain = CommandBufferPool.Get();
            try
            {
                drain.SetExecutionFlags(CommandBufferExecutionFlags.AsyncCompute);
                GraphicsFence drainFence = drain.CreateAsyncGraphicsFence();
                QueueAsync(context, drain);
                lastAsyncFence = drainFence;
                hasQueuedAsync = true;
            }
            catch (Exception drainError)
            {
                m_UnrecoverableAsyncSubmission = true;
                Debug.LogException(drainError);
            }
            finally
            {
                drain.Clear();
                CommandBufferPool.Release(drain);
            }
        }
    }
}
