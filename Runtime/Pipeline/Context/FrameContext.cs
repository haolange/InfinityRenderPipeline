using UnityEngine;
using UnityEngine.Rendering;

namespace InfinityTech.Rendering.Pipeline
{
    // Only logical inputs span debugger redraws. Native contexts, fences and queue epochs never do.
    internal struct FrameClock
    {
        internal int frame;
        internal double realtime;
        internal double sceneTime;
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
        internal bool replay;
#else
        internal bool replay => false;
#endif

        internal bool Sample()
        {
#if UNITY_EDITOR || UNITY_ENABLE_CHECKS
            bool debugging = FrameDebugger.enabled;
            if (debugging && replay)
            {
                return false;
            }
            replay = debugging;
#endif
            frame = Time.frameCount;
            realtime = Time.realtimeSinceStartupAsDouble;
            sceneTime = Application.isPlaying ? Time.timeAsDouble : realtime;
            return true;
        }
    }

    // One Render call's engine facts, read once when the call begins (R5) and passed down by value. Nothing stores it past
    // the call: the scriptable render context is valid only inside it.
    internal readonly struct FrameContext
    {
        internal readonly ScriptableRenderContext scriptableRenderContext;
        internal readonly FrameClock clock;
        internal int frame => clock.frame;
        internal double realtime => clock.realtime;
        internal readonly ShadowmaskMode shadowmaskMode;

        internal FrameContext(ScriptableRenderContext scriptableRenderContext, in FrameClock clock)
        {
            this.scriptableRenderContext = scriptableRenderContext;
            this.clock = clock;
            shadowmaskMode = QualitySettings.shadowmaskMode;
        }
    }
}
