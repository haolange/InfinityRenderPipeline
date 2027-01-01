using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using InfinityTech.Core;
using InfinityTech.Rendering.MeshPipeline;
using InfinityTech.Rendering.SceneModules;

namespace InfinityTech.Rendering.Pipeline
{
    /// <summary>
    /// The inputs of the frame-scope graph: the facts of one Render call that no camera owns, read once after the scene world
    /// commits and before the first camera (R5). Frame-scope passes (ray tracing scene build, global illumination) record from
    /// it and never read a camera: an interest point is a position a camera gave, not a camera.
    /// </summary>
    internal readonly struct FrameScopeContext
    {
        internal readonly ScriptableRenderContext scriptableRenderContext;
        internal readonly int frame;
        internal readonly bool replay;
        internal readonly double realtime;
        internal readonly SceneWorld sceneWorld;
        internal readonly EMeshDrawBackendPolicy meshBackendPolicy;
        // Cameras this Render call draws; 0 for a call without cameras.
        internal readonly int cameraCount;
        // The Game and Scene view cameras of this Render call: where resident data follows the viewers. Preview and
        // reflection cameras are not viewers; a call that draws only those has none. The list is the pipeline's, reused per
        // call: read it while recording, do not keep it.
        internal readonly List<ViewInterestPoint> interestPoints;

        internal FrameScopeContext(in FrameContext frameContext, SceneWorld sceneWorld, EMeshDrawBackendPolicy meshBackendPolicy, int cameraCount, List<ViewInterestPoint> interestPoints)
        {
            scriptableRenderContext = frameContext.scriptableRenderContext;
            frame = frameContext.frame;
            replay = frameContext.clock.replay;
            realtime = frameContext.realtime;
            this.sceneWorld = sceneWorld;
            this.meshBackendPolicy = meshBackendPolicy;
            this.cameraCount = cameraCount;
            this.interestPoints = interestPoints;
        }
    }
}
