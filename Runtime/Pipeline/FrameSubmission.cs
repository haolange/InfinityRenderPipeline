using System;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    internal interface IFrameSubmission
    {
        bool NativeSubmitted { get; }
        void Queue(CommandBuffer commands);
        void Submit();
    }

    internal struct ContextFrameSubmission : IFrameSubmission
    {
        private readonly ScriptableRenderContext m_Context;
        public bool NativeSubmitted { get; private set; }
        internal ContextFrameSubmission(ScriptableRenderContext context) { m_Context = context; NativeSubmitted = false; }
        public void Queue(CommandBuffer commands)
        {
            using var queueScope = PipelineCpuMarkers.s_FrameQueueFences.Auto();
            m_Context.ExecuteCommandBuffer(commands);
        }

        public void Submit()
        {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            using (new PipelineFrameMeasurement.NativeSubmitScope(true))
#endif
            {
                using var nativeScope = PipelineCpuMarkers.s_FrameNativeSubmit.Auto();
                m_Context.Submit();
            }
            NativeSubmitted = true;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            PipelineDiagnostics.AfterNativeSubmit();
#endif
        }
    }

    internal static class FrameSubmission
    {
        internal static bool Execute<T>(T submission, CommandBuffer commands, ref Exception firstError, out bool submitted, out bool fenceCommandsQueued, out bool nativeSubmitted)
            where T : IFrameSubmission
        {
            bool queued = false;
            submitted = false;
            try { submission.Queue(commands); queued = true; }
            catch (Exception error) { if (firstError == null) firstError = error; }
            // Queue failure cannot undo earlier accepted work from other passes/cameras.
            try { submission.Submit(); submitted = true; }
            catch (Exception error) { if (firstError == null) firstError = error; }
            fenceCommandsQueued = queued;
            nativeSubmitted = submission.NativeSubmitted;
            return queued && submitted;
        }
    }
}
