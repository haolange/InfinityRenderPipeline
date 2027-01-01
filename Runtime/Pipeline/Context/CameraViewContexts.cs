using System;
using InfinityTech.Rendering.AnalyticShadow;
using InfinityTech.Rendering.Decal;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.LightPipeline;
using InfinityTech.Rendering.Reflection;

namespace InfinityTech.Rendering.Pipeline
{
    /// <summary>
    /// Per-camera view contexts owned by <see cref="CameraFrameState"/> so multiple cameras can prepare, cull, and
    /// record inside a single frame-wide graph without clobbering shared scene-world singletons.
    /// </summary>
    internal sealed class CameraViewContexts : ICameraStateExtension
    {
        internal static readonly CameraExtensionKey<CameraViewContexts> Key = CameraExtensionKey<CameraViewContexts>.Default;
        // The four view contexts own direct GraphicsBuffers with FlushRetiredBuffers rather than pooled BufferHandles,
        // preserving LightResourceLifetimeTests release semantics (buffer.IsValid() == false after flush).
        internal static readonly Func<ResourcePool, CameraViewContexts> Factory = _ => new CameraViewContexts();

        internal readonly LightContext lights = new LightContext();
        internal readonly ReflectionContext reflections = new ReflectionContext();
        internal readonly DecalContext decals = new DecalContext();
        internal readonly AnalyticShadowContext analyticShadows = new AnalyticShadowContext();

        public void BeginFrame() { }
        public void CommitFrame(FrameFeatureSet features, int frameCount) { }
        public void RollbackFrame() { }
        public void CameraFailed(bool queueUncertain) { }

        public void FlushRetired(ResourceReuseFence fence)
        {
            lights.FlushRetiredBuffers();
            reflections.FlushRetiredBuffers();
            decals.FlushRetiredBuffers();
            analyticShadows.FlushRetiredBuffers();
        }

        public void Dispose(ResourceReuseFence fence) => Dispose();

        public void Dispose()
        {
            lights.Dispose();
            reflections.Dispose();
            decals.Dispose();
            analyticShadows.Dispose();
        }
    }
}
