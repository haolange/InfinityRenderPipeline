#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
using System;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    // The camera owns the selection. No graph handles survive the recording scope.
    public sealed class CameraDebugState
    {
        internal static readonly EDebugView[] views = (EDebugView[])Enum.GetValues(typeof(EDebugView));
        private readonly string[] m_Reasons = new string[views.Length];
        internal DebugUI.Panel[] panels;
        internal bool availabilityRequested;
        internal bool published;

        public InfinityDebugDisplaySettingsRendering rendering { get; } = new();
        public InfinityDebugDisplaySettingsLighting lighting { get; } = new();
        public EDebugView view { get; internal set; }
        public string notice { get; internal set; }
        public bool stable = true;

        internal bool StabilizeProjection()
        {
            if (!stable || view == EDebugView.None)
                return false;
            switch (view)
            {
                case EDebugView.MotionMagnitude:
                case EDebugView.TAAConfidence:
                case EDebugView.PreTonemapLuma:
                case EDebugView.AO:
                case EDebugView.SpecularVisibility:
                case EDebugView.SSR:
                case EDebugView.SSGI:
                case EDebugView.SSRTileClass:
                case EDebugView.SSRRayHit:
                case EDebugView.SSRConfidence:
                    return false;
                default:
                    return true;
            }
        }

        public void RequestAvailability() => availabilityRequested = true;

        public string UnavailableReason(EDebugView candidate)
        {
            if (candidate == EDebugView.None)
                return null;
            return published ? m_Reasons[(int)candidate] : "Waiting for this camera to render.";
        }

        internal void SetReason(EDebugView candidate, string reason)
        {
            m_Reasons[(int)candidate] = reason;
        }

        internal void InvalidateFrame()
        {
            rendering.Reset();
            lighting.Reset();
            published = false;
            notice = null;
        }

        internal void Reset()
        {
            InvalidateFrame();
            availabilityRequested = false;
            view = EDebugView.None;
            stable = true;
        }
    }
}
#endif
