using UnityEngine;

namespace InfinityTech.Rendering.Pipeline
{
    // Scene view wire drawing: none, the wireframe over the shaded image (Shaded Wireframe), or the wireframe alone (Wireframe).
    internal enum ESceneWireMode
    {
        None,
        Overlay,
        Only,
    }

    // Resolved once per camera. An encoded output target never aliases a display-linear resource.
    internal readonly struct OutputPlan
    {
        internal readonly bool linearIntermediate;
        internal readonly bool uiOverlay;
        internal readonly ESceneWireMode wire;
        internal readonly bool gizmos;
        // A diagnostics pass (debug view) writes the output from the linear intermediate; false in release builds.
        internal readonly bool debugOutput;
        internal bool editorDepth => wire != ESceneWireMode.None || gizmos;

        internal OutputPlan(bool uiOverlay, EOutputEncodePolicy policy, bool debugOutput,
            bool linearCapture, ESceneWireMode wire, bool gizmos)
        {
            this.uiOverlay = uiOverlay;
            this.wire = wire;
            this.gizmos = gizmos;
            this.debugOutput = debugOutput;
            // A struct constructor cannot read a property of this before every field is assigned.
            linearIntermediate = debugOutput || linearCapture || wire != ESceneWireMode.None || gizmos ||
                (uiOverlay && policy != EOutputEncodePolicy.HardwareSRGB);
        }

        internal static bool CoversTarget(Rect normalizedViewport) =>
            normalizedViewport.x == 0 && normalizedViewport.y == 0 &&
            normalizedViewport.width == 1 && normalizedViewport.height == 1;
    }
}
