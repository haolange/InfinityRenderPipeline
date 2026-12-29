using System;
using System.Collections.Generic;
using UnityEngine;
using InfinityTech.Rendering.SceneModules;
using InfinityTech.Rendering.GPUResource;
using InfinityTech.Rendering.RenderGraph;
using InfinityTech.Rendering.MeshPipeline;

namespace InfinityTech.Rendering.Pipeline
{
    /// <summary>
    /// The pipeline-lifetime root: every service that outlives a frame, built in dependency order and disposed in reverse.
    /// A frame's engine facts live in <see cref="FrameContext"/> and a camera's in <see cref="ViewContext"/>; neither is
    /// stored here. The root forwards nothing and no subsystem refers back to it: the pipeline hands each pass the services
    /// it reads.
    /// </summary>
    internal sealed class RenderContext : IDisposable
    {
        internal readonly ResourcePool resourcePool;
        internal readonly SceneWorld sceneWorld;
        internal readonly RGBuilder graph;
        internal readonly AtmosphereSharedCache atmosphereCache;
        internal readonly ShadingLookupTables shadingLookup;
        internal readonly ProbeVolumeIntegration probeVolumes;
        internal readonly InfinityRayTracingEnvironment rayTracing;
        internal readonly CameraStateTable cameras;
        // The scene wind (SceneWorld.wind), uploaded once per render call for every camera.
        internal readonly UniformBuffer<WindUniform> windUniform;
        // The global illumination constants (SceneWorld.globalIllumination), uploaded once per render call before the
        // frame-scope graph; receivers and the solver read them.
        internal readonly UniformBuffer<GlobalIllumination.GlobalIlluminationUniform> globalIlluminationUniform;
        // Pipeline-wide frame transactions in completion order; camera-owned ones live in CameraFrameState.
        internal readonly IFrameTransaction[] frameTransactions;

        // The capabilities give the mesh pass table and its shadow caster pass, and whether the pipeline lets its graph use
        // the async queue; the device still has to support it.
        internal RenderContext(in InfinityRenderPipelineAsset.Settings settings, ComputeShader meshDrawShader, in PipelineCapabilities capabilities)
        {
            try
            {
                resourcePool = new ResourcePool();
                sceneWorld = new SceneWorld(resourcePool, meshDrawShader, capabilities.meshPasses, capabilities.shadowCasterPass,
                    settings.globalIllumination, settings.supportGlobalIllumination);
                graph = new RGBuilder("RenderGraph", resourcePool, capabilities.asyncCompute && SystemInfo.supportsAsyncCompute);
                graph.SetMeshWorld(sceneWorld.meshes);
                atmosphereCache = new AtmosphereSharedCache(resourcePool);
                shadingLookup = new ShadingLookupTables(resourcePool);
                probeVolumes = new ProbeVolumeIntegration(settings);
                rayTracing = settings.enableRayTrace ? new InfinityRayTracingEnvironment(resourcePool) : null;
                cameras = new CameraStateTable(resourcePool);
                windUniform = new UniformBuffer<WindUniform>();
                globalIlluminationUniform = new UniformBuffer<GlobalIllumination.GlobalIlluminationUniform>();
                frameTransactions = new IFrameTransaction[]
                {
                    atmosphereCache, shadingLookup, sceneWorld.lights.shadowCache, sceneWorld.lights.cookieAtlas, sceneWorld.probes.atlas,
                    sceneWorld.decals.textures, sceneWorld.wind, sceneWorld.globalIllumination
                };
            }
            catch (Exception constructionFailure)
            {
                try { Dispose(); }
                catch (Exception cleanupFailure) { throw new AggregateException(constructionFailure, cleanupFailure); }
                throw;
            }
        }

        // Reverse construction order. A recorded graph is cleared first: its draw lists and camera reads return to their
        // owners before those dispose. Construction rollback reaches here with the later services unbuilt.
        public void Dispose()
        {
            var failures = new List<Exception>();
            void Release(Action action)
            {
                try { action(); }
                catch (Exception error) { failures.Add(error); }
            }
            if (graph != null) Release(graph.ClearRecordedGraph);
            if (globalIlluminationUniform != null) Release(globalIlluminationUniform.Dispose);
            if (windUniform != null) Release(windUniform.Dispose);
            if (cameras != null) Release(cameras.Dispose);
            if (rayTracing != null) Release(rayTracing.Dispose);
            if (probeVolumes != null) Release(probeVolumes.Dispose);
            if (shadingLookup != null) Release(shadingLookup.Dispose);
            if (atmosphereCache != null) Release(atmosphereCache.Dispose);
            if (graph != null) Release(graph.Dispose);
            if (sceneWorld != null) Release(sceneWorld.Dispose);
            if (resourcePool != null) Release(resourcePool.Dispose);
            if (failures.Count == 1)
            {
                throw failures[0];
            }
            if (failures.Count > 1)
            {
                throw new AggregateException(failures);
            }
        }
    }
}
