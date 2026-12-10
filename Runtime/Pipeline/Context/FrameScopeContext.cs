using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline
{
    /// <summary>
    /// The inputs of the frame-scope graph: the facts of one Render call that no camera owns, read once after the scene world
    /// commits and before the first camera (R5). Frame-scope passes (ray tracing scene build, global illumination) record from
    /// it and never read a camera: the interest point is a position the cameras gave, not a camera.
    /// </summary>
    internal readonly struct FrameScopeContext
    {
        internal readonly ScriptableRenderContext scriptableRenderContext;
        internal readonly int frame;
        internal readonly double realtime;
        internal readonly SceneWorld sceneWorld;
        // Cameras this Render call draws; 0 for a call without cameras.
        internal readonly int cameraCount;
        // The first camera's world position: where residency follows the viewer. Meaningful only when cameraCount > 0.
        internal readonly Vector3 interestPoint;

        internal FrameScopeContext(in FrameContext frameContext, SceneWorld sceneWorld, int cameraCount, Vector3 interestPoint)
        {
            scriptableRenderContext = frameContext.scriptableRenderContext;
            frame = frameContext.frame;
            realtime = frameContext.realtime;
            this.sceneWorld = sceneWorld;
            this.cameraCount = cameraCount;
            this.interestPoint = interestPoint;
        }
    }
}
