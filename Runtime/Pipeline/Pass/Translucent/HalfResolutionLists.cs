using System.Collections.Generic;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RendererUtils;

namespace InfinityTech.Rendering.Pipeline
{
    // Two native lists per camera. Start preparation before opaque recording, query only when each stage is reached.
    internal sealed class HalfResolutionLists
    {
        private readonly List<RendererList> m_Lists = new List<RendererList>(2);

        internal void Prepare(in ViewContext view, bool instancing)
        {
            m_Lists.Clear();
            Add(view, InfinityPassIDs.RasterTranslucentT0Pass, instancing);
            Add(view, InfinityPassIDs.RasterTranslucentT2Pass, instancing);
            view.scriptableRenderContext.PrepareRendererListsAsync(m_Lists);
        }

        private void Add(in ViewContext view, ShaderTagId tag, bool instancing)
        {
            var range = new RenderQueueRange(InfinityMeshPasses.HalfQueue, InfinityMeshPasses.HalfQueue);
            var parameters = CameraRendererLists.Create(view.cullingResults, view.camera, tag, range,
                SortingCriteria.CommonTransparent, TranslucentPass.LightingData | PerObjectData.MotionVectors, instancing);
            m_Lists.Add(view.scriptableRenderContext.CreateRendererList(ref parameters));
        }

        internal RendererList Get(in ViewContext view, bool beforeRefraction)
        {
            RendererList list = m_Lists[beforeRefraction ? 0 : 1];
            return view.scriptableRenderContext.QueryRendererListStatus(list) == RendererListStatus.kRendererListEmpty
                ? RendererList.nullRendererList : list;
        }
    }
}
